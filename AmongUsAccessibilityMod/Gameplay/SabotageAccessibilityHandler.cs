using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using AmongUsAccessibilityMod.Speech;

namespace AmongUsAccessibilityMod.Gameplay;

// Announces sabotages (and their resolution) as they happen, by polling the
// ShipStatus system objects each tick and speaking only on the off->on / on->off
// transition. This polling approach avoids matching a sabotage-RPC signature,
// which differs between the pinned GameLibs and the live runtime.
//
// IsActive and Countdown are read via reflection so we never need to cast the
// dictionary's ISystemType values to the concrete system types (and so we don't
// depend on members that exist in only one of the two assembly versions).
public class SabotageAccessibilityHandler {
    private readonly ManualLogSource log;

    // SystemTypes we've already announced as active, so each sabotage is spoken
    // once on start and once on resolve rather than every frame.
    private readonly HashSet<SystemTypes> active = new();

    private struct Watch {
        public SystemTypes Type;
        public string Onset;     // spoken when the sabotage begins
        public string Fixed;     // spoken when it is resolved
        public bool HasCountdown; // reactor / O2 style timed sabotages
    }

    private readonly List<Watch> watched = new();

    public SabotageAccessibilityHandler(ManualLogSource log) {
        this.log = log;

        // Present in both GameLibs 2022.10.25 and the live runtime enum.
        watched.Add(new Watch { Type = SystemTypes.Reactor,    Onset = "Reactor meltdown",        Fixed = "Reactor fixed",          HasCountdown = true });
        watched.Add(new Watch { Type = SystemTypes.Laboratory, Onset = "Reactor meltdown",        Fixed = "Reactor fixed",          HasCountdown = true });
        watched.Add(new Watch { Type = SystemTypes.LifeSupp,   Onset = "Oxygen depleted",         Fixed = "Oxygen fixed",           HasCountdown = false });
        watched.Add(new Watch { Type = SystemTypes.Comms,      Onset = "Communications sabotaged", Fixed = "Communications restored", HasCountdown = false });
        watched.Add(new Watch { Type = SystemTypes.Electrical, Onset = "Lights sabotaged",        Fixed = "Lights restored",        HasCountdown = false });

        // HeliSabotage (Airship reactor) only exists in newer enum versions, so
        // resolve it by name at runtime instead of referencing it at compile time.
        var heli = ResolveSystemType("HeliSabotage");
        if (heli.HasValue) {
            watched.Add(new Watch { Type = heli.Value, Onset = "Reactor sabotaged", Fixed = "Reactor fixed", HasCountdown = true });
        }
    }

    public void Poll() {
        ShipStatus ship;
        try {
            ship = ShipStatus.Instance;
        } catch {
            return;
        }

        if (ship == null) {
            // Left the match / between games — drop tracked state so a fresh game
            // re-announces cleanly.
            if (active.Count > 0) active.Clear();
            return;
        }

        foreach (var w in watched) {
            object system;
            try {
                var systems = ship.Systems;
                if (systems == null || !systems.ContainsKey(w.Type)) continue;
                system = systems[w.Type];
            } catch {
                continue;
            }
            if (system == null) continue;

            bool isActive = ReadBool(system, "IsActive");
            bool wasActive = active.Contains(w.Type);

            if (isActive && !wasActive) {
                active.Add(w.Type);
                string line = w.Onset;
                if (w.HasCountdown) {
                    float? secs = ReadFloat(system, "Countdown");
                    // Countdown sits at a large sentinel value while inactive; only
                    // speak it when it looks like a real running timer.
                    if (secs.HasValue && secs.Value > 0f && secs.Value < 1000f) {
                        line += $". {Math.Ceiling(secs.Value)} seconds";
                    }
                }
                SpeechSynthesizer.SpeakText(line);
            } else if (!isActive && wasActive) {
                active.Remove(w.Type);
                SpeechSynthesizer.SpeakText(w.Fixed);
            }
        }
    }

    private static SystemTypes? ResolveSystemType(string name) {
        try {
            foreach (SystemTypes v in Enum.GetValues(typeof(SystemTypes))) {
                if (string.Equals(v.ToString(), name, StringComparison.Ordinal)) return v;
            }
        } catch {
        }
        return null;
    }

    private static bool ReadBool(object obj, string name) {
        try {
            var p = obj.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return p?.GetValue(obj) is bool b && b;
        } catch {
            return false;
        }
    }

    private static float? ReadFloat(object obj, string name) {
        try {
            var p = obj.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var v = p?.GetValue(obj);
            if (v is float f) return f;
            if (v is double d) return (float)d;
        } catch {
        }
        return null;
    }
}
