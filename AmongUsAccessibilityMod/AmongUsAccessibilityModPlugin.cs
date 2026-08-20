using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;
using AmongUsAccessibilityMod.UI;
using AmongUsAccessibilityMod.Speech;
using AmongUsAccessibilityMod.Navigation;
using AmongUsAccessibilityMod.Gameplay;
using InnerNet;

namespace AmongUsAccessibilityMod;

// Main plugin class for Among Us Accessibility Mod.
[BepInPlugin(Id, "Among Us Accessibility Mod", VersionString)]
[BepInProcess("Among Us.exe")]
public partial class AmongUsAccessibilityModPlugin : BasePlugin {
    public const string Id = "greenbean.amongusaccessibilitymod";
    public const string VersionString = "1.0.0";
    public static AmongUsAccessibilityModPlugin Instance { get; private set; }

    public Harmony Harmony { get; } = new(Id);

    // Configuration entries for keybinds
    public ConfigEntry<KeyCode> NextButtonKey { get; private set; }
    public ConfigEntry<KeyCode> PreviousButtonKey { get; private set; }
    public ConfigEntry<KeyCode> ActivateButtonKey { get; private set; }
    public ConfigEntry<KeyCode> ScanSurroundingsKey { get; private set; }
    public ConfigEntry<KeyCode> TaskDetectionKey { get; private set; }
    public ConfigEntry<KeyCode> BodyDetectionKey { get; private set; }
    public ConfigEntry<KeyCode> PlayerDetectionKey { get; private set; }
    public ConfigEntry<KeyCode> AutoTaskKey { get; private set; }
    public ConfigEntry<KeyCode> HudStatusKey { get; private set; }
    public ConfigEntry<KeyCode> ChatKey { get; private set; }
    public ConfigEntry<KeyCode> SabotageMapKey { get; private set; }
    public ConfigEntry<KeyCode> PauseMenuKey { get; private set; }
    public ConfigEntry<KeyCode> DebugKey { get; private set; }

    // Core handlers for UI and navigation features
    public UIAccessibilityHandler uiHandler;
    public NavigationHandler navigationHandler;
    public GameplayAccessibilityHandler gameplayHandler;
    public SabotageAccessibilityHandler sabotageHandler;
    public AbilityCueHandler abilityCueHandler;
    public MapAccessibilityHandler mapHandler;
    public MinigameAccessibilityHandler minigameHandler;
    public EndGameAccessibilityHandler endGameHandler;
    public PauseMenuAccessibilityHandler pauseMenuHandler;
    public MenuLayoutConfigs menuLayoutConfigs;

    // Initializes the plugin, sets up configuration, and starts core systems
    public override void Load() {
        Instance = this;
        Log.LogInfo("Loading Among Us Accessibility Mod...");

        // Initialize keybind configuration
        NextButtonKey = Config.Bind("Controls", "NextButton", KeyCode.RightArrow, "Key to select next button");
        PreviousButtonKey = Config.Bind("Controls", "PreviousButton", KeyCode.LeftArrow, "Key to select previous button");
        ActivateButtonKey = Config.Bind("Controls", "ActivateButton", KeyCode.Return, "Key to activate selected button");
        ScanSurroundingsKey = Config.Bind("Controls", "ScanSurroundings", KeyCode.Tab, "Key to scan surroundings");
        TaskDetectionKey = Config.Bind("Controls", "TaskDetection", KeyCode.T, "Key to detect nearest task");
        BodyDetectionKey = Config.Bind("Controls", "BodyDetection", KeyCode.U, "Key to detect nearest dead body");
        PlayerDetectionKey = Config.Bind("Controls", "PlayerDetection", KeyCode.P, "Key to announce living players in your current room");
        AutoTaskKey = Config.Bind("Controls", "AutoTask", KeyCode.Y, "Key to automatically use the nearest available task console");
        HudStatusKey = Config.Bind("Controls", "HudStatus", KeyCode.H, "Key to announce your status: color, role, room, task progress, players alive, and kill cooldown");
        ChatKey = Config.Bind("Controls", "Chat", KeyCode.C, "Key to jump directly to the chat input field");
        SabotageMapKey = Config.Bind("Controls", "SabotageMap", KeyCode.B, "Impostor: open or close the sabotage map to trigger a sabotage");
        PauseMenuKey = Config.Bind("Controls", "PauseMenu", KeyCode.M, "Open the in-game pause menu (Resume / Leave game)");
        DebugKey = Config.Bind("Controls", "LogUIInfo", KeyCode.F3, "Used for debugging Among Us Accessibility Mod. Meant for developers only.");

        Log.LogInfo($"Navigation keys configured: Up={PreviousButtonKey.Value}, Down={NextButtonKey.Value}, " +
                   $"Activate={ActivateButtonKey.Value}, Scan={ScanSurroundingsKey.Value}, " +
                   $"Task={TaskDetectionKey.Value}, Body={BodyDetectionKey.Value}, Player={PlayerDetectionKey.Value}, " +
                   $"AutoTask={AutoTaskKey.Value}, Debug={DebugKey.Value}");

        // Bind the announcement toggles so handlers can gate on them.
        AccessibilityOptions.Bind(Config);

        // Initialize core handlers
        uiHandler = new UIAccessibilityHandler(
            Log,
            DebugKey,
            NextButtonKey,
            PreviousButtonKey,
            ActivateButtonKey,
            ChatKey
        );

        navigationHandler = new NavigationHandler(
            Log,
            ScanSurroundingsKey,
            TaskDetectionKey
        );

        gameplayHandler = new GameplayAccessibilityHandler(
            Log,
            BodyDetectionKey,
            PlayerDetectionKey,
            AutoTaskKey,
            HudStatusKey
        );

        sabotageHandler = new SabotageAccessibilityHandler(Log);
        abilityCueHandler = new AbilityCueHandler(Log);

        mapHandler = new MapAccessibilityHandler(Log, SabotageMapKey);
        minigameHandler = new MinigameAccessibilityHandler(Log);
        endGameHandler = new EndGameAccessibilityHandler(Log, PreviousButtonKey, NextButtonKey, ActivateButtonKey);
        pauseMenuHandler = new PauseMenuAccessibilityHandler(Log, PauseMenuKey, PreviousButtonKey, NextButtonKey, ActivateButtonKey);

        // Initialize menu configurations
        menuLayoutConfigs = new MenuLayoutConfigs(uiHandler, Log);

        // Initialize speech system
        try {
            SpeechSynthesizer.Initialize(Log);
            Log.LogInfo("Speech synthesizer initialized");
            SpeechSynthesizer.SpeakText("Among Us Accessibility Mod loaded");
        }
        catch (System.Exception e) {
            Log.LogError($"Failed to initialize speech: {e}");
        }

        // Apply Harmony patches
        try {
            Harmony.PatchAll();
            Log.LogInfo("Patches applied successfully");
        }
        catch (System.Exception e) {
            Log.LogError($"Failed to apply patches: {e}");
        }

        // Configure menus
        menuLayoutConfigs.ConfigureAllMenus();

        Log.LogInfo("Among Us Accessibility Mod loaded successfully!");
    }

    // Spoken on F1: the full keybind list, so no-one has to memorise or look up the keys.
    public void AnnounceKeybinds() {
        var parts = new System.Collections.Generic.List<string> {
            $"Next button: {NextButtonKey.Value}",
            $"Previous button: {PreviousButtonKey.Value}",
            $"Activate: {ActivateButtonKey.Value}",
            $"Scan surroundings: {ScanSurroundingsKey.Value}",
            $"Nearest task: {TaskDetectionKey.Value}",
            $"Nearest body: {BodyDetectionKey.Value}",
            $"Players in room: {PlayerDetectionKey.Value}",
            $"Auto task: {AutoTaskKey.Value}",
            $"Status: {HudStatusKey.Value}",
            $"Chat: {ChatKey.Value}",
            $"Sabotage map: {SabotageMapKey.Value}",
            $"Pause menu: {PauseMenuKey.Value}",
            $"Vent or spectate: {AccessibilityOptions.VentKey.Value}",
            $"Keybind help: {AccessibilityOptions.HelpKey.Value}",
            $"Mute: {AccessibilityOptions.MuteKey.Value}",
            "Control comma: repeat previous announcement",
            "Control period: repeat next announcement"
        };
        SpeechSynthesizer.SpeakText("Keybinds. " + string.Join(". ", parts) + ".");
    }
}

// Patches the ControllerManager to handle UI accessibility features
[HarmonyPatch(typeof(ControllerManager), nameof(ControllerManager.Update))]
public static class ControllerManagerPatch {
    public static void Postfix(ControllerManager __instance) {
        var plugin = AmongUsAccessibilityModPlugin.Instance;
        if (plugin == null) return;

        try {
            if (plugin.endGameHandler?.HandleUpdate() == true) {
                return;
            }
        }
        catch (System.Exception e) {
            plugin.Log.LogWarning($"End game accessibility update failed: {e.Message}");
        }

        // Re-speak past announcements (Ctrl+, previous / Ctrl+. next) — works everywhere,
        // including menus and minigames, so it never fights a driver for its keys.
        try {
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            if (ctrl && Input.GetKeyDown(KeyCode.Comma)) SpeechSynthesizer.SpeakPrevious();
            if (ctrl && Input.GetKeyDown(KeyCode.Period)) SpeechSynthesizer.SpeakNext();
        }
        catch (System.Exception e) {
            plugin.Log.LogWarning($"Speech history failed: {e.Message}");
        }

        // Keybind help (F1) and temporary mute (F2) work in every screen.
        try {
            if (AccessibilityOptions.HelpKey != null && Input.GetKeyDown(AccessibilityOptions.HelpKey.Value)) {
                plugin.AnnounceKeybinds();
            }
            if (AccessibilityOptions.MuteKey != null && Input.GetKeyDown(AccessibilityOptions.MuteKey.Value)) {
                AccessibilityOptions.ToggleMute();
            }
        }
        catch (System.Exception e) {
            plugin.Log.LogWarning($"Keybind help / mute failed: {e.Message}");
        }

        // Announce quick-chat menu navigation (announcements only, never consumes keys).
        try {
            QuickChatAccessibility.Poll();
        }
        catch (System.Exception e) {
            plugin.Log.LogWarning($"Quick chat accessibility failed: {e.Message}");
        }

        // Lobby readout: players, settings, and the start countdown.
        try {
            LobbyAccessibility.Poll();
        }
        catch (System.Exception e) {
            plugin.Log.LogWarning($"Lobby accessibility failed: {e.Message}");
        }

        try {
            if (plugin.pauseMenuHandler?.HandleUpdate() == true) {
                return;
            }
        }
        catch (System.Exception e) {
            plugin.Log.LogWarning($"Pause menu accessibility update failed: {e.Message}");
        }

        try {
            if (plugin.mapHandler?.HandleUpdate() == true) {
                return;
            }
        }
        catch (System.Exception e) {
            plugin.Log.LogWarning($"Map accessibility update failed: {e.Message}");
        }

        // Drive any open task minigame at frame rate. While one is active, skip menu navigation
        // so its arrow/space/number keys don't double as button navigation.
        try {
            plugin.minigameHandler?.HandleUpdate();
            if (MinigameAccessibilityHandler.IsActive) {
                return;
            }
        }
        catch (System.Exception e) {
            plugin.Log.LogWarning($"Minigame accessibility update failed: {e.Message}");
        }

        // Vent navigation: while inside a vent the menu owns the keys and consumes the frame.
        try {
            if (VentAccessibility.Poll()) {
                return;
            }
        }
        catch (System.Exception e) {
            plugin.Log.LogWarning($"Vent accessibility failed: {e.Message}");
        }

        // Ghost spectate: while dead, the vent key cycles living players to follow.
        try {
            GhostSpectate.Poll();
        }
        catch (System.Exception e) {
            plugin.Log.LogWarning($"Ghost spectate failed: {e.Message}");
        }

        try {
            plugin.uiHandler?.HandleUpdate(__instance);
        }
        catch (System.Exception e) {
            plugin.Log.LogWarning($"UI accessibility update failed: {e.Message}");
        }
    }
}

// Patches PlayerControl to handle navigation assistance features
[HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.FixedUpdate))]
public static class PlayerUpdatePatch {
    public static void Postfix(PlayerControl __instance) {
        if (__instance == null || !__instance.AmOwner) return;
        var plugin = AmongUsAccessibilityModPlugin.Instance;
        if (plugin == null) return;

        plugin.navigationHandler?.HandleUpdate(__instance);
        plugin.gameplayHandler?.HandleUpdate(__instance);
        plugin.sabotageHandler?.Poll();
        plugin.abilityCueHandler?.Poll();
    }
}

[HarmonyPatch(typeof(ChatController), nameof(ChatController.Update))]
public static class ChatControllerAccessibilityPatch {
    // Captured every frame so TryFocusChatInput can reach it even when the panel is inactive.
    internal static ChatController LatestInstance;

    public static void Postfix(ChatController __instance) {
        LatestInstance = __instance;
        ChatAccessibility.ReadNewMessages(__instance);
    }
}

// Patches AmongUsClient to announce when players leave the game
[HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnPlayerLeft))]
public static class PlayerLeftAnnouncementsPatch {
    public static void Postfix(AmongUsClient __instance, [HarmonyArgument(0)] ClientData data) {
        if (data == null) {
            SpeechSynthesizer.SpeakText("An unknown player left the game");
            return;
        }

        // Retrieve the player's name from the ClientData object.
        string playerName = data.PlayerName;

        SpeechSynthesizer.SpeakText($"{playerName} left the game");
    }
}

// Holds context captured by ReportDeadBodyPatch so MeetingAnnouncementsPatch can use it.
public static class MeetingContext {
    public static string ReporterDescription = "";
    public static string VictimName = "";
    public static bool IsEmergency = false;
}

// Captures who triggered a meeting and, for body reports, the victim's name.
[HarmonyPatch(typeof(PlayerControl), "ReportDeadBody")]
public static class ReportDeadBodyPatch {
    public static void Prefix(PlayerControl __instance, [HarmonyArgument(0)] object target) {
        MeetingContext.ReporterDescription = GameplayAccessibilityHandler.DescribePlayer(__instance);
        if (target == null) {
            MeetingContext.IsEmergency = true;
            MeetingContext.VictimName = "";
        } else {
            MeetingContext.IsEmergency = false;
            try {
                var nameProp = target.GetType().GetProperty("PlayerName",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                MeetingContext.VictimName = nameProp?.GetValue(target)?.ToString() ?? "Unknown";
            } catch {
                MeetingContext.VictimName = "Unknown";
            }
        }
    }
}

// Reads MeetingHud.state via reflection. The member is a field in some game builds and
// a property in others; a direct access compiles to a getter call that can fail to
// resolve at JIT time, which no try/catch inside the caller can catch.
internal static class MeetingStateReader {
    public static int? GetState(MeetingHud meeting) {
        if (meeting == null) return null;

        try {
            const System.Reflection.BindingFlags flags =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            var prop = typeof(MeetingHud).GetProperty("state", flags);
            if (prop != null && prop.GetIndexParameters().Length == 0) {
                return System.Convert.ToInt32(prop.GetValue(meeting));
            }

            var field = typeof(MeetingHud).GetField("state", flags);
            return field == null ? null : System.Convert.ToInt32(field.GetValue(meeting));
        }
        catch {
            return null;
        }
    }
}

// Patches MeetingHud to announce when meetings start, including who called it and why.
[HarmonyPatch(typeof(MeetingHud), nameof(MeetingHud.Start))]
public static class MeetingAnnouncementsPatch {
    public static void Postfix(MeetingHud __instance) {
        MeetingPhaseTransitionPatch.Reset();
        MeetingAccessibility.OnMeetingStarted(__instance);
        if (!AccessibilityOptions.MeetingStart.Value) return;
        if (MeetingStateReader.GetState(__instance) != (int)MeetingHud.VoteStates.Discussion) return;

        string context;
        if (MeetingContext.IsEmergency) {
            context = string.IsNullOrWhiteSpace(MeetingContext.ReporterDescription)
                ? "Emergency meeting called"
                : $"{MeetingContext.ReporterDescription} called an emergency meeting";
        } else {
            string victimPart = string.IsNullOrWhiteSpace(MeetingContext.VictimName)
                ? "a body"
                : $"the body of {MeetingContext.VictimName}";
            context = string.IsNullOrWhiteSpace(MeetingContext.ReporterDescription)
                ? "Body reported"
                : $"{MeetingContext.ReporterDescription} reported {victimPart}";
        }

        SpeechSynthesizer.SpeakText($"Meeting started. {context}. Discussion phase.");
    }
}

// Announces when the meeting transitions from discussion into the voting phase.
[HarmonyPatch(typeof(MeetingHud), nameof(MeetingHud.Update))]
public static class MeetingPhaseTransitionPatch {
    // seenDiscussion guards against Start() being called mid-meeting (network resync),
    // which would reset state and re-trigger the announcement.
    private static bool seenDiscussion = false;
    private static bool announced = false;

    public static void Reset() {
        seenDiscussion = false;
        announced = false;
    }

    public static void Postfix(MeetingHud __instance) {
        if (__instance == null) return;

        // Per-frame meeting extras: vote lock-in, countdown, results.
        MeetingAccessibility.Poll(__instance);
        if (announced) return;

        if (MeetingStateReader.GetState(__instance) == (int)MeetingHud.VoteStates.Discussion) {
            seenDiscussion = true;
        } else if (seenDiscussion) {
            announced = true;
            if (AccessibilityOptions.VotingPhase.Value) {
                SpeechSynthesizer.SpeakText("Voting phase. Cast your vote.");
            }
            MeetingAccessibility.BeginVoteTracking(__instance);
        }
    }
}

// Announces the player's role at the start of each game. Both intro paths funnel
// into the same builder, which reads the specific role (Engineer, Scientist, etc.)
// and, for Impostors, lists fellow Impostors.
[HarmonyPatch(typeof(IntroCutscene), "BeginImpostor")]
public static class IntroImpostorPatch {
    public static void Postfix() {
        RoleAccessibility.AnnounceLocalRole();
    }
}

[HarmonyPatch(typeof(IntroCutscene), "BeginCrewmate")]
public static class IntroCrewmatePatch {
    public static void Postfix() {
        RoleAccessibility.AnnounceLocalRole();
    }
}

[HarmonyPatch(typeof(ExileController))]
public static class ExileControllerPatch {
    [HarmonyPatch("WrapUp")]
    [HarmonyPostfix]
    public static void WrapUpPostfix(ExileController __instance) {
        SpeechSynthesizer.SpeakText(__instance.completeString);
    }
}
