using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using AmongUsAccessibilityMod.Audio;
using AmongUsAccessibilityMod.Speech;
using UnityEngine;
using GameConsole = global::Console;

namespace AmongUsAccessibilityMod.Gameplay;

public sealed class GameplayAccessibilityHandler {
    private readonly ManualLogSource logger;
    private readonly ConfigEntry<KeyCode> findBodyKey;
    private readonly ConfigEntry<KeyCode> findPlayerKey;
    private readonly ConfigEntry<KeyCode> autoTaskKey;
    private readonly ConfigEntry<KeyCode> hudStatusKey;

    private bool bodyKeyHeld;
    private bool playerKeyHeld;
    private bool autoTaskKeyHeld;
    private bool hudStatusKeyHeld;
    private bool wasDead;
    private int lastTaskBarPct = -1;


    public GameplayAccessibilityHandler(
        ManualLogSource log,
        ConfigEntry<KeyCode> bodyKey,
        ConfigEntry<KeyCode> playerKey,
        ConfigEntry<KeyCode> taskKey,
        ConfigEntry<KeyCode> statusKey) {
        logger = log;
        findBodyKey = bodyKey;
        findPlayerKey = playerKey;
        autoTaskKey = taskKey;
        hudStatusKey = statusKey;
    }

    public void HandleUpdate(PlayerControl player) {
        if (player == null || !player.AmOwner) return;

        // Announce your own death the moment it happens (edge-triggered; resets itself
        // on the next game when the player comes back alive).
        bool dead = IsPlayerDead(player);
        if (dead && !wasDead && AccessibilityOptions.OwnDeath.Value) {
            SpeechSynthesizer.SpeakText("You died.");
        }
        wasDead = dead;

        // Call out game-wide task bar milestones so a blind crewmate knows how close
        // the team is to finishing (everyone sees the vanilla bar, so no role check).
        TrackTaskBarProgress();

        // Advance any task being performed, regardless of input focus.
        UpdatePendingTask(player);

        // While an interactive minigame is open, its driver owns the keyboard.
        if (MinigameAccessibilityHandler.IsActive) {
            bodyKeyHeld = false;
            playerKeyHeld = false;
            autoTaskKeyHeld = false;
            hudStatusKeyHeld = false;
            return;
        }

        if (IsTextInputFocused()) {
            bodyKeyHeld = false;
            playerKeyHeld = false;
            autoTaskKeyHeld = false;
            hudStatusKeyHeld = false;
            return;
        }

        RunOnKey(findBodyKey.Value, ref bodyKeyHeld, () => AnnounceClosestBody(player));
        RunOnPlayerKey(() => AnnounceClosestPlayer(player));
        // Impostors have no real tasks, so the task key instead reports what they
        // can sabotage; everyone else uses it to auto-use the nearest task.
        RunOnKey(autoTaskKey.Value, ref autoTaskKeyHeld, () => {
            if (IsImpostorRole(player)) DetectClosestSabotage(player);
            else UseClosestTask(player);
        });
        RunOnKey(hudStatusKey.Value, ref hudStatusKeyHeld, () => AnnounceStatus(player));
    }

    private static void RunOnKey(KeyCode key, ref bool held, Action action) {
        if (key == KeyCode.None) {
            held = false;
            return;
        }

        bool down = Input.GetKey(key);
        if (down && !held) action();
        held = down;
    }

    private void RunOnPlayerKey(Action action) {
        if (findPlayerKey.Value == KeyCode.None) {
            playerKeyHeld = false;
            return;
        }

        bool down = Input.GetKey(findPlayerKey.Value);
        if (down && !playerKeyHeld) action();
        playerKeyHeld = down;
    }

