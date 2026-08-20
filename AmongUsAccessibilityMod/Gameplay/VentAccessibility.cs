using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AmongUsAccessibilityMod.Audio;
using AmongUsAccessibilityMod.Speech;
using UnityEngine;

namespace AmongUsAccessibilityMod.Gameplay;

// Vent navigation for Impostors and Engineers. The vanilla vent menu is click-only, so a blind
// player can neither see the destinations nor choose one. We map the game's three destination
// buttons to keys: Left/Right arrows pick the Left/Right vent, Up/Enter/Space the Center vent,
// and Escape climbs back out (Vent.ExitVent via reflection).
//
// While the local player is inside a vent (Vent.currentVent set), this handler owns the keyboard
// and returns true so the menu navigator doesn't fight it. A dedicated key (V by default) also
// locates the nearest vent while standing, so you can find one to enter at all.
//
// Everything is read through reflection (property-first, field fallback) per the project's
// field/property trap rules.
public static class VentAccessibility {
    private static object announcedVent;
    private static bool wasInVent;

    public static bool Poll() {
        try {
            var me = PlayerControl.LocalPlayer;
            if (me == null) {
                announcedVent = null;
                wasInVent = false;
                return false;
            }

            object current = GetStatic("Vent", "currentVent");
            bool inVent = current != null;

            if (inVent && !wasInVent) {
                // Just climbed in: the announce-on-change below fires this frame too.
                announcedVent = null;
            }
            else if (!inVent && wasInVent && AccessibilityOptions.VentCallouts.Value) {
                SpeechSynthesizer.SpeakText("Left the vent.");
            }
            wasInVent = inVent;

            if (!inVent) {
                // Locator: press the vent key while alive, able to vent, and out of meetings.
                if (AccessibilityOptions.VentKey != null && Input.GetKeyDown(AccessibilityOptions.VentKey.Value)
                    && CanVent(me) && !GameplayAccessibilityHandler.IsPlayerDead(me) && !InMeeting()) {
                    LocateNearestVent(me);
                }
                return false;
            }

            if (!ReferenceEquals(current, announcedVent)) {
                announcedVent = current;
                if (AccessibilityOptions.VentCallouts.Value) AnnounceOptions(current);
            }

            if (!AccessibilityOptions.VentCallouts.Value) return true;

            if (Input.GetKeyDown(KeyCode.LeftArrow)) { Invoke(current, "ClickLeft"); return true; }
            if (Input.GetKeyDown(KeyCode.RightArrow)) { Invoke(current, "ClickRight"); return true; }
            if (Input.GetKeyDown(KeyCode.UpArrow) || Input.GetKeyDown(KeyCode.Return)
                || Input.GetKeyDown(KeyCode.KeypadEnter) || Input.GetKeyDown(KeyCode.Space)) {
                Invoke(current, "ClickCenter");
                return true;
            }
            if (Input.GetKeyDown(KeyCode.Escape)) {
                Invoke(current, "ExitVent", me);
                return true;
            }
            if (Input.GetKeyDown(KeyCode.Tab)) { AnnounceOptions(current); return true; }

            // The vent menu owns the keyboard while open.
            return true;
        }
        catch {
            return false;
        }
    }

    // Speaks the current vent's destinations as room names with their button direction.
    private static void AnnounceOptions(object vent) {
        try {
            var parts = new List<string>();
            AppendVent(parts, vent, "Left", "left");
            AppendVent(parts, vent, "Right", "right");
            AppendVent(parts, vent, "Center", "center");
            SpeechSynthesizer.SpeakText(parts.Count == 0
                ? "In a vent. No destinations."
                : "In a vent. " + string.Join(". ", parts) + ".");
        }
        catch {
        }
    }

    private static void AppendVent(List<string> parts, object vent, string member, string direction) {
        object other = GetMember(vent, member);
        if (other == null) return;
        string room = RoomAt(other);
        parts.Add(string.IsNullOrEmpty(room) ? $"Nothing on the {direction}" : $"{room} on the {direction}");
    }

    private static string RoomAt(object vent) {
        try {
            var tr = (vent as Component)?.transform;
            return tr == null ? "" : GameplayAccessibilityHandler.GetRoomNameAt(tr.position);
        }
        catch {
            return "";
        }
    }

    private static void LocateNearestVent(PlayerControl me) {
        try {
            Vent nearest = null;
            float best = float.MaxValue;
            Vector2 from = (Vector2)me.GetTruePosition();
            foreach (var vent in UnityEngine.Object.FindObjectsOfType<Vent>()) {
                if (vent == null) continue;
                float d = Vector2.Distance(from, (Vector2)vent.transform.position);
                if (d < best) { best = d; nearest = vent; }
            }

            if (nearest == null) {
                SpeechSynthesizer.SpeakText("No vents nearby.");
                return;
            }

            var to = (Vector2)nearest.transform.position;
            var pan = BeepSynthesizer.PanFromPositions(from, to);
            BeepSynthesizer.Play(560f, pan, 0.16f);
            SpeechSynthesizer.SpeakText($"Vent {Direction(from, to)}, {Math.Round(best * 10f) / 10f} meters");
        }
        catch {
        }
    }

    private static string Direction(Vector2 from, Vector2 to) {
        Vector2 d = to - from;
        string dir = "";
        if (Mathf.Abs(d.x) > Mathf.Abs(d.y)) dir = d.x > 0f ? "east" : "west";
        else dir = d.y > 0f ? "north" : "south";
        return dir;
    }

    // Impostors and Engineers can vent; freeplay (tutorial) is allowed for testing.
    private static bool CanVent(PlayerControl me) {
        try {
            var role = GameplayAccessibilityHandler.GetRoleBehaviour(me);
            if (role != null && GetMember(role, "CanVent") is bool canVent) return canVent;
            if (UnityEngine.Object.FindObjectOfType<TutorialManager>() != null) return true;
            return GameplayAccessibilityHandler.IsImpostorRole(me);
        }
        catch {
            return false;
        }
    }

    private static bool InMeeting() => GetStatic("MeetingHud", "Instance") != null;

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

    private static void Invoke(object target, string name, params object[] args) {
        if (target == null) return;
        try {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var method = target.GetType().GetMethods(flags)
                .FirstOrDefault(m => m.Name == name && m.GetParameters().Length == args.Length);
            method?.Invoke(target, args);
        }
        catch {
        }
    }
}