using System;
using System.Collections.Generic;
using System.Reflection;
using AmongUsAccessibilityMod.Speech;
using UnityEngine;

namespace AmongUsAccessibilityMod.Gameplay;

// Announces quick-chat navigation: when the quick-chat wheel opens, which menu is showing and
// what its options are, re-announcing whenever the player moves to a submenu or presses Tab.
// Selections themselves are already covered by ChatAccessibility reading new chat messages.
//
// All game state is read via reflection (property-first, field fallback) to survive the
// field/property differences between the pinned GameLibs and the live runtime.
public static class QuickChatAccessibility {
    private static bool wasOpen;
    private static object lastMenu;

    public static void Poll() {
        if (!AccessibilityOptions.QuickChatAnnouncements.Value) return;

        try {
            QuickChatMenu menu = null;
            foreach (var m in UnityEngine.Object.FindObjectsOfType<QuickChatMenu>()) {
                if (m != null && m.isActiveAndEnabled) { menu = m; break; }
            }

            if (menu == null) {
                wasOpen = false;
                lastMenu = null;
                return;
            }

            if (!wasOpen) {
                wasOpen = true;
                lastMenu = GetMember(menu, "currentMenu");
                Announce(menu);
                return;
            }

            object current = GetMember(menu, "currentMenu");
            if (!ReferenceEquals(current, lastMenu)) {
                lastMenu = current;
                Announce(menu);
                return;
            }

            if (Input.GetKeyDown(KeyCode.Tab)) Announce(menu);
        }
        catch {
        }
    }

    private static void Announce(QuickChatMenu menu) {
        try {
            // Fill-in-the-blank prompts offer generated options; announce them instead of the menu.
            if (GetMember(menu, "fillInBlankMode") is bool fillInBlank && fillInBlank) {
                var entries = GetMember(menu, "fillInBlankEntries") as List<string>;
                if (entries != null && entries.Count > 0) {
                    SpeechSynthesizer.SpeakText("Choose: " + string.Join(", ", entries));
                    return;
                }
            }

            object submenu = GetMember(menu, "currentMenu") ?? GetMember(menu, "topLevelMenu");
            if (submenu == null) return;

            object strings = Invoke(submenu, "GetMenuButtonStrings");
            if (strings is string[] labels && labels.Length > 0) {
                SpeechSynthesizer.SpeakText("Quick chat. " + string.Join(", ", labels));
            }
        }
        catch {
        }
    }

    private static object GetMember(object source, string name) {
        if (source == null) return null;
        try {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var type = source.GetType();
            var prop = type.GetProperty(name, flags);
            if (prop != null && prop.GetIndexParameters().Length == 0) return prop.GetValue(source);
            var field = type.GetField(name, flags);
            return field?.GetValue(source);
        }
        catch {
            return null;
        }
    }

    private static object Invoke(object target, string name) {
        if (target == null) return null;
        try {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var method = target.GetType().GetMethod(name, flags, null, Type.EmptyTypes, null);
            return method?.Invoke(target, Array.Empty<object>());
        }
        catch {
            return null;
        }
    }
}