    private void AnnounceClosestBody(PlayerControl player) {
        var playerPosition = (Vector2)player.GetTruePosition();
        DeadBody closest = null;
        float closestDistance = float.MaxValue;

        foreach (var body in UnityEngine.Object.FindObjectsOfType<DeadBody>()) {
            if (body == null) continue;
            float distance = Vector2.Distance(playerPosition, body.TruePosition);
            if (distance < closestDistance) {
                closest = body;
                closestDistance = distance;
            }
        }

        if (closest == null) {
            SpeechSynthesizer.SpeakText("No dead bodies found");
            return;
        }

        var direction = Direction(playerPosition, closest.TruePosition);
        var pan = BeepSynthesizer.PanFromPositions(playerPosition, closest.TruePosition);
        BeepSynthesizer.Play(330f + Mathf.Clamp(8f - closestDistance, 0f, 8f) * 30f, pan, 0.28f);
        SpeechSynthesizer.SpeakText($"Dead body {direction}, {Mathf.Round(closestDistance * 10f) / 10f} meters");
    }

    private void AnnounceClosestPlayer(PlayerControl player) {
        var playerPosition = (Vector2)player.GetTruePosition();
        string currentRoom = GetRoomNameAt(playerPosition);
        var playersInRoom = new List<(PlayerControl Player, float Distance)>();

        foreach (var other in UnityEngine.Object.FindObjectsOfType<PlayerControl>()) {
            if (other == null || other == player || IsPlayerDead(other)) continue;
            var otherPosition = (Vector2)other.GetTruePosition();
            if (!string.Equals(GetRoomNameAt(otherPosition), currentRoom, StringComparison.OrdinalIgnoreCase)) continue;

            playersInRoom.Add((other, Vector2.Distance(playerPosition, otherPosition)));
        }

        if (playersInRoom.Count == 0) {
            SpeechSynthesizer.SpeakText(string.IsNullOrWhiteSpace(currentRoom)
                ? "No living players found nearby"
                : $"No living players in {currentRoom}");
            return;
        }

        var closest = playersInRoom.OrderBy(p => p.Distance).First();
        var targetPosition = (Vector2)closest.Player.GetTruePosition();
        var pan = BeepSynthesizer.PanFromPositions(playerPosition, targetPosition);
        BeepSynthesizer.Play(720f + Mathf.Clamp(8f - closest.Distance, 0f, 8f) * 35f, pan, 0.16f);

        var descriptions = playersInRoom
            .OrderBy(p => p.Distance)
            .Select(p => {
                var otherPosition = (Vector2)p.Player.GetTruePosition();
                return $"{DescribePlayer(p.Player)} {Direction(playerPosition, otherPosition)}, {Mathf.Round(p.Distance * 10f) / 10f} meters";
            });

        string roomText = string.IsNullOrWhiteSpace(currentRoom) ? "nearby" : $"in {currentRoom}";
        SpeechSynthesizer.SpeakText($"{playersInRoom.Count} living {(playersInRoom.Count == 1 ? "player" : "players")} {roomText}: {string.Join("; ", descriptions)}");
    }

    // A pure locator: pings toward the nearest unfinished task and announces its direction and
    // distance. It does NOT open or complete anything — you walk over (using T to navigate within
    // the room) and open the task yourself with the in-game use key, then play it by ear via the
    // interactive minigame drivers. (Previously this auto-opened/auto-completed tasks; now that the
    // minigames are accessible that shortcut is no longer needed.)
    private void UseClosestTask(PlayerControl player) {
        var playerPosition = player.GetTruePosition();
        GameConsole closest = null;
        float closestDistance = float.MaxValue;

        foreach (var console in UnityEngine.Object.FindObjectsOfType<Console>()) {
            if (console == null) continue;

            var task = console.FindTask(player);
            if (task == null || task.IsComplete || !task.ValidConsole(console)) continue;
            if (console.onlyFromBelow && playerPosition.y > console.transform.position.y) continue;

            float distance = Vector2.Distance(playerPosition, console.transform.position);
            if (distance < closestDistance) {
                closest = console;
                closestDistance = distance;
            }
        }

        if (closest == null) {
            SpeechSynthesizer.SpeakText("No tasks remaining");
            return;
        }

        var pan = BeepSynthesizer.PanFromPositions(playerPosition, closest.transform.position);
        BeepSynthesizer.Play(520f + Mathf.Clamp(8f - closestDistance, 0f, 8f) * 25f, pan, 0.2f);
        SpeechSynthesizer.SpeakText($"{TaskName(closest)} {Direction(playerPosition, closest.transform.position)}, {Mathf.Round(closestDistance * 10f) / 10f} meters");
    }

