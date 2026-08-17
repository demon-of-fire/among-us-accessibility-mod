using System;
using System.Text.RegularExpressions;
using TMPro;
using UnityEngine;

namespace AmongUsAccessibilityMod.Gameplay;

public static class TextHelpers {
    private static readonly Regex ColorTag = new("<color=.*?>|</color>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SpriteTag = new("<sprite=.*?>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MarkupTag = new("<.*?>", RegexOptions.Compiled);
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    public static string Clean(string text) {
        if (string.IsNullOrWhiteSpace(text)) return "";

        text = ColorTag.Replace(text, "");
        text = SpriteTag.Replace(text, "");
        text = MarkupTag.Replace(text, "");
        text = text.Replace("\r", " ").Replace("\n", " ");
        return Whitespace.Replace(text, " ").Trim();
    }

    public static bool IsNoise(string text) {
        text = Clean(text);
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (Regex.IsMatch(text, @"^[\d\s/#:.,%-]+$")) return true;
        if (Regex.IsMatch(text, @"^\d+\s*s$", RegexOptions.IgnoreCase)) return true;  // timer text: "30 s", "15s"
        if (Regex.IsMatch(text, @"^(ping|ms|fps)\b", RegexOptions.IgnoreCase)) return true;
        if (Regex.IsMatch(text, @"^(red|blue|green|pink|orange|yellow|black|white|purple|brown|cyan|lime|rose|banana|gray|grey|tan|coral)\s*\d*$", RegexOptions.IgnoreCase)) return true;
        return false;
    }

    public static string ReadableName(Component component) {
        if (component == null) return "";

        foreach (var text in component.GetComponentsInChildren<TextMeshPro>(true)) {
            string clean = Clean(text.text);
            if (!IsNoise(clean)) return clean;
        }

        foreach (var text in component.GetComponentsInChildren<TextMeshProUGUI>(true)) {
            string clean = Clean(text.text);
            if (!IsNoise(clean)) return clean;
        }

        return Clean(component.name);
    }
}
