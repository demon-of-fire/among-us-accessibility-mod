using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AmongUsAccessibilityMod.Audio;
using AmongUsAccessibilityMod.Speech;
using UnityEngine;

namespace AmongUsAccessibilityMod.Gameplay;

// Spectating for ghosts. The vanilla game has no spectate UI on PC, so when you die and press
// the vent key we cycle through living players and teleport the invisible ghost to their
// position — the camera follows along and we announce who we're following, where they are,
// and whenever they change rooms.
public static class GhostSpectate {
    private static PlayerControl spectating;
    private static string lastRoom = "";

    public static void Poll() {
        try {
            var me = PlayerControl.LocalPlayer;
            if (me == null) { spectating = null; lastRoom = ""; return; }

            bool dead = GameplayAccessibilityHandler.IsPlayerDead(me);
            bool inPlay = GetStatic("ShipStatus", "Instance") != null;
            bool inMeeting = GetStatic("MeetingHud", "Instance") != null;
            if (!AccessibilityOptions.SpectateCallouts.Value || !dead || !inPlay || inMeeting) {
                spectating = null;
                lastRoom = "";
                return;
            }

            if (AccessibilityOptions.VentKey != null && Input.GetKeyDown(AccessibilityOptions.VentKey.Value)) {
                var alive = AlivePlayers(me);
                if (alive.Count == 0) {
                    SpeechSynthesizer.SpeakText("No living players to spectate.");
                    return;
                }
                int idx = spectating == null ? 0 : (alive.IndexOf(spectating) + 1) % alive.Count;
                spectating = alive[idx];
                lastRoom = RoomOf(spectating);
                Teleport(me, spectating);
                var pan = BeepSynthesizer.PanFromPositions((Vector2)me.GetTruePosition(), (Vector2)spectating.GetTruePosition());
                BeepSynthesizer.Play(620f, pan, 0.14f);
                string room = lastRoom;
                SpeechSynthesizer.SpeakText($"Spectating {GameplayAccessibilityHandler.DescribePlayer(spectating)}" +
                    (string.IsNullOrEmpty(room) ? "" : $", in {room}"));
            }

            if (spectating != null) {
                string room = RoomOf(spectating);
                if (!string.Equals(room, lastRoom, StringComparison.Ordinal)) {
                    lastRoom = room;
                    if (!string.IsNullOrEmpty(room)) SpeechSynthesizer.SpeakText($"Entered {room}");
                }
            }
        }
        catch {
        }
    }

    private static void Teleport(PlayerControl me, PlayerControl target) {
        try {
            me.transform.position = target.transform.position;
        }
        catch {
        }
    }

    private static List<PlayerControl> AlivePlayers(PlayerControl me) {
        var list = new List<PlayerControl>();
        foreach (var p in UnityEngine.Object.FindObjectsOfType<PlayerControl>()) {
            if (p == null || p == me) continue;
            if (!GameplayAccessibilityHandler.IsPlayerDead(p)) list.Add(p);
        }
        return list;
    }

    private static string RoomOf(PlayerControl p) {
        try {
            return GameplayAccessibilityHandler.GetRoomNameAt((Vector2)p.GetTruePosition());
        }
        catch {
            return "";
        }
    }

    // ---- reflection helpers (property first, then field) ----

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
}