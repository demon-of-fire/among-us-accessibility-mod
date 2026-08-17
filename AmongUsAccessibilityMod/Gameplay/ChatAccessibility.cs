using System;
using System.Collections.Generic;
using System.Linq;
using AmongUsAccessibilityMod.Speech;
using TMPro;
using UnityEngine;

namespace AmongUsAccessibilityMod.Gameplay;

public static class ChatAccessibility {
    private const int MaxSeenMessages = 80;
    private static readonly Queue<string> seenOrder = new();
    private static readonly HashSet<string> seenMessages = new();

    public static void ReadNewMessages(Component chatRoot) {
        if (chatRoot == null) return;

        try {
            // Prefer scanning only ChatBubble components — human messages live there.
            // System messages (meeting countdowns, etc.) are elsewhere in the hierarchy
            // and would otherwise be read on every unique countdown string.
            //
            // Each ChatBubble exposes NameText (the speaker) and TextArea (the message)
            // separately. Both members exist in the old GameLibs and the live runtime,
            // so reading them is cross-version safe. We pair them into "<name> said, <msg>".
            List<string> candidates;
            try {
                var bubbles = chatRoot.GetComponentsInChildren<ChatBubble>(true);
                if (bubbles.Length > 0) {
                    candidates = bubbles
                        .Select(BuildSpokenLine)
                        .Where(t => !string.IsNullOrEmpty(t) && !TextHelpers.IsNoise(t))
                        .Distinct()
                        .ToList();
                } else {
                    throw new System.Exception("no bubbles");
                }
            } catch {
                // Fallback: scan all TMP text as before (no name prefixing possible).
                candidates = chatRoot.GetComponentsInChildren<TextMeshPro>(true)
                    .Select(t => TextHelpers.Clean(t.text))
                    .Where(t => !TextHelpers.IsNoise(t))
                    .Distinct()
                    .ToList();
            }

            foreach (string message in candidates) {
                if (message.Length < 2 || seenMessages.Contains(message)) continue;
                Remember(message);
                SpeechSynthesizer.SpeakText(message);
            }
        }
        catch {
            // Chat scanning is intentionally best-effort.
        }
    }

    // Turn one chat bubble into the line NVDA should speak.
    // Returns "<name> said, <message>" when a speaker name is present, otherwise
    // just the message text (system notifications/warnings have no NameText).
    private static string BuildSpokenLine(ChatBubble bubble) {
        try {
            if (bubble == null) return null;

            string message = bubble.TextArea != null ? TextHelpers.Clean(bubble.TextArea.text) : null;
            if (string.IsNullOrEmpty(message)) return null;

            string name = bubble.NameText != null ? TextHelpers.Clean(bubble.NameText.text) : null;
            if (string.IsNullOrEmpty(name) || TextHelpers.IsNoise(name)) return message;

            return $"{name} said, {message}";
        } catch {
            return null;
        }
    }

    private static void Remember(string message) {
        seenMessages.Add(message);
        seenOrder.Enqueue(message);

        while (seenOrder.Count > MaxSeenMessages) {
            seenMessages.Remove(seenOrder.Dequeue());
        }
    }
}
