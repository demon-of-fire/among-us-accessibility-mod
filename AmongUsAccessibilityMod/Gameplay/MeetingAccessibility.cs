using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AmongUsAccessibilityMod.Speech;
using UnityEngine;

namespace AmongUsAccessibilityMod.Gameplay;

// Meeting-phase announcements beyond the existing start/transition cues:
//   * Roster       — at meeting start, who is alive and who is dead.
//   * Vote lock-in — when your own vote is confirmed, who you voted for.
//   * Countdown    — time left to vote at 10 / 5 / 3 / 1 seconds.
//   * Results      — how many votes each player (or Skip) received.
//
// All state is read via reflection (property-first, field fallback) because the pinned
// GameLibs and the live runtime disagree on field/property shapes; direct access can
// fail to resolve at JIT time, which no try/catch can catch. Lists are walked through
// reflected Count / Item so the same code works against both assembly versions.
public static class MeetingAccessibility {
    private const byte HasNotVoted = 255;
    private const byte MissedVote = 254;
    private const byte SkippedVote = 253;
    private const byte DeadVote = 252;

    private static readonly int[] countdownThresholds = { 10, 5, 3, 1 };

    // Per-meeting edge-detection state, reset when a meeting starts.
    private static bool trackVotes;
    private static bool lockInAnnounced;
    private static bool resultsAnnounced;
    private static float lastCountdownCeil = -1f;
    private static bool wasVoting;

    public static void Reset() {
        trackVotes = false;
        lockInAnnounced = false;
        resultsAnnounced = false;
        lastCountdownCeil = -1f;
        wasVoting = false;
        lastVotesCast = -1;
    }

    // Called from MeetingAnnouncementsPatch.Postfix (meeting just started, Discussion state).
    public static void OnMeetingStarted(MeetingHud meeting) {
        Reset();
        if (!AccessibilityOptions.MeetingRoster.Value) return;
        string roster = BuildRoster();
        if (!string.IsNullOrWhiteSpace(roster)) SpeechSynthesizer.SpeakText(roster);
    }

    // Called every frame from MeetingPhaseTransitionPatch.Postfix.
    public static void Poll(MeetingHud meeting) {
        if (meeting == null || !trackVotes) return;

        int? state = MeetingStateReader.GetState(meeting);
        if (state == null) return;

        bool voting = state == (int)MeetingHud.VoteStates.NotVoted || state == (int)MeetingHud.VoteStates.Voted;

        if (voting) {
            PollLockIn(meeting);
            PollCountdown(meeting);
            PollVoteProgress(meeting);
        }
        wasVoting = voting;

        if (state == (int)MeetingHud.VoteStates.Results && !resultsAnnounced) {
            resultsAnnounced = true;
            if (AccessibilityOptions.VoteResults.Value) {
                string results = BuildVoteResults(meeting);
                if (!string.IsNullOrWhiteSpace(results)) SpeechSynthesizer.SpeakText(results);
            }
        }
    }

    public static void BeginVoteTracking(MeetingHud meeting) {
        trackVotes = true;
        lockInAnnounced = false;
        resultsAnnounced = false;
        lastCountdownCeil = -1f;
        wasVoting = false;
        lastVotesCast = -1;
    }

    private static void PollLockIn(MeetingHud meeting) {
        if (lockInAnnounced || !AccessibilityOptions.VoteLockIn.Value) return;
        var mine = MyVoteArea(meeting);
        if (mine == null) return;
        if (GetMember(mine, "DidVote") is bool didVote && didVote) {
            lockInAnnounced = true;
            string target = VoteTargetLabel(mine, meeting);
            SpeechSynthesizer.SpeakText(string.IsNullOrEmpty(target)
                ? "Vote locked in."
                : $"Vote locked in for {target}.");
        }
    }

    private static void PollCountdown(MeetingHud meeting) {
        if (!AccessibilityOptions.VoteCountdown.Value) return;
        float timer = GetMember(meeting, "discussionTimer") is float t ? t : -1f;
        if (timer < 0f) return;

        int ceil = Mathf.CeilToInt(timer);
        if (ceil != lastCountdownCeil) {
            lastCountdownCeil = ceil;
            foreach (int threshold in countdownThresholds) {
                if (ceil == threshold) {
                    SpeechSynthesizer.SpeakText($"{threshold} {(threshold == 1 ? "second" : "seconds")} left to vote");
                    break;
                }
            }
        }
    }

    // My PlayerVoteArea, found by matching its TargetPlayerId to the local PlayerId.
    private static object MyVoteArea(MeetingHud meeting) {
        try {
            var local = PlayerControl.LocalPlayer;
            if (local == null) return null;
            int myId = Convert.ToInt32(GetMember(local, "PlayerId"));
            foreach (var area in VoteAreas(meeting)) {
                if (Convert.ToInt32(GetMember(area, "TargetPlayerId")) == myId) return area;
            }
        }
        catch {
        }
        return null;
    }

    // Counts non-dead vote areas and announces each time a new vote is cast, so a
    // blind player knows how close voting is to finishing.
    private static int lastVotesCast = -1;

    private static void PollVoteProgress(MeetingHud meeting) {
        if (!AccessibilityOptions.VoteProgress.Value) return;
        try {
            var areas = VoteAreas(meeting);
            int total = 0, cast = 0;
            foreach (var area in areas) {
                if (GetMember(area, "AmDead") is bool dead && dead) continue;
                total++;
                if (GetMember(area, "DidVote") is bool voted && voted) cast++;
            }
            if (total > 0 && cast != lastVotesCast) {
                lastVotesCast = cast;
                if (cast > 0) SpeechSynthesizer.SpeakText($"{cast} of {total} votes cast");
            }
        }
        catch {
        }
    }

