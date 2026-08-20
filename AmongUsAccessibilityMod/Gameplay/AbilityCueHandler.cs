using System;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using AmongUsAccessibilityMod.Audio;
using AmongUsAccessibilityMod.Speech;
using UnityEngine;

namespace AmongUsAccessibilityMod.Gameplay;

// Plays a cue the instant an ability becomes usable, so a blind player knows when
// they can actually act:
//   * Kill button  -> a short beep panned toward the killable target. Fires only
//     when off cooldown AND a target is in range (i.e. you really can kill now).
//   * Ability button (Shapeshifter, Phantom, Engineer, Scientist, ...) -> spoken
//     "Ability ready" when it comes off cooldown, but only while the role actually
//     has an ability button shown.
//
// Button state is read via reflection: isCoolingDown / currentTarget are FIELDS in
// the pinned GameLibs but PROPERTIES in the live runtime, so direct access would
// throw MissingFieldException at runtime. Property-first-then-field works on both.
public class AbilityCueHandler {
    private readonly ManualLogSource log;

    // Edge detection so each cue fires once when the ability turns available,
    // not every frame it stays available.
    private bool wasKillable;
    private bool wasAbilityReady;
    private int lastKillCeil = -1;

    // Cooldown milestones announced as the kill timer counts down, so a blind
    // Impostor can anticipate the kill button without staring at the HUD.
    private static readonly int[] killMilestones = { 15, 10, 5, 3 };

    public AbilityCueHandler(ManualLogSource log) {
        this.log = log;
    }

    private bool wasKillReady;

    public void Poll() {
        try {
            // Only cue during live gameplay — not in menus, meetings, or while dead,
            // where button/timer state is paused or meaningless.
            if (!InActivePlay()) {
                wasKillable = false;
                wasKillReady = false;
                wasAbilityReady = false;
                return;
            }

            var hud = GetStatic("HudManager", "Instance");
            PollKill(hud);
            PollAbility(hud);
        } catch {
            // Best-effort, like the rest of the mod.
        }
    }

    private void PollKill(object hud) {
        var me = PlayerControl.LocalPlayer;
        if (me == null || !LocalCanKill(me)) {
            wasKillReady = false;
            wasKillable = false;
            lastKillCeil = -1;
            return;
        }

        // Drive "Kill ready" off the kill timer rather than the button UI: it is
        // role-driven, always present, and not dependent on a target being nearby
        // (so it fires even when nobody is in range yet).
        float timer = GetFloat(me, "killTimer") ?? 1f;
        bool ready = timer <= 0.05f;
        if (ready && !wasKillReady) {
            SpeechSynthesizer.SpeakText("Kill ready");
        }
        wasKillReady = ready;

        // Countdown milestones while the timer is running down (not while ready).
        if (!ready && AccessibilityOptions.KillCooldownCallouts.Value) {
            int ceil = Mathf.CeilToInt(timer);
            if (ceil != lastKillCeil) {
                foreach (int milestone in killMilestones) {
                    if (ceil <= milestone && lastKillCeil > milestone) {
                        SpeechSynthesizer.SpeakText($"Kill in {milestone} seconds");
                        break;
                    }
                }
                lastKillCeil = ceil;
            }
        } else {
            lastKillCeil = Mathf.CeilToInt(timer);
        }

        // Bonus: when ready AND a valid victim is in range, beep toward them.
        object target = null;
        if (ready && hud != null) {
            var button = GetMember(hud, "KillButton");
            if (button != null) target = GetMember(button, "currentTarget");
        }
        bool killable = target != null;
        if (killable && !wasKillable) {
            PlayKillCue(target, me);
        }
        wasKillable = killable;
    }

    private static bool LocalCanKill(PlayerControl me) {
        var role = GameplayAccessibilityHandler.GetRoleBehaviour(me);
        if (role == null) return false;
        // CanUseKillButton is true for Impostor/Shapeshifter, false for crewmates
        // and non-killing roles like Phantom — exactly the gate we want.
        if (GetMember(role, "CanUseKillButton") is bool b) return b;
        return GameplayAccessibilityHandler.IsImpostorRole(me);
    }

    private static bool InActivePlay() {
        try {
            if (GetStatic("ShipStatus", "Instance") == null) return false;
            if (GetStatic("MeetingHud", "Instance") != null) return false;
            var me = PlayerControl.LocalPlayer;
            if (me == null || GameplayAccessibilityHandler.IsPlayerDead(me)) return false;
            return true;
        } catch {
            return false;
        }
    }

    private void PollAbility(object hud) {
        var button = GetMember(hud, "AbilityButton");
        // Hidden for roles without an ability (plain crewmate / impostor), so the
        // active check keeps this from firing when there is nothing to use.
        bool ready = button != null && IsButtonActive(button) && !GetBool(button, "isCoolingDown");

        if (ready && !wasAbilityReady) {
            SpeechSynthesizer.SpeakText("Ability ready");
        }
        wasAbilityReady = ready;
    }

    private void PlayKillCue(object targetObj, PlayerControl me) {
        float pan = 0f;
        try {
            if (me != null && targetObj is PlayerControl target) {
                Vector2 from = (Vector2)me.GetTruePosition();
                Vector2 to = (Vector2)target.GetTruePosition();
                pan = BeepSynthesizer.PanFromPositions(from, to);
            }
        } catch {
        }
        // Distinct pitch from the task-complete (880) and player-scan (720) beeps.
        BeepSynthesizer.Play(600f, pan, 0.16f);
    }

    private static float? GetFloat(object obj, string name) {
        var v = GetMember(obj, name);
        if (v is float f) return f;
        if (v is double d) return (float)d;
        return null;
    }

    // ---- reflection helpers (property first, then field) ----

    private static bool IsButtonActive(object button) {
        var v = GetMember(button, "isActiveAndEnabled");
        return v is bool b ? b : true;
    }

    private static bool GetBool(object obj, string name) {
        return GetMember(obj, name) is bool b && b;
    }

    private static object GetMember(object obj, string name) {
        if (obj == null) return null;
        try {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var type = obj.GetType();
            var prop = type.GetProperty(name, flags);
            if (prop != null && prop.GetIndexParameters().Length == 0) return prop.GetValue(obj);
            var field = type.GetField(name, flags);
            return field?.GetValue(obj);
        } catch {
            return null;
        }
    }

    private static object GetStatic(string typeName, string member) {
        try {
            var type = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType(typeName))
                .FirstOrDefault(t => t != null);
            if (type == null) return null;

            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var prop = type.GetProperty(member, flags);
            if (prop != null) return prop.GetValue(null);
            var field = type.GetField(member, flags);
            return field?.GetValue(null);
        } catch {
            return null;
        }
    }
}