    // When a by-ear driver (Stabilize Steering / NavigationMinigame) finishes a task whose own
    // completion trigger we can't reach through the interop, it raises this flag and we commit the
    // task here through the reliable NextStep/Complete path. Called every frame from HandleUpdate.
    private void UpdatePendingTask(PlayerControl player) {
        if (MinigameAccessibilityHandler.RequestPendingTaskComplete) CommitByEarTask(player);
    }

    // Locates the open steering task on the local player and commits it via the proven
    // console.Use + NextStep/Complete path (the minigame's own completion never fires for it).
    private void CommitByEarTask(PlayerControl player) {
        MinigameAccessibilityHandler.RequestPendingTaskComplete = false;

        PlayerTask task = null;
        GameConsole console = null;
        string name = "steering";
        foreach (var c in UnityEngine.Object.FindObjectsOfType<Console>()) {
            if (c == null) continue;
            var t = c.FindTask(player);
            if (t == null || t.IsComplete) continue;
            var type = GetInstanceMemberValue(t, "TaskType");
            if (type != null && type.ToString().Equals("StabilizeSteering", StringComparison.OrdinalIgnoreCase)) {
                task = t; console = c; name = TaskName(c); break;
            }
        }

        if (task == null) {
            SpeechSynthesizer.SpeakText("Could not complete steering");
            return;
        }

        try {
            CompleteTask(task, console);
            PlayCompletionFeedback();
            CloseOpenTaskWindow();
            SpeechSynthesizer.SpeakText($"Completed {name}");
        }
        catch (Exception e) {
            logger.LogWarning($"[nav-commit] failed: {e}");
            SpeechSynthesizer.SpeakText("Could not complete steering");
        }
    }

    // Spoken status readout bound to a hotkey. Leads with the player's color
    // (the main ask) and adds the context that is otherwise invisible without
    // sight: role, alive/dead, current room, task progress, players still alive,
    // and — for killers — the kill cooldown.
    private void AnnounceStatus(PlayerControl player) {
        try {
            if (player == null) {
                SpeechSynthesizer.SpeakText("Status unavailable");
                return;
            }

            var parts = new List<string> { $"You are {ColorName(GetPlayerColorId(player))}" };

            string role = GetRoleName(player);
            if (!string.IsNullOrWhiteSpace(role)) parts.Add(role);

            bool dead = IsPlayerDead(player);
            parts.Add(dead ? "dead" : "alive");

            string room = GetRoomNameAt((Vector2)player.GetTruePosition());
            if (!string.IsNullOrWhiteSpace(room)) parts.Add($"in {room}");

            var (done, total) = CountTasks(player);
            if (total > 0) parts.Add($"{done} of {total} tasks done");

            int alive = CountLivingPlayers();
            if (alive > 0) parts.Add($"{alive} {(alive == 1 ? "player" : "players")} alive");

            if (!dead && CanUseKill(player)) {
                float timer = GetInstanceMemberValue(player, "killTimer") is float f ? f : -1f;
                if (timer > 0.5f) parts.Add($"kill in {Mathf.CeilToInt(timer)} seconds");
                else if (timer >= 0f) parts.Add("kill ready");
            }

            SpeechSynthesizer.SpeakText(string.Join(", ", parts) + ".");
        }
        catch (Exception e) {
            logger.LogWarning($"Status announcement failed: {e.Message}");
            SpeechSynthesizer.SpeakText("Status unavailable");
        }
    }

    // Impostor counterpart to DetectClosestTask: instead of pinging task consoles
    // (impostors only have fake tasks), it pings the nearest room that hosts a
    // sabotage-able system, reusing the same directional beep + spoken direction.
    //
    // Each room's RoomId is a SystemTypes, and sabotage rooms only exist on maps
    // where that system can be sabotaged, so iterating FastRooms gives map-correct
    // targets without touching ShipStatus.Systems (the field/property member that
    // broke the auto-announcement).
    private void DetectClosestSabotage(PlayerControl player) {
        try {
            if (ShipStatus.Instance == null) {
                SpeechSynthesizer.SpeakText("No sabotages available right now");
                return;
            }

            Vector2 playerPos = (Vector2)player.GetTruePosition();

            // The sabotage room the player is standing in (if any), plus the nearest
            // sabotage room overall (for the directional ping when not standing in one).
            PlainShipRoom hereRoom = null;
            string hereLabel = null;
            string bestLabel = null;
            Vector2 bestPos = default;
            float bestDist = float.MaxValue;

            foreach (var room in ShipStatus.Instance.FastRooms.Values) {
                if (room?.roomArea == null) continue;

                string roomId = room.RoomId.ToString().Replace("System", "").Trim();
                string label = SabotageLabelForRoom(roomId);
                if (label == null) continue;

                Vector2 pos = room.roomArea.bounds.center;
                float distance = Vector2.Distance(playerPos, pos);
                if (distance < bestDist) {
                    bestDist = distance;
                    bestLabel = label;
                    bestPos = pos;
                }

                if (room.roomArea.OverlapPoint(playerPos)) {
                    hereRoom = room;
                    hereLabel = label;
                }
            }

            // Locator only: announce the sabotage you're standing in, or ping the nearest one to
            // walk to. Triggering is left to the game's own sabotage map (this used to fire the
            // sabotage directly, which bypassed the cooldown / one-at-a-time limit — a hack we've
            // removed).
            if (hereRoom != null) {
                BeepSynthesizer.Play(880f, 0f, 0.18f);
                SpeechSynthesizer.SpeakText($"You are at {hereLabel}");
                return;
            }

            if (bestLabel == null) {
                SpeechSynthesizer.SpeakText("No sabotages available here");
                return;
            }

            // Not in a sabotage room: ping the nearest one so you can walk to it,
            // using the same cue as the task scanner (pan toward it, pitch by range).
            var pan = BeepSynthesizer.PanFromPositions(playerPos, bestPos);
            BeepSynthesizer.Play(480f + Mathf.Clamp(8f - bestDist, 0f, 8f) * 25f, pan, 0.2f);
            SpeechSynthesizer.SpeakText(
                $"Nearest sabotage, {bestLabel} {Direction(playerPos, bestPos)}, {Mathf.Round(bestDist * 10f) / 10f} meters");
        }
        catch (Exception e) {
            logger.LogWarning($"Sabotage scan failed: {e.Message}");
            SpeechSynthesizer.SpeakText("Sabotage scan unavailable");
        }
    }

    // Maps a room id to the sabotage it hosts, or null if the room has none.
    private static string SabotageLabelForRoom(string roomId) {
        switch (roomId.ToLowerInvariant()) {
            case "reactor":
            case "laboratory": return "Reactor";
            case "lifesupp": return "Oxygen";
            case "electrical": return "Lights";
            case "comms": return "Communications";
            default: return null;
        }
    }

    private static int CountLivingPlayers() {
        int n = 0;
        foreach (var p in UnityEngine.Object.FindObjectsOfType<PlayerControl>()) {
            if (p != null && !IsPlayerDead(p)) n++;
        }
        return n;
    }

    private static bool CanUseKill(PlayerControl player) {
        var role = GetRoleBehaviour(player);
        return role != null && GetInstanceMemberValue(role, "CanUseKillButton") is bool b && b;
    }

    // Counts completed vs total tasks from Data.Tasks (an Il2Cpp List<TaskInfo>),
    // walked via reflection so it works against both assembly versions.
    private static (int done, int total) CountTasks(PlayerControl player) {
        try {
            var data = GetPlayerData(player);
            var tasks = data == null ? null : GetInstanceMemberValue(data, "Tasks");
            if (tasks == null) return (0, 0);

            var type = tasks.GetType();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var countProp = type.GetProperty("Count", flags);
            var indexer = type.GetProperty("Item", flags);
            if (countProp == null || indexer == null) return (0, 0);

            int count = (int)countProp.GetValue(tasks);
            int done = 0;
            for (int i = 0; i < count; i++) {
                var info = indexer.GetValue(tasks, new object[] { i });
                if (GetInstanceMemberValue(info, "Complete") is bool c && c) done++;
            }
            return (done, count);
        }
        catch {
            return (0, 0);
        }
    }

    // GameData.Instance is shared client-side: TotalTasks/CompletedTasks are the
    // exact numbers the vanilla task bar renders.
    private static readonly int[] taskBarMilestones = { 100, 75, 50 };

    private void TrackTaskBarProgress() {
        if (!AccessibilityOptions.TaskBarCallouts.Value) return;
        try {
            var gameData = GetStatic("GameData", "Instance");
            if (gameData == null) return;

            int total = GetIntMember(gameData, "TotalTasks");
            int done = GetIntMember(gameData, "CompletedTasks");
            if (total <= 0) return;

            int pct = (int)(done * 100f / total);
            if (pct == lastTaskBarPct) return;

            if (pct < lastTaskBarPct) {
                // A fresh game resets the bar — re-arm the milestones.
                lastTaskBarPct = -1;
            }
            else {
                foreach (int m in taskBarMilestones) {
                    if (pct >= m && lastTaskBarPct < m) {
                        SpeechSynthesizer.SpeakText(m == 100 ? "All tasks done." : $"Tasks are {m} percent done");
                        break;
                    }
                }
            }
            lastTaskBarPct = pct;
        }
        catch {
        }
    }

    private static int GetIntMember(object source, string memberName) {
        var v = GetInstanceMemberValue(source, memberName);
        try {
            if (v is int i) return i;
            return v == null ? 0 : Convert.ToInt32(v);
        }
        catch {
            return 0;
        }
    }

    // Static member read (property first, then field) by type name, so we never
    // need a compile-time reference to a game assembly type.
    private static object GetStatic(string typeName, string memberName) {
        try {
            var type = System.AppDomain.CurrentDomain.GetAssemblies()
                .SelectMany(a => {
                    try { return new[] { a.GetType(typeName) }; }
                    catch { return Array.Empty<Type>(); }
                })
                .FirstOrDefault(t => t != null);
            if (type == null) return null;

            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var property = type.GetProperty(memberName, flags);
            if (property != null) {
                try { return property.GetValue(null); } catch { }
            }
            var field = type.GetField(memberName, flags);
            if (field == null) return null;
            try { return field.GetValue(null); } catch { }
            return null;
        }
        catch {
            return null;
        }
    }

    public static string DescribePlayer(PlayerControl player) {
        if (player == null) return "Unknown player";
        string name = TextHelpers.Clean(GetPlayerName(player));
        string color = ColorName(GetPlayerColorId(player));
        if (string.IsNullOrWhiteSpace(name)) name = "Unnamed";
        return $"{name}, {color}";
    }

    public static bool IsPlayerDead(PlayerControl player) {
        var data = GetPlayerData(player);
        if (data == null) return false;

        return GetInstanceMemberValue(data, "IsDead") is bool isDead && isDead;
    }

    // Data.Role is a RoleBehaviour; both Role (RoleTypes) and NiceName/IsImpostor
    // exist in the pinned GameLibs and the live runtime, so reflection is safe.
    public static object GetRoleBehaviour(PlayerControl player) {
        var data = GetPlayerData(player);
        if (data == null) return null;
        return GetInstanceMemberValue(data, "Role");
    }

