using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using AmongUsAccessibilityMod.Speech;

namespace AmongUsAccessibilityMod.Gameplay;

// Makes the post-game victory/defeat screen usable without a mouse: it announces the result, the win
// reason, and the XP/level earned, then lets the player arrow through the Continue / Play Again /
// Leave buttons and activate them. The end screen registers no ControllerManager UiState, so the
// generic UI handler can't see it — this handler drives it directly.
public sealed class EndGameAccessibilityHandler {
    private readonly ManualLogSource logger;
    private readonly ConfigEntry<KeyCode> prevKey;
    private readonly ConfigEntry<KeyCode> nextKey;
    private readonly ConfigEntry<KeyCode> activateKey;

    private bool announcedResult;
    private int index;
    private int lastButtonCount;
    private string lastDiag = "";
    private float clickCooldownUntil;

    // Logs which end-screen buttons were found, to confirm coverage of the progression screen.
    private static readonly bool LogEndGame = false;

    // Name token -> (spoken label, sort order). Matched against each PassiveButton's GameObject name.
    private static readonly (string token, string label, int order)[] ButtonMap = {
        ("continue", "Continue", 0),
        ("playagain", "Play again", 1),
        ("exit", "Leave game", 2),
        ("quit", "Leave game", 2),
        ("leave", "Leave game", 2),
    };

    public EndGameAccessibilityHandler(ManualLogSource log, ConfigEntry<KeyCode> previous,
        ConfigEntry<KeyCode> next, ConfigEntry<KeyCode> activate) {
        logger = log;
        prevKey = previous;
        nextKey = next;
        activateKey = activate;
    }

    public bool HandleUpdate() {
        EndGameManager mgr;
        try { mgr = UnityEngine.Object.FindObjectOfType<EndGameManager>(); }
        catch { mgr = null; }

        // ONLY act inside the post-game flow. The button scan matches generic names ("exit"/"quit")
        // that ALSO exist on the MAIN MENU, so we must gate on an end-flow anchor object — never on
        // "found a matching button". EndGameManager covers the result screen; it's already destroyed by
        // the rewards/"Game Complete" screen, so ProgressionScreen/EndGameNavigation cover that one.
        // None of these exist on the main menu or lobby.
        if (mgr == null && !EndFlowPresent()) {
            announcedResult = false;
            index = 0;
            lastButtonCount = 0;
            return false;
        }

        var buttons = CollectActiveButtons();

        // Retry until there's actually something to say — WinText/cached results may be empty on the
        // first frame the screen exists.
        if (mgr != null && !announcedResult && AnnounceResult(mgr)) {
            announcedResult = true;
        }

        if (LogEndGame) DiagnoseEndScreen(mgr, buttons);

        if (buttons.Count == 0) {
            lastButtonCount = 0;
            return false;                  // nothing to drive yet — don't swallow input
        }

        // Buttons just became available (after the stinger / progression): focus the first and prompt.
        if (lastButtonCount == 0) {
            index = 0;
            AnnounceButton(buttons, "Use left and right to choose, then press enter. ");
        }
        lastButtonCount = buttons.Count;
        if (index >= buttons.Count) index = buttons.Count - 1;

        if (prevKey != null && Input.GetKeyDown(prevKey.Value)) {
            index = (index - 1 + buttons.Count) % buttons.Count;
            AnnounceButton(buttons, "");
            return true;
        }
        if (nextKey != null && Input.GetKeyDown(nextKey.Value)) {
            index = (index + 1) % buttons.Count;
            AnnounceButton(buttons, "");
            return true;
        }
        if ((activateKey != null && Input.GetKeyDown(activateKey.Value)) || Input.GetKeyDown(KeyCode.Space)) {
            if (Time.time >= clickCooldownUntil) {
                clickCooldownUntil = Time.time + 0.75f;   // guard against any double activation
                SpeechSynthesizer.SpeakText($"Selected {buttons[index].label}");
                ClickButton(buttons[index].go);
            }
            return true;
        }

        return false;                      // present the buttons but let other input through otherwise
    }

