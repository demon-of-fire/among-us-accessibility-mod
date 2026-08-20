using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AmongUsAccessibilityMod.Speech;
using UnityEngine;

namespace AmongUsAccessibilityMod.Gameplay;

// Lobby readout: when the lobby first appears (and whenever the player count changes) we speak
// who is present plus the game settings, and we call out the final start countdown
// (GameStartManager.countDownTimer counts down from 5).
public static class LobbyAccessibility {
    private static bool announced;
    private static int lastPlayerCount = -1;
    private static float lastCountdownCeil = -1f;

    private static readonly string[] mapNames = {
        "The Skeld", "Mira HQ", "Polus", "The Airship", "The Fungle"
    };

    public static void Poll() {
        try {
            if (!AccessibilityOptions.LobbyReadout.Value) { Reset(); return; }

            // In a game (ShipStatus alive) — nothing to announce here.
            if (GetStatic("ShipStatus", "Instance") != null) { Reset(); return; }

            var client = GetStatic("AmongUsClient", "Instance");
            var gameData = GetStatic("GameData", "Instance");
            if (client == null || gameData == null) { Reset(); return; }

            int count = ListCount(GetMember(gameData, "AllPlayers"));
            if (!announced || count != lastPlayerCount) {
                announced = true;
                lastPlayerCount = count;
                AnnounceLobby(gameData);
            }

            var gsm = UnityEngine.Object.FindObjectOfType<GameStartManager>();
            if (gsm != null) {
                float? t = GetFloat(gsm, "countDownTimer");
                if (t.HasValue && t.Value > 0f && t.Value < 5f) {
                    int ceil = Mathf.CeilToInt(t.Value);
                    if (ceil != (int)lastCountdownCeil) {
                        lastCountdownCeil = ceil;
                        if (ceil >= 1) SpeechSynthesizer.SpeakText($"Game starting in {ceil}");
                    }
                }
                else {
                    lastCountdownCeil = -1f;
                }
            }
        }
        catch {
        }
    }

    private static void AnnounceLobby(object gameData) {
        var names = new List<string>();
        var players = GetMember(gameData, "AllPlayers");
        int n = ListCount(players);
        for (int i = 0; i < n; i++) {
            object info = ListItem(players, i);
            string name = GetString(GetMember(info, "PlayerName"));
            if (!string.IsNullOrEmpty(name)) names.Add(name);
        }

        string line = n == 0 ? "Lobby. No players yet." : $"Lobby. {n} players: {string.Join(", ", names)}.";
        line += SettingsLine();
        SpeechSynthesizer.SpeakText(line);
    }

    // Reads the host's chosen options through GameOptionsManager.Instance.CurrentGameOptions.
    private static string SettingsLine() {
        try {
            var mgr = GetStatic("GameOptionsManager", "Instance");
            var opts = GetMember(mgr, "CurrentGameOptions");
            if (opts == null) return "";

            int map = GetInt(opts, "MapId");
            int impostors = GetInt(opts, "NumImpostors");
            int common = GetInt(opts, "NumCommonTasks");
            int shortT = GetInt(opts, "NumShortTasks");
            int longT = GetInt(opts, "NumLongTasks");

            string mapName = map >= 0 && map < mapNames.Length ? mapNames[map] : $"map {map}";
            var bits = new List<string> { $"Map: {mapName}", $"{impostors} impostors" };
            if (common > 0 || shortT > 0 || longT > 0) {
                bits.Add($"Tasks: {common} common, {shortT} short, {longT} long");
            }
            return " " + string.Join(". ", bits) + ".";
        }
        catch {
            return "";
        }
    }

    private static void Reset() {
        announced = false;
        lastPlayerCount = -1;
        lastCountdownCeil = -1f;
    }

    // ---- reflection helpers (property first, then field) ----

    private static object GetMember(object obj, string name) {
        if (obj == null) return null;
        try {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var type = obj.GetType();
            var prop = type.GetProperty(name, flags);
            if (prop != null && prop.GetIndexParameters().Length == 0) return prop.GetValue(obj);
            var field = type.GetField(name, flags);
            return field?.GetValue(obj);
        }
        catch {
            return null;
        }
    }

    private static object GetStatic(string typeName, string member) {
        try {
            var type = AppDomain.CurrentDomain.GetAssemblies()
                .SelectMany(a => {
                    try { return new[] { a.GetType(typeName) }; }
                    catch { return Array.Empty<Type>(); }
                })
                .FirstOrDefault(t => t != null);
            if (type == null) return null;

            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var prop = type.GetProperty(member, flags);
            if (prop != null) return prop.GetValue(null);
            var field = type.GetField(member, flags);
            return field?.GetValue(null);
        }
        catch {
            return null;
        }
    }

    private static int ListCount(object list) {
        if (list == null) return 0;
        var v = GetMember(list, "Count") ?? GetMember(list, "Length");
        try { return v == null ? 0 : Convert.ToInt32(v); } catch { return 0; }
    }

    private static object ListItem(object list, int index) {
        if (list == null) return null;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var type = list.GetType();
        var getItem = type.GetMethods(flags).FirstOrDefault(m => m.Name == "get_Item" && m.GetParameters().Length == 1);
        if (getItem != null) {
            try { return getItem.Invoke(list, new object[] { index }); } catch { }
        }
        var indexer = type.GetProperty("Item", flags);
        if (indexer != null && indexer.GetIndexParameters().Length == 1) {
            try { return indexer.GetValue(list, new object[] { index }); } catch { }
        }
        return null;
    }

    private static float? GetFloat(object obj, string name) {
        try {
            var v = GetMember(obj, name);
            if (v is float f) return f;
            if (v is double d) return (float)d;
            if (v is int i) return i;
        }
        catch {
        }
        return null;
    }

    private static int GetInt(object obj, string name) {
        try {
            var v = GetMember(obj, name);
            if (v is int i) return i;
            if (v is byte b) return b;
        }
        catch {
        }
        return 0;
    }

    private static string GetString(object v) => v as string ?? "";
}