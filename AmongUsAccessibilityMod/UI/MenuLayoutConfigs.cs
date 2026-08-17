using UnityEngine;
using TMPro;
using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using AmongUsAccessibilityMod.Gameplay;

namespace AmongUsAccessibilityMod.UI;

public partial class MenuLayoutConfigs {
    private readonly UIAccessibilityHandler uiHandler;
    private readonly ManualLogSource logger;

    public MenuLayoutConfigs(UIAccessibilityHandler handler, ManualLogSource log) {
        uiHandler = handler;
        logger = log;
    }

    public void ConfigureAllMenus() {
        try {
            ConfigureFindAGameMenu();
        }
        catch (Exception ex) {
            logger.LogError($"Error configuring menus: {ex.Message}");
        }
    }

    private void ConfigureFindAGameMenu() {
        MenuLayoutBuilder.ForScene("FindAGame")
            .WithElements("JoinMMGame(Clone)")
            .WithCustomSpeechProvider("JoinMMGame(Clone)", (element) => {
                try {
                    var parts = new List<string>();

                    string host = CleanText(element.GetComponent<PassiveButton>()?.GetComponentInChildren<TextMeshPro>()?.text ?? "");
                    string playerCount = ChildText(element.transform, "PlayerCountText_TMP");
                    playerCount = FormatPlayerCapacity(playerCount);
                    string impostorCount = ChildText(element.transform, "ImpostorCountText_TMP");
                    string language = ChildText(element.transform, "LanguageText");
                    string map = ChildText(element.transform, "MapText");
                    string gameMode = ChildText(element.transform, "GameModeText");
                    string platform = ChildText(element.transform, "PlatformText");

                    if (host.Contains(" of ", StringComparison.OrdinalIgnoreCase)) {
                        host = host.Substring(0, host.LastIndexOf(" ", StringComparison.Ordinal));
                    }

                    AddPart(parts, string.IsNullOrWhiteSpace(language) ? "" : $"{language} language");
                    AddPart(parts, string.IsNullOrWhiteSpace(host) ? "" : $"host {host}");
                    AddPart(parts, string.IsNullOrWhiteSpace(impostorCount) ? "" : $"{impostorCount} impostors");
                    AddPart(parts, playerCount);
                    AddPart(parts, string.IsNullOrWhiteSpace(map) ? "" : $"map {map}");
                    AddPart(parts, gameMode);
                    AddPart(parts, platform);

                    foreach (string text in GetAllVisibleText(element.transform)) {
                        if (LooksLikePlayerCapacity(text)) continue;
                        AddPart(parts, text);
                    }

                    return parts.Count == 0 ? "Lobby" : "Lobby, " + string.Join(", ", parts);
                }
                catch (Exception ex) {
                    logger.LogError($"Error reading lobby information: {ex.Message}");
                    return "Error reading lobby information";
                }
            })
            .Apply(uiHandler);
    }

    private static string ChildText(Transform transform, string childName) {
        var child = FindDeepChild(transform, childName);
        return child == null ? "" : FirstText(child);
    }

    private static Transform FindDeepChild(Transform root, string childName) {
        foreach (var child in root.GetComponentsInChildren<Transform>(true)) {
            if (child.name.Equals(childName, StringComparison.OrdinalIgnoreCase)) {
                return child;
            }
        }

        return null;
    }

    private static string FirstText(Component component) {
        var text = component.GetComponent<TextMeshPro>();
        if (text != null) return CleanText(text.text);

        var uiText = component.GetComponent<TextMeshProUGUI>();
        return uiText == null ? "" : CleanText(uiText.text);
    }

    private static List<string> GetAllVisibleText(Transform root) {
        return root.GetComponentsInChildren<TMP_Text>(true)
            .OrderByDescending(t => t.transform.position.y)
            .ThenBy(t => t.transform.position.x)
            .Select(t => CleanText(t.text))
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToList();
    }

    private static void AddPart(List<string> parts, string text) {
        text = CleanText(text);
        if (string.IsNullOrWhiteSpace(text)) return;

        if (!parts.Any(p => p.Equals(text, StringComparison.OrdinalIgnoreCase))) {
            parts.Add(text);
        }
    }

    private static string CleanText(string text) {
        return TextHelpers.Clean(text ?? "").Trim();
    }

    private static string FormatPlayerCapacity(string text) {
        text = CleanText(text);
        if (string.IsNullOrWhiteSpace(text)) return "";

        var match = PlayerCapacityRegex().Match(text);
        if (!match.Success) return text;

        string current = match.Groups[1].Value;
        string capacity = match.Groups[2].Value;
        return $"{current} of {capacity} players, capacity {capacity}";
    }

    private static bool LooksLikePlayerCapacity(string text) {
        return PlayerCapacityRegex().IsMatch(CleanText(text));
    }

    private static System.Text.RegularExpressions.Regex PlayerCapacityRegex() {
        return new System.Text.RegularExpressions.Regex(@"\b(\d{1,2})\s*/\s*(\d{1,2})\b");
    }
}