    // True when the post-game rewards/"Game Complete" screen is up but EndGameManager is already gone.
    // ProgressionScreen (XP/beans) and EndGameNavigation exist only in the end flow, never on the menu.
    private static bool EndFlowPresent() {
        try { if (UnityEngine.Object.FindObjectOfType<ProgressionScreen>() != null) return true; } catch { }
        try { if (UnityEngine.Object.FindObjectOfType<EndGameNavigation>() != null) return true; } catch { }
        return false;
    }

    // One-shot diagnostic: dump every active PassiveButton's real GameObject name + the Navigation
    // field button names/active state, logging only when the picture changes (avoids per-frame spam).
    private void DiagnoseEndScreen(EndGameManager mgr, List<(GameObject go, string label)> matched) {
        try {
            var sb = new System.Text.StringBuilder();
            sb.Append("[endgame] mgr=").Append(mgr != null);

            PassiveButton[] pbs;
            try { pbs = UnityEngine.Object.FindObjectsOfType<PassiveButton>(); } catch { pbs = Array.Empty<PassiveButton>(); }
            sb.Append(" passive=[");
            foreach (var pb in pbs) {
                if (pb == null || pb.gameObject == null) continue;
                sb.Append(pb.gameObject.name).Append(pb.gameObject.activeInHierarchy ? "" : "(inactive)").Append("; ");
            }
            sb.Append("]");

            if (mgr != null) {
                var nav = GetMember(mgr, "Navigation");
                sb.Append(" nav=").Append(nav != null);
                if (nav != null) {
                    foreach (var f in new[] { "ContinueButton", "PlayAgainButton", "ExitButton" }) {
                        var go = AsGameObject(GetMember(nav, f));
                        sb.Append($" {f}={(go == null ? "null" : go.name + (go.activeInHierarchy ? "/on" : "/off"))}");
                    }
                }
            }
            sb.Append(" matched=[").Append(string.Join(", ", matched.ConvertAll(b => b.label))).Append("]");

            string diag = sb.ToString();
            if (diag != lastDiag) {
                lastDiag = diag;
                logger.LogInfo(diag);
            }
        }
        catch { }
    }

    private static GameObject AsGameObject(object o) {
        return o switch {
            GameObject g => g,
            Component c => c.gameObject,
            _ => null
        };
    }

    private bool AnnounceResult(EndGameManager mgr) {
        try {
            var parts = new List<string>();

            string winText = GetMember(GetMember(mgr, "WinText"), "text") as string;
            winText = TextHelpers.Clean(winText ?? "");
            if (!string.IsNullOrWhiteSpace(winText)) parts.Add(winText);

            string reason = ReasonPhrase(GetStaticMember("EndGameResult", "CachedGameOverReason")?.ToString());
            if (!string.IsNullOrEmpty(reason)) parts.Add(reason);

            // XP / level gained, read from the cached grant result.
            var xp = GetStaticMember("EndGameResult", "CachedXpGrantResult");
            if (xp != null) {
                int granted = ToInt(GetMember(xp, "GrantedXp"));
                if (granted > 0) parts.Add($"You earned {granted} XP");
                if (GetMember(xp, "LevelledUp") is bool up && up) {
                    int newLevel = ToInt(GetMember(xp, "NewLevel"));
                    if (newLevel > 0) parts.Add($"You reached level {newLevel}");
                }
            }

            // Beans earned (Beans/Pods share CurrencyGrantResult; the granted amount is the "Pods"
            // member regardless of currency).
            var beans = GetStaticMember("EndGameResult", "CachedBeansGrantResult");
            if (beans != null) {
                int earned = ToInt(GetMember(beans, "GrantedPodsWithMultiplierApplied"));
                if (earned > 0) parts.Add($"You earned {earned} beans");
            }

            if (parts.Count == 0) return false;
            SpeechSynthesizer.SpeakText(string.Join(". ", parts) + ".");
            return true;
        }
        catch (Exception e) {
            logger.LogWarning($"[endgame] result announce failed: {e.Message}");
            return false;
        }
    }