    // "Name" for a vote target: a player's name, or Skip / Missed / Dead / Not voted.
    private static string VoteTargetLabel(object area, MeetingHud meeting) {
        try {
            byte voted = Convert.ToByte(GetMember(area, "VotedFor"));
            if (voted == SkippedVote) return "Skip";
            if (voted == MissedVote) return "Missed";
            if (voted == DeadVote) return "a dead player";
            if (voted == HasNotVoted) return "";

            var areas = VoteAreas(meeting);
            if (voted < areas.Count) {
                int targetId = Convert.ToInt32(GetMember(areas[voted], "TargetPlayerId"));
                string name = PlayerNameById(targetId);
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }
            return $"player {voted}";
        }
        catch {
            return "";
        }
    }

    private static string BuildRoster() {
        try {
            var players = AllPlayers();
            if (players.Count == 0) return "";

            var alive = new List<string>();
            var dead = new List<string>();
            foreach (var p in players) {
                string name = GameplayAccessibilityHandler.GetPlayerName(p);
                if (string.IsNullOrWhiteSpace(name)) name = "Unnamed";
                if (GameplayAccessibilityHandler.IsPlayerDead(p)) dead.Add(name);
                else alive.Add(name);
            }

            string rosterText = $"{players.Count} players, {alive.Count} alive, {dead.Count} dead.";
            if (alive.Count > 0) rosterText += $" Alive: {string.Join(", ", alive)}.";
            if (dead.Count > 0) rosterText += $" Dead: {string.Join(", ", dead)}.";
            return rosterText;
        }
        catch {
            return "";
        }
    }

    private static string BuildVoteResults(MeetingHud meeting) {
        try {
            var tallies = new Dictionary<string, int>();
            int missed = 0;
            int notVoted = 0;
            foreach (var area in VoteAreas(meeting)) {
                byte voted = Convert.ToByte(GetMember(area, "VotedFor"));
                if (voted == HasNotVoted) { notVoted++; continue; }
                if (voted == MissedVote) { missed++; continue; }

                string label = VoteTargetLabel(area, meeting);
                if (string.IsNullOrWhiteSpace(label)) label = "Unknown";
                tallies[label] = tallies.TryGetValue(label, out int n) ? n + 1 : 1;
            }

            var parts = new List<string>();
            foreach (var pair in tallies) {
                parts.Add($"{pair.Key} {pair.Value} {(pair.Value == 1 ? "vote" : "votes")}");
            }
            if (missed > 0) parts.Add($"{missed} {(missed == 1 ? "player" : "players")} missed the vote");
            if (notVoted > 0) parts.Add($"{notVoted} {(notVoted == 1 ? "player" : "players")} did not vote");

            return parts.Count > 0 ? "Vote results: " + string.Join(", ", parts) + "." : "";
        }
        catch {
            return "";
        }
    }

    // ---- reflection helpers ----

    private static List<object> VoteAreas(MeetingHud meeting) {
        var list = new List<object>();
        object states = GetMember(meeting, "playerStates");
        if (states is PlayerVoteArea[] direct) {
            foreach (var area in direct) list.Add(area);
            return list;
        }
        Enumerate(states, list);
        return list;
    }

    private static List<PlayerControl> AllPlayers() {
        var list = new List<PlayerControl>();
        object all = GetStatic("PlayerControl", "AllPlayerControls");
        if (all is List<PlayerControl> direct) {
            foreach (var p in direct) list.Add(p);
            return list;
        }
        var items = new List<object>();
        Enumerate(all, items);
        foreach (var item in items) {
            if (item is PlayerControl pc) list.Add(pc);
        }
        return list;
    }

    private static string PlayerNameById(int playerId) {
        foreach (var p in AllPlayers()) {
            try {
                if (Convert.ToInt32(GetMember(p, "PlayerId")) == playerId) {
                    string name = GameplayAccessibilityHandler.GetPlayerName(p);
                    if (!string.IsNullOrWhiteSpace(name)) return name;
                }
            }
            catch {
            }
        }
        return "";
    }

    // Walks any list-like object through reflected Count / Item, so it works for
    // Il2Cpp lists whose runtime type doesn't cast to List<T> here.
    private static void Enumerate(object list, List<object> into) {
        if (list == null) return;
        try {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var type = list.GetType();
            var countProp = type.GetProperty("Count", flags);
            var itemProp = type.GetProperty("Item", flags);
            if (countProp == null || itemProp == null) return;
            int count = Convert.ToInt32(countProp.GetValue(list));
            for (int i = 0; i < count; i++) {
                into.Add(itemProp.GetValue(list, new object[] { i }));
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

    private static object GetStatic(string typeName, string member) {
        try {
            var type = System.AppDomain.CurrentDomain.GetAssemblies()
                .SelectMany(a => {
                    try { return new[] { a.GetType(typeName) }; }
                    catch { return Array.Empty<Type>(); }
                })
                .FirstOrDefault(t => t != null);
            if (type == null) return null;

            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var prop = type.GetProperty(member, flags);
            if (prop != null) return prop.GetValue(null);
            var field = type.GetField(member, flags);
            return field?.GetValue(null);
        }
        catch {
            return null;
        }
    }
}