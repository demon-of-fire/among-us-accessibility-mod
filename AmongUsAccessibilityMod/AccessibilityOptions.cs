using BepInEx.Configuration;
using UnityEngine;

namespace AmongUsAccessibilityMod;

// Central toggles for each announcement type, bound to BepInEx config entries so the
// player can turn any announcement on or off in the config file without editing code.
// Every announcement site in the mod checks its toggle before speaking.
public static class AccessibilityOptions {
    public static ConfigEntry<bool> MeetingStart { get; private set; }
    public static ConfigEntry<bool> MeetingRoster { get; private set; }
    public static ConfigEntry<bool> VotingPhase { get; private set; }
    public static ConfigEntry<bool> VoteLockIn { get; private set; }
    public static ConfigEntry<bool> VoteCountdown { get; private set; }
    public static ConfigEntry<bool> VoteResults { get; private set; }
    public static ConfigEntry<bool> KillCooldownCallouts { get; private set; }
    public static ConfigEntry<bool> OwnDeath { get; private set; }
    public static ConfigEntry<bool> VitalsReadout { get; private set; }
    public static ConfigEntry<bool> AdminTableReadout { get; private set; }
    public static ConfigEntry<bool> QuickChatAnnouncements { get; private set; }
    public static ConfigEntry<bool> WitnessAnnouncements { get; private set; }
    public static ConfigEntry<bool> VentCallouts { get; private set; }
    public static ConfigEntry<bool> SabotageCountdowns { get; private set; }
    public static ConfigEntry<bool> TaskBarCallouts { get; private set; }
    public static ConfigEntry<bool> VoteProgress { get; private set; }
    public static ConfigEntry<bool> SpectateCallouts { get; private set; }
    public static ConfigEntry<bool> ShapeshiftAnnouncements { get; private set; }
    public static ConfigEntry<bool> LobbyReadout { get; private set; }

    // Extra keys bound here so the static handlers can reach them.
    public static ConfigEntry<KeyCode> VentKey { get; private set; }
    public static ConfigEntry<KeyCode> HelpKey { get; private set; }
    public static ConfigEntry<KeyCode> MuteKey { get; private set; }

    // Temporary mute: all SpeakText is suppressed until MutedUntil passes.
    private static float mutedUntil = -1f;
    public static bool IsMuted => Time.time < mutedUntil;

    public static void ToggleMute() {
        if (IsMuted) {
            mutedUntil = -1f;
            Speech.SpeechSynthesizer.SpeakUnmuted("Announcements on.");
        }
        else {
            mutedUntil = Time.time + 30f;
            Speech.SpeechSynthesizer.SpeakUnmuted("Announcements muted for 30 seconds.");
        }
    }

    public static void Bind(ConfigFile config) {
        MeetingStart = config.Bind("Announcements", "MeetingStart", true,
            "Announce when a meeting starts and who called it.");
        MeetingRoster = config.Bind("Announcements", "MeetingRoster", true,
            "At meeting start, list who is alive and who is dead.");
        VotingPhase = config.Bind("Announcements", "VotingPhase", true,
            "Announce when discussion ends and voting begins.");
        VoteLockIn = config.Bind("Announcements", "VoteLockIn", true,
            "Announce when your vote is locked in and who you voted for.");
        VoteCountdown = config.Bind("Announcements", "VoteCountdown", true,
            "Call out the remaining voting time at 10, 5, 3 and 1 seconds.");
        VoteResults = config.Bind("Announcements", "VoteResults", true,
            "After voting, announce how many votes each player received.");
        VoteProgress = config.Bind("Announcements", "VoteProgress", true,
            "During voting, announce how many players have cast their vote.");
        KillCooldownCallouts = config.Bind("Announcements", "KillCooldownCallouts", true,
            "Call out when your kill cooldown drops below 15, 10, 5 and 3 seconds.");
        OwnDeath = config.Bind("Announcements", "OwnDeath", true,
            "Announce when you die.");
        VitalsReadout = config.Bind("Announcements", "VitalsReadout", true,
            "Read out the MedBay vitals monitor: who is alive and where they are.");
        AdminTableReadout = config.Bind("Announcements", "AdminTableReadout", true,
            "Read out the admin table: how many players are in each room.");
        QuickChatAnnouncements = config.Bind("Announcements", "QuickChatAnnouncements", true,
            "Announce quick-chat menu navigation and selections.");
        WitnessAnnouncements = config.Bind("Announcements", "WitnessAnnouncements", true,
            "Announce kills and venting you could actually see.");
        VentCallouts = config.Bind("Announcements", "VentCallouts", true,
            "Announce vent destinations while venting and locate nearby vents.");
        SabotageCountdowns = config.Bind("Announcements", "SabotageCountdowns", true,
            "Call out reactor / O2 countdown milestones at 30, 10, 5 and 3 seconds.");
        TaskBarCallouts = config.Bind("Announcements", "TaskBarCallouts", true,
            "Announce game-wide task bar milestones: 50%, 75% and all tasks done.");
        SpectateCallouts = config.Bind("Announcements", "SpectateCallouts", true,
            "While dead, cycle spectate targets with the vent key and hear who you follow.");
        ShapeshiftAnnouncements = config.Bind("Announcements", "ShapeshiftAnnouncements", true,
            "Announce the shapeshift target picker and selections.");
        LobbyReadout = config.Bind("Announcements", "LobbyReadout", true,
            "In the lobby, announce who is present, the game settings, and the start countdown.");

        VentKey = config.Bind("Controls", "Vent", KeyCode.V,
            "Impostor/Engineer: locate the nearest vent; while in a vent, navigate destinations. While dead: cycle spectate targets.");
        HelpKey = config.Bind("Controls", "KeybindHelp", KeyCode.F1,
            "Speak the full keybind list.");
        MuteKey = config.Bind("Controls", "Mute", KeyCode.F2,
            "Mute or unmute all announcements for 30 seconds.");
    }
}