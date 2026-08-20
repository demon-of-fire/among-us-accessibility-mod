using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using AmongUsAccessibilityMod.Speech;
using UnityEngine;

namespace AmongUsAccessibilityMod.Gameplay;

public sealed class MapAccessibilityHandler {
    private readonly ManualLogSource logger;
    private readonly ConfigEntry<KeyCode> sabotageMapKey;
    private readonly Dictionary<MapRoom, string> roomNames = new();
    private Component currentSelection;
    private bool mapWasOpen;
    private bool adminOverlayWasActive;

    public MapAccessibilityHandler(ManualLogSource log, ConfigEntry<KeyCode> sabotageMapKey) {
        logger = log;
        this.sabotageMapKey = sabotageMapKey;
    }

    public bool HandleUpdate() {
        var map = MapBehaviour.Instance;

        // The hotkey is role-based. Impostors (and freeplay, for testing) open/close the sabotage
        // map — the on-screen sabotage button can't be clicked without sight. Crewmates instead get
        // a read-out of their remaining tasks and where to do them.
        if (sabotageMapKey != null && Input.GetKeyDown(sabotageMapKey.Value)) {
            if (IsLocalPlayerImpostor() || IsFreeplay()) {
                if (map != null && map.IsOpen) {
                    map.Close();
                    SpeechSynthesizer.SpeakText("Sabotage map closed");
                    mapWasOpen = false;
                    currentSelection = null;
                }
                else if (map != null) {
                    try {
                        map.ShowSabotageMap();
                        SpeechSynthesizer.SpeakText("Sabotage map. Use the arrows to choose a target, then press enter.");
                    }
                    catch (Exception e) {
                        logger.LogWarning($"Failed to open sabotage map: {e.Message}");
                    }
                }
                else SpeechSynthesizer.SpeakText("Sabotage map not available yet.");
            }
            else {
                ReadTaskList();
            }
            return true;
        }

        if (map == null || !map.IsOpen) {
            mapWasOpen = false;
            currentSelection = null;
            adminOverlayWasActive = false;
            return false;
        }

        // Admin table: while the local player stands at the table, the open map shows the count
        // overlay (how many players are in each room). Read it out on open and on Tab.
        var adminOverlay = GetInstanceMemberValue(map, "countOverlay") as MapCountOverlay;
        if (adminOverlay != null && adminOverlay.isActiveAndEnabled) {
            if (AccessibilityOptions.AdminTableReadout.Value) {
                bool newly = !adminOverlayWasActive;
                adminOverlayWasActive = true;
                if (newly || Input.GetKeyDown(KeyCode.Tab)) AnnounceCounts(adminOverlay);
            }
            return true;
        }
        adminOverlayWasActive = false;

        // infectedOverlay / rooms / allButtons are PROPERTIES at runtime (fields only in GameLibs), so
        // read them property-first via reflection. Sabotage map is impostor/freeplay only.
        if (!IsLocalPlayerImpostor() && !IsFreeplay()) {
            return false;
        }
        var overlay = GetInstanceMemberValue(map, "infectedOverlay");
        if (overlay == null) {
            return false;
        }

        var rooms = ToComponents(GetInstanceMemberValue(overlay, "rooms"), false);
        var buttons = ToComponents(GetInstanceMemberValue(overlay, "allButtons"), true);

        var items = rooms.Concat(buttons).Distinct().ToList();
        if (items.Count == 0) {
            return false;
        }

        if (!mapWasOpen || currentSelection == null || !items.Contains(currentSelection)) {
            var localPlayer = PlayerControl.LocalPlayer;
            currentSelection = GetClosestItem(items, localPlayer == null ? Vector3.zero : localPlayer.transform.position);
            mapWasOpen = true;
            AnnounceSelection();
        }

        bool handled = false;
        handled |= HandleDirectional(items, Vector2.left, KeyCode.LeftArrow);
        handled |= HandleDirectional(items, Vector2.right, KeyCode.RightArrow);
        handled |= HandleDirectional(items, Vector2.up, KeyCode.UpArrow);
        handled |= HandleDirectional(items, Vector2.down, KeyCode.DownArrow);

        if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter) || Input.GetKeyDown(KeyCode.Space)) {
            handled = true;
            ActivateSelection();
        }

        return handled;
    }

    // Freeplay (practice mode) is driven by TutorialManager; in it the player has no impostor role
    // but can still trigger sabotages, so we allow the sabotage map there for testing.
    private static bool IsFreeplay() {
        try { return UnityEngine.Object.FindObjectOfType<TutorialManager>() != null; }
        catch { return false; }
    }

    // Crewmate B: read out the remaining tasks and the room each is done in. myTasks holds the
    // assigned PlayerTasks; each exposes TaskType, Location (a room SystemTypes), and IsComplete.
    // myTasks is an il2cpp List<>, which does NOT implement .NET IEnumerable, so enumerate it by
    // reflection (Count + get_Item) rather than foreach.
    private void ReadTaskList() {
        try {
            var player = PlayerControl.LocalPlayer;
            var myTasks = GetInstanceMemberValue(player, "myTasks");
            int n = ListCount(myTasks);
            if (myTasks == null) {
                SpeechSynthesizer.SpeakText("Task list not available.");
                return;
            }

            var pending = new List<string>();
            int total = 0;
            for (int i = 0; i < n; i++) {
                var t = ListItem(myTasks, i);
                if (t == null) continue;
                total++;
                if (GetInstanceMemberValue(t, "IsComplete") is bool done && done) continue;
                string name = FriendlyName(GetInstanceMemberValue(t, "TaskType")?.ToString() ?? "task");
                string room = RoomName(GetInstanceMemberValue(t, "Location")?.ToString());
                pending.Add(string.IsNullOrEmpty(room) ? name : $"{name} in {room}");
            }

            if (total == 0) SpeechSynthesizer.SpeakText("You have no tasks.");
            else if (pending.Count == 0) SpeechSynthesizer.SpeakText("All tasks complete.");
            else SpeechSynthesizer.SpeakText($"{pending.Count} of {total} tasks left. " + string.Join(". ", pending) + ".");
        }
        catch (Exception e) {
            logger.LogWarning($"Task list failed: {e.Message}");
            SpeechSynthesizer.SpeakText("Task list not available.");
        }
    }

    // Reads out the admin-table count overlay: for every room with players, "Room N". The
    // per-room count is the number of pooled player icons (myIcons) currently shown there.
    private void AnnounceCounts(MapCountOverlay overlay) {
        try {
            var areas = ToComponents(GetInstanceMemberValue(overlay, "CountAreas"), false);
            var parts = new List<string>();
            int total = 0;
            foreach (var area in areas) {
                int n = ListCount(GetInstanceMemberValue(area, "myIcons"));
                if (n <= 0) continue;
                total += n;
                string room = RoomName(GetInstanceMemberValue(area, "RoomType")?.ToString());
                parts.Add(string.IsNullOrEmpty(room) ? $"{n} players somewhere" : $"{room} {n}");
            }

            if (parts.Count == 0) {
                SpeechSynthesizer.SpeakText("Admin table. No players detected.");
                return;
            }
            SpeechSynthesizer.SpeakText($"Admin table. {total} players: " + string.Join(", ", parts) + ".");
        }
        catch (Exception e) {
            logger.LogWarning($"Admin table readout failed: {e.Message}");
        }
    }

    // Count / element of an il2cpp List<> (or array) via reflection.
    private static int ListCount(object list) {
        if (list == null) return 0;
        var v = GetInstanceMemberValue(list, "Count") ?? GetInstanceMemberValue(list, "Length");
        try { return v == null ? 0 : Convert.ToInt32(v); } catch { return 0; }
    }

    private static object ListItem(object list, int i) {
        if (list == null) return null;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var t = list.GetType();
        var getItem = t.GetMethods(flags).FirstOrDefault(m => m.Name == "get_Item" && m.GetParameters().Length == 1);
        if (getItem != null) {
            try { return getItem.Invoke(list, new object[] { i }); } catch { }
        }
        var indexer = t.GetProperty("Item", flags);
        if (indexer != null && indexer.GetIndexParameters().Length == 1) {
            try { return indexer.GetValue(list, new object[] { i }); } catch { }
        }
        return null;
    }

    private static string RoomName(string systemType) {
        if (string.IsNullOrEmpty(systemType)) return "";
        return systemType switch {
            "LifeSupp" => "Oxygen",
            "Comms" => "Communications",
            "MeetingRoom" => "Cafeteria",
            "Hallway" => "",
            _ => FriendlyName(systemType)
        };
    }

    private bool IsLocalPlayerImpostor() {
        try {
            var localPlayer = PlayerControl.LocalPlayer;
            if (localPlayer == null) return false;

            var data = GetInstanceMemberValue(localPlayer, "Data");
            if (data == null) return false;

            var role = GetInstanceMemberValue(data, "Role");
            if (role == null) return false;

            if (GetInstanceMemberValue(role, "IsImpostor") is bool isImpostor) {
                return isImpostor;
            }
        }
        catch {
            return false;
        }

        return false;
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

    private bool HandleDirectional(List<Component> items, Vector2 direction, KeyCode key) {
        if (!Input.GetKeyDown(key)) return false;

        var next = FindNextItem(items, direction);
        if (next != null && next != currentSelection) {
            currentSelection = next;
            AnnounceSelection();
        }

        return true;
    }

    private Component FindNextItem(List<Component> items, Vector2 direction) {
        if (currentSelection == null) return null;

        Vector2 currentPosition = currentSelection.transform.position;
        Component best = null;
        float bestScore = float.MinValue;

        foreach (var item in items) {
            if (item == currentSelection) continue;

            Vector2 delta = (Vector2)item.transform.position - currentPosition;
            if (delta.sqrMagnitude < 0.0001f) continue;

            Vector2 normalized = delta.normalized;
            float alignment = Vector2.Dot(normalized, direction);
            if (alignment < 0.25f) continue;

            float score = alignment * 10f - delta.magnitude;
            if (score > bestScore) {
                bestScore = score;
                best = item;
            }
        }

        return best ?? currentSelection;
    }

    private static Component GetClosestItem(List<Component> items, Vector3 from) {
        Component best = null;
        float bestDistance = float.MaxValue;

        foreach (var item in items) {
            float distance = Vector2.Distance(from, item.transform.position);
            if (distance < bestDistance) {
                best = item;
                bestDistance = distance;
            }
        }

        return best;
    }

    private void AnnounceSelection() {
        if (currentSelection == null) return;

        if (currentSelection is MapRoom room) {
            SpeechSynthesizer.SpeakText($"{GetRoomName(room)} sabotage target");
            return;
        }

        if (currentSelection is ButtonBehavior button) {
            string roomName = FindNearestRoomName(button.transform.position);
            string buttonName = FriendlyName(button.name);
            string label = string.IsNullOrWhiteSpace(roomName) ? buttonName : $"{roomName}, {buttonName}";
            SpeechSynthesizer.SpeakText(label);
        }
    }

    private void ActivateSelection() {
        try {
            if (currentSelection is ButtonBehavior button) {
                button.ReceiveClick();
                SpeechSynthesizer.SpeakText($"Activated {FriendlyName(button.name)}");
            }
            else if (currentSelection is MapRoom room) {
                InvokeBestRoomAction(room);
                SpeechSynthesizer.SpeakText($"Selected {GetRoomName(room)}");
            }
        }
        catch (Exception e) {
            logger.LogWarning($"Failed to activate map selection: {e.Message}");
        }
    }

    // Trigger a room's sabotage: its special sabotage if the room has one (Electrical->lights etc.),
    // otherwise sabotage its doors. The special/door renderers are field-trap members, so we just try
    // the special method then fall back to doors (TryInvokeRoomAction is reflection + caught).
    private void InvokeBestRoomAction(MapRoom room) {
        string specialMethod = GetSpecialSabotageMethod(room);
        if (!string.IsNullOrEmpty(specialMethod) && TryInvokeRoomAction(room, specialMethod)) {
            return;
        }
        TryInvokeRoomAction(room, "SabotageDoors");
    }

    private bool TryInvokeRoomAction(MapRoom room, string methodName) {
        try {
            var method = room.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.Public);
            if (method == null || method.GetParameters().Length != 0) {
                logger.LogInfo($"[sab] room action '{methodName}' not found on {room.GetType().Name}");
                return false;
            }
            method.Invoke(room, Array.Empty<object>());
            logger.LogInfo($"[sab] invoked {methodName}");
            return true;
        }
        catch (Exception e) {
            logger.LogWarning($"[sab] {methodName} failed: {e.Message}");
            return false;
        }
    }

    private static string GetSpecialSabotageMethod(MapRoom room) {
        string roomType = GetInstanceMemberValue(room, "room")?.ToString() ?? "";
        return roomType switch {
            "Electrical" => "SabotageLights",
            "LifeSupp" => "SabotageOxygen",
            "Reactor" => "SabotageReactor",
            "Laboratory" => "SabotageSeismic",
            "Comms" => "SabotageComms",
            _ => ""
        };
    }

    private string FindNearestRoomName(Vector3 buttonPosition) {
        var overlay = GetInstanceMemberValue(MapBehaviour.Instance, "infectedOverlay");
        var rooms = ToComponents(GetInstanceMemberValue(overlay, "rooms"), false);
        Component best = null;
        float bestDistance = float.MaxValue;

        foreach (var room in rooms) {
            float distance = Vector2.Distance(buttonPosition, room.transform.position);
            if (distance < bestDistance) {
                best = room;
                bestDistance = distance;
            }
        }

        return best is MapRoom mr ? GetRoomName(mr) : "";
    }

    // Enumerate an il2cpp reference array (rooms/allButtons properties) into Components.
    private static List<Component> ToComponents(object il2cppArray, bool requireActive) {
        var list = new List<Component>();
        if (il2cppArray is System.Collections.IEnumerable en) {
            foreach (var o in en) {
                if (o is Component c && c != null) {
                    if (requireActive && !(c is Behaviour b && b.isActiveAndEnabled)) continue;
                    list.Add(c);
                }
            }
        }
        return list;
    }

    private string GetRoomName(MapRoom room) {
        if (roomNames.TryGetValue(room, out string cached)) {
            return cached;
        }

        string name = FriendlyName(GetInstanceMemberValue(room, "room")?.ToString() ?? room.name);
        roomNames[room] = name;
        return name;
    }

    private static string FriendlyName(string text) {
        if (string.IsNullOrWhiteSpace(text)) return "map item";

        text = TextHelpers.Clean(text.Replace("(Clone)", ""));
        text = text.Replace("System", "").Replace("Btn", " button").Replace("Button", " button");

        for (int i = text.Length - 2; i >= 0; i--) {
            if (char.IsUpper(text[i + 1]) && !char.IsWhiteSpace(text[i])) {
                text = text.Insert(i + 1, " ");
            }
        }

        return text.Trim();
    }
}