    // The localized role name, e.g. "Crewmate", "Impostor", "Engineer", "Scientist",
    // "Shapeshifter", "Phantom", "Tracker", "Noisemaker", "Guardian Angel".
    public static string GetRoleName(PlayerControl player) {
        var role = GetRoleBehaviour(player);
        if (role == null) return "";
        return TextHelpers.Clean(GetInstanceMemberValue(role, "NiceName")?.ToString() ?? "");
    }

    // True only when this client is actually told the player is an Impostor — which
    // vanilla does only for fellow Impostors when the local player is one.
    public static bool IsImpostorRole(PlayerControl player) {
        var role = GetRoleBehaviour(player);
        if (role == null) return false;
        return GetInstanceMemberValue(role, "IsImpostor") is bool b && b;
    }

    public static string GetPlayerName(PlayerControl player) {
        var data = GetPlayerData(player);
        if (data == null) return "";

        var property = data.GetType().GetProperty("PlayerName", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return property?.GetValue(data)?.ToString() ?? "";
    }

    public static int GetPlayerColorId(PlayerControl player) {
        var data = GetPlayerData(player);
        if (data == null) return -1;

        var outfitProperty = data.GetType().GetProperty("DefaultOutfit", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        var outfit = outfitProperty?.GetValue(data);
        if (outfit == null) return -1;

        return GetInstanceMemberValue(outfit, "ColorId") is int colorId ? colorId : -1;
    }

    private static object GetPlayerData(PlayerControl player) {
        try {
            if (player == null) return null;
            var property = player.GetType().GetProperty("Data", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return property?.GetValue(player);
        }
        catch {
            return null;
        }
    }

    private static object GetInstanceMemberValue(object source, string memberName) {
        if (source == null) return null;

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var type = source.GetType();
        var property = type.GetProperty(memberName, flags);
        if (property != null && property.GetIndexParameters().Length == 0) {
            try {
                return property.GetValue(source);
            }
            catch {
            }
        }

        var field = type.GetField(memberName, flags);
        if (field == null) return null;

        try {
            return field.GetValue(source);
        }
        catch {
            return null;
        }
    }

    private static bool IsTextInputFocused() {
        try {
            if (UnityEngine.Object.FindObjectsOfType<TMPro.TMP_InputField>()
                .Any(input => input != null && input.isFocused)) return true;

            // The chat input is a TextBoxTMP, not a TMP_InputField — detect its focus too.
            return UnityEngine.Object.FindObjectsOfType<TextBoxTMP>()
                .Any(box => box != null && box.hasFocus);
        }
        catch {
            return false;
        }
    }

    public static string GetRoomNameAt(Vector2 position) {
        try {
            if (ShipStatus.Instance == null) return "";

            foreach (var room in ShipStatus.Instance.FastRooms.Values) {
                if (room?.roomArea != null && room.roomArea.OverlapPoint(position)) {
                    return room.RoomId.ToString().Replace("System", "").Trim();
                }
            }
        }
        catch {
        }

        return "hallway";
    }

    public static string ColorName(int colorId) {
        string[] names = {
            "red", "blue", "green", "pink", "orange", "yellow", "black", "white",
            "purple", "brown", "cyan", "lime", "maroon", "rose", "banana", "gray",
            "tan", "coral"
        };
        return colorId >= 0 && colorId < names.Length ? names[colorId] : $"color {colorId}";
    }

    private static string TaskName(GameConsole console) {
        try {
            if (console.TaskTypes != null && console.TaskTypes.Length > 0) {
                return SplitWords(console.TaskTypes[0].ToString().Replace("None", "task"));
            }
        }
        catch {
        }

        return SplitWords(TextHelpers.Clean(console.name.Replace("(Clone)", "")));
    }

    private static string SplitWords(string text) {
        if (string.IsNullOrWhiteSpace(text)) return "task";
        for (int i = text.Length - 2; i >= 0; i--) {
            if (char.IsUpper(text[i + 1]) && !char.IsWhiteSpace(text[i])) {
                text = text.Insert(i + 1, " ");
            }
        }

        return text.Trim();
    }

    private static string Direction(Vector2 from, Vector2 to) {
        Vector2 delta = to - from;
        float angle = (Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg + 360f) % 360f;
        if (angle >= 337.5f || angle < 22.5f) return "right";
        if (angle < 67.5f) return "up and right";
        if (angle < 112.5f) return "up";
        if (angle < 157.5f) return "up and left";
        if (angle < 202.5f) return "left";
        if (angle < 247.5f) return "down and left";
        if (angle < 292.5f) return "down";
        return "down and right";
    }

    private static void InvokeBestEffort(object target, string methodName) {
        var method = target.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(m => m.Name == methodName && m.GetParameters().Length == 0);
        method?.Invoke(target, Array.Empty<object>());
    }

    private void PlayCompletionFeedback() {
        try {
            if (TryPlayNativeCompletionSound()) {
                return;
            }
        }
        catch (Exception e) {
            logger.LogWarning($"Failed to play native task complete sound: {e.Message}");
        }

        BeepSynthesizer.Play(880f, 0f, 0.18f);
    }

    private static bool TryPlayNativeCompletionSound() {
        var clip = FindCompletionClip();
        return clip != null && TryPlayClip(clip);
    }

    private static AudioClip FindCompletionClip() {
        var resourceClip = UnityEngine.Object.FindObjectsOfType<AudioClip>()
            .FirstOrDefault(clip => clip != null && IsCompletionName(clip.name));
        if (resourceClip != null) {
            return resourceClip;
        }

        var candidates = new List<object> {
            GetStaticMemberValue("HudManager", "Instance"),
            GetStaticMemberValue("SoundManager", "Instance"),
            PlayerControl.LocalPlayer,
            UnityEngine.Object.FindObjectOfType<Minigame>()
        };

        foreach (var candidate in candidates.Where(c => c != null)) {
            var clip = FindCompletionClip(candidate, new HashSet<object>());
            if (clip != null) {
                return clip;
            }
        }

        return null;
    }

    private static AudioClip FindCompletionClip(object source, HashSet<object> visited) {
        if (source == null || !visited.Add(source)) return null;
        if (source is AudioClip sourceClip && IsCompletionName(sourceClip.name)) return sourceClip;

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (var member in source.GetType().GetMembers(flags)) {
            if (member is not FieldInfo && member is not PropertyInfo) continue;

            object value;
            try {
                value = member switch {
                    FieldInfo field => field.GetValue(source),
                    PropertyInfo property when property.GetIndexParameters().Length == 0 => property.GetValue(source),
                    _ => null
                };
            }
            catch {
                continue;
            }

            if (value is AudioClip clip && (IsCompletionName(member.Name) || IsCompletionName(clip.name))) {
                return clip;
            }

            if (IsCompletionName(member.Name) && value != null) {
                var nestedClip = FindFirstAudioClip(value, visited);
                if (nestedClip != null) {
                    return nestedClip;
                }
            }
        }

        return null;
    }

    private static AudioClip FindFirstAudioClip(object source, HashSet<object> visited) {
        if (source == null || !visited.Add(source)) return null;
        if (source is AudioClip clip) return clip;

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (var member in source.GetType().GetMembers(flags)) {
            if (member is not FieldInfo && member is not PropertyInfo) continue;

            try {
                object value = member switch {
                    FieldInfo field => field.GetValue(source),
                    PropertyInfo property when property.GetIndexParameters().Length == 0 => property.GetValue(source),
                    _ => null
                };

                if (value is AudioClip nestedClip) {
                    return nestedClip;
                }
            }
            catch {
            }
        }

        return null;
    }

    private static bool TryPlayClip(AudioClip clip) {
        var soundManager = GetStaticMemberValue("SoundManager", "Instance");
        if (soundManager == null) {
            AudioSource.PlayClipAtPoint(clip, Vector3.zero, 1f);
            return true;
        }

        foreach (var method in soundManager.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) {
            if (method.Name != "PlaySound") continue;

            var parameters = method.GetParameters();
            if (parameters.Length == 0 || parameters[0].ParameterType != typeof(AudioClip)) continue;

            var args = new object[parameters.Length];
            args[0] = clip;
            for (int i = 1; i < parameters.Length; i++) {
                var parameterType = parameters[i].ParameterType;
                if (parameterType == typeof(bool)) args[i] = false;
                else if (parameterType == typeof(float)) args[i] = 1f;
                else args[i] = null;
            }

            try {
                method.Invoke(soundManager, args);
                return true;
            }
            catch {
                // Try the next overload before falling back to a plain AudioSource.
            }
        }

        AudioSource.PlayClipAtPoint(clip, Vector3.zero, 1f);
        return true;
    }

    private static object GetStaticMemberValue(string typeName, string memberName) {
        var type = AppDomain.CurrentDomain.GetAssemblies()
            .Select(assembly => assembly.GetType(typeName))
            .FirstOrDefault(t => t != null);
        if (type == null) return null;

        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var property = type.GetProperty(memberName, flags);
        if (property != null) return property.GetValue(null);

        var field = type.GetField(memberName, flags);
        return field?.GetValue(null);
    }

    private static bool IsCompletionName(string name) {
        if (string.IsNullOrWhiteSpace(name)) return false;

        return name.IndexOf("complete", StringComparison.OrdinalIgnoreCase) >= 0 ||
            name.IndexOf("task_complete", StringComparison.OrdinalIgnoreCase) >= 0 ||
            name.IndexOf("success", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void CloseOpenTaskWindow() {
        try {
            foreach (var candidate in GetTaskWindowCloseCandidates()) {
                if (TryCloseTaskWindow(candidate)) {
                    return;
                }
            }
        }
        catch (Exception e) {
            logger.LogWarning($"Failed to close completed task window: {e.Message}");
        }
    }

    private static IEnumerable<object> GetTaskWindowCloseCandidates() {
        var candidates = new List<object> {
            GetStaticMemberValue("Minigame", "Instance"),
            GetStaticMemberValue("HudManager", "Instance"),
            GetInstanceMemberValue(GetStaticMemberValue("HudManager", "Instance"), "Minigame"),
            GetInstanceMemberValue(GetStaticMemberValue("HudManager", "Instance"), "minigame")
        };

        try {
            foreach (var minigame in UnityEngine.Object.FindObjectsOfType<Minigame>()) {
                if (minigame == null || !minigame.isActiveAndEnabled) continue;
                candidates.Add(minigame);
            }
        }
        catch {
        }

        return candidates.Where(candidate => candidate != null).Distinct();
    }

    private static bool TryCloseTaskWindow(object candidate) {
        if (candidate == null) return false;

        foreach (string methodName in new[] { "CloseTask", "Close", "ForceClose", "CloseSpawn", "Hide" }) {
            if (TryInvokeNoArgs(candidate, methodName)) {
                return true;
            }
        }

        return false;
    }

    private static bool TryInvokeNoArgs(object target, string methodName) {
        try {
            if (target == null) return false;

            var method = target.GetType()
                .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(m => m.Name == methodName && m.GetParameters().Length == 0);
            if (method == null) return false;

            method.Invoke(target, Array.Empty<object>());
            return true;
        }
        catch {
            return false;
        }
    }

    private static void CompleteTask(PlayerTask task, GameConsole console) {
        InvokeBestEffort(console, "Use");

        if (task is NormalPlayerTask normalTask) {
            int guard = 0;
            while (!normalTask.IsComplete && guard++ < 16) {
                normalTask.NextStep();
            }
        }

        if (!task.IsComplete) {
            task.Complete();
        }
    }
}
