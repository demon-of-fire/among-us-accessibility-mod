using UnityEngine;
using System.Collections.Generic;
using System.Linq;
using System;
using TMPro;
using BepInEx.Logging;
using BepInEx.Configuration;
using AmongUsAccessibilityMod.Speech;
using AmongUsAccessibilityMod.Gameplay;
using AmongUsAccessibilityMod;
using UnityEngine.SceneManagement;
using System.Reflection;

namespace AmongUsAccessibilityMod.UI;

// Represents a custom menu layout configuration for a specific scene
public class MenuLayoutConfig {
    public List<string> OrderedElements { get; set; } = new();
    public List<string> HiddenElements { get; set; } = new();
    public bool HideUnorganizedElements { get; set; } = false;

    // Required elements for this layout to be active
    public List<string> RequiredElements { get; set; } = new();

    // Custom speech mappings (element name -> custom speech text)
    public Dictionary<string, string> CustomSpeechText { get; set; } = new();

    // Custom speech providers (element name -> speech generator)
    public Dictionary<string, Func<UiElement, string>> CustomSpeechProviders { get; set; } = new();

    // Custom action handlers (element name -> action to perform)
    public Dictionary<string, Action<UiElement>> ActionHandlers { get; set; } = [];
}

// Fluent builder for creating menu layouts
public class MenuLayoutBuilder {
    private readonly MenuLayoutConfig config = new();
    private readonly string sceneName;

    private MenuLayoutBuilder(string sceneName) {
        this.sceneName = sceneName;
    }

    // Creates a new menu layout builder for the specified scene
    public static MenuLayoutBuilder ForScene(string sceneName) {
        return new MenuLayoutBuilder(sceneName);
    }

    // Adds elements in the specified order
    public MenuLayoutBuilder WithElements(params string[] elements) {
        config.OrderedElements.AddRange(elements);
        return this;
    }

    // Hides the specified elements from the menu
    public MenuLayoutBuilder HideElements(params string[] elements) {
        config.HiddenElements.AddRange(elements);
        return this;
    }

    // Sets whether to hide elements not explicitly ordered
    public MenuLayoutBuilder HideUnorganizedElements(bool hide = true) {
        config.HideUnorganizedElements = hide;
        return this;
    }

    // Specifies elements that must be present for this layout to be active
    public MenuLayoutBuilder RequireElements(params string[] elements) {
        config.RequiredElements.AddRange(elements);
        return this;
    }

    // Adds custom speech text for an element
    public MenuLayoutBuilder WithCustomSpeech(string elementName, string speechText) {
        config.CustomSpeechText[elementName] = speechText;
        return this;
    }

    // Adds a custom speech provider for complex element reading
    public MenuLayoutBuilder WithCustomSpeechProvider(string elementName, Func<UiElement, string> provider) {
        config.CustomSpeechProviders[elementName] = provider;
        return this;
    }

    // Adds a custom action handler when navigating to an element
    public MenuLayoutBuilder WithActionHandler(string elementName, Action<UiElement> handler) {
        config.ActionHandlers[elementName] = handler;
        return this;
    }

    // Builds and applies the menu layout configuration
    public void Apply(UIAccessibilityHandler handler) {
        handler.SetMenuConfig(sceneName, config);
    }
}

// Extension methods for UIAccessibilityHandler to support simpler configuration
public static class UIAccessibilityHandlerExtensions {
    // Configure menu with just ordered elements
    public static void ConfigureMenu(
        this UIAccessibilityHandler handler,
        string sceneName,
        params string[] orderedElements) {
        MenuLayoutBuilder.ForScene(sceneName)
            .WithElements(orderedElements)
            .Apply(handler);
    }

    // Configure menu with ordered and hidden elements
    public static void ConfigureMenu(
        this UIAccessibilityHandler handler,
        string sceneName,
        string[] orderedElements,
        string[] hiddenElements,
        bool hideUnorganizedElements = false) {
        MenuLayoutBuilder.ForScene(sceneName)
            .WithElements(orderedElements)
            .HideElements(hiddenElements)
            .HideUnorganizedElements(hideUnorganizedElements)
            .Apply(handler);
    }
}

// Handles general UI accessibility features
public class UIAccessibilityHandler {
    private const float VERTICAL_THRESHOLD = 0.1f;  // Distance threshold for grouping UI elements vertically

    private UiElement lastFocusedElement = null;
    private List<UiElement> currentElements = new List<UiElement>();
    private bool isProcessingInput = false;
    private readonly ManualLogSource logger;

    // Keybind configuration
    private readonly ConfigEntry<KeyCode> DebugKey;
    private readonly ConfigEntry<KeyCode> nextButtonKey;
    private readonly ConfigEntry<KeyCode> previousButtonKey;
    private readonly ConfigEntry<KeyCode> activateButtonKey;
    private readonly ConfigEntry<KeyCode> chatKey;

    // Custom menu layout configuration
    private readonly Dictionary<string, MenuLayoutConfig> sceneMenuConfigs = new();
    private string currentScene = "";
    private bool announcedMainMenuReady = false;