    private static string ReasonPhrase(string gameOverReason) {
        return gameOverReason switch {
            "CrewmatesByVote" => "Crewmates won by voting out the impostors",
            "CrewmatesByTask" => "Crewmates won by completing all tasks",
            "ImpostorsByVote" => "Impostors won by voting",
            "ImpostorsByKill" => "Impostors won by killing the crew",
            "ImpostorsBySabotage" => "Impostors won by sabotage",
            "ImpostorDisconnect" => "An impostor disconnected",
            "CrewmateDisconnect" => "A crewmate disconnected",
            "HideAndSeek_CrewmatesByTimer" => "Crewmates survived",
            "HideAndSeek_ImpostorsByKills" => "Impostors caught everyone",
            _ => ""
        };
    }

    // The end-screen buttons currently on screen, in reading order. We scan the live PassiveButtons and
    // match by GameObject name (ContinueButton / PlayAgainButton / ExitButton / QuitButton) rather than
    // the EndGameManager.Navigation fields, because those don't resolve on the progression screen.
    private List<(GameObject go, string label)> CollectActiveButtons() {
        var found = new List<(GameObject go, string label, int order)>();
        PassiveButton[] pbs;
        try { pbs = UnityEngine.Object.FindObjectsOfType<PassiveButton>(); }
        catch { return new List<(GameObject, string)>(); }

        foreach (var pb in pbs) {
            if (pb == null) continue;
            var go = pb.gameObject;
            if (go == null || !go.activeInHierarchy) continue;
            string n = go.name.ToLowerInvariant().Replace("_", "").Replace(" ", "");
            foreach (var (token, label, order) in ButtonMap) {
                if (n.Contains(token)) {
                    if (!found.Exists(f => f.go == go)) found.Add((go, label, order));
                    break;
                }
            }
        }

        found.Sort((a, b) => a.order.CompareTo(b.order));
        var result = new List<(GameObject, string)>();
        foreach (var f in found) result.Add((f.go, f.label));
        return result;
    }

    private void AnnounceButton(List<(GameObject go, string label)> buttons, string prefix) {
        if (index < 0 || index >= buttons.Count) return;
        SpeechSynthesizer.SpeakText(prefix + buttons[index].label);
    }

    // A mouse click on a PassiveButton is ReceiveClickDown + ReceiveClickUp; that fires its listeners
    // (NextGame / Exit / show progression), which is exactly what we want.
    private void ClickButton(GameObject go) {
        try {
            var pb = go.GetComponent<PassiveButton>() ?? go.GetComponentInChildren<PassiveButton>(true);
            if (pb == null) {
                logger.LogWarning($"[endgame] no PassiveButton on {go.name}");
                return;
            }

            // Fire OnClick exactly ONCE. ReceiveClickDown()+ReceiveClickUp() can trigger the action
            // twice, and Play Again rejoins the server — a double-fire causes "Duplicate login
            // detected". OnClick.Invoke() is the single, clean click.
            var onClick = GetMember(pb, "OnClick");
            if (onClick != null) {
                var invoke = onClick.GetType().GetMethod("Invoke", Type.EmptyTypes);
                if (invoke != null) { invoke.Invoke(onClick, null); return; }
            }
            pb.ReceiveClickUp();   // fallback: a single up-click
        }
        catch (Exception e) {
            logger.LogWarning($"[endgame] click failed: {e.Message}");
        }
    }

    private static object GetStaticMember(string typeName, string member) {
        try {
            var type = AccessTools.TypeByName(typeName);
            if (type == null) return null;
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var prop = type.GetProperty(member, flags);
            if (prop != null) return prop.GetValue(null);
            var field = type.GetField(member, flags);
            return field?.GetValue(null);
        }
        catch { return null; }
    }

    private static object GetMember(object source, string name) {
        if (source == null) return null;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var type = source.GetType();
        var prop = type.GetProperty(name, flags);
        if (prop != null && prop.GetIndexParameters().Length == 0) {
            try { return prop.GetValue(source); } catch { }
        }
        var field = type.GetField(name, flags);
        if (field != null) {
            try { return field.GetValue(source); } catch { }
        }
        return null;
    }

    private static int ToInt(object o) {
        try { return o == null ? 0 : Convert.ToInt32(o); } catch { return 0; }
    }
}
