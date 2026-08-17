using System;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using TMPro;
using UnityEngine;
using AmongUsAccessibilityMod.Speech;

namespace AmongUsAccessibilityMod.Gameplay;

// A small accessible in-game pause menu, opened with a hotkey (default M). Among Us has no keyboard
// pause menu and the in-game settings cog has no "leave game" option, so this provides the essentials
// by ear: Resume and Leave game. Resume is first so an accidental Enter is harmless. Leave calls
// AmongUsClient.ExitGame directly.
public sealed class PauseMenuAccessibilityHandler {
    private readonly ManualLogSource logger;
    private readonly ConfigEntry<KeyCode> menuKey;
    private readonly ConfigEntry<KeyCode> prevKey;
    private readonly ConfigEntry<KeyCode> nextKey;
    private readonly ConfigEntry<KeyCode> activateKey;

    private static readonly string[] Options = { "Resume", "Leave game" };

    private bool isOpen;
    private int index;

    public PauseMenuAccessibilityHandler(ManualLogSource log, ConfigEntry<KeyCode> menu,
        ConfigEntry<KeyCode> previous, ConfigEntry<KeyCode> next, ConfigEntry<KeyCode> activate) {
        logger = log;
        menuKey = menu;
        prevKey = previous;
        nextKey = next;
        activateKey = activate;
    }

    public bool HandleUpdate() {
        if (isOpen) {
            // Close while the game has ended/left under us.
            if (!InGame()) { isOpen = false; return false; }

            if ((menuKey != null && Input.GetKeyDown(menuKey.Value)) || Input.GetKeyDown(KeyCode.Escape)) {
                Close("Menu closed");
                return true;
            }
            if (prevKey != null && Input.GetKeyDown(prevKey.Value)) {
                index = (index - 1 + Options.Length) % Options.Length;
                SpeechSynthesizer.SpeakText(Options[index]);
                return true;
            }
            if (nextKey != null && Input.GetKeyDown(nextKey.Value)) {
                index = (index + 1) % Options.Length;
                SpeechSynthesizer.SpeakText(Options[index]);
                return true;
            }
            if ((activateKey != null && Input.GetKeyDown(activateKey.Value)) || Input.GetKeyDown(KeyCode.Space)) {
                Activate();
                return true;
            }
            return true;   // modal: swallow everything else while open
        }

        // Closed: open on the menu key, but only during a match and not while typing.
        if (menuKey != null && Input.GetKeyDown(menuKey.Value) && InGame() && !TextInputFocused()) {
            isOpen = true;
            index = 0;
            SpeechSynthesizer.SpeakText($"Pause menu. {Options[index]}. Use left and right to choose, then press enter.");
            return true;
        }

        return false;
    }

    private void Activate() {
        switch (Options[index]) {
            case "Resume":
                Close("Resumed");
                break;
            case "Leave game":
                SpeechSynthesizer.SpeakText("Leaving game");
                isOpen = false;
                LeaveGame();
                break;
        }
    }

    private void Close(string message) {
        isOpen = false;
        SpeechSynthesizer.SpeakText(message);
    }

    // AmongUsClient.Instance.ExitGame(DisconnectReasons.ExitGame). Called reflectively so the
    // DisconnectReasons enum (absent from the pinned GameLibs in this form) doesn't need referencing.
    private void LeaveGame() {
        try {
            var client = AmongUsClient.Instance;
            if (client == null) { logger.LogWarning("[pause] no AmongUsClient"); return; }
            var method = client.GetType().GetMethod("ExitGame", BindingFlags.Instance | BindingFlags.Public);
            if (method == null) { logger.LogWarning("[pause] ExitGame not found"); return; }
            var enumType = method.GetParameters()[0].ParameterType;
            object reason = Enum.Parse(enumType, "ExitGame");
            method.Invoke(client, new[] { reason });
        }
        catch (Exception e) {
            logger.LogWarning($"[pause] leave failed: {e.Message}");
        }
    }

    private static bool InGame() {
        try {
            return PlayerControl.LocalPlayer != null
                && (ShipStatus.Instance != null || MeetingHud.Instance != null);
        }
        catch { return false; }
    }

    private static bool TextInputFocused() {
        try {
            if (UnityEngine.Object.FindObjectsOfType<TMP_InputField>().Any(i => i != null && i.isFocused)) return true;
            return UnityEngine.Object.FindObjectsOfType<TextBoxTMP>().Any(b => b != null && b.hasFocus);
        }
        catch { return false; }
    }
}
