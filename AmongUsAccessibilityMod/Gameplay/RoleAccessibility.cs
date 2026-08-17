using System;
using System.Collections.Generic;
using System.Linq;
using AmongUsAccessibilityMod.Speech;
using UnityEngine;

namespace AmongUsAccessibilityMod.Gameplay;

// Builds the spoken announcement shown at the role-assignment / intro cutscene.
// Reports the player's specific role (Crewmate, Engineer, Scientist, Impostor,
// Shapeshifter, etc.) and, for Impostors, the names of their fellow Impostors.
public static class RoleAccessibility {

    public static void AnnounceLocalRole() {
        try {
            var me = PlayerControl.LocalPlayer;
            if (me == null) {
                SpeechSynthesizer.SpeakText("Role assigned.");
                return;
            }

            string roleName = GameplayAccessibilityHandler.GetRoleName(me);
            string line = string.IsNullOrWhiteSpace(roleName)
                ? "Your role is unknown."
                : $"You are {WithArticle(roleName)}.";

            if (GameplayAccessibilityHandler.IsImpostorRole(me)) {
                var mates = FindFellowImpostors(me);
                if (mates.Count == 0) {
                    line += " You are the only Impostor.";
                } else if (mates.Count == 1) {
                    line += $" Your fellow Impostor is {mates[0]}.";
                } else {
                    line += $" Your fellow Impostors are {JoinNames(mates)}.";
                }
            }

            SpeechSynthesizer.SpeakText(line);
        } catch {
            // Best-effort, matching the rest of the mod.
            SpeechSynthesizer.SpeakText("Role assigned.");
        }
    }

    private static List<string> FindFellowImpostors(PlayerControl me) {
        var mates = new List<string>();
        try {
            foreach (var other in UnityEngine.Object.FindObjectsOfType<PlayerControl>()) {
                if (other == null || other == me) continue;
                if (!GameplayAccessibilityHandler.IsImpostorRole(other)) continue;
                mates.Add(GameplayAccessibilityHandler.DescribePlayer(other));
            }
        } catch {
        }
        return mates;
    }

    // "a Crewmate", "an Engineer", "an Impostor" — pick the article from the
    // first letter so the line reads naturally for any role name.
    private static string WithArticle(string roleName) {
        if (string.IsNullOrEmpty(roleName)) return roleName;
        bool vowel = "aeiouAEIOU".IndexOf(roleName[0]) >= 0;
        return (vowel ? "an " : "a ") + roleName;
    }

    // "X", "X and Y", "X, Y, and Z".
    private static string JoinNames(List<string> names) {
        if (names.Count == 0) return "";
        if (names.Count == 1) return names[0];
        if (names.Count == 2) return $"{names[0]} and {names[1]}";
        return string.Join(", ", names.Take(names.Count - 1)) + ", and " + names[names.Count - 1];
    }
}