    public string GetCurrentScene() {
        UpdateSceneInfo();
        return currentScene;
    }

    private void UpdateSceneInfo() {
        try {
            Scene activeScene = SceneManager.GetActiveScene();
            if (activeScene.name != currentScene) {
                UpdateCurrentScene(activeScene.name);
            }
        }
        catch (Exception e) {
            logger.LogError($"Error updating scene info: {e}");
        }
    }

    public UIAccessibilityHandler(
        ManualLogSource log,
        ConfigEntry<KeyCode> debugKey,
        ConfigEntry<KeyCode> nextKey,
        ConfigEntry<KeyCode> prevKey,
        ConfigEntry<KeyCode> activateKey,
        ConfigEntry<KeyCode> chatKey) {
        logger = log;
        this.DebugKey = debugKey;
        nextButtonKey = nextKey;
        previousButtonKey = prevKey;
        activateButtonKey = activateKey;
        this.chatKey = chatKey;
    }

    // Adds or updates a menu layout configuration for a specific scene
    public void SetMenuConfig(string sceneName, MenuLayoutConfig config) {
        sceneMenuConfigs[sceneName] = config;
        logger.LogInfo($"Updated menu configuration for scene: {sceneName}");
    }

    // Updates the current scene name and refreshes the UI if needed
    public void UpdateCurrentScene(string sceneName) {
        if (currentScene != sceneName) {
            logger.LogInfo($"Scene changing from '{currentScene}' to '{sceneName}'");
            currentScene = sceneName;
            currentElements.Clear();
            if (string.Equals(sceneName, "MainMenu", StringComparison.OrdinalIgnoreCase)) {
                if (!announcedMainMenuReady) {
                    SpeechSynthesizer.SpeakText("Among Us Accessibility Mod ready");
                    announcedMainMenuReady = true;
                }
            }
            else {
                announcedMainMenuReady = false;
            }
        }
    }

    // Gets UI elements sorted according to the current scene's layout configuration
    private List<UiElement> GetSortedElements(ControllerManager manager) {
        if (manager?.CurrentUiState?.SelectableUiElements == null) {
            return new List<UiElement>();
        }

        // Get all active UI elements
        var elements = new List<UiElement>();
        foreach (var e in manager.CurrentUiState.SelectableUiElements) {
            if (e != null && ((Behaviour)e).isActiveAndEnabled && IsNavigableElement(e)) {
                elements.Add(e);
            }
        }

        // Apply scene-specific configuration if available
        if (sceneMenuConfigs.TryGetValue(currentScene, out var config)) {
            return ApplyMenuConfig(elements, config);
        }

        // Fall back to default vertical position-based sorting
        return SortElementsByPosition(elements);
    }

    // Applies the menu configuration to sort and filter UI elements
    private List<UiElement> ApplyMenuConfig(List<UiElement> elements, MenuLayoutConfig config) {
        // Check if required elements are present
        if (config.RequiredElements.Any() &&
            !config.RequiredElements.All(req =>
                elements.Any(e => ((UnityEngine.Object)e).name.Equals(req, StringComparison.OrdinalIgnoreCase)))) {
            return SortElementsByPosition(elements);
        }

        var orderedElements = new List<UiElement>();
        var remainingElements = new List<UiElement>(elements);

        // Add elements in specified order
        foreach (string elementName in config.OrderedElements) {
            var element = FindElementByName(remainingElements, elementName);
            if (element != null) {
                orderedElements.Add(element);
                remainingElements.Remove(element);
            }
        }

        // Remove hidden elements
        remainingElements.RemoveAll(e => IsElementHidden(e, config.HiddenElements));

        // Add remaining elements if not hidden
        if (!config.HideUnorganizedElements) {
            orderedElements.AddRange(SortElementsByPosition(remainingElements));
        }

        return orderedElements;
    }

    // Sorts elements by vertical position and left-to-right within rows
    private List<UiElement> SortElementsByPosition(List<UiElement> elements) {
        var groupedElements = elements.GroupBy(e => {
            float yPos = ((Component)e).transform.position.y;
            return Mathf.Round(yPos / VERTICAL_THRESHOLD) * VERTICAL_THRESHOLD;
        });

        return groupedElements
            .OrderByDescending(g => g.Key)
            .SelectMany(group => group.OrderBy(e => ((Component)e).transform.position.x))
            .ToList();
    }

