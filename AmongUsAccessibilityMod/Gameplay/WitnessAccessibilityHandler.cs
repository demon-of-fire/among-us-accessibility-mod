using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using AmongUsAccessibilityMod.Speech;

namespace AmongUsAccessibilityMod.Gameplay;

// Announces critical in-world events (kills, vents) ONLY when the local player would actually be
// able to see them — i.e. within their current light radius and not blocked by a wall. This mirrors
// what a sighted player perceives: you don't learn about a kill across the map or through a wall,
// because you couldn't see it either. The light radius comes from the game's own
// ShipStatus.CalculateLightRadius, so it already shrinks during a Lights sabotage and is larger for
// Impostors. See [[design-preserve-blind-player-experience]].
public static class WitnessAccessibilityHandler {
    // World-unit multiplier applied to the game's light radius before the distance test. Tuned in-game
    // against what a sighted player can actually see; 1.0 treats the returned light radius as the
    // visible radius directly.
    private const float VisionScale = 1.0f;

    // Diagnostic logging of each event's visibility decision (distance / radius / blocked).
    private static readonly bool LogVisibility = false;

    // When true, also announce YOUR OWN kills/vents/tasks (normally skipped, since you already know).
    // Used for solo testing; off for real play.
    private static readonly bool AnnounceOwnActions = false;

    // Returns true if the local player can currently see `actor`: within their light radius (the
    // game's own ShipStatus.CalculateLightRadius, which shrinks with Lights sabotage and is larger for
    // Impostors) AND with no wall between. (We tried CosmeticsLayer.Visible as a "rendered" signal but
    // the in-game log proved it's true for everyone everywhere — it means "cosmetics are drawing", not
    // "I can see them" — so it's not used.) A failed radius read counts as NOT visible, so the gate
    // can never silently fall open.
    public static bool CanSee(PlayerControl actor, out string why) {
        why = "";
        try {
            var me = PlayerControl.LocalPlayer;
            if (me == null) { why = "no local player"; return false; }

            // A dead player (ghost) can roam freely and sees everything.
            if (GameplayAccessibilityHandler.IsPlayerDead(me)) { why = "ghost"; return true; }
            if (actor == null) { why = "no actor"; return false; }

            Vector2 from = me.GetTruePosition();
            Vector2 to = actor.GetTruePosition();
            float dist = Vector2.Distance(from, to);
            float radius = LocalLightRadius() * VisionScale;

            bool inRange = radius > 0f && dist <= radius;
            bool blocked = inRange && IsWallBetween(from, to);
            bool visible = inRange && !blocked;

            if (LogVisibility) {
                why = $"dist={dist:0.0} radius={radius:0.0} inRange={inRange} blocked={blocked} -> {visible}";
            }
            return visible;
        }
        catch (Exception e) {
            why = "error: " + e.Message;
            return false;
        }
    }

    // ShipStatus.CalculateLightRadius(localData) via reflection — the param type differs between the
    // pinned GameLibs (PlayerInfo) and the live runtime (NetworkedPlayerInfo), so we can't call it
    // directly. Returns 0 if unavailable (treated as "no range limit" by the caller).
    private static float LocalLightRadius() {
        try {
            var ship = ShipStatus.Instance;
            if (ship == null) return 0f;
            var me = PlayerControl.LocalPlayer;
            // Data is a field in GameLibs but a property at runtime, so read it reflectively.
            var data = me == null ? null : GetMember(me, "Data");

            var method = ship.GetType().GetMethod("CalculateLightRadius",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (method == null) return 0f;
            var result = method.Invoke(ship, new object[] { data });
            return result is float f ? f : 0f;
        }
        catch {
            return 0f;
        }
    }

    // Property-first reflective read (field-in-GameLibs / property-at-runtime trap).
    private static object GetMember(object source, string name) {
        if (source == null) return null;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var type = source.GetType();
        var prop = type.GetProperty(name, flags);
        if (prop != null && prop.GetIndexParameters().Length == 0) {
            try { return prop.GetValue(source); } catch { }
        }
        var field = type.GetField(name, flags);
        if (field != null) {
            try { return field.GetValue(source); } catch { }
        }
        return null;
    }

    private static bool IsWallBetween(Vector2 from, Vector2 to) {
        Vector2 delta = to - from;
        float dist = delta.magnitude;
        if (dist < 0.05f) return false;
        var hit = Physics2D.Raycast(from, delta.normalized, dist - 0.05f, Constants.ShipAndObjectsMask);
        return hit.collider != null;
    }

    public static void OnKill(PlayerControl killer, PlayerControl victim) {
        try {
            if (killer == null || victim == null) return;
            if (!InActivePlay()) return;
            if (!AccessibilityOptions.WitnessAnnouncements.Value) return;

            // You always perceive a kill you're part of (a sighted player would see the animation).
            if (killer.AmOwner) {                             // you did it; you know
                if (AnnounceOwnActions) {
                    string r = RoomAt(victim.GetTruePosition());
                    SpeechSynthesizer.SpeakText($"You killed {Label(victim)}{(string.IsNullOrEmpty(r) ? "" : $" in {r}")}");
                }
                return;
            }
            if (victim.AmOwner) {
                SpeechSynthesizer.SpeakText($"{Label(killer)} killed you");
                return;
            }

            // Gate on the killer's visibility — both are co-located, but the victim is becoming a body
            // (its rendered state flips), so the still-live killer is the stable signal.
            bool visible = CanSee(killer, out string why);
            if (LogVisibility) Log($"[witness] kill {Label(killer)}->{Label(victim)} {why}");
            if (!visible) return;

            string room = RoomAt(victim.GetTruePosition());
            string where = string.IsNullOrEmpty(room) ? "" : $" in {room}";
            SpeechSynthesizer.SpeakText($"{Label(killer)} killed {Label(victim)}{where}");
        }
        catch (Exception e) {
            Log($"[witness] kill error: {e.Message}");
        }
    }

    public static void OnVent(Vent vent, PlayerControl player, bool entering) {
        try {
            if (vent == null || player == null) return;
            if (!InActivePlay()) return;
            if (!AccessibilityOptions.WitnessAnnouncements.Value) return;
            if (player.AmOwner) {                              // you're venting; you know
                if (AnnounceOwnActions) {
                    string r = RoomAt(player.GetTruePosition());
                    string v = entering ? "vented" : "climbed out of a vent";
                    SpeechSynthesizer.SpeakText($"You {v}{(string.IsNullOrEmpty(r) ? "" : $" in {r}")}");
                }
                return;
            }

            bool visible = CanSee(player, out string why);
            if (LogVisibility) Log($"[witness] vent {Label(player)} enter={entering} {why}");
            if (!visible) return;

            string room = RoomAt(player.GetTruePosition());
            string where = string.IsNullOrEmpty(room) ? "" : $" in {room}";
            string verb = entering ? "vented" : "climbed out of a vent";
            SpeechSynthesizer.SpeakText($"{Label(player)} {verb}{where}");
        }
        catch (Exception e) {
            Log($"[witness] vent error: {e.Message}");
        }
    }

    // The tasks whose completion plays an animation other players can SEE (when the host has Visual
    // Tasks enabled). Only these are safe to announce as a witnessed alibi — a bystander can't see a
    // non-visual task, so neither should the blind player. Value = past-tense phrase to speak.
    private static readonly Dictionary<string, string> VisualTaskPhrases = new() {
        { "SubmitScan", "did the medbay scan" },
        { "ClearAsteroids", "cleared asteroids" },
        { "PrimeShields", "primed the shields" },
        { "EmptyGarbage", "emptied the garbage" },
        { "EmptyChute", "emptied the garbage" },
    };

    // Fired on every client when any player completes a task. We announce it only if it's a VISUAL
    // task, visual tasks are enabled, and the doer is in sight — i.e. exactly when a sighted player
    // would witness the animation and could vouch for them.
    public static void OnTaskCompleted(PlayerControl player, uint taskId) {
        try {
            if (player == null || !InActivePlay()) return;
            if (!AccessibilityOptions.WitnessAnnouncements.Value) return;

            object task = FindTaskById(player, taskId);
            if (task == null) return;
            string type = GetMember(task, "TaskType")?.ToString() ?? "";
            if (!VisualTaskPhrases.TryGetValue(type, out string phrase)) return;   // not a visual task

            if (player.AmOwner) {                                                  // you did it; you know
                if (AnnounceOwnActions) {
                    string r = RoomAt(player.GetTruePosition());
                    SpeechSynthesizer.SpeakText($"You {phrase}{(string.IsNullOrEmpty(r) ? "" : $" in {r}")}");
                }
                return;
            }

            // Visual tasks off → no animation plays, so a sighted player sees nothing; stay silent.
            if (!VisualTasksEnabled()) return;

            bool visible = CanSee(player, out string why);
            if (LogVisibility) Log($"[witness] task {Label(player)} {type} {why}");
            if (!visible) return;

            string room = RoomAt(player.GetTruePosition());
            string where = string.IsNullOrEmpty(room) ? "" : $" in {room}";
            SpeechSynthesizer.SpeakText($"{Label(player)} {phrase}{where}");
        }
        catch (Exception e) {
            Log($"[witness] task error: {e.Message}");
        }
    }

    // Find a player's task by its network Id. myTasks is an il2cpp List<PlayerTask> (no .NET
    // IEnumerable), so enumerate by reflected Count + get_Item.
    private static object FindTaskById(PlayerControl player, uint id) {
        var myTasks = GetMember(player, "myTasks");
        int n = ListCount(myTasks);
        for (int i = 0; i < n; i++) {
            var t = ListItem(myTasks, i);
            if (t == null) continue;
            var tid = GetMember(t, "Id");
            try { if (tid != null && Convert.ToUInt32(tid) == id) return t; } catch { }
        }
        return null;
    }

    private static int ListCount(object list) {
        var v = GetMember(list, "Count") ?? GetMember(list, "Length");
        try { return v == null ? 0 : Convert.ToInt32(v); } catch { return 0; }
    }

    private static object ListItem(object list, int i) {
        if (list == null) return null;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var getItem = list.GetType().GetMethod("get_Item", flags, null, new[] { typeof(int) }, null);
        if (getItem != null) {
            try { return getItem.Invoke(list, new object[] { i }); } catch { }
        }
        return null;
    }

    // GameOptionsManager.Instance.CurrentGameOptions.GetBool(BoolOptionNames.VisualTasks). The runtime
    // IGameOptions.GetBool + BoolOptionNames aren't in the pinned GameLibs, so resolve everything
    // reflectively (type by name, enum by parse). Defaults to true if it can't be read so the feature
    // still works; the real-game log will surface any read failure.
    private static bool VisualTasksEnabled() {
        try {
            var mgrType = AccessTools.TypeByName("GameOptionsManager");
            var inst = mgrType?.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public)?.GetValue(null);
            var opts = GetMember(inst, "CurrentGameOptions");
            if (opts == null) return true;
            var getBool = opts.GetType().GetMethod("GetBool", BindingFlags.Instance | BindingFlags.Public);
            if (getBool == null) return true;
            var enumType = getBool.GetParameters()[0].ParameterType;
            object val = Enum.Parse(enumType, "VisualTasks");
            return getBool.Invoke(opts, new[] { val }) is bool b ? b : true;
        }
        catch {
            return true;
        }
    }

    // Active gameplay: ship present and no meeting open (kills/vents can't be witnessed mid-meeting).
    private static bool InActivePlay() {
        try {
            return ShipStatus.Instance != null && MeetingHud.Instance == null;
        }
        catch {
            return false;
        }
    }

    // Players are identified by colour (how you vote and call them out), so announce by colour.
    private static string Label(PlayerControl p) {
        return GameplayAccessibilityHandler.ColorName(GameplayAccessibilityHandler.GetPlayerColorId(p));
    }

    private static string RoomAt(Vector2 pos) {
        string room = GameplayAccessibilityHandler.GetRoomNameAt(pos);
        return string.Equals(room, "hallway", StringComparison.OrdinalIgnoreCase) ? "" : room;
    }

    private static void Log(string msg) {
        try { AmongUsAccessibilityModPlugin.Instance?.Log?.LogInfo(msg); } catch { }
    }
}

// Every client runs MurderPlayer to play the kill animation, so this fires for all kills. The runtime
// signature is MurderPlayer(PlayerControl, MurderResultFlags) while the pinned GameLibs has only
// MurderPlayer(PlayerControl) — patching by name (it isn't overloaded at runtime) resolves correctly,
// and we only need the instance (killer) plus argument 0 (victim).
[HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.MurderPlayer))]
public static class WitnessMurderPatch {
    public static void Postfix(PlayerControl __instance, [HarmonyArgument(0)] PlayerControl target) {
        WitnessAccessibilityHandler.OnKill(__instance, target);
    }
}

[HarmonyPatch(typeof(Vent), nameof(Vent.EnterVent))]
public static class WitnessEnterVentPatch {
    public static void Postfix(Vent __instance, [HarmonyArgument(0)] PlayerControl pc) {
        WitnessAccessibilityHandler.OnVent(__instance, pc, true);
    }
}

// Runs on every client when any player completes a task (RpcCompleteTask -> CompleteTask), so it
// catches remote players' visual-task completions. Same signature in GameLibs and runtime.
[HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.CompleteTask))]
public static class WitnessCompleteTaskPatch {
    public static void Postfix(PlayerControl __instance, [HarmonyArgument(0)] uint idx) {
        WitnessAccessibilityHandler.OnTaskCompleted(__instance, idx);
    }
}