    // Finds a UI element by its name
    private UiElement FindElementByName(List<UiElement> elements, string name) {
        return elements.FirstOrDefault(e =>
            ((UnityEngine.Object)e).name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    // Checks if an element should be hidden based on the configuration
    private bool IsElementHidden(UiElement element, List<string> hiddenElements) {
        string objectName = ((UnityEngine.Object)element).name;
        return hiddenElements.Any(h =>
            objectName.Equals(h, StringComparison.OrdinalIgnoreCase));
    }

    private bool IsNavigableElement(UiElement element) {
        // Text inputs are valid navigation targets; Enter activates/focuses them.
        if (IsTextInputElement(element)) return true;

        string objectName = ((UnityEngine.Object)element).name;
        if (objectName.Equals("Fill", StringComparison.OrdinalIgnoreCase) ||
            objectName.Equals("BlockFill", StringComparison.OrdinalIgnoreCase)) {
            return false;
        }

        return !string.IsNullOrWhiteSpace(GetElementSpeechText(element));
    }

    private string GetElementSpeechText(UiElement element) {
        if (element == null) return "";

        if (element is Component inputComp && IsTextInputElement(element))
            return GetTextInputSpeechText(inputComp);

        if (IsFindGameScene() && element is Component lobbyComponent && LooksLikeLobbyCard(lobbyComponent)) {
            string lobbyText = BuildLobbyCardText(lobbyComponent);
            if (!string.IsNullOrWhiteSpace(lobbyText)) {
                return lobbyText;
            }
        }

        string elementName = ((UnityEngine.Object)element).name;
        if (sceneMenuConfigs.TryGetValue(currentScene, out var config)) {
            if (config.CustomSpeechProviders.TryGetValue(elementName, out var provider)) {
                return provider(element);
            }

            if (config.CustomSpeechText.TryGetValue(elementName, out var customText)) {
                return customText;
            }
        }

        return GetButtonText(element as Component);
    }

    // Gets the readable text from a button
    private string GetButtonText(Component button) {
        try {
            if (button == null)
                return "";

            string meetingActionText = TryGetMeetingActionButtonText(button);
            if (!string.IsNullOrEmpty(meetingActionText))
                return meetingActionText;

            string playerVoteText = TryGetPlayerVoteText(button);
            if (!string.IsNullOrEmpty(playerVoteText))
                return playerVoteText;

            string lobbyCardText = BuildLobbyCardText(button);
            if (!string.IsNullOrEmpty(lobbyCardText))
                return lobbyCardText;

            // First try to get text from UI components
            var tmpTexts = button.GetComponentsInChildren<TextMeshPro>(true)
                .OrderByDescending(t => t.transform.position.y)
                .ThenBy(t => t.transform.position.x)
                .Select(t => TextHelpers.Clean(t.text))
                .Where(t => !TextHelpers.IsNoise(t))
                .ToList();
            if (tmpTexts.Count > 0)
                return string.Join(", ", tmpTexts);

            var tmpProTexts = button.GetComponentsInChildren<TextMeshProUGUI>(true)
                .OrderByDescending(t => t.transform.position.y)
                .ThenBy(t => t.transform.position.x)
                .Select(t => TextHelpers.Clean(t.text))
                .Where(t => !TextHelpers.IsNoise(t))
                .ToList();
            if (tmpProTexts.Count > 0)
                return string.Join(", ", tmpProTexts);

            // Fall back to GameObject name
            try {
                if (!string.IsNullOrEmpty(button.name))
                    return button.name;

                if (button.gameObject != null && !string.IsNullOrEmpty(button.gameObject.name))
                    return button.gameObject.name;
            }
            catch {
                // Ignore errors in name getting attempts
            }

            return "";
        }
        catch (Exception e) {
            logger.LogError($"Error getting button text: {e}");
            return "";
        }
    }

    private string TryGetPlayerVoteText(Component button) {
        try {
            var playerVoteArea = button.GetComponentInParent<PlayerVoteArea>();

            // Fallback: GetComponentInParent can return null in IL2CPP when the button
            // isn't a strict GameObject child of the PlayerVoteArea. Walk all vote areas
            // and pick the one whose transform is an ancestor of this button.
            if (playerVoteArea == null) {
                foreach (var va in UnityEngine.Object.FindObjectsOfType<PlayerVoteArea>()) {
                    if (va != null && button.transform.IsChildOf(va.transform)) {
                        playerVoteArea = va;
                        break;
                    }
                }
            }

            if (playerVoteArea == null) return "";

            var parts = new List<string>();

            // Use reflection for TargetPlayerId — the member is a field in some game
            // builds and a property in others. A direct access compiles to a getter call
            // that can fail to resolve at JIT time, which a try/catch inside this method
            // cannot catch, so reflection (property-first, then field) only.
            string playerIdStr = (GetMemberValue(playerVoteArea, "TargetPlayerId")
                ?? GetMemberValue(playerVoteArea, "targetPlayerId"))?.ToString() ?? "";

            foreach (var player in UnityEngine.Object.FindObjectsOfType<PlayerControl>()) {
                try {
                    string candidateId = GetMemberValue(player, "PlayerId")?.ToString() ?? "";
                    if (player != null && !string.IsNullOrEmpty(playerIdStr) && candidateId == playerIdStr) {
                        string description = GameplayAccessibilityHandler.DescribePlayer(player);
                        string status = GameplayAccessibilityHandler.IsPlayerDead(player) ? "dead" : "alive";
                        AddSpeechPart(parts, description);
                        AddSpeechPart(parts, status);
                        break;
                    }
                } catch { }
            }

            foreach (string text in GetVisibleTexts(playerVoteArea.transform)) {
                AddSpeechPart(parts, text);
            }

            AddBooleanState(parts, playerVoteArea, "DidVote", "voted");
            AddBooleanState(parts, playerVoteArea, "didVote", "voted");
            AddBooleanState(parts, playerVoteArea, "isDead", "dead");
            AddBooleanState(parts, playerVoteArea, "IsDead", "dead");
            AddBooleanState(parts, playerVoteArea, "disconnected", "disconnected");
            AddBooleanState(parts, playerVoteArea, "Disconnected", "disconnected");

            string voteTarget = GetMemberValue(playerVoteArea, "VotedFor")?.ToString() ??
                GetMemberValue(playerVoteArea, "votedFor")?.ToString() ??
                GetMemberValue(playerVoteArea, "VoteFor")?.ToString();
            if (!string.IsNullOrWhiteSpace(voteTarget) && voteTarget != "252" && voteTarget != "253" && voteTarget != "255") {
                string targetDescription = voteTarget;
                if (byte.TryParse(voteTarget, out byte targetId)) {
                    foreach (var p in UnityEngine.Object.FindObjectsOfType<PlayerControl>()) {
                        object pId = GetMemberValue(p, "PlayerId");
                        if (p != null && pId != null && Convert.ToInt32(pId) == targetId) {
                            string name = GameplayAccessibilityHandler.GetPlayerName(p);
                            if (!string.IsNullOrWhiteSpace(name))
                                targetDescription = name;
                            break;
                        }
                    }
                }
                AddSpeechPart(parts, $"voted for {targetDescription}");
            }

            return parts.Count == 0 ? "" : string.Join(", ", parts);
        }
        catch {
        }

        return "";
    }

    private static string TryGetMeetingActionButtonText(Component button) {
        try {
            if (button == null) return "";

            var voteArea = button.GetComponentInParent<PlayerVoteArea>();
            var meetingHud = button.GetComponentInParent<MeetingHud>() ?? UnityEngine.Object.FindObjectOfType<MeetingHud>();
            if (voteArea == null && meetingHud == null) return "";

            string objectName = button.name ?? "";
            string text = FirstActionText(button);
            string haystack = $"{objectName} {text}";

            if (ContainsAny(haystack, "confirm") || ContainsWholeWord(haystack, "yes")) return "Confirm";
            if (ContainsAny(haystack, "cancel", "cancle") || ContainsWholeWord(haystack, "no")) return "Cancel";
            if (ContainsAny(haystack, "skip")) return "Skip vote";
            // If "vote" matches because of the class name "PlayerVoteArea", yield to
            // TryGetPlayerVoteText so it can announce the actual player name instead.
            if (ContainsAny(haystack, "vote")) {
                if (voteArea != null) return "";
                return string.IsNullOrWhiteSpace(text) ? "Vote" : text;
            }

            return "";
        }
        catch {
            return "";
        }
    }

    private static string FirstActionText(Component button) {
        return button.GetComponentsInChildren<TMP_Text>(true)
            .Select(t => TextHelpers.Clean(t.text))
            .FirstOrDefault(t => !TextHelpers.IsNoise(t)) ?? "";
    }

    private static bool ContainsAny(string text, params string[] needles) {
        return needles.Any(needle => text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0);
    }

    private static bool ContainsWholeWord(string text, string word) {
        return System.Text.RegularExpressions.Regex.IsMatch(
            text ?? "",
            $@"\b{System.Text.RegularExpressions.Regex.Escape(word)}\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    private string BuildLobbyCardText(Component button) {
        try {
            if (!LooksLikeLobbyCard(button)) return "";

            var parts = new List<string>();
            string playerCount = FindChildText(button.transform, "PlayerCountText_TMP");
            if (string.IsNullOrWhiteSpace(playerCount)) {
                playerCount = FindFirstTextMatching(button, @"\b\d{1,2}\s*/\s*\d{1,2}\b");
            }
            playerCount = FormatPlayerCapacity(playerCount);

            string impostorCount = FindChildText(button.transform, "ImpostorCountText_TMP");
            string language = FindChildText(button.transform, "LanguageText");
            string host = FindLikelyLobbyHost(button);

            AddSpeechPart(parts, string.IsNullOrWhiteSpace(language) ? "" : $"{language} language");
            AddSpeechPart(parts, string.IsNullOrWhiteSpace(host) ? "" : $"host {host}");
            AddSpeechPart(parts, string.IsNullOrWhiteSpace(impostorCount) ? "" : $"{impostorCount} impostors");
            AddSpeechPart(parts, playerCount);

            foreach (string text in GetVisibleTexts(button)) {
                if (LooksLikePlayerCapacity(text)) continue;
                AddSpeechPart(parts, text);
            }

            return parts.Count == 0 ? "" : "Lobby, " + string.Join(", ", parts);
        }
        catch {
            return "";
        }
    }

    private static bool LooksLikeLobbyCard(Component button) {
        string objectName = button.name ?? "";
        if (objectName.IndexOf("JoinMMGame", StringComparison.OrdinalIgnoreCase) >= 0 ||
            objectName.IndexOf("Lobby", StringComparison.OrdinalIgnoreCase) >= 0) {
            return true;
        }

        return FindDeepChild(button.transform, "PlayerCountText_TMP") != null ||
            FindDeepChild(button.transform, "ImpostorCountText_TMP") != null;
    }

    private static string FindChildText(Transform root, string childName) {
        var child = FindDeepChild(root, childName);
        if (child == null) return "";

        var text = child.GetComponentInChildren<TMP_Text>(true);
        return text == null ? "" : TextHelpers.Clean(text.text);
    }

    private static string FindFirstTextMatching(Component root, string pattern) {
        foreach (string text in GetVisibleTexts(root)) {
            if (System.Text.RegularExpressions.Regex.IsMatch(text, pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase)) {
                return text;
            }
        }

        return "";
    }

    private static string FindLikelyLobbyHost(Component root) {
        var texts = GetVisibleTexts(root);
        foreach (string text in texts) {
            if (System.Text.RegularExpressions.Regex.IsMatch(text, @"\b\d{1,2}\s*/\s*\d{1,2}\b")) continue;
            if (System.Text.RegularExpressions.Regex.IsMatch(text, @"^\d+$")) continue;
            if (text.Equals("public", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("private", StringComparison.OrdinalIgnoreCase)) continue;
            return text;
        }

        return "";
    }

    private static string FormatPlayerCapacity(string text) {
        text = TextHelpers.Clean(text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(text)) return "";

        var match = PlayerCapacityRegex().Match(text);
        if (!match.Success) return text;

        string current = match.Groups[1].Value;
        string capacity = match.Groups[2].Value;
        return $"{current} of {capacity} players, capacity {capacity}";
    }

    private static bool LooksLikePlayerCapacity(string text) {
        return PlayerCapacityRegex().IsMatch(TextHelpers.Clean(text ?? ""));
    }

    private static System.Text.RegularExpressions.Regex PlayerCapacityRegex() {
        return new System.Text.RegularExpressions.Regex(@"\b(\d{1,2})\s*/\s*(\d{1,2})\b");
    }

    private static Transform FindDeepChild(Transform root, string childName) {
        foreach (var child in root.GetComponentsInChildren<Transform>(true)) {
            if (child.name.Equals(childName, StringComparison.OrdinalIgnoreCase)) {
                return child;
            }
        }

        return null;
    }

    private static List<string> GetVisibleTexts(Component root) {
        return root.GetComponentsInChildren<TMP_Text>(true)
            .OrderByDescending(t => t.transform.position.y)
            .ThenBy(t => t.transform.position.x)
            .Select(t => TextHelpers.Clean(t.text))
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToList();
    }

    private static void AddSpeechPart(List<string> parts, string text) {
        text = TextHelpers.Clean(text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(text)) return;

        if (!parts.Any(p => p.Equals(text, StringComparison.OrdinalIgnoreCase))) {
            parts.Add(text);
        }
    }

    private static void AddBooleanState(List<string> parts, object source, string memberName, string text) {
        if (GetMemberValue(source, memberName) is bool value && value) {
            AddSpeechPart(parts, text);
        }
    }

    private static object GetMemberValue(object source, string memberName) {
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

    // Gets the element's position index for announcements
    private string GetElementIndex(ControllerManager manager, UiElement element) {
        var elements = GetSortedElements(manager);
        int index = elements.IndexOf(element);
        return index >= 0 ? $" {index + 1} of {elements.Count}" : "";
    }

    // Main update handler for UI accessibility features
    public void HandleUpdate(ControllerManager manager) {
        try {
            if (manager?.CurrentUiState == null) return;

            if (IsTextInputFocused() && !Input.GetKeyDown(KeyCode.Tab)) {
                return;
            }

            // Jump directly to the chat input without needing to Tab through everything.
            if (!IsTextInputFocused() && chatKey?.Value != KeyCode.None && Input.GetKeyDown(chatKey.Value)) {
                TryFocusChatInput();
                return;
            }

            HandleKeyboardNavigation(manager);
            if (!IsTextInputFocused()) {
                HandleScreenReader(manager);
            }
        }
        catch (Exception e) {
            logger.LogError($"Error in UI update: {e}");
        }
    }

    // Handles keyboard navigation input and button activation
    private void HandleKeyboardNavigation(ControllerManager manager) {
        if (isProcessingInput)
            return;

        try {
            isProcessingInput = true;
            var sortedElements = GetSortedElements(manager);
            var currentElement = manager.CurrentUiState.CurrentSelection;
            int currentIndex = sortedElements.IndexOf(currentElement);
            bool activatePressed = IsActivatePressed();
            bool backPressed = Input.GetKeyDown(KeyCode.Escape);

            if (sortedElements.Count == 0)
                return;

            if (backPressed && TryActivateBackElement(sortedElements, currentElement ?? lastFocusedElement)) {
                return;
            }

            if (currentIndex < 0) {
                var fallbackElement = lastFocusedElement != null && sortedElements.Contains(lastFocusedElement)
                    ? lastFocusedElement
                    : sortedElements[0];

                if (activatePressed) {
                    ActivateElement(fallbackElement);
                    return;
                }

                // Only announce when the element actually changes; without this guard the
                // branch runs every frame and re-reads the first element (e.g. a countdown
                // timer) at 60 fps whenever the game hasn't set a current selection.
                if (fallbackElement != lastFocusedElement) {
                    HighlightAndAnnounce(manager, fallbackElement);
                }
                return;
            }

            if (activatePressed) {
                ActivateElement(currentElement ?? lastFocusedElement);
                return;
            }

            // Handle next element selection. Tab keeps the old spoken menu flow alive.
            if (Input.GetKeyDown(nextButtonKey.Value) || Input.GetKeyDown(KeyCode.Tab) ||
                Input.GetKeyDown(KeyCode.DownArrow) || Input.GetKeyDown(KeyCode.RightArrow)) {
                int nextIndex = currentIndex >= sortedElements.Count - 1 ? 0 : currentIndex + 1;
                HighlightAndAnnounce(manager, sortedElements[nextIndex]);
            }
            // Handle previous element selection
            else if (Input.GetKeyDown(previousButtonKey.Value) ||
                Input.GetKeyDown(KeyCode.UpArrow) || Input.GetKeyDown(KeyCode.LeftArrow)) {
                int previousIndex = currentIndex <= 0 ? sortedElements.Count - 1 : currentIndex - 1;
                HighlightAndAnnounce(manager, sortedElements[previousIndex]);
            }
            // Handle debug keys
            if (Input.GetKeyDown(KeyCode.F3)) {
                string currentSceneName = GetCurrentScene();
                string elementName = currentElement != null ? GetElementSpeechText(currentElement) : "None";
                SpeechSynthesizer.SpeakText($"Current scene: {currentSceneName}, Current element: {elementName}");
            }
        }
        catch (Exception e) {
            logger.LogError($"Error in keyboard navigation: {e}");
        }
        finally {
            isProcessingInput = false;
        }
    }

    // Handles screen reader announcements for UI changes
    private void HandleScreenReader(ControllerManager manager) {
        var newElements = GetSortedElements(manager);

        // Check if UI elements have changed
        bool elementsChanged = HasElementsChanged(newElements);

        if (elementsChanged) {
            HandleElementsChanged(manager, newElements);
        }

        // Handle focus changes
        HandleFocusChange(manager);
    }

    // Checks if the UI elements have meaningfully changed
    private bool HasElementsChanged(List<UiElement> newElements) {
        try {
            if (currentElements == null || newElements == null)
                return true;

            if (currentElements.Count != newElements.Count)
                return true;

            var currentIds = new HashSet<int>(currentElements
                .Where(e => e != null)
                .Select(e => ((MonoBehaviour)e).gameObject.GetInstanceID()));

            var newIds = new HashSet<int>(newElements
                .Where(e => e != null)
                .Select(e => ((MonoBehaviour)e).gameObject.GetInstanceID()));

            return !currentIds.SetEquals(newIds);
        }
        catch (Exception e) {
            logger.LogError($"Error in HasElementsChanged: {e}");
            return true;
        }
    }

    // Handles UI element changes
    private void HandleElementsChanged(ControllerManager manager, List<UiElement> newElements) {
        try {
            UpdateSceneInfo();

            if (manager == null || newElements == null) {
                logger.LogWarning("Null manager or elements in HandleElementsChanged");
                return;
            }

            logger.LogInfo("Menu elements changed:");
            foreach (var e in newElements.Where(e => e != null)) {
                var obj = e as UnityEngine.Object;
                logger.LogInfo($"  - {(obj != null ? obj.name : "Unknown")}");
            }

            currentElements = newElements.Where(e => e != null).ToList();

            if (currentElements.Count > 0) {
                if (IsFindGameScene() && AnnounceLobbySummary(currentElements)) {
                    var firstElement = currentElements[0];
                    manager.HighlightSelection(firstElement);
                    lastFocusedElement = firstElement;
                    return;
                }

                SpeechSynthesizer.SpeakText($"{currentElements.Count} items available.");

                try {
                    var firstElement = currentElements[0];
                    if (firstElement != null) {
                        manager.HighlightSelection(firstElement);
                        var obj = firstElement as UnityEngine.Object;
                        logger.LogInfo($"Auto-focused on first element: {(obj != null ? obj.name : "Unknown")}");

                        AnnounceElement(firstElement, manager);
                        lastFocusedElement = firstElement;
                    }
                }
                catch (Exception e) {
                    logger.LogError($"Error handling first element: {e}");
                }
            }
        }
        catch (Exception e) {
            logger.LogError($"Error in HandleElementsChanged: {e}");
        }
    }

    // Handles focus changes between UI elements
    private void HandleFocusChange(ControllerManager manager) {
        try {
            var currentElement = manager.CurrentUiState?.CurrentSelection;

            if (currentElement != null && currentElement != lastFocusedElement && IsNavigableElement(currentElement)) {
                // Announce the element
                AnnounceElement(currentElement, manager);

                // Check for and execute any custom action handlers
                if (sceneMenuConfigs.TryGetValue(currentScene, out var config)) {
                    string elementName = ((UnityEngine.Object)currentElement).name;
                    if (config.ActionHandlers.TryGetValue(elementName, out var handler)) {
                        try {
                            handler(currentElement);
                        }
                        catch (Exception e) {
                            logger.LogError($"Error executing action handler for {elementName}: {e}");
                        }
                    }
                }

                lastFocusedElement = currentElement;
            }
        }
        catch (Exception e) {
            logger.LogError($"Error in HandleFocusChange: {e}");
        }
    }

    // Announces the current UI element with its text and position
    private void AnnounceElement(UiElement element, ControllerManager manager) {
        try {
            if (element == null || manager == null) {
                logger.LogWarning("Attempted to announce null element or manager");
                return;
            }

            string indexInfo = GetElementIndex(manager, element);
            string speechText = GetElementSpeechText(element);

            // Only announce if we have something to say
            if (!string.IsNullOrEmpty(speechText)) {
                SpeechSynthesizer.SpeakText($"{speechText}{indexInfo}");
            }
        }
        catch (Exception e) {
            logger.LogError($"Error announcing element: {e}");
        }
    }

    private bool AnnounceLobbySummary(List<UiElement> elements) {
        var lobbies = elements
            .OfType<Component>()
            .Where(LooksLikeLobbyCard)
            .Select(BuildLobbyCardText)
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();

        if (lobbies.Count == 0) return false;

        string prefix = lobbies.Count == 1 ? "1 lobby available. " : $"{lobbies.Count} lobbies available. ";
        string summary = prefix + string.Join(". ", lobbies.Select((text, index) => $"{index + 1}, {text}"));
        SpeechSynthesizer.SpeakText(summary);
        return true;
    }

    private void HighlightAndAnnounce(ControllerManager manager, UiElement element) {
        manager.HighlightSelection(element);
        AnnounceElement(element, manager);
        lastFocusedElement = element;
    }

    private bool IsActivatePressed() {
        return Input.GetKeyDown(activateButtonKey.Value) ||
            Input.GetKeyDown(KeyCode.Return) ||
            Input.GetKeyDown(KeyCode.KeypadEnter) ||
            Input.GetKeyDown(KeyCode.Space);
    }

    private static bool IsTextInputFocused() {
        try {
            if (UnityEngine.Object.FindObjectsOfType<TMP_InputField>()
                .Any(input => input != null && input.isFocused)) return true;

            // Among Us's chat input is a TextBoxTMP (not a TMP_InputField); while it has focus we
            // must suppress the mod's gameplay hotkeys so typing isn't intercepted.
            return UnityEngine.Object.FindObjectsOfType<TextBoxTMP>()
                .Any(box => box != null && box.hasFocus);
        }
        catch {
            return false;
        }
    }

    private bool TryActivateBackElement(List<UiElement> sortedElements, UiElement preferredElement) {
        if (preferredElement != null && IsBackElement(preferredElement)) {
            ActivateElement(preferredElement);
            return true;
        }

        var backElement = sortedElements.FirstOrDefault(IsBackElement);
        if (backElement == null) {
            logger.LogInfo("Escape pressed, but no back button was found in the current menu");
            return false;
        }

        ActivateElement(backElement);
        return true;
    }

    private bool IsBackElement(UiElement element) {
        if (element == null) return false;

        string objectName = ((UnityEngine.Object)element).name ?? "";
        string speechText = GetElementSpeechText(element);
        return IsBackText(objectName) || IsBackText(speechText);
    }

    private static bool IsBackText(string text) {
        if (string.IsNullOrWhiteSpace(text)) return false;

        string clean = TextHelpers.Clean(text).Trim();
        return clean.Equals("back", StringComparison.OrdinalIgnoreCase) ||
            clean.Equals("close", StringComparison.OrdinalIgnoreCase) ||
            clean.Equals("cancel", StringComparison.OrdinalIgnoreCase) ||
            clean.Equals("exit", StringComparison.OrdinalIgnoreCase) ||
            clean.Equals("quit", StringComparison.OrdinalIgnoreCase) ||
            clean.Equals("done", StringComparison.OrdinalIgnoreCase) ||
            clean.Equals("return", StringComparison.OrdinalIgnoreCase) ||
            clean.IndexOf("back", StringComparison.OrdinalIgnoreCase) >= 0 ||
            clean.IndexOf("close", StringComparison.OrdinalIgnoreCase) >= 0 ||
            clean.IndexOf("cancel", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private bool IsFindGameScene() {
        return currentScene.IndexOf("FindAGame", StringComparison.OrdinalIgnoreCase) >= 0 ||
            SceneManager.GetActiveScene().name.IndexOf("FindAGame", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void ActivateElement(UiElement element) {
        if (element == null) return;
        if (element is Component inputComp && IsTextInputElement(element)) {
            FocusTextInput(inputComp);
            return;
        }

        if (TryActivateObject(element)) {
            return;
        }

        if (element is Component component) {
            if (TryActivateObject(component.GetComponent<ButtonBehavior>()) ||
                TryActivateObject(component.GetComponent<PassiveButton>()) ||
                TryActivateObject(component.GetComponentInChildren<ButtonBehavior>(true)) ||
                TryActivateObject(component.GetComponentInChildren<PassiveButton>(true)) ||
                TryActivateObject(component.GetComponentInParent<ButtonBehavior>()) ||
                TryActivateObject(component.GetComponentInParent<PassiveButton>())) {
                return;
            }
        }

        logger.LogWarning($"Could not activate UI element {((UnityEngine.Object)element).name}");
    }

    private static string GetTextInputSpeechText(Component element) {
        try {
            var inputField = element.GetComponent<TMP_InputField>()
                ?? element.GetComponentInChildren<TMP_InputField>(true);
            if (inputField == null) return "text input";

            string placeholder = "";
            try {
                var ph = inputField.placeholder;
                if (ph != null) {
                    var phText = ph.GetComponent<TMPro.TMP_Text>()
                        ?? ph.GetComponentInChildren<TMPro.TMP_Text>(true);
                    if (phText != null) placeholder = TextHelpers.Clean(phText.text);
                }
            } catch { }

            string label = string.IsNullOrWhiteSpace(placeholder) ? "text input" : placeholder;
            string current = TextHelpers.Clean(inputField.text);
            return string.IsNullOrWhiteSpace(current) ? $"{label}, empty" : $"{label}: {current}";
        } catch {
            return "text input";
        }
    }

    private static void FocusTextInput(Component element) {
        try {
            var inputField = element.GetComponent<TMP_InputField>()
                ?? element.GetComponentInChildren<TMP_InputField>(true);
            if (inputField == null) return;
            inputField.ActivateInputField();
            SpeechSynthesizer.SpeakText(GetTextInputSpeechText(element) + ", editing");
        } catch { }
    }

    private static void TryFocusChatInput() {
        try {
            var chatController = ChatControllerAccessibilityPatch.LatestInstance;
            if (chatController == null) {
                SpeechSynthesizer.SpeakText("Chat not ready");
                return;
            }

            // The chat input's wrapper type changed across Among Us versions (older builds expose
            // it on ChatController directly; newer builds wrap it in FreeChatInputField). The one
            // stable component in every version is the underlying TextBoxTMP, and TextBoxTMP
            // .GiveFocus() is what routes keyboard input into the field — the same thing a mouse
            // click does. So we find that component and focus it directly.
            var box = FindFreeChatBox(chatController);
            if (box == null) {
                SpeechSynthesizer.SpeakText("Chat not available");
                return;
            }

            // During meetings and voting the chat panel is already open. During free roam it may be
            // closed, in which case the box is inactive and GiveFocus can't capture keys — open it.
            if (!box.gameObject.activeInHierarchy) {
                try { chatController.SetVisible(true); } catch { }
                if (!box.gameObject.activeInHierarchy) {
                    try { chatController.Toggle(); } catch { }
                }
            }

            box.GiveFocus();
            SpeechSynthesizer.SpeakText("Chat, type your message, press Enter to send");
        } catch {
            SpeechSynthesizer.SpeakText("Could not open chat");
        }
    }

    // Picks the free-chat text box out of the chat hierarchy, avoiding the quick-chat field.
    private static TextBoxTMP FindFreeChatBox(Component chatController) {
        var boxes = chatController.GetComponentsInChildren<TextBoxTMP>(true);
        TextBoxTMP fallback = null;
        foreach (var box in boxes) {
            if (box == null) continue;
            if (NameChainContains(box.transform, "quick")) continue; // skip quick-chat box
            if (NameChainContains(box.transform, "free")) return box; // strong free-chat match
            fallback ??= box;
        }
        return fallback ?? boxes.FirstOrDefault(b => b != null);
    }

    // True if the transform or any ancestor's name contains the given token (case-insensitive).
    private static bool NameChainContains(Transform t, string token) {
        for (var cur = t; cur != null; cur = cur.parent) {
            if (cur.name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        }
        return false;
    }

    private static bool IsTextInputElement(UiElement element) {
        if (element is not Component component) return false;

        return component.GetComponent<TMP_InputField>() != null ||
            component.GetComponentInChildren<TMP_InputField>(true) != null ||
            component.GetComponentInParent<TMP_InputField>() != null;
    }

    private static bool TryActivateObject(object target) {
        if (target == null) return false;

        if (TryInvoke(target, "ReceiveClick")) return true;
        if (TryInvoke(target, "DoClick")) return true;
        if (TryInvoke(target, "OnClick")) return true;

        bool down = TryInvoke(target, "ReceiveClickDown");
        bool up = TryInvoke(target, "ReceiveClickUp");
        return down || up;
    }

    private static bool TryInvoke(object target, string methodName) {
        try {
            if (target == null) return false;
            var method = target.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (method == null || method.GetParameters().Length != 0) return false;
            method.Invoke(target, Array.Empty<object>());
            return true;
        }
        catch {
            return false;
        }
    }
}
