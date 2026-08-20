using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using AmongUsAccessibilityMod.Audio;
using AmongUsAccessibilityMod.Speech;
using UnityEngine;

namespace AmongUsAccessibilityMod.Gameplay;

// Makes the interactive "visual" task minigames playable by ear. GameplayAccessibilityHandler
// opens the REAL game minigame for these tasks (so other players see the genuine animation —
// the alibi value), and this handler replaces mouse aiming with keyboard controls + spoken state.
//
// Covered: Prime Shields (ShieldMinigame), Clear Asteroids (WeaponsMinigame),
// Empty Garbage / Empty Chute (EmptyGarbageMinigame), Unlock Manifolds (UnlockManifoldsMinigame).
// Medbay's Submit Scan needs no driver — it self-runs once opened.
//
// VERSION TRAP (see project notes): every data member of these minigames is a *field* in
// GameLibs 2022.10.25 but a *property* in the live runtime. Direct C# access compiled against
// a GameLibs field emits ldfld and throws MissingFieldException at runtime. So ALL member
// reads/writes go through reflection (property-first, field fallback), and methods are invoked
// by reflection on name + argument count to dodge signature drift. Only the TYPES themselves
// (for FindObjectsOfType) and pure UnityEngine members (gameObject, transform) are used directly.
public sealed class MinigameAccessibilityHandler {
    private const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private readonly ManualLogSource logger;

    // Exposed to the driver classes for diagnostic logging while bringing a new minigame online.
    internal static ManualLogSource Log;

    // True while a minigame driver is active, so the world-navigation hotkeys (task/body/player/
    // sabotage/scan) and menu navigation stay quiet and don't fight the minigame keys.
    public static bool IsActive { get; private set; }

    // Set by a driver when the player has genuinely finished a task by ear but the minigame's own
    // completion trigger is unreachable through the interop (NavigationMinigame's lives in an
    // unreadable FixedUpdate). GameplayAccessibilityHandler watches this and commits the pending
    // task through the proven NextStep/Complete path instead. Consumed (reset) by that handler.
    internal static bool RequestPendingTaskComplete;

    private object current;     // the Minigame instance currently being driven
    private IDriver driver;     // its per-minigame driver
    private bool escapeHeld;

    public MinigameAccessibilityHandler(ManualLogSource log) {
        logger = log;
        Log = log;
    }

    private interface IDriver {
        void OnOpen(object mg);
        void Update(object mg);
    }

    // Polled every frame from ControllerManager.Update (frame-rate input, unlike the
    // FixedUpdate world handlers — so GetKeyDown is reliable here).
    public void HandleUpdate() {
        try {
            var mg = FindOpenMinigame(out string typeName);
            if (mg == null) {
                EndDriver();
                DiagnoseOpenMinigames();
                return;
            }

            if (!ReferenceEquals(mg, current)) {
                EndDriver();
                current = mg;
                driver = CreateDriver(typeName);
                if (driver != null) {
                    IsActive = true;
                    driver.OnOpen(mg);
                }
            }

            if (driver == null) {
                IsActive = false;
                return;
            }

            IsActive = true;

            // Let the player bail out of a task with Escape (ForceClose), in case the
            // game's own close isn't reachable without sight.
            bool esc = Input.GetKey(KeyCode.Escape);
            if (esc && !escapeHeld) {
                escapeHeld = true;
                if (Invoke(mg, "ForceClose") == null) Invoke(mg, "Close");
                SpeechSynthesizer.SpeakText("Task closed");
                EndDriver();
                return;
            }
            escapeHeld = esc;

            driver.Update(mg);
        }
        catch (Exception e) {
            logger.LogWarning($"Minigame accessibility update failed: {e.Message}");
        }
    }

    private void EndDriver() {
        driver = null;
        current = null;
        escapeHeld = false;
        IsActive = false;
        FakeMouse.Clear();
        DragInject.Active = false;
        DragInject.Release = false;
        DragInject.TargetCol = null;
    }

    // Diagnostic: when no supported minigame is detected but one is open, log its real runtime
    // type so we can learn the class name (e.g. which class Stabilize Steering actually uses on a
    // given map). Throttled, and only logs when something is actually open.
    private float lastDiagAt;
    private void DiagnoseOpenMinigames() {
        if (Time.time < lastDiagAt) return;
        lastDiagAt = Time.time + 1f;
        try {
            foreach (var m in UnityEngine.Object.FindObjectsOfType<Minigame>()) {
                if (m is Behaviour b && b.isActiveAndEnabled) {
                    // GetType() yields the base "Minigame" for il2cpp, so identify by the prefab's
                    // GameObject name instead (e.g. "AdjustSteering(Clone)").
                    Log?.LogInfo($"[mg-diag] open minigame go='{b.gameObject.name}'");
                }
            }
        }
        catch (Exception e) {
            Log?.LogWarning($"[mg-diag] failed: {e.Message}");
        }
    }

    private static IDriver CreateDriver(string typeName) {
        switch (typeName) {
            case "ShieldMinigame": return new ShieldDriver();
            case "WeaponsMinigame": return new WeaponsDriver();
            case "EmptyGarbageMinigame": return new GarbageDriver();
            case "UnlockManifoldsMinigame": return new ManifoldsDriver();
            case "WireMinigame": return new WireDriver();
            case "CardSlideGame": return new SwipeDriver();
            case "SimonSaysGame": return new SimonDriver();
            case "AdjustSteeringGame": return new SteeringDriver();
            case "NavigationMinigame": return new NavigationDriver();
            case "SampleMinigame": return new SampleDriver();
            case "MedScanMinigame": return new ScanDriver();
            case "AlignGame": return new AlignDriver();
            case "DivertPowerMinigame": return new DivertDriver();
            case "AcceptDivertPowerGame": return new AcceptDivertDriver();
            case "RefuelStage": return new FuelDriver();
            case "CourseMinigame": return new CourseDriver();
            case "LeafMinigame": return new LeafDriver();
            case "VentCleaningMinigame": return new VentDriver();
            case "SweepMinigame": return new SweepDriver();
            case "SwitchMinigame": return new LightsDriver();
            case "KeypadGame": return new KeypadDriver();
            case "ReactorMinigame": return new ReactorDriver();
            case "TuneRadioMinigame": return new CommsDriver();
            case "VitalsMinigame": return new VitalsDriver();
            case "ShapeshifterMinigame": return new ShapeshiftDriver();
            default: return null;
        }
    }

    // Probe each supported concrete type. FindObjectsOfType on the base Minigame can't recover
    // the derived il2cpp type reliably, so we ask for each subclass directly.
    private object FindOpenMinigame(out string typeName) {
        typeName = null;
        foreach (var m in UnityEngine.Object.FindObjectsOfType<ShieldMinigame>())
            if (IsUsable(m)) { typeName = "ShieldMinigame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<WeaponsMinigame>())
            if (IsUsable(m)) { typeName = "WeaponsMinigame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<EmptyGarbageMinigame>())
            if (IsUsable(m)) { typeName = "EmptyGarbageMinigame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<UnlockManifoldsMinigame>())
            if (IsUsable(m)) { typeName = "UnlockManifoldsMinigame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<WireMinigame>())
            if (IsUsable(m)) { typeName = "WireMinigame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<CardSlideGame>())
            if (IsUsable(m)) { typeName = "CardSlideGame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<SimonSaysGame>())
            if (IsUsable(m)) { typeName = "SimonSaysGame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<AdjustSteeringGame>())
            if (IsUsable(m)) { typeName = "AdjustSteeringGame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<NavigationMinigame>())
            if (IsUsable(m)) { typeName = "NavigationMinigame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<SampleMinigame>())
            if (IsUsable(m)) { typeName = "SampleMinigame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<MedScanMinigame>())
            if (IsUsable(m)) { typeName = "MedScanMinigame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<AlignGame>())
            if (IsUsable(m)) { typeName = "AlignGame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<DivertPowerMinigame>())
            if (IsUsable(m)) { typeName = "DivertPowerMinigame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<AcceptDivertPowerGame>())
            if (IsUsable(m)) { typeName = "AcceptDivertPowerGame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<RefuelStage>())
            if (IsUsable(m)) { typeName = "RefuelStage"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<CourseMinigame>())
            if (IsUsable(m)) { typeName = "CourseMinigame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<LeafMinigame>())
            if (IsUsable(m)) { typeName = "LeafMinigame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<VentCleaningMinigame>())
            if (IsUsable(m)) { typeName = "VentCleaningMinigame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<SweepMinigame>())
            if (IsUsable(m)) { typeName = "SweepMinigame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<SwitchMinigame>())
            if (IsUsable(m)) { typeName = "SwitchMinigame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<KeypadGame>())
            if (IsUsable(m)) { typeName = "KeypadGame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<ReactorMinigame>())
            if (IsUsable(m)) { typeName = "ReactorMinigame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<TuneRadioMinigame>())
            if (IsUsable(m)) { typeName = "TuneRadioMinigame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<VitalsMinigame>())
            if (IsUsable(m)) { typeName = "VitalsMinigame"; return m; }
        foreach (var m in UnityEngine.Object.FindObjectsOfType<ShapeshifterMinigame>())
            if (IsUsable(m)) { typeName = "ShapeshifterMinigame"; return m; }
        return null;
    }

    private static bool IsUsable(object mg) {
        if (mg is not Behaviour beh || !beh.isActiveAndEnabled) return false;
        if (GetMember(mg, "amClosing") is bool closing && closing) return false;
        return true;
    }

    // ---- Drivers -----------------------------------------------------------------------

    // Prime Shields: turn every shield on. shields[] holds each shield's on/off state;
    // ToggleShield(i) flips one. Navigate with arrows, toggle with space.
    private sealed class ShieldDriver : IDriver {
        private int sel;
        private int total;
        private bool haveStates;   // whether the shields bool[] is readable for on/off announcements
        private int lastOff = -1;

        public void OnOpen(object mg) {
            sel = 0;
            int stateCount = Count(GetMember(mg, "shields"));   // bool[] of on/off
            int buttonCount = Count(GetMember(mg, "Shields"));  // the shield buttons
            haveStates = stateCount > 0;
            total = stateCount > 0 ? stateCount : buttonCount;

            if (total > 0) {
                SpeechSynthesizer.SpeakText(
                    $"Prime shields. {total} shields. Left and right arrows to move, space to toggle one, or press enter to turn them all on at once.");
                if (haveStates) AnnounceOff(mg, true);
            }
            else {
                SpeechSynthesizer.SpeakText("Prime shields opened, but the shields could not be read.");
            }
        }

        public void Update(object mg) {
            if (total <= 0) {
                // Re-probe in case the array populates a frame or two after opening.
                int c = Count(GetMember(mg, "shields"));
                if (c > 0) { total = c; haveStates = true; }
                else { total = Count(GetMember(mg, "Shields")); }
                if (total <= 0) return;
            }

            if (Input.GetKeyDown(KeyCode.RightArrow)) { sel = (sel + 1) % total; AnnounceShield(mg, sel); }
            else if (Input.GetKeyDown(KeyCode.LeftArrow)) { sel = (sel - 1 + total) % total; AnnounceShield(mg, sel); }
            else if (Input.GetKeyDown(KeyCode.Return)) { PrimeAll(mg); }
            else if (Input.GetKeyDown(KeyCode.Space)) {
                Invoke(mg, "ToggleShield", sel);
                if (haveStates) {
                    bool on = State(mg, sel);
                    BeepSynthesizer.Play(on ? 760f : 300f, 0f, 0.12f);
                    SpeechSynthesizer.SpeakText($"Shield {sel + 1} {(on ? "on" : "off")}");
                    AnnounceOff(mg, false);
                }
                else {
                    BeepSynthesizer.Play(600f, 0f, 0.12f);
                    SpeechSynthesizer.SpeakText($"Toggled shield {sel + 1}");
                }
            }
            else if (Input.GetKeyDown(KeyCode.Tab)) {
                if (haveStates) AnnounceOff(mg, true);
                else SpeechSynthesizer.SpeakText($"Shield {sel + 1} of {total}");
            }
        }

        // Turn on every shield that is currently off, in one keypress — avoids accidentally
        // toggling an already-on shield back off while navigating. The game completes the task
        // the instant all shields are on, so there is no separate confirm step.
        private void PrimeAll(object mg) {
            if (!haveStates) {
                for (int i = 0; i < total; i++) Invoke(mg, "ToggleShield", i);
                BeepSynthesizer.Play(760f, 0f, 0.15f);
                SpeechSynthesizer.SpeakText("Toggled all shields");
                return;
            }
            int toggled = 0;
            for (int i = 0; i < total; i++) {
                if (!State(mg, i)) { Invoke(mg, "ToggleShield", i); toggled++; }
            }
            BeepSynthesizer.Play(760f, 0f, 0.15f);
            SpeechSynthesizer.SpeakText(toggled == 0 ? "All shields already on" : $"Primed {toggled} shields");
            AnnounceOff(mg, true);
        }

        private void AnnounceShield(object mg, int i) {
            BeepSynthesizer.Play(520f, 0f, 0.08f);
            if (haveStates) SpeechSynthesizer.SpeakText($"Shield {i + 1}, {(State(mg, i) ? "on" : "off")}");
            else SpeechSynthesizer.SpeakText($"Shield {i + 1}");
        }

        private void AnnounceOff(object mg, bool always) {
            int off = 0;
            for (int i = 0; i < total; i++) if (!State(mg, i)) off++;
            if (off == 0) { SpeechSynthesizer.SpeakText("All shields primed."); lastOff = 0; return; }
            if (always || off != lastOff)
                SpeechSynthesizer.SpeakText($"{off} {(off == 1 ? "shield" : "shields")} still off");
            lastOff = off;
        }

        private static bool State(object mg, int i) => Item(GetMember(mg, "shields"), i) is bool b && b;
    }

    // Clear Asteroids: aiming is meaningless by ear, so a single fire key auto-targets the
    // nearest active asteroid and BreakApart()s it (adds score + plays the real explosion).
    private sealed class WeaponsDriver : IDriver {
        private int destroyed;
        private float nextAutoFire;

        public void OnOpen(object mg) {
            destroyed = 0;
            SpeechSynthesizer.SpeakText(
                "Clear asteroids. Press space to fire at the nearest asteroid. Hold space to keep firing.");
        }

        public void Update(object mg) {
            if (Input.GetKeyDown(KeyCode.Tab)) {
                SpeechSynthesizer.SpeakText($"{destroyed} asteroids destroyed");
                return;
            }

            bool fire = Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Return);
            if (!fire && (Input.GetKey(KeyCode.Space) || Input.GetKey(KeyCode.Return)) && Time.time >= nextAutoFire)
                fire = true;
            if (!fire) return;

            nextAutoFire = Time.time + 0.3f;

            var asteroid = FindActiveAsteroid();
            if (asteroid == null) { BeepSynthesizer.Play(200f, 0f, 0.08f); return; }

            Invoke(mg, "BreakApart", asteroid);
            destroyed++;
            BeepSynthesizer.Play(620f, 0f, 0.1f);
            if (destroyed % 5 == 0) SpeechSynthesizer.SpeakText($"{destroyed}");
        }

        private static object FindActiveAsteroid() {
            foreach (var a in UnityEngine.Object.FindObjectsOfType<Asteroid>()) {
                if (a != null && a.gameObject.activeInHierarchy) return a;
            }
            return null;
        }
    }

    // Empty Garbage / Empty Chute: the lever is driven by the RAW MOUSE (the minigame polls
    // Input.mousePosition + Input.GetMouseButton and raycasts the handle) — not by leverInput,
    // touchpad.delta, or DeltaL, all of which we ruled out. So while a key is held we fake a
    // mouse press on the handle and drag it downward (FakeMouse, fed in Unity screen space via
    // the handle's WorldToScreenPoint, so there is no OS-pixel/DPI conversion to get wrong).
    private sealed class GarbageDriver : IDriver {
        private bool wasPulling;
        private float dragY;

        public void OnOpen(object mg) {
            wasPulling = false;
            FakeMouse.Clear();
            SpeechSynthesizer.SpeakText(
                "Empty garbage. Hold the down arrow to grab the lever and pull it down until the garbage is gone.");
        }

        public void Update(object mg) {
            bool held = Input.GetKey(KeyCode.DownArrow) || Input.GetKey(KeyCode.Space);
            Vector3 handle = HandleScreenPos(mg);

            FakeMouse.DownEdge = false;
            FakeMouse.UpEdge = false;

            if (held) {
                if (!wasPulling) {
                    // Grab: press on the handle.
                    FakeMouse.Active = true;
                    FakeMouse.Button0 = true;
                    FakeMouse.DownEdge = true;
                    dragY = handle.y;
                    BeepSynthesizer.Play(300f, 0f, 0.1f);
                }
                else {
                    // Drag the handle downward over time (stay anchored to its x).
                    dragY = Mathf.Max(dragY - 12f, handle.y - 300f);
                }
                FakeMouse.Position = new Vector3(handle.x, dragY, 0f);
            }
            else if (wasPulling) {
                // Release this frame.
                FakeMouse.UpEdge = true;
                FakeMouse.Button0 = false;
                FakeMouse.Position = new Vector3(handle.x, dragY, 0f);
            }
            else {
                FakeMouse.Active = false;
                FakeMouse.Button0 = false;
            }
            wasPulling = held;

            if (Input.GetKeyDown(KeyCode.Tab)) {
                SpeechSynthesizer.SpeakText("Hold the down arrow to keep pulling the lever until the task completes.");
            }
        }

        // Screen position of the lever handle, in the same coordinate space as Input.mousePosition.
        private static Vector3 HandleScreenPos(object mg) {
            try {
                var handle = GetMember(mg, "Handle");
                var tr = handle as Transform
                    ?? (handle as Component)?.transform
                    ?? (handle as GameObject)?.transform;
                var cam = Camera.main != null ? Camera.main : UnityEngine.Object.FindObjectOfType<Camera>();
                if (tr != null && cam != null) return cam.WorldToScreenPoint(tr.position);
            }
            catch {
            }
            return new Vector3(Screen.width / 2f, Screen.height / 2f, 0f);
        }
    }

    // Unlock Manifolds: press buttons numbered 1..10 in order. buttonCounter tracks progress;
    // pressing out of order fails and resets. The on-screen positions are scrambled (visual
    // only), so mapping number keys straight to the button bearing that number is the
    // accessible equivalent of the sighted task.
    private sealed class ManifoldsDriver : IDriver {
        private Dictionary<int, int> numberToIndex;

        public void OnOpen(object mg) {
            BuildMap(mg);
            SpeechSynthesizer.SpeakText(
                "Unlock manifolds. Press the number keys 1 through 9, and 0 for ten, in order. Or press space to press the next number automatically.");
        }

        public void Update(object mg) {
            if (Input.GetKeyDown(KeyCode.Tab)) {
                SpeechSynthesizer.SpeakText($"{Counter(mg)} of 10 unlocked");
                return;
            }

            int n = ReadNumberKey();
            if (n == -1 && (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Return)))
                n = Counter(mg) + 1; // the next number we still need

            if (n >= 1 && n <= 10) Press(mg, n);
        }

        private void Press(object mg, int number) {
            int idx = numberToIndex != null && numberToIndex.TryGetValue(number, out var m) ? m : number - 1;
            int before = Counter(mg);
            Invoke(mg, "HitButton", idx);
            int after = Counter(mg);

            if (after > before) {
                BeepSynthesizer.Play(680f + after * 25f, 0f, 0.1f);
                if (after >= 10) SpeechSynthesizer.SpeakText("All manifolds unlocked.");
                else SpeechSynthesizer.SpeakText($"{number}. {after} of 10");
            }
            else if (after < before || (before > 0 && after == 0)) {
                BeepSynthesizer.Play(180f, 0f, 0.25f);
                SpeechSynthesizer.SpeakText("Wrong order, start again from one");
            }
            else {
                SpeechSynthesizer.SpeakText($"{number}");
            }
        }

        private static int Counter(object mg) => GetMember(mg, "buttonCounter") is int c ? c : 0;

        // Read the digit shown on each button so number keys map to the right one regardless of
        // scrambled layout. Falls back to index identity if any label can't be read.
        private void BuildMap(object mg) {
            numberToIndex = new Dictionary<int, int>();
            var buttons = GetMember(mg, "Buttons");
            int count = Count(buttons);
            for (int i = 0; i < count; i++) {
                int num = ReadButtonNumber(Item(buttons, i));
                if (num >= 1 && num <= 10 && !numberToIndex.ContainsKey(num)) numberToIndex[num] = i;
            }
            if (count <= 0 || numberToIndex.Count < count) numberToIndex = null;
        }

        private static int ReadButtonNumber(object button) {
            try {
                if (button is not Component comp) return -1;
                var tmp = comp.GetComponentInChildren<TMPro.TMP_Text>(true);
                if (tmp == null) return -1;
                string digits = new string(tmp.text.Where(char.IsDigit).ToArray());
                return int.TryParse(digits, out int n) ? n : -1;
            }
            catch {
                return -1;
            }
        }

        private static int ReadNumberKey() {
            for (int n = 1; n <= 9; n++) {
                if (Input.GetKeyDown(KeyCode.Alpha0 + n) || Input.GetKeyDown(KeyCode.Keypad0 + n)) return n;
            }
            if (Input.GetKeyDown(KeyCode.Alpha0) || Input.GetKeyDown(KeyCode.Keypad0)) return 10;
            return -1;
        }
    }

    // Fix Wiring, played by ear: navigate the left wires and right nodes by colour, pick up a
    // wire, find the matching colour on the right, and connect. Each connection is a synthetic
    // mouse drag (FakeMouse) from the left node to the chosen right node. Space auto-connects the
    // next wire for players who want speed. Matching is by colour (BaseSymbol read as null).
    private sealed class WireDriver : IDriver {
        private enum Col { Left, Right }

        private Col column = Col.Left;
        private int leftSel, rightSel;
        private int held = -1;          // picked-up left wire, -1 = none
        private int total, rightCount;
        private bool[] connected;

        private int phase = -1;         // drag animation phase; -1 = idle
        private Vector3 from, to;
        private int pendingLeft;
        private string pendingLeftColor, pendingRightColor;
        private const int Grab = 3, Move = 10, Release = 3;

        public void OnOpen(object mg) {
            column = Col.Left;
            leftSel = 0;
            rightSel = 0;
            held = -1;
            phase = -1;
            total = Count(GetMember(mg, "LeftNodes"));
            rightCount = Count(GetMember(mg, "RightNodes"));
            connected = new bool[Mathf.Max(total, 0)];
            FakeMouse.Clear();
            SpeechSynthesizer.SpeakText(
                $"Fix wiring. {total} wires. Up and down arrows to move, enter to pick up a wire, then go to the right side and press enter on the matching colour to connect. Or press space to connect a wire automatically.");
            AnnounceLeft(mg);
        }

        public void Update(object mg) {
            if (phase >= 0) { Advance(mg); return; } // mid-drag: ignore input

            if (Input.GetKeyDown(KeyCode.UpArrow)) { MoveSel(mg, -1); }
            else if (Input.GetKeyDown(KeyCode.DownArrow)) { MoveSel(mg, +1); }
            else if (Input.GetKeyDown(KeyCode.LeftArrow)) { column = Col.Left; AnnounceLeft(mg); }
            else if (Input.GetKeyDown(KeyCode.RightArrow)) { column = Col.Right; AnnounceRight(mg); }
            else if (Input.GetKeyDown(KeyCode.Return)) { Activate(mg); }
            else if (Input.GetKeyDown(KeyCode.Space)) { AutoConnectNext(mg); }
            else if (Input.GetKeyDown(KeyCode.Tab)) { AnnounceStatus(); }
        }

        private void MoveSel(object mg, int dir) {
            if (column == Col.Left) {
                if (total <= 0) return;
                leftSel = (leftSel + dir + total) % total;
                AnnounceLeft(mg);
            }
            else {
                if (rightCount <= 0) return;
                rightSel = (rightSel + dir + rightCount) % rightCount;
                AnnounceRight(mg);
            }
        }

        // Enter: pick up the focused left wire, or connect the held wire to the focused node.
        private void Activate(object mg) {
            if (column == Col.Left) {
                held = leftSel;
                column = Col.Right;
                SpeechSynthesizer.SpeakText(
                    $"Holding {LeftColor(mg, held)} wire. Find the matching colour on the right and press enter.");
                AnnounceRight(mg);
            }
            else {
                if (held < 0) { SpeechSynthesizer.SpeakText("Pick up a wire first with enter on the left side."); return; }
                StartConnect(mg, held, Item(GetMember(mg, "RightNodes"), rightSel));
            }
        }

        // Space: auto-connect the next unconnected wire to its colour match.
        private void AutoConnectNext(object mg) {
            int li = NextUnconnected();
            if (li < 0) { SpeechSynthesizer.SpeakText("All wires connected"); return; }
            var left = Item(GetMember(mg, "LeftNodes"), li);
            var right = NearestColorNode(GetMember(mg, "RightNodes"), NodeColor(left));
            if (right == null) { SpeechSynthesizer.SpeakText($"Could not find the match for wire {li + 1}"); return; }
            StartConnect(mg, li, right);
        }

        private void StartConnect(object mg, int leftIdx, object rightNode) {
            var left = Item(GetMember(mg, "LeftNodes"), leftIdx);
            if (left == null || rightNode == null) { SpeechSynthesizer.SpeakText("Could not connect that wire"); return; }
            from = ScreenPos(left);
            to = ScreenPos(rightNode);
            pendingLeft = leftIdx;
            pendingLeftColor = ColorName(NodeColor(left));
            pendingRightColor = ColorName(NodeColor(rightNode));
            phase = 0;
        }

        private void AnnounceLeft(object mg) {
            if (total <= 0) { SpeechSynthesizer.SpeakText("No wires"); return; }
            BeepSynthesizer.Play(520f, -0.5f, 0.07f);
            string state = connected[leftSel] ? ", connected" : "";
            SpeechSynthesizer.SpeakText($"Left wire {leftSel + 1}, {LeftColor(mg, leftSel)}{state}");
        }

        private void AnnounceRight(object mg) {
            if (rightCount <= 0) { SpeechSynthesizer.SpeakText("No nodes"); return; }
            BeepSynthesizer.Play(520f, 0.5f, 0.07f);
            string hint = held >= 0 ? $" — holding {LeftColor(mg, held)}" : "";
            SpeechSynthesizer.SpeakText($"Right node {rightSel + 1}, {RightColor(mg, rightSel)}{hint}");
        }

        private void AnnounceStatus() {
            int done = 0;
            for (int i = 0; i < connected.Length; i++) if (connected[i]) done++;
            SpeechSynthesizer.SpeakText($"{done} of {total} wires connected.");
        }

        private string LeftColor(object mg, int i) => ColorName(NodeColor(Item(GetMember(mg, "LeftNodes"), i)));
        private string RightColor(object mg, int i) => ColorName(NodeColor(Item(GetMember(mg, "RightNodes"), i)));

        private int NextUnconnected() {
            for (int i = 0; i < connected.Length; i++) if (!connected[i]) return i;
            return -1;
        }

        private static object NearestColorNode(object rights, Color target) {
            int n = Count(rights);
            object best = null;
            float bestDiff = float.MaxValue;
            for (int i = 0; i < n; i++) {
                var node = Item(rights, i);
                float d = ColorDiff(target, NodeColor(node));
                if (d < bestDiff) { bestDiff = d; best = node; }
            }
            return bestDiff < 0.4f ? best : null;
        }

        // A wire node's colour = its most saturated, opaque child sprite (the coloured wire,
        // ignoring near-white/black backing sprites).
        private static Color NodeColor(object node) {
            var comp = node as Component;
            if (comp == null) return Color.black;
            Color best = Color.black;
            float bestSat = -1f;
            try {
                foreach (var r in comp.GetComponentsInChildren<SpriteRenderer>(true)) {
                    if (r == null) continue;
                    Color c = r.color;
                    if (c.a < 0.5f) continue;
                    float sat = Mathf.Max(c.r, c.g, c.b) - Mathf.Min(c.r, c.g, c.b);
                    if (sat > bestSat) { bestSat = sat; best = c; }
                }
            }
            catch {
            }
            return best;
        }

        private static float ColorDiff(Color a, Color b) {
            return Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b);
        }

        // Nearest of the wiring palette, for spoken colour names.
        private static string ColorName(Color c) {
            (string name, Color col)[] palette = {
                ("red", new Color(0.86f, 0.16f, 0.15f)),
                ("blue", new Color(0.13f, 0.21f, 0.85f)),
                ("yellow", new Color(0.95f, 0.84f, 0.16f)),
                ("pink", new Color(0.92f, 0.30f, 0.76f)),
                ("purple", new Color(0.42f, 0.18f, 0.62f)),
                ("orange", new Color(0.95f, 0.50f, 0.12f)),
            };
            string best = "unknown";
            float bestDiff = float.MaxValue;
            foreach (var p in palette) {
                float d = ColorDiff(c, p.col);
                if (d < bestDiff) { bestDiff = d; best = p.name; }
            }
            return best;
        }

        // Plays out one connection as a press-drag-release over a handful of frames.
        private void Advance(object mg) {
            phase++;
            if (phase <= Grab) {
                FakeMouse.Active = true;
                FakeMouse.Button0 = true;
                FakeMouse.DownEdge = phase == 1;
                FakeMouse.UpEdge = false;
                FakeMouse.Position = from;
            }
            else if (phase <= Grab + Move) {
                FakeMouse.DownEdge = false;
                FakeMouse.Position = Vector3.Lerp(from, to, (phase - Grab) / (float)Move);
            }
            else if (phase <= Grab + Move + Release) {
                FakeMouse.Position = to;
                FakeMouse.Button0 = false;
                FakeMouse.UpEdge = phase == Grab + Move + 1;
            }
            else {
                FakeMouse.Clear();
                phase = -1;
                OnConnected();
            }
        }

        private void OnConnected() {
            bool correct = pendingLeftColor == pendingRightColor;
            held = -1;
            if (correct) {
                if (pendingLeft >= 0 && pendingLeft < connected.Length) connected[pendingLeft] = true;
                BeepSynthesizer.Play(740f, 0f, 0.12f);
                int next = NextUnconnected();
                if (next < 0) {
                    SpeechSynthesizer.SpeakText($"Connected {pendingLeftColor}. All wires connected.");
                }
                else {
                    leftSel = next;
                    column = Col.Left;
                    SpeechSynthesizer.SpeakText($"Connected {pendingLeftColor}. {connectedCount()} of {total} done. Now on left wire {next + 1}.");
                }
            }
            else {
                BeepSynthesizer.Play(200f, 0f, 0.22f);
                column = Col.Left;
                SpeechSynthesizer.SpeakText(
                    $"Connected {pendingLeftColor} to {pendingRightColor}. Those don't match — pick the wire up again and try another node.");
            }
        }

        private int connectedCount() {
            int done = 0;
            for (int i = 0; i < connected.Length; i++) if (connected[i]) done++;
            return done;
        }
    }

    // Swipe Card, played by ear. The fantasy of this task is the physical act of dragging the
    // card across the reader, so rather than auto-complete it on one keypress we let the player
    // PERFORM the swipe: press and hold, and the card slides left-to-right under your control
    // while a rising tone pans across the stereo field (the card crossing the reader), ending in
    // a click. Let go too early and the swipe fails — the by-ear equivalent of a botched drag.
    //
    // The drag speed (the real, invisible-by-ear challenge) is calibrated to the middle of the
    // game's accept window, so holding all the way to the click always reads; the skill becomes
    // "commit to the full motion and listen for the click." Enter does an instant swipe as a
    // quick fallback. The card's xPos is driven directly (it tracks the controller/touchpad delta,
    // not Input.mousePosition), while a faked mouse press supplies the grab + drag-time the game
    // measures, and the release triggers the game's own read.
    private sealed class SwipeDriver : IDriver {
        private int state;          // 0 idle, 1 swiping, 2 checking result
        private bool auto;          // true = instant swipe (Enter), false = player-held swipe
        private float grabTime, targetTime, checkAt, nextZipAt;
        private Vector3 fromScreen, toScreen;
        private float xMin, xMax;

        public void OnOpen(object mg) {
            state = 0;
            FakeMouse.Clear();
            SpeechSynthesizer.SpeakText(
                "Swipe card. Press and hold space to slide the card across the reader, and keep holding until you hear the click. Or tap enter to swipe automatically.");
        }

        public void Update(object mg) {
            switch (state) {
                case 0: Idle(mg); break;
                case 1: Swiping(mg); break;
                case 2: Checking(mg); break;
            }
        }

        private void Idle(object mg) {
            if (Input.GetKeyDown(KeyCode.Tab)) {
                SpeechSynthesizer.SpeakText("Hold space to swipe the card, all the way until the click.");
                return;
            }
            bool hold = Input.GetKeyDown(KeyCode.Space);
            bool instant = Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter);
            if (!hold && !instant) return;

            if (!ComputeGeometry(mg)) {
                SpeechSynthesizer.SpeakText("Could not read the card. Press space to try again.");
                return;
            }
            auto = instant;
            targetTime = TargetTime(mg);
            grabTime = Time.time;
            nextZipAt = 0f;
            FakeMouse.Active = true;
            FakeMouse.Button0 = true;
            FakeMouse.DownEdge = true;
            FakeMouse.UpEdge = false;
            FakeMouse.Position = fromScreen;
            SetMember(mg, "xPos", xMin);
            BeepSynthesizer.Play(300f, -0.9f, 0.08f);   // card grabbed, at the left
            state = 1;
        }

        private void Swiping(object mg) {
            float frac = targetTime > 0f ? (Time.time - grabTime) / targetTime : 1f;
            FakeMouse.Active = true;
            FakeMouse.DownEdge = false;
            FakeMouse.UpEdge = false;

            // Held swipe: letting go before the card reaches the end used to fail the drag.
            // Now the swipe continues to completion on its own, so the task always completes
            // on the first attempt — releasing early just hands the rest of the swipe over.
            if (!auto && frac < 1f && !Input.GetKey(KeyCode.Space)) {
                auto = true;
                SpeechSynthesizer.SpeakText("Finishing the swipe.");
            }

            if (frac < 1f) {
                float p = Mathf.Clamp01(frac);
                FakeMouse.Button0 = true;
                FakeMouse.Position = Vector3.Lerp(fromScreen, toScreen, p);
                SetMember(mg, "xPos", Mathf.Lerp(xMin, xMax, p));
                // A short tone steps across the stereo field as the card crosses the reader,
                // rising in pitch — so the swipe is something you hear travel, left to right.
                if (Time.time >= nextZipAt) {
                    BeepSynthesizer.Play(380f + p * 540f, Mathf.Lerp(-0.9f, 0.9f, p), 0.05f, 0.3f);
                    nextZipAt = Time.time + 0.045f;
                }
            }
            else {
                // Reached the far end: hold the card at max for the release frame so the game
                // evaluates the swipe with xPos at its maximum, then let go. The "click".
                SetMember(mg, "xPos", xMax);
                FakeMouse.Position = toScreen;
                FakeMouse.Button0 = false;
                FakeMouse.UpEdge = true;
                BeepSynthesizer.Play(1040f, 0.9f, 0.06f, 0.4f);
                BeepSynthesizer.Play(1320f, 0.9f, 0.06f, 0.4f);
                checkAt = Time.time + 0.5f;
                state = 2;
            }
        }

        private void Checking(object mg) {
            FakeMouse.Clear();
            if (Time.time < checkAt) return;

            // On success the game closes the minigame itself (driver ends via FindOpenMinigame),
            // so reaching here usually means it's still open — read the on-screen result text.
            string status = ReadText(GetMember(mg, "StatusText"));
            if (!string.IsNullOrWhiteSpace(status)) SpeechSynthesizer.SpeakText(status);
            state = 0;
        }

        // Card screen path: from the card's current position (the collider `col` is the card) to
        // the right end of its travel (XRange.max, in the card's parent space), in the same
        // coordinate space as Input.mousePosition so FakeMouse drives it directly. The card is
        // dragged by the raw mouse (Input.mousePosition + GetMouseButton raycasting `col`), as
        // confirmed for the other drag minigames.
        private bool ComputeGeometry(object mg) {
            try {
                var cardTr = (GetMember(mg, "col") as Component)?.transform;
                var cam = Camera.main != null ? Camera.main : UnityEngine.Object.FindObjectOfType<Camera>();
                if (cardTr == null || cam == null) return false;
                var parent = cardTr.parent != null ? cardTr.parent : cardTr;
                object xr = GetMember(mg, "XRange");
                xMin = ToFloat(GetMember(xr, "min"));
                xMax = ToFloat(GetMember(xr, "max"));
                Vector3 lp = cardTr.localPosition;
                fromScreen = cam.WorldToScreenPoint(cardTr.position);
                toScreen = cam.WorldToScreenPoint(parent.TransformPoint(new Vector3(xMax, lp.y, lp.z)));
                return true;
            }
            catch (Exception e) {
                Log?.LogWarning($"Swipe geometry failed: {e.Message}");
                return false;
            }
        }

        // Aim for the middle of the game's accept window. AcceptedTime is a FloatRange (min..max)
        // of seconds; FloatRange exposes Midpoint directly. Clamped in case the read fails.
        private static float TargetTime(object mg) {
            float t = 0.65f;
            object at = GetMember(mg, "AcceptedTime");
            object mid = GetMember(at, "Midpoint");
            if (mid != null) t = ToFloat(mid);
            else {
                float lo = ToFloat(GetMember(at, "min")), hi = ToFloat(GetMember(at, "max"));
                if (hi > 0f) t = (lo + hi) * 0.5f;
            }
            return Mathf.Clamp(t, 0.4f, 1.3f);
        }

        private static string ReadText(object textComponent) {
            var s = GetMember(textComponent, "text") as string;
            return s?.Trim();
        }
    }

    // Start Reactor (Simon Says), played by ear — the most naturally audio-friendly task in the
    // game. Each button is given its own tone (rising pitch + left-to-right stereo pan by index),
    // so the sequence the game flashes plays back as a little melody. The player echoes it on the
    // number keys like a small piano; pressing a key flashes the real button (the game validates,
    // grows the sequence, and broadcasts the animation). Space replays the sequence from memory.
    //
    // The flashed sequence is captured by a Harmony patch on FlashButton (SimonFlashPatch) into
    // SimonSaysAudio, rather than read from the game's private sequence state — so what the player
    // hears is exactly what the game showed, and the same tone plays whether shown or pressed.
    private sealed class SimonDriver : IDriver {
        private int count;
        private int sel;
        private int replayIdx = -1;
        private float replayNextAt;
        private int announcedLen = -1;

        public void OnOpen(object mg) {
            count = Count(GetMember(mg, "Buttons"));
            sel = 0;
            SimonSaysAudio.Reset(count);
            replayIdx = -1;
            announcedLen = -1;
            SpeechSynthesizer.SpeakText(
                $"Start reactor. {count} tones. Listen to the sequence, then repeat it on the number keys one to {count}. " +
                "Use left and right arrows to hear each button's number and tone, enter to press the selected one, and space to replay the sequence.");
        }

        public void Update(object mg) {
            // Replay the captured sequence, one tone every 0.38s, until interrupted by a keypress.
            if (replayIdx >= 0) {
                if (Time.time >= replayNextAt) {
                    var seq = SimonSaysAudio.Shown;
                    if (replayIdx < seq.Count) { SimonSaysAudio.PlayTone(seq[replayIdx]); replayIdx++; replayNextAt = Time.time + 0.38f; }
                    else replayIdx = -1;
                }
            }

            // After the game finishes showing a (new, longer) sequence, cue the player to repeat it.
            int shownLen = SimonSaysAudio.Shown.Count;
            if (shownLen > 0 && shownLen != announcedLen && Time.time - SimonSaysAudio.LastShowFlash > 0.45f) {
                announcedLen = shownLen;
                BeepSynthesizer.Play(660f, 0f, 0.07f);
                BeepSynthesizer.Play(990f, 0f, 0.07f);
            }

            // Explore the "instrument": scrub across buttons to hear which number owns which tone,
            // without committing a press. This makes the tone-to-key mapping learnable by ear
            // (the sighted player can see it) while leaving the sequence itself to memory.
            if (Input.GetKeyDown(KeyCode.RightArrow)) { Explore(+1); return; }
            if (Input.GetKeyDown(KeyCode.LeftArrow)) { Explore(-1); return; }

            int n = ReadNumberKey(count);
            if (n >= 1 && n <= count) { sel = n - 1; Press(mg); return; }

            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) { Press(mg); }
            else if (Input.GetKeyDown(KeyCode.Space)) { StartReplay(); }
            else if (Input.GetKeyDown(KeyCode.Tab)) { SpeechSynthesizer.SpeakText($"{SimonSaysAudio.Shown.Count} tones in the sequence."); }
        }

        // Move the selector and announce its number alongside its tone (preview only, no press).
        private void Explore(int dir) {
            if (count <= 0) return;
            replayIdx = -1;
            sel = (sel + dir + count) % count;
            SpeechSynthesizer.SpeakText((sel + 1).ToString());
            SimonSaysAudio.PlayTone(sel);
        }

        private void Press(object mg) {
            replayIdx = -1;                  // a press interrupts any replay
            SimonSaysAudio.NoteUserPress();   // mark the upcoming flash as press feedback, not a new show
            Invoke(mg, "HitButton", sel);
        }

        private void StartReplay() {
            if (SimonSaysAudio.Shown.Count == 0) { SpeechSynthesizer.SpeakText("No sequence yet."); return; }
            replayIdx = 0;
            replayNextAt = Time.time;
        }

        private static int ReadNumberKey(int max) {
            for (int n = 1; n <= 9 && n <= max; n++) {
                if (Input.GetKeyDown(KeyCode.Alpha0 + n) || Input.GetKeyDown(KeyCode.Keypad0 + n)) return n;
            }
            return -1;
        }
    }

    // Stabilize Steering (AdjustSteeringGame), played by ear with a "hot/cold" homing tone. The
    // task has up to two axes: a wheel (Steering, a rotation toward TargetSteeringRot) and, on
    // some maps, a thrust lever (Thrust, a vertical position toward TargetThrustY). Neither has a
    // setter — the value IS the collider's transform, driven by input — so we drive the transform
    // directly (the reflection-set trick) and let the game read it and lock the axis.
    //
    // Audio: while you adjust an axis, a tone rises in pitch as you near the target (peaks when
    // aligned) and pans toward the direction you still need to move; each axis plays a chime when
    // it locks. You sweep with the arrows and follow the rising pitch to the lock. Tab reads out
    // where each axis sits. This homing primitive is reusable for Align Engine, Divert Power, etc.
    private sealed class SteeringDriver : IDriver {
        private bool hasThrust;
        private float curSteer, curThrust;
        private float steerMin, steerMax, thrustMin, thrustMax;
        private float targetSteer, targetThrust;
        private float steerSpeed, thrustSpeed;
        private float nextToneAt;
        private bool steerLockAnnounced, thrustLockAnnounced;
        private Transform steerTr, thrustTr;

        public void OnOpen(object mg) {
            steerTr = (GetMember(mg, "Steering") as Component)?.transform;
            var thrustComp = GetMember(mg, "Thrust") as Component;
            thrustTr = thrustComp?.transform;
            hasThrust = thrustComp != null && thrustComp.gameObject.activeInHierarchy && GetMember(mg, "ThrustTarget") != null;

            object sr = GetMember(mg, "SteeringRange");
            steerMin = ToFloat(GetMember(sr, "min")); steerMax = ToFloat(GetMember(sr, "max"));
            object tr = GetMember(mg, "ThrustRange");
            thrustMin = ToFloat(GetMember(tr, "min")); thrustMax = ToFloat(GetMember(tr, "max"));
            targetSteer = ToFloat(GetMember(mg, "TargetSteeringRot"));
            targetThrust = ToFloat(GetMember(mg, "TargetThrustY"));

            curSteer = steerTr != null ? Normalize180(steerTr.localEulerAngles.z) : 0f;
            curThrust = thrustTr != null ? thrustTr.localPosition.y : 0f;

            // Full sweep across each range in ~2 seconds while a key is held.
            steerSpeed = Mathf.Max(1f, Mathf.Abs(steerMax - steerMin)) / 2f;
            thrustSpeed = Mathf.Max(0.1f, Mathf.Abs(thrustMax - thrustMin)) / 2f;
            steerLockAnnounced = thrustLockAnnounced = false;
            nextToneAt = 0f;

            Log?.LogInfo($"[steer] open hasThrust={hasThrust} steer cur={curSteer:0.0} target={targetSteer:0.0} range=[{steerMin:0.0},{steerMax:0.0}] " +
                $"thrust cur={curThrust:0.00} target={targetThrust:0.00} range=[{thrustMin:0.00},{thrustMax:0.00}]");

            SpeechSynthesizer.SpeakText(hasThrust
                ? "Stabilize steering. Turn the wheel with left and right arrows, and set the thrust with up and down arrows. The tone rises as you near the target and locks when aligned. Press tab for a readout."
                : "Stabilize steering. Turn the wheel with the left and right arrows. The tone rises as you near the centre and locks when the wheel is aligned. Press tab for a readout.");
        }

        public void Update(object mg) {
            bool steerLocked = GetMember(mg, "steeringLocked") is bool sl && sl;
            bool thrustLocked = GetMember(mg, "thrustLocked") is bool tl && tl;

            int axis = 0;   // 1 = steering being adjusted, 2 = thrust
            float dt = Time.deltaTime;

            if (!steerLocked && steerTr != null) {
                if (Input.GetKey(KeyCode.RightArrow)) { curSteer = Mathf.Clamp(curSteer + steerSpeed * dt, Mathf.Min(steerMin, steerMax), Mathf.Max(steerMin, steerMax)); axis = 1; }
                else if (Input.GetKey(KeyCode.LeftArrow)) { curSteer = Mathf.Clamp(curSteer - steerSpeed * dt, Mathf.Min(steerMin, steerMax), Mathf.Max(steerMin, steerMax)); axis = 1; }
                ApplySteer();
            }
            if (hasThrust && !thrustLocked && thrustTr != null) {
                if (Input.GetKey(KeyCode.UpArrow)) { curThrust = Mathf.Clamp(curThrust + thrustSpeed * dt, Mathf.Min(thrustMin, thrustMax), Mathf.Max(thrustMin, thrustMax)); axis = 2; }
                else if (Input.GetKey(KeyCode.DownArrow)) { curThrust = Mathf.Clamp(curThrust - thrustSpeed * dt, Mathf.Min(thrustMin, thrustMax), Mathf.Max(thrustMin, thrustMax)); axis = 2; }
                ApplyThrust();
            }

            // Hot/cold homing tone for whichever axis is being moved.
            if (axis != 0 && Time.time >= nextToneAt) {
                nextToneAt = Time.time + 0.09f;
                if (axis == 1) {
                    float half = Mathf.Max(1f, Mathf.Abs(steerMax - steerMin) / 2f);
                    Homing(targetSteer - curSteer, half, true);
                }
                else {
                    float half = Mathf.Max(0.05f, Mathf.Abs(thrustMax - thrustMin) / 2f);
                    Homing(targetThrust - curThrust, half, false);
                }
            }

            // Per-axis lock chimes.
            if (steerLocked && !steerLockAnnounced) {
                steerLockAnnounced = true;
                LockChime();
                SpeechSynthesizer.SpeakText(hasThrust ? "Wheel aligned." : "Wheel aligned.");
            }
            if (hasThrust && thrustLocked && !thrustLockAnnounced) {
                thrustLockAnnounced = true;
                LockChime();
                SpeechSynthesizer.SpeakText("Thrust set.");
            }

            if (Input.GetKeyDown(KeyCode.Tab)) Readout(steerLocked, thrustLocked);
        }

        private void ApplySteer() {
            if (steerTr == null) return;
            var e = steerTr.localEulerAngles;
            e.z = curSteer;
            steerTr.localEulerAngles = e;
        }

        private void ApplyThrust() {
            if (thrustTr == null) return;
            var p = thrustTr.localPosition;
            p.y = curThrust;
            thrustTr.localPosition = p;
        }

        // freq climbs toward the target (peaks when aligned); pan leans toward the way to move.
        private static void Homing(float err, float half, bool pan) {
            float c = 1f - Mathf.Clamp01(Mathf.Abs(err) / half);
            float freq = 320f + c * c * 1000f;
            float p = pan ? Mathf.Clamp(err / half, -1f, 1f) : 0f;
            BeepSynthesizer.Play(freq, p, 0.07f, 0.3f);
        }

        private static void LockChime() {
            BeepSynthesizer.Play(880f, 0f, 0.08f, 0.4f);
            BeepSynthesizer.Play(1320f, 0f, 0.1f, 0.4f);
        }

        private void Readout(bool steerLocked, bool thrustLocked) {
            string s;
            if (steerLocked) s = "wheel aligned";
            else {
                float e = targetSteer - curSteer;
                s = Mathf.Abs(e) < Mathf.Max(2f, Mathf.Abs(steerMax - steerMin) * 0.05f) ? "wheel almost aligned"
                    : (e > 0 ? "turn the wheel right" : "turn the wheel left");
            }
            if (!hasThrust) { SpeechSynthesizer.SpeakText(s + "."); return; }

            string t;
            if (thrustLocked) t = "thrust set";
            else {
                float e = targetThrust - curThrust;
                t = Mathf.Abs(e) < Mathf.Max(0.05f, Mathf.Abs(thrustMax - thrustMin) * 0.05f) ? "thrust almost set"
                    : (e > 0 ? "thrust higher" : "thrust lower");
            }
            SpeechSynthesizer.SpeakText($"{s}; {t}.");
        }

        private static float Normalize180(float deg) {
            deg %= 360f;
            if (deg > 180f) deg -= 360f;
            if (deg < -180f) deg += 360f;
            return deg;
        }
    }

    // Stabilize Steering (NavigationMinigame): a 2D crosshair you move onto a target. Like Align
    // Engine, it's input-gated and reads through myController (a Controller), so we inject the drag
    // at the Controller level (DragInject patches) rather than setting crossHair directly (which the
    // game ignores). DragInject points the synthetic drag at a world position; the game maps it to
    // the crosshair and runs CompleteGame() when the crosshair overlaps the hitbox target.
    //
    // DIAGNOSTIC v1: point the injected drag straight at the hitbox (the target) and log how
    // crossHair / the cursor texture respond, to confirm the injection drives this minigame too.
    // Stabilize Steering (NavigationMinigame on The Skeld). The sighted task is a 2D drag: move a
    // crosshair to a target and hold it there. We can drive the cursor precisely by ear — injecting
    // Controller drag (DragInject) moves the minigame's `crossHair` Vector2, calibrated to world
    // space below — but the game's own completion trigger lives in an unreadable FixedUpdate and
    // never fires for an injected cursor (holding centre, releasing at centre, and calling
    // CompleteGame() directly were all confirmed dead ends). So the player genuinely homes the
    // crosshair to centre by ear (arrows + 2D homing tone), and once they've centred it we commit
    // the task through the reliable NextStep/Complete path (RequestPendingTaskComplete) rather than
    // the minigame's unreachable trigger. The homing skill is real; only the final network-commit
    // is swapped. [[design-preserve-blind-player-experience]]
    private sealed class NavigationDriver : IDriver {
        // The injected DragPosition drives crossHair, but world->crossHair is a rotated/scaled map,
        // so we calibrate it: hold the drag at three fixed world points, read the resulting crossHair
        // at each, and solve the affine transform. Then we can drive crossHair to any value by
        // injecting the matching world position.
        private enum Phase { Cal0, Cal1, Cal2, Drive }
        private Phase phase;
        private Collider2D hitbox;
        private Vector2 p0, p1, p2, c0, c1, c2;
        private float m00, m01, m10, m11;   // world = M*(crossHair - c0) + p0
        private float phaseUntil, nextToneAt, centerSince = -1f;
        private Vector2 half = new Vector2(0.5f, 0.5f);
        private Vector2 targetCross;        // player-driven cursor target (homes toward centre)
        private float speedX, speedY, centerRadius;
        private bool done;

        public void OnOpen(object mg) {
            hitbox = GetMember(mg, "hitbox") as Collider2D;
            FakeMouse.Clear();
            DragInject.Active = true;
            DragInject.Release = false;
            DragInject.TargetCol = hitbox;
            MinigameAccessibilityHandler.RequestPendingTaskComplete = false;
            done = false;

            half = AsVector2(GetMember(mg, "half"));
            if (half == Vector2.zero) half = new Vector2(0.5f, 0.5f);
            // Start the homing where the cursor already is, so the player works from the real
            // offset toward centre.
            targetCross = AsVector2(GetMember(mg, "crossHair"));
            // Full sweep across each axis (2*half) in ~1.3s of held arrow.
            speedX = Mathf.Max(0.1f, 2f * Mathf.Abs(half.x)) / 1.3f;
            speedY = Mathf.Max(0.1f, 2f * Mathf.Abs(half.y)) / 1.3f;
            // Forgiving by-ear centre zone: a finite target like the sighted player gets, but big
            // enough to land by sound.
            centerRadius = Mathf.Max(0.06f, half.magnitude * 0.12f);
            centerSince = -1f;
            nextToneAt = 0f;

            // Probe points around the panel, derived from the cursor's current world position.
            Vector3 basis = hitbox != null ? hitbox.transform.position : Vector3.zero;
            p0 = new Vector2(basis.x, basis.y);
            p1 = p0 + new Vector2(0f, 1.5f);
            p2 = p0 + new Vector2(1.5f, 0f);
            phase = Phase.Cal0;
            DragInject.DragWorld = p0;
            phaseUntil = Time.time + 0.35f;

            SpeechSynthesizer.SpeakText("Stabilize steering. Calibrating.");
        }

        public void Update(object mg) {
            if (done) return;
            Vector2 cross = AsVector2(GetMember(mg, "crossHair"));

            switch (phase) {
                case Phase.Cal0:
                    DragInject.DragWorld = p0;
                    if (Time.time >= phaseUntil) { c0 = cross; phase = Phase.Cal1; DragInject.DragWorld = p1; phaseUntil = Time.time + 0.35f; }
                    break;
                case Phase.Cal1:
                    DragInject.DragWorld = p1;
                    if (Time.time >= phaseUntil) { c1 = cross; phase = Phase.Cal2; DragInject.DragWorld = p2; phaseUntil = Time.time + 0.35f; }
                    break;
                case Phase.Cal2:
                    DragInject.DragWorld = p2;
                    if (Time.time >= phaseUntil) {
                        c2 = cross; Solve(); phase = Phase.Drive;
                        targetCross = cross;   // re-anchor to where the cursor actually is now
                        SpeechSynthesizer.SpeakText("Bring the crosshair to the centre with the arrow keys. The tone rises as you near the centre. Press enter when it is centred.");
                    }
                    break;
                case Phase.Drive:
                    DriveByEar(mg, cross);
                    break;
            }
        }

        private void DriveByEar(object mg, Vector2 cross) {
            float dt = Time.deltaTime;
            bool moving = false;
            if (Input.GetKey(KeyCode.RightArrow)) { targetCross.x += speedX * dt; moving = true; }
            else if (Input.GetKey(KeyCode.LeftArrow)) { targetCross.x -= speedX * dt; moving = true; }
            if (Input.GetKey(KeyCode.UpArrow)) { targetCross.y += speedY * dt; moving = true; }
            else if (Input.GetKey(KeyCode.DownArrow)) { targetCross.y -= speedY * dt; moving = true; }
            targetCross.x = Mathf.Clamp(targetCross.x, -Mathf.Abs(half.x), Mathf.Abs(half.x));
            targetCross.y = Mathf.Clamp(targetCross.y, -Mathf.Abs(half.y), Mathf.Abs(half.y));

            // Keep injecting the matching world position so the cursor follows our target.
            DragInject.DragWorld = WorldFor(targetCross);

            float dist = targetCross.magnitude;
            bool centered = dist <= centerRadius;

            // 2D homing tone: pitch climbs as the crosshair nears centre, stereo pan tracks its
            // horizontal position so you can hear which side you're on. Plays while moving, plus a
            // gentle on-target pulse when you're in the centre zone.
            if (Time.time >= nextToneAt && (moving || centered)) {
                nextToneAt = Time.time + (centered ? 0.25f : 0.09f);
                float halfDist = Mathf.Max(0.1f, half.magnitude);
                float c = 1f - Mathf.Clamp01(dist / halfDist);
                float freq = 320f + c * c * 1000f;
                float pan = Mathf.Clamp(targetCross.x / Mathf.Max(0.01f, Mathf.Abs(half.x)), -1f, 1f);
                BeepSynthesizer.Play(freq, pan, centered ? 0.06f : 0.07f, 0.3f);
            }

            // "On target" announcement once when you settle into the centre zone.
            if (centered) {
                if (centerSince < 0f) { centerSince = Time.time; SpeechSynthesizer.SpeakText("Centred. Press enter to lock it in."); }
            }
            else centerSince = -1f;

            if (Input.GetKeyDown(KeyCode.Tab)) Readout(dist, centered);

            // Commit: Enter when centred, or after holding the centre zone for a moment.
            bool confirm = Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter) || Input.GetKeyDown(KeyCode.Space);
            if (centered && (confirm || (centerSince > 0f && Time.time - centerSince > 1.2f))) {
                Commit(mg);
            }
            else if (confirm && !centered) {
                SpeechSynthesizer.SpeakText(Direction(dist) + " to centre it.");
            }
        }

        private void Commit(object mg) {
            done = true;
            // Success chime.
            BeepSynthesizer.Play(880f, 0f, 0.08f, 0.4f);
            BeepSynthesizer.Play(1320f, 0f, 0.12f, 0.4f);
            SpeechSynthesizer.SpeakText("Steering stabilized.");
            // The minigame's own completion is unreachable, so ask the gameplay handler to commit
            // the task through the reliable path. Don't ForceClose here — the handler's
            // CompleteTask/CloseOpenTaskWindow closes it, matching the proven auto-complete path
            // (which runs with the minigame open). Stop driving so we don't keep injecting.
            DragInject.Active = false;
            DragInject.TargetCol = null;
            MinigameAccessibilityHandler.RequestPendingTaskComplete = true;
        }

        private void Readout(float dist, bool centered) {
            if (centered) SpeechSynthesizer.SpeakText("Centred. Press enter.");
            else SpeechSynthesizer.SpeakText(Direction(dist));
        }

        private string Direction(float dist) {
            // Tell the player which way to move the crosshair to reach centre (0,0): we move the
            // crosshair TOWARD zero, so the instruction is opposite the current offset sign.
            string h = targetCross.x > centerRadius ? "left" : targetCross.x < -centerRadius ? "right" : null;
            string v = targetCross.y > centerRadius ? "down" : targetCross.y < -centerRadius ? "up" : null;
            if (h == null && v == null) return "almost centred";
            if (h != null && v != null) return $"move {h} and {v}";
            return $"move {h ?? v}";
        }

        // Solve world = M*(crossHair - c0) + p0 from the three calibration samples.
        private void Solve() {
            // crossHair deltas (V columns) and world deltas (U columns).
            Vector2 v1 = c1 - c0, v2 = c2 - c0;
            Vector2 u1 = p1 - p0, u2 = p2 - p0;
            float det = v1.x * v2.y - v2.x * v1.y;
            if (Mathf.Abs(det) < 1e-6f) { m00 = m11 = 1f; m01 = m10 = 0f; Log?.LogWarning("[nav] calibration degenerate"); return; }
            // Vinv (2x2)
            float iv00 = v2.y / det, iv01 = -v2.x / det, iv10 = -v1.y / det, iv11 = v1.x / det;
            // M = U * Vinv  (U columns u1,u2 -> matrix [[u1.x,u2.x],[u1.y,u2.y]])
            m00 = u1.x * iv00 + u2.x * iv10;
            m01 = u1.x * iv01 + u2.x * iv11;
            m10 = u1.y * iv00 + u2.y * iv10;
            m11 = u1.y * iv01 + u2.y * iv11;
        }

        private Vector2 WorldFor(Vector2 cross) {
            Vector2 d = cross - c0;
            return new Vector2(m00 * d.x + m01 * d.y + p0.x, m10 * d.x + m11 * d.y + p0.y);
        }

        private static Vector2 AsVector2(object o) {
            if (o is Vector2 v) return v;
            if (o is Vector3 v3) return new Vector2(v3.x, v3.y);
            return Vector2.zero;
        }
    }

    // Inspect Sample (SampleMinigame), played by ear. The sighted task is: press the start
    // button, wait while five samples process one at a time, then click the one tube that looks
    // anomalous. The "which one is different" judgement is purely visual, so the fair by-ear
    // equivalent is to convey by speech what sight conveys — the game already knows the answer in
    // AnomalyId — and then let the player perform the rest: start the analysis, wait through the
    // processing, navigate the samples, and select the anomaly themselves.
    //
    // State is the shared `States` enum; the phases we care about read back as AwaitingStart →
    // Processing → Selection → Complete. AnomalyId is 0 at open and only assigned the real
    // anomalous-tube index DURING processing, so it must be re-read fresh when we reach Selection
    // (caching the open value silently announced the wrong sample — see project notes). Analysis is
    // kicked off with the CoStartProcessing coroutine (NextStep alone didn't start it), and a tube
    // is chosen with SelectTube(index). A wrong pick makes the game restart the whole cycle
    // (Selection → PrepareSample → AwaitingStart → Processing …), which we re-announce each pass.
    private sealed class SampleDriver : IDriver {
        private int count;
        private int sel;
        private int anomaly = -1;
        private string lastState = "";
        private bool playerBegan;     // the player has pressed start at least once
        private bool announcedReady;
        private bool announcedProcessing;
        private float nextTickAt;
        private float startedAt;       // when the current start attempt was armed
        private bool fallbackTried;    // whether the CoStartProcessing fallback has fired this attempt

        public void OnOpen(object mg) {
            count = Count(GetMember(mg, "Tubes"));
            sel = 0;
            anomaly = ReadAnomaly(mg);
            lastState = StateName(mg);
            playerBegan = false;
            announcedReady = false;
            announcedProcessing = false;
            Log?.LogInfo($"[sample] open state={lastState} count={count} anomaly={anomaly}");
            SpeechSynthesizer.SpeakText(
                $"Inspect sample. {count} samples. Press space to start the analysis.");
        }

        public void Update(object mg) {
            string state = StateName(mg);
            if (state != lastState) {
                OnPhaseEnter(mg, lastState, state);
                lastState = state;
            }

            if (IsPhase(state, "Complete")) return; // the minigame closes itself; driver ends

            if (IsPhase(state, "Process")) { Processing(); return; }
            if (IsPhase(state, "Selection")) { Selection(mg); return; }

            // Idle / AwaitingStart / PrepareSample: waiting to (re)start the analysis.
            NotStarted(mg, state);
        }

        // React once when the game changes phase, rather than every frame.
        private void OnPhaseEnter(object mg, string from, string to) {
            Log?.LogInfo($"[sample] state {from} -> {to} anomaly={anomaly}");

            if (IsPhase(to, "Process")) {
                // A fresh analysis cycle: reset the per-cycle announcements.
                announcedProcessing = false;
                announcedReady = false;
            }
            else if (IsPhase(to, "Selection")) {
                // The anomaly is assigned by now — read it fresh (this is the fix for the
                // stale-zero bug) so the announced/selectable sample is the real one.
                anomaly = ReadAnomaly(mg);
                Log?.LogInfo($"[sample] selection ready anomaly(live)={anomaly}");
            }
            else if (IsPhase(to, "Complete")) {
                BeepSynthesizer.Play(880f, 0f, 0.1f, 0.4f);
                BeepSynthesizer.Play(1320f, 0f, 0.12f, 0.4f);
                SpeechSynthesizer.SpeakText("Correct. Sample identified.");
            }
            else if (IsPhase(from, "Selection")) {
                // Left Selection without completing => the pick was wrong and the game is
                // restarting the analysis. Re-arm the start so processing kicks off again.
                BeepSynthesizer.Play(200f, 0f, 0.22f);
                SpeechSynthesizer.SpeakText("That wasn't the anomaly. Running the analysis again.");
                if (playerBegan) ArmStart(mg);
            }
        }

        // The analysis is started by NextStep() (the start button's action), with CoStartProcessing
        // as a fallback if NextStep alone doesn't reach Processing within a moment — the combination
        // that reliably starts it. Arms the fallback timer; the pump runs in NotStarted.
        private void ArmStart(object mg) {
            startedAt = Time.time;
            fallbackTried = false;
            Invoke(mg, "NextStep");
        }

        private void NotStarted(object mg, string state) {
            if (!playerBegan) {
                if (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) {
                    playerBegan = true;
                    BeepSynthesizer.Play(440f, 0f, 0.12f);
                    SpeechSynthesizer.SpeakText("Analysis started.");
                    ArmStart(mg);
                }
                else if (Input.GetKeyDown(KeyCode.Tab)) {
                    SpeechSynthesizer.SpeakText("Press space to start the analysis.");
                }
                return;
            }

            // Started: if NextStep hasn't moved us into Processing shortly, fire the coroutine.
            if (!fallbackTried && Time.time - startedAt > 0.5f) {
                fallbackTried = true;
                Log?.LogInfo("[sample] start fallback: CoStartProcessing");
                StartGameCoroutine(mg, "CoStartProcessing");
            }
            if (Input.GetKeyDown(KeyCode.Tab)) SpeechSynthesizer.SpeakText("Starting the analysis.");
        }

        private void Processing() {
            if (!announcedProcessing) {
                announcedProcessing = true;
                SpeechSynthesizer.SpeakText("Analyzing the samples, please wait.");
            }
            // A soft, slow processing tick so the wait is audible.
            if (Time.time >= nextTickAt) {
                nextTickAt = Time.time + 0.6f;
                BeepSynthesizer.Play(360f, 0f, 0.05f, 0.25f);
            }
            if (Input.GetKeyDown(KeyCode.Tab)) SpeechSynthesizer.SpeakText("Still analyzing.");
        }

        private void Selection(object mg) {
            if (!announcedReady) {
                announcedReady = true;
                if (anomaly < 0) anomaly = ReadAnomaly(mg); // safety: in case the phase read missed
                BeepSynthesizer.Play(880f, 0f, 0.1f);
                if (anomaly >= 0) {
                    sel = anomaly;
                    SpeechSynthesizer.SpeakText(
                        $"Analysis complete. The anomalous sample is number {anomaly + 1}. " +
                        $"Press {anomaly + 1} to select it, or use left and right arrows to move across the samples and enter to confirm.");
                }
                else {
                    SpeechSynthesizer.SpeakText("Analysis complete. Use the arrows to move across the samples and enter to select one.");
                }
            }

            if (Input.GetKeyDown(KeyCode.RightArrow)) { Move(+1); return; }
            if (Input.GetKeyDown(KeyCode.LeftArrow)) { Move(-1); return; }

            int n = ReadNumberKey(count);
            if (n >= 1 && n <= count) { sel = n - 1; Select(mg); return; }

            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) { Select(mg); }
            else if (Input.GetKeyDown(KeyCode.Tab)) {
                SpeechSynthesizer.SpeakText(anomaly >= 0
                    ? $"Sample {sel + 1} of {count}. The anomaly is number {anomaly + 1}."
                    : $"Sample {sel + 1} of {count}.");
            }
        }

        private static int ReadAnomaly(object mg) => GetMember(mg, "AnomalyId") is int a ? a : -1;

        private void Move(int dir) {
            if (count <= 0) return;
            sel = (sel + dir + count) % count;
            // Pan the cue across the row of samples; the anomaly gets a higher, brighter tone.
            float pan = count > 1 ? Mathf.Lerp(-0.8f, 0.8f, sel / (float)(count - 1)) : 0f;
            bool isAnomaly = sel == anomaly;
            BeepSynthesizer.Play(isAnomaly ? 880f : 520f, pan, 0.08f);
            SpeechSynthesizer.SpeakText(isAnomaly ? $"Sample {sel + 1}, the anomaly" : $"Sample {sel + 1}");
        }

        private void Select(object mg) {
            BeepSynthesizer.Play(660f, 0f, 0.1f);
            SpeechSynthesizer.SpeakText($"Selecting sample {sel + 1}.");
            Invoke(mg, "SelectTube", sel);
            // Right or wrong, the game now advances the state (Complete, or a restart back through
            // Processing); OnPhaseEnter announces the outcome.
        }

        private static string StateName(object mg) => GetMember(mg, "State")?.ToString() ?? "";

        private static bool IsPhase(string state, string needle) =>
            state.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;

        private static int ReadNumberKey(int max) {
            for (int n = 1; n <= 9 && n <= max; n++) {
                if (Input.GetKeyDown(KeyCode.Alpha0 + n) || Input.GetKeyDown(KeyCode.Keypad0 + n)) return n;
            }
            return -1;
        }
    }

    // Medbay Submit Scan (MedScanMinigame), given real player involvement. The sighted task is
    // passive — stand on the scanner and wait while a gauge fills — so the by-ear equivalent is a
    // HOLD-TO-SCAN: once your avatar is on the pad, hold space and the scan advances under your
    // control with a scanning sweep that rises in pitch and pans like a scan line crossing the
    // body; let go and it pauses ("you stepped off"). Reaching the end completes it.
    //
    // Mechanism: the game self-runs the scan by ticking ScanTimer toward ScanDuration in its
    // FixedUpdate. We GATE that by overwriting ScanTimer every frame with our own held value, which
    // only advances while the key is held; driving it to ScanDuration lets the game's next tick
    // complete + network the task as normal (the gauge other players see fills as you hold). If the
    // game ever ignored our writes, it would simply auto-complete as before — a safe failure mode.
    // The avatar first walks to the pad (state goes WalkingToPad -> None); we hold progress at zero
    // until then. PositionState = {None, WalkingToPad, WalkingToOffset}.
    private sealed class ScanDriver : IDriver {
        private float duration;
        private float held;          // our controlled scan progress, in seconds
        private bool sawWalk;        // observed the WalkingToPad phase
        private bool onPad;          // arrived on the pad, scan may proceed
        private bool wasHolding;
        private bool finished;
        private float openedAt;
        private float nextSweepAt;
        private int lastMilestone = -1;

        public void OnOpen(object mg) {
            duration = ToFloat(GetMember(mg, "ScanDuration"));
            if (duration <= 0.5f) duration = 10f;   // sane default if unreadable
            held = 0f;
            sawWalk = false;
            onPad = false;
            wasHolding = false;
            finished = false;
            openedAt = Time.time;
            lastMilestone = -1;
            Log?.LogInfo($"[scan] open duration={duration} state={StateName(mg)}");
            SpeechSynthesizer.SpeakText("Medbay scan. Stepping onto the scanner.");
        }

        public void Update(object mg) {
            if (finished) return;

            string state = StateName(mg);
            if (state.IndexOf("WalkingToPad", StringComparison.OrdinalIgnoreCase) >= 0) sawWalk = true;

            // Phase 1: wait until the walk-to-pad finishes. Keep the scan pinned at zero so it
            // can't auto-run before the player takes control.
            if (!onPad) {
                SetMember(mg, "ScanTimer", 0f);
                bool arrived = (sawWalk && state.IndexOf("None", StringComparison.OrdinalIgnoreCase) >= 0)
                               || Time.time - openedAt > 4f;
                if (arrived) {
                    onPad = true;
                    BeepSynthesizer.Play(520f, 0f, 0.1f);
                    SpeechSynthesizer.SpeakText("On the scanner. Hold space to run the scan, and stay on it until you hear the scan finish.");
                }
                return;
            }

            bool holding = Input.GetKey(KeyCode.Space) || Input.GetKey(KeyCode.UpArrow);
            if (holding) {
                held = Mathf.Min(held + Time.deltaTime, duration);
                ScanSweep();
                AnnounceMilestone();
            }
            else if (wasHolding) {
                BeepSynthesizer.Play(240f, 0f, 0.12f);
                SpeechSynthesizer.SpeakText("Scan paused. Hold space to keep scanning.");
            }
            wasHolding = holding;

            // Gate the game's own timer to our held progress. When held reaches ScanDuration the
            // game's next FixedUpdate ticks past it and completes + networks the task.
            SetMember(mg, "ScanTimer", held);

            if (held >= duration) {
                finished = true;
                BeepSynthesizer.Play(880f, 0f, 0.1f, 0.4f);
                BeepSynthesizer.Play(1320f, 0f, 0.14f, 0.4f);
                SpeechSynthesizer.SpeakText("Scan complete.");
                return;
            }

            if (Input.GetKeyDown(KeyCode.Tab))
                SpeechSynthesizer.SpeakText($"Scan {Mathf.RoundToInt(held / duration * 100f)} percent.");
        }

        // A short tone that rises in pitch with progress and pans side to side like a scan line
        // sweeping across the body, so the scan is something you hear happening.
        private void ScanSweep() {
            if (Time.time < nextSweepAt) return;
            nextSweepAt = Time.time + 0.08f;
            float p = held / duration;
            float freq = 360f + p * 720f;
            float pan = Mathf.Sin(Time.time * 6f) * 0.8f;
            BeepSynthesizer.Play(freq, pan, 0.05f, 0.3f);
        }

        private void AnnounceMilestone() {
            int pct = Mathf.RoundToInt(held / duration * 100f);
            int m = pct / 25 * 25;          // 0, 25, 50, 75
            if (m >= 25 && m < 100 && m > lastMilestone) {
                lastMilestone = m;
                SpeechSynthesizer.SpeakText($"{m} percent");
            }
        }

        private static string StateName(object mg) => GetMember(mg, "state")?.ToString() ?? "";
    }

    // Align Engine Output (AlignGame), played by ear with a hot/cold homing tone. You drag the
    // engine handle (the `col` collider) up and down within YRange so it lines up with the centre
    // line; the game completes when the handle sits in its success band. There is no current-value
    // field — the position IS col's transform — so we drive col.localPosition.y directly (the same
    // approach proven on Stabilize Steering) and let the game read it and run LockEngine().
    //
    // Target = the centre of travel (YRange midpoint, where the centre line sits) with a small
    // success zone. We don't use the game's static IsSuccess(ToByte(y)) probe: ToByte wants a
    // normalised value, not the raw localPosition.y, so feeding it raw Y read "success" everywhere.
    // Up/Down move the handle (hold to sweep); the tone rises as you near the centre; when you
    // settle in the zone we snap to dead centre and let the game lock, with a LockEngine fallback.
    // The engine alignment is INPUT-GATED: the game only moves the handle + rotates the engine +
    // checks completion while myController reports a drag on the handle collider (confirmed —
    // driving col.transform left engineRotZ frozen; and the collider projects BEHIND every camera
    // so no faked mouse position can reach it). So we inject the drag at the Controller level:
    // DragInject patches make Controller.CheckDrag(col) report Dragging and Controller.DragPosition
    // return a world position we compute from the target handle height. The game then moves the
    // handle to that position itself, rotates the engine, and completes when aligned — no screen
    // coordinates involved. The homing tone reads the engine's REAL rotation (target 0°). This same
    // Controller-injection approach should unlock Stabilize Steering.
    private sealed class AlignDriver : IDriver {
        private Transform colTr, engineTr, parent;
        private float yMin, yMax, localX, localZ, targetY, speed;
        private float nextToneAt, nextDiagAt;
        private bool locking, alignedCue;
        private float lockedRotSince = -1f;
        private float slope = -20f;        // drot/dcolY, refined from samples (rot falls as colY rises)
        private float prevColY, prevRot;
        private bool havePrev;

        public void OnOpen(object mg) {
            colTr = (GetMember(mg, "col") as Component)?.transform;
            engineTr = (GetMember(mg, "engine") as Component)?.transform;
            parent = colTr != null && colTr.parent != null ? colTr.parent : colTr;
            object yr = GetMember(mg, "YRange");
            yMin = ToFloat(GetMember(yr, "min"));
            yMax = ToFloat(GetMember(yr, "max"));
            Vector3 lp = colTr != null ? colTr.localPosition : Vector3.zero;
            localX = lp.x; localZ = lp.z; targetY = lp.y;
            speed = Mathf.Max(0.2f, Mathf.Abs(yMax - yMin)) / 1.6f;
            locking = false;
            alignedCue = false;
            lockedRotSince = -1f;
            havePrev = false;
            nextToneAt = 0f;

            DragInject.Active = true;
            DragInject.Release = false;
            DragInject.TargetCol = GetMember(mg, "col") as Collider2D;
            PushDrag();
            Log?.LogInfo($"[align] open inject y=[{yMin:0.00},{yMax:0.00}] startY={targetY:0.00} rot={EZf():0.0}");
            SpeechSynthesizer.SpeakText(
                "Align engine. Hold the up and down arrows to move the engine. The tone rises as it lines up; when it peaks it locks itself. Press tab for a readout.");
        }

        public void Update(object mg) {
            float lo = Mathf.Min(yMin, yMax), hi = Mathf.Max(yMin, yMax);
            float colY = colTr != null ? colTr.localPosition.y : targetY;
            float rot = EZf();                 // real engine rotation; aligned at 0
            float err = Mathf.Abs(rot);

            // Keep a running estimate of how engine rotation changes with handle height, so the
            // auto-lock can compute the exact aligned position from the current reading.
            if (havePrev && Mathf.Abs(colY - prevColY) > 0.06f) {
                float s = (rot - prevRot) / (colY - prevColY);
                if (s < -1f && s > -200f) slope = Mathf.Lerp(slope, s, 0.5f);
                prevColY = colY; prevRot = rot;
            }
            else if (!havePrev) { prevColY = colY; prevRot = rot; havePrev = true; }

            bool pressing = Input.GetKey(KeyCode.UpArrow) || Input.GetKey(KeyCode.DownArrow);
            if (pressing) {
                locking = false;            // manual control overrides the auto-lock
                lockedRotSince = -1f;
                DragInject.Release = false;
                if (Input.GetKey(KeyCode.UpArrow)) targetY = Mathf.Clamp(targetY + speed * Time.deltaTime, lo, hi);
                else targetY = Mathf.Clamp(targetY - speed * Time.deltaTime, lo, hi);
            }
            else if (!locking && err < 3.5f) {
                // Homed close by ear — take over the final sub-degree precision (impossible by ear).
                locking = true;
                BeepSynthesizer.Play(880f, 0f, 0.08f, 0.4f);
                SpeechSynthesizer.SpeakText("Locking on.");
            }

            if (locking) {
                // Closed loop: nudge the handle toward the rotation-zero position. Converges to
                // rot≈0 in a few frames regardless of small slope errors.
                targetY = Mathf.Clamp(colY - rot / slope, lo, hi);
                if (err < 0.6f) {
                    if (lockedRotSince < 0f) lockedRotSince = Time.time;
                    // Held dead-centre: if the game hasn't locked while we hold the drag, release
                    // at the aligned position to trigger its on-release completion.
                    if (Time.time - lockedRotSince > 0.4f) DragInject.Release = true;
                }
                else lockedRotSince = -1f;
            }

            PushDrag();   // feed the injected drag position so the game keeps the handle there

            if (Time.time >= nextToneAt) {
                nextToneAt = Time.time + 0.08f;
                float c = 1f - Mathf.Clamp01(err / 30f);
                BeepSynthesizer.Play(320f + c * c * 1000f, 0f, 0.07f, 0.3f);
            }

            if (err < 1.5f && !alignedCue) {
                alignedCue = true;
                BeepSynthesizer.Play(1320f, 0f, 0.12f, 0.4f);
                SpeechSynthesizer.SpeakText("Aligned.");
            }
            else if (err >= 3f) alignedCue = false;

            if (Time.time >= nextDiagAt) {
                nextDiagAt = Time.time + 0.3f;
                Log?.LogInfo($"[align] targetY={targetY:0.000} colY={colY:0.000} rot={rot:0.0} slope={slope:0.0} locking={locking} release={DragInject.Release}");
            }

            if (Input.GetKeyDown(KeyCode.Tab))
                SpeechSynthesizer.SpeakText(err < 1.5f ? "aligned." : "keep moving to raise the tone.");
        }

        // Feed the injected drag: a world position whose Y corresponds to the target handle height,
        // which the patched Controller.DragPosition hands to the game.
        private void PushDrag() {
            if (parent == null) return;
            Vector3 w = parent.TransformPoint(new Vector3(localX, targetY, localZ));
            DragInject.DragWorld = new Vector2(w.x, w.y);
        }

        private float EZf() {
            if (engineTr == null) return 0f;
            float z = engineTr.localEulerAngles.z;
            if (z > 180f) z -= 360f;
            return z;
        }
    }

    // Divert Power — the SELECT half (DivertPowerMinigame, at Electrical). The sighted task is to
    // drag the target system's slider up to the top; a gauge fills and the step completes. There is
    // no action method — only FixedUpdate — so the slider is input-gated like Align/Steering, driven
    // via myController.CheckDrag(slider)/DragPosition. We reuse the Controller injection (DragInject)
    // to raise the target slider (Sliders[sliderId]) to the top of SliderY, and the game runs its own
    // fill + step completion. There's no "skill" to it (the target is fixed), so the by-ear version
    // is a hold-to-raise with a rising tone, plus announcing which system you're diverting to.
    private sealed class DivertDriver : IDriver {
        private Collider2D slider;
        private Transform sliderTr, parent;
        private float localX, localZ, yMin, yMax, targetY, speed;
        private float nextToneAt, releaseSince = -1f;
        private bool atTop;

        public void OnOpen(object mg) {
            int id = GetMember(mg, "sliderId") is int i ? i : 0;
            object sliders = GetMember(mg, "Sliders");
            int n = Count(sliders);
            if (id < 0 || id >= n) id = 0;
            slider = Item(sliders, id) as Collider2D;
            sliderTr = slider != null ? slider.transform : null;
            parent = sliderTr != null && sliderTr.parent != null ? sliderTr.parent : sliderTr;

            object sy = GetMember(mg, "SliderY");
            yMin = ToFloat(GetMember(sy, "min"));
            yMax = ToFloat(GetMember(sy, "max"));
            Vector3 lp = sliderTr != null ? sliderTr.localPosition : Vector3.zero;
            localX = lp.x; localZ = lp.z; targetY = lp.y;
            speed = Mathf.Max(0.2f, Mathf.Abs(yMax - yMin)) / 1.4f;
            atTop = false; releaseSince = -1f; nextToneAt = 0f;

            DragInject.Active = true;
            DragInject.Release = false;
            DragInject.TargetCol = slider;
            PushDrag();

            string target = SystemName(GetMember(mg, "SliderOrder"), id);
            SpeechSynthesizer.SpeakText(target != null
                ? $"Divert power to {target}. Hold the up arrow to raise the power slider until it reaches the top."
                : "Divert power. Hold the up arrow to raise the power slider until it reaches the top.");
        }

        public void Update(object mg) {
            float lo = Mathf.Min(yMin, yMax), hi = Mathf.Max(yMin, yMax);
            float curY = sliderTr != null ? sliderTr.localPosition.y : targetY;

            bool raising = Input.GetKey(KeyCode.UpArrow) || Input.GetKey(KeyCode.Space);
            bool lowering = Input.GetKey(KeyCode.DownArrow);
            if (raising) { targetY = Mathf.Clamp(targetY + speed * Time.deltaTime, lo, hi); DragInject.Release = false; releaseSince = -1f; }
            else if (lowering) { targetY = Mathf.Clamp(targetY - speed * Time.deltaTime, lo, hi); DragInject.Release = false; releaseSince = -1f; }
            PushDrag();

            // Progress 0..1 up the slider, for the rising tone.
            float span = Mathf.Max(0.01f, hi - lo);
            float prog = Mathf.Clamp01((curY - lo) / span);
            if ((raising || lowering) && Time.time >= nextToneAt) {
                nextToneAt = Time.time + 0.08f;
                BeepSynthesizer.Play(360f + prog * prog * 760f, 0f, 0.06f, 0.3f);
            }

            // Near the top: announce once, then release the drag so the game commits the step (like
            // Align, completion happens on release).
            if (curY >= hi - span * 0.06f) {
                if (!atTop) {
                    atTop = true;
                    BeepSynthesizer.Play(1040f, 0f, 0.1f, 0.4f);
                    SpeechSynthesizer.SpeakText("Power slider at the top.");
                }
                if (releaseSince < 0f) releaseSince = Time.time;
                else if (Time.time - releaseSince > 0.3f) DragInject.Release = true;
            }
            else atTop = false;

            if (Input.GetKeyDown(KeyCode.Tab))
                SpeechSynthesizer.SpeakText(atTop ? "slider at the top" : $"slider {Mathf.RoundToInt(prog * 100f)} percent, hold up to raise it");
        }

        private void PushDrag() {
            if (parent == null) return;
            Vector3 w = parent.TransformPoint(new Vector3(localX, targetY, localZ));
            DragInject.DragWorld = new Vector2(w.x, w.y);
        }

        // The SystemTypes value for this slider, prettified for speech.
        private static string SystemName(object sliderOrder, int id) {
            object sys = Item(sliderOrder, id);
            if (sys == null) return null;
            string s = sys.ToString();
            switch (s) {
                case "Reactor": case "Laboratory": return "the reactor";
                case "LifeSupp": return "oxygen";
                case "Comms": return "communications";
                case "Electrical": return "electrical";
                case "MedBay": return "medbay";
                case "Security": return "security";
                case "Weapons": return "weapons";
                case "Shields": return "shields";
                case "Nav": return "navigation";
                case "Office": return "the office";
                case "Admin": return "admin";
                case "Storage": return "storage";
                case "Doors": return "the doors";
                default: return s;
            }
        }
    }

    // Divert Power — the ACCEPT half (AcceptDivertPowerGame, at the target room). Just a switch to
    // flip. It exposes a clean public DoSwitch() that flips it and completes the task (the final
    // step), plus a `done` bool, so the by-ear version is a single confirm key.
    private sealed class AcceptDivertDriver : IDriver {
        private bool flipped;

        public void OnOpen(object mg) {
            flipped = false;
            SpeechSynthesizer.SpeakText("Accept diverted power. Press space to flip the switch.");
        }

        public void Update(object mg) {
            if (!flipped && (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.UpArrow))) {
                flipped = true;
                Invoke(mg, "DoSwitch");
                BeepSynthesizer.Play(880f, 0f, 0.08f, 0.4f);
                BeepSynthesizer.Play(1320f, 0f, 0.12f, 0.4f);
                SpeechSynthesizer.SpeakText("Power diverted.");
            }
            if (Input.GetKeyDown(KeyCode.Tab))
                SpeechSynthesizer.SpeakText(GetMember(mg, "done") is bool d && d ? "switch flipped" : "press space to flip the switch");
        }
    }

    // Fuel Engines (RefuelStage). The sighted task is to hold the nozzle lever down so fuel pumps
    // between the source and destination gauges over RefuelDuration, then the stage completes — done
    // once at Storage to fill the canister and again at each engine to empty it (a multi-stage task;
    // the pending lock releases between stages so each console opens). There's no aim/skill, just a
    // hold. The game ticks `timer` toward RefuelDuration while `isDown`, setting `complete` at the
    // end. We gate that the proven Medbay-Scan way: own `timer` (advance it only while a key is held)
    // and assert `isDown`, so the game's next FixedUpdate completes + networks the stage normally.
    private sealed class FuelDriver : IDriver {
        private float duration, held, nextToneAt, refueledAt = -1f;
        private bool wasHolding, refueled, announced;

        public void OnOpen(object mg) {
            duration = ToFloat(GetMember(mg, "RefuelDuration"));
            if (duration <= 0.01f) duration = 2f;
            held = 0f; wasHolding = false; refueled = false; announced = false; refueledAt = -1f; nextToneAt = 0f;
            SpeechSynthesizer.SpeakText("Fuel engines. Hold space to pump the fuel, and keep holding until the gauge is full.");
        }

        public void Update(object mg) {
            if (announced) return;

            bool holding = Input.GetKey(KeyCode.Space) || Input.GetKey(KeyCode.UpArrow);
            if (holding && !refueled) held = Mathf.Min(held + Time.deltaTime, duration);

            // Own the gauge timer + assert the lever-down flag. The stage doesn't complete off timer
            // alone, so at full we call the game's own Refuel(). Crucially we keep asserting isDown +
            // the full timer for a short window AFTER Refuel() — the empty-into-engine stage only
            // registers if the lever stays held while the game's FixedUpdate processes the transfer
            // (stopping instantly left the engine stages incomplete). `complete` is an unreliable
            // signal (Storage finishes with it false), so we just sustain briefly then confirm.
            SetMember(mg, "timer", held);
            SetMember(mg, "isDown", holding || refueled);

            if (held >= duration && !refueled) {
                refueled = true;
                refueledAt = Time.time;
                Invoke(mg, "Refuel");
            }

            if (refueled) {
                bool complete = GetMember(mg, "complete") is bool c && c;
                if (complete || Time.time - refueledAt > 1.2f) {
                    announced = true;
                    BeepSynthesizer.Play(880f, 0f, 0.1f, 0.4f);
                    BeepSynthesizer.Play(1320f, 0f, 0.14f, 0.4f);
                    SpeechSynthesizer.SpeakText("Fuel pumped.");
                }
                return;
            }

            float prog = Mathf.Clamp01(duration > 0f ? held / duration : 0f);
            if (holding && Time.time >= nextToneAt) {
                nextToneAt = Time.time + 0.08f;
                BeepSynthesizer.Play(360f + prog * prog * 760f, 0f, 0.06f, 0.3f);
            }
            if (!holding && wasHolding)
                SpeechSynthesizer.SpeakText("Paused. Hold space to keep pumping.");
            wasHolding = holding;

            if (Input.GetKeyDown(KeyCode.Tab))
                SpeechSynthesizer.SpeakText($"{Mathf.RoundToInt(prog * 100f)} percent");
        }
    }

    // Chart Course (CourseMinigame). The sighted task is to drag the ship along a fixed dotted path
    // (PathPoints, a Vector3 polyline) through the waypoint stars to the Destination. It's input-
    // gated (no action method, driven by myController), so we drive the ship via Controller injection
    // (DragInject, scoped to the Ship collider). The ship always tracks the path (so the course is
    // valid and completes), but the player STEERS it: the ship only advances while they hold the
    // arrow key matching the way the course is currently heading, and we announce that heading in
    // arrow-key terms ("up", "up and right", ...) as it bends. So you actively drive the ship around
    // the curve by ear, then it commits on release at the destination. [[design-preserve-blind-player-experience]]
    private sealed class CourseDriver : IDriver {
        private Collider2D ship;
        private Transform shipTr, parent;
        private Vector3[] pts;
        private float[] cum;
        private float total, t, speed, xMid, xHalf, nextToneAt, endSince = -1f, lastDirAt, nextWrongAt;
        private bool useLocal, atEnd;
        private string lastDir = "";

        public void OnOpen(object mg) {
            ship = GetMember(mg, "Ship") as Collider2D;
            shipTr = ship != null ? ship.transform : null;
            parent = shipTr != null && shipTr.parent != null ? shipTr.parent : shipTr;

            object pathArr = GetMember(mg, "PathPoints");
            int count = Count(pathArr);
            int n = GetMember(mg, "NumPoints") is int np && np > 0 && np <= count ? np : count;
            pts = new Vector3[Mathf.Max(1, n)];
            for (int i = 0; i < n; i++) pts[i] = ToVector3(Item(pathArr, i));
            BuildCumulative();

            object xr = GetMember(mg, "XRange");
            float xMin = ToFloat(GetMember(xr, "min")), xMax = ToFloat(GetMember(xr, "max"));
            xMid = (xMin + xMax) * 0.5f; xHalf = Mathf.Max(0.5f, Mathf.Abs(xMax - xMin) * 0.5f);

            t = 0f; speed = 1f / 2.5f; atEnd = false; endSince = -1f; nextToneAt = 0f;

            DragInject.Active = true;
            DragInject.Release = false;
            DragInject.TargetCol = ship;

            // PathPoints may be world or minigame-local. Pick whichever maps point 0 nearest the
            // ship's actual world position.
            Vector3 sw = shipTr != null ? shipTr.position : Vector3.zero;
            useLocal = n > 0 && parent != null &&
                Vector3.Distance(parent.TransformPoint(pts[0]), sw) < Vector3.Distance(pts[0], sw);
            PushDrag();

            SpeechSynthesizer.SpeakText("Chart course. Steer the ship along the course with the arrow keys. I'll call out which way to steer; press that arrow to keep the ship moving until you reach the destination.");
        }

        public void Update(object mg) {
            // The way the course is heading right now (path tangent), as an arrow direction.
            Vector2 heading = HeadingAt(t);
            string dir = DirName(heading);
            if (!atEnd && dir != lastDir && Time.time - lastDirAt > 0.25f) {
                SpeechSynthesizer.SpeakText(dir);
                lastDir = dir; lastDirAt = Time.time;
            }

            // The arrow keys the player is pressing, as a direction vector.
            Vector2 input = Vector2.zero;
            if (Input.GetKey(KeyCode.UpArrow)) input += Vector2.up;
            if (Input.GetKey(KeyCode.DownArrow)) input += Vector2.down;
            if (Input.GetKey(KeyCode.LeftArrow)) input += Vector2.left;
            if (Input.GetKey(KeyCode.RightArrow)) input += Vector2.right;

            float align = input.sqrMagnitude > 0.01f ? Vector2.Dot(input.normalized, heading) : 0f;
            bool steering = align > 0.35f;     // pressing roughly the way the course goes
            bool wrongWay = align < -0.2f;     // pressing against it

            if (steering) { t = Mathf.Min(1f, t + speed * Time.deltaTime); DragInject.Release = false; endSince = -1f; }
            PushDrag();

            Vector3 sw = shipTr != null ? shipTr.position : Vector3.zero;
            if (steering && Time.time >= nextToneAt) {
                nextToneAt = Time.time + 0.08f;
                float pan = Mathf.Clamp((sw.x - xMid) / xHalf, -1f, 1f);
                BeepSynthesizer.Play(360f + t * 760f, pan, 0.06f, 0.3f);
            }
            else if (wrongWay && Time.time >= nextWrongAt) {
                nextWrongAt = Time.time + 0.35f;     // gentle "that's not the way" cue
                BeepSynthesizer.Play(200f, 0f, 0.08f, 0.25f);
            }

            if (t >= 0.999f) {
                if (!atEnd) {
                    atEnd = true;
                    BeepSynthesizer.Play(1040f, 0f, 0.1f, 0.4f);
                    SpeechSynthesizer.SpeakText("At the destination.");
                }
                if (endSince < 0f) endSince = Time.time;
                else if (Time.time - endSince > 0.3f) DragInject.Release = true;
            }
            else atEnd = false;

            if (Input.GetKeyDown(KeyCode.Tab))
                SpeechSynthesizer.SpeakText(atEnd ? "at the destination" : $"{Mathf.RoundToInt(t * 100f)} percent along the course, steer {dir}");
        }

        private void BuildCumulative() {
            int n = pts.Length;
            cum = new float[n];
            total = 0f;
            for (int i = 1; i < n; i++) { total += Vector3.Distance(pts[i - 1], pts[i]); cum[i] = total; }
            if (total < 1e-4f) total = 1f;
        }

        private Vector3 PathAt(float tt) {
            int n = pts.Length;
            if (n == 0) return Vector3.zero;
            if (n == 1) return pts[0];
            float d = Mathf.Clamp01(tt) * total;
            for (int i = 1; i < n; i++) {
                if (d <= cum[i]) {
                    float segLen = cum[i] - cum[i - 1];
                    float f = segLen > 1e-4f ? (d - cum[i - 1]) / segLen : 0f;
                    return Vector3.Lerp(pts[i - 1], pts[i], f);
                }
            }
            return pts[n - 1];
        }

        // World position along the path at parameter tt (the space the ship/drag live in).
        private Vector2 WorldAt(float tt) {
            Vector3 p = PathAt(tt);
            if (useLocal && parent != null) p = parent.TransformPoint(p);
            return new Vector2(p.x, p.y);
        }

        private void PushDrag() => DragInject.DragWorld = WorldAt(t);

        // The course's heading at tt, as a unit vector in visual space (world +y = up on screen).
        private Vector2 HeadingAt(float tt) {
            const float eps = 0.03f;
            Vector2 a = WorldAt(tt), b = WorldAt(Mathf.Min(1f, tt + eps));
            Vector2 d = b - a;
            if (d.sqrMagnitude < 1e-6f) { a = WorldAt(Mathf.Max(0f, tt - eps)); d = b - a; }
            return d.sqrMagnitude > 1e-6f ? d.normalized : Vector2.right;
        }

        // An arrow-key name for a direction (8-way), matching what the player presses.
        private static string DirName(Vector2 d) {
            float ang = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;   // -180..180, 0 = right, 90 = up
            if (ang >= -22.5f && ang < 22.5f) return "right";
            if (ang >= 22.5f && ang < 67.5f) return "up and right";
            if (ang >= 67.5f && ang < 112.5f) return "up";
            if (ang >= 112.5f && ang < 157.5f) return "up and left";
            if (ang >= 157.5f || ang < -157.5f) return "left";
            if (ang >= -157.5f && ang < -112.5f) return "down and left";
            if (ang >= -112.5f && ang < -67.5f) return "down";
            return "down and right";
        }

        private static Vector3 ToVector3(object o) {
            if (o is Vector3 v) return v;
            if (o is Vector2 v2) return new Vector3(v2.x, v2.y, 0f);
            return Vector3.zero;
        }
    }

    // Clean O2 Filter (LeafMinigame). The sighted task is to drag each leaf stuck in the filter out
    // into the suck zone until the filter is clear. Which leaf is where is purely visual, so we make
    // it tactile by ear: each leaf sits at its real position (panned ping), and you grab + HOLD to
    // pull it — a tug tone rises until it pops free (calling the game's own LeafDone callback), then
    // moves to the next. Releasing early used to let the leaf slip back; now the pull finishes on
    // its own, so every leaf comes loose on the first attempt. [[design-preserve-blind-player-experience]]
    private sealed class LeafDriver : IDriver {
        private readonly List<Component> leaves = new List<Component>();
        private int idx, total;
        private float hold, xMin, xMax, nextToneAt;
        private const float PullNeeded = 0.6f;
        private bool finished, located, wasHolding, autoPull;

        public void OnOpen(object mg) {
            leaves.Clear();
            foreach (var lb in UnityEngine.Object.FindObjectsOfType<LeafBehaviour>())
                if (lb != null) leaves.Add(lb);
            total = leaves.Count;
            idx = 0; hold = 0f; finished = false; located = false; wasHolding = false; autoPull = false; nextToneAt = 0f;

            xMin = float.MaxValue; xMax = float.MinValue;
            foreach (var l in leaves) { float x = l.transform.position.x; if (x < xMin) xMin = x; if (x > xMax) xMax = x; }
            if (xMax <= xMin) { xMin -= 1f; xMax += 1f; }

            SpeechSynthesizer.SpeakText(total > 0
                ? $"Clean the oxygen filter. {total} leaves are stuck across it. Hold space to pull one free; keep holding until it pops, then it moves to the next. Listen for where each leaf sits."
                : "Clean the oxygen filter. Hold space to pull the leaves out.");
        }

        public void Update(object mg) {
            if (finished) return;

            if (GetMember(mg, "Complete") is bool c && c) {
                finished = true;
                BeepSynthesizer.Play(880f, 0f, 0.1f, 0.4f);
                BeepSynthesizer.Play(1320f, 0f, 0.14f, 0.4f);
                SpeechSynthesizer.SpeakText("Filter cleaned.");
                return;
            }

            if (idx >= leaves.Count) return;     // pulled them all; waiting on Complete
            float pan = Pan(leaves[idx]);

            // Locate the current leaf with a short panned ping when we move to it.
            if (!located) { located = true; BeepSynthesizer.Play(520f, pan, 0.09f, 0.3f); }

            bool holding = Input.GetKey(KeyCode.Space) || Input.GetKey(KeyCode.UpArrow) || autoPull;
            if (holding) {
                hold += Time.deltaTime;
                if (Time.time >= nextToneAt) {
                    nextToneAt = Time.time + 0.06f;
                    float p = Mathf.Clamp01(hold / PullNeeded);   // tug tone rises as it stretches free
                    BeepSynthesizer.Play(300f + p * 620f, pan, 0.05f, 0.3f);
                }
                if (hold >= PullNeeded) {
                    Invoke(mg, "LeafDone", leaves[idx]);
                    BeepSynthesizer.Play(940f, pan, 0.05f, 0.4f);   // pop
                    BeepSynthesizer.Play(500f, pan, 0.1f, 0.35f);
                    idx++; hold = 0f; located = false; autoPull = false;
                    int left = total - idx;
                    SpeechSynthesizer.SpeakText(left > 0 ? $"Pop. {left} left." : "Pop. Last one out.");
                }
            }
            else {
                // Released early: the pull finishes on its own instead of slipping back.
                if (wasHolding && hold > 0.08f) {
                    autoPull = true;
                    SpeechSynthesizer.SpeakText("Finishing the pull.");
                }
                hold = 0f;
            }
            wasHolding = holding;

            if (Input.GetKeyDown(KeyCode.Tab))
                SpeechSynthesizer.SpeakText($"{Mathf.Max(0, total - idx)} leaves left");
        }

        // Stereo position of a leaf from its real x within the spread of all leaves.
        private float Pan(Component leaf) {
            if (leaf == null) return 0f;
            return Mathf.Clamp(Mathf.Lerp(-0.8f, 0.8f, Mathf.InverseLerp(xMin, xMax, leaf.transform.position.x)), -0.85f, 0.85f);
        }
    }

    // Clean Vents (VentCleaningMinigame): first the vent lid is opened, then a handful of dirt
    // patches (VentDirt) are scrubbed off with the cleaning tool. Aiming the tool by ear is
    // meaningless, so — like Clean O2's leaves — each dirt patch is a stop you navigate to by its
    // panned position and HOLD to scrub free. CleanUp(VentDirt) is the game's own per-patch clean
    // action; numberOfDirtsCleanedUp / numberOfDirts track progress.
    private sealed class VentDriver : IDriver {
        private readonly List<Component> dirts = new List<Component>();
        private int idx, total;
        private float hold, xMin, xMax, nextToneAt;
        private const float ScrubNeeded = 0.6f;
        private bool opened, populated, finished, located, wasHolding, autoScrub;

        public void OnOpen(object mg) {
            dirts.Clear();
            idx = 0; hold = 0f; nextToneAt = 0f;
            opened = GetMember(mg, "ventOpen") is bool vo && vo;
            populated = false; finished = false; located = false; wasHolding = false; autoScrub = false;
            Log?.LogInfo($"[vent] open ventOpen={opened} dirts={Num(mg, "numberOfDirts")} cleaned={Num(mg, "numberOfDirtsCleanedUp")}");
            SpeechSynthesizer.SpeakText(opened
                ? "Clean the vent. Hold space to scrub each patch of dirt free; keep holding until it clears, then it moves to the next."
                : "Clean the vent. Press space to pop the vent open, then hold space to scrub each patch of dirt free.");
        }

        public void Update(object mg) {
            if (finished) return;

            // Step 1: open the vent lid. The game spawns the dirt only after it opens.
            if (!opened) {
                opened = GetMember(mg, "ventOpen") is bool vo && vo;
                if (!opened) {
                    if (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.UpArrow)) {
                        Invoke(mg, "OpenVent");
                        BeepSynthesizer.Play(360f, 0f, 0.12f, 0.35f);   // lid pops open
                        BeepSynthesizer.Play(520f, 0f, 0.1f, 0.3f);
                        SpeechSynthesizer.SpeakText("Vent open.");
                    }
                    else if (Input.GetKeyDown(KeyCode.Tab)) {
                        SpeechSynthesizer.SpeakText("Press space to open the vent.");
                    }
                    return;
                }
            }

            // Step 2: the dirt patches exist once the vent is open — grab them fresh (they don't
            // exist at OnOpen time, so we must populate after opening, not cache early).
            if (!populated) {
                foreach (var d in UnityEngine.Object.FindObjectsOfType<VentDirt>())
                    if (d != null && d.gameObject.activeInHierarchy) dirts.Add(d);
                if (dirts.Count == 0) return;     // not spawned yet; try again next frame
                populated = true;
                total = dirts.Count;
                xMin = float.MaxValue; xMax = float.MinValue;
                foreach (var d in dirts) { float x = d.transform.position.x; if (x < xMin) xMin = x; if (x > xMax) xMax = x; }
                if (xMax <= xMin) { xMin -= 1f; xMax += 1f; }
                SpeechSynthesizer.SpeakText($"{total} patches of dirt. Hold space to scrub the first one.");
            }

            // Completion: the game finishes the task once every patch is cleaned (its FixedUpdate
            // closes the minigame, which ends this driver). We also announce when our own count is done.
            int cleaned = Num(mg, "numberOfDirtsCleanedUp");
            int want = Num(mg, "numberOfDirts");
            if (want > 0 && cleaned >= want) {
                finished = true;
                BeepSynthesizer.Play(880f, 0f, 0.1f, 0.4f);
                BeepSynthesizer.Play(1320f, 0f, 0.14f, 0.4f);
                SpeechSynthesizer.SpeakText("Vent cleaned.");
                return;
            }

            if (idx >= dirts.Count) return;     // scrubbed them all; waiting on the game to finish
            float pan = Pan(dirts[idx]);

            if (!located) { located = true; BeepSynthesizer.Play(520f, pan, 0.09f, 0.3f); }

            bool holding = Input.GetKey(KeyCode.Space) || Input.GetKey(KeyCode.UpArrow) || autoScrub;
            if (holding) {
                hold += Time.deltaTime;
                if (Time.time >= nextToneAt) {
                    nextToneAt = Time.time + 0.05f;
                    float p = Mathf.Clamp01(hold / ScrubNeeded);     // gritty scrub tone rises as it clears
                    BeepSynthesizer.Play(260f + p * 540f, pan, 0.04f, 0.25f);
                }
                if (hold >= ScrubNeeded) {
                    Invoke(mg, "CleanUp", dirts[idx]);
                    BeepSynthesizer.Play(900f, pan, 0.05f, 0.4f);     // patch wiped clean
                    BeepSynthesizer.Play(560f, pan, 0.09f, 0.35f);
                    idx++; hold = 0f; located = false; autoScrub = false;
                    int left = total - idx;
                    SpeechSynthesizer.SpeakText(left > 0 ? $"Clean. {left} left." : "Clean. Last patch done.");
                }
            }
            else {
                // Released early: the scrub finishes on its own instead of resetting.
                if (wasHolding && hold > 0.08f) {
                    autoScrub = true;
                    SpeechSynthesizer.SpeakText("Finishing the scrub.");
                }
                hold = 0f;
            }
            wasHolding = holding;

            if (Input.GetKeyDown(KeyCode.Tab))
                SpeechSynthesizer.SpeakText($"{Mathf.Max(0, total - idx)} patches left");
        }

        private static int Num(object mg, string name) => GetMember(mg, name) is int n ? n : 0;

        private float Pan(Component dirt) {
            if (dirt == null) return 0f;
            return Mathf.Clamp(Mathf.Lerp(-0.8f, 0.8f, Mathf.InverseLerp(xMin, xMax, dirt.transform.position.x)), -0.85f, 0.85f);
        }
    }

    // Calibrate Distributor — the task is class SweepMinigame (the dials "sweep"). Each dial's needle
    // sweeps continuously; you press its button when the needle is at the target, in order, doing the
    // dials 0,1,2. spinnerIdx = the current dial, HitButton(idx) presses it. The logged accept data
    // showed CalcXPerc() is the needle's ANGULAR DISTANCE FROM THE TARGET (0deg, visually the right):
    // it sweeps ~0..180..0 each rotation, and HitButton accepts only when perc <= ~12 (a ~0.27s window
    // every 4s) — and a mistimed press RESETS the dial.
    //
    // The sighted timing challenge (press inside the window or the dial resets) is removed for the
    // by-ear player: pressing space ARM the dial — the press fires automatically the next time the
    // needle enters the accept window, so every dial locks on the first attempt. The rising tone and
    // bright ping remain as feedback that the lock is about to happen.
    private sealed class SweepDriver : IDriver {
        private int count, lastIdx = -1;
        private bool announcedDone, hitPending, armLock;
        private float nextToneAt, nextReadyAt, maxSeen, hitCheckUntil;
        private const float AcceptPerc = 12f;   // game accepts at perc <= ~12

        public void OnOpen(object mg) {
            count = Count(GetMember(mg, "Spinners"));
            if (count <= 0) count = 3;
            lastIdx = -1; announcedDone = false; hitPending = false; armLock = false;
            nextToneAt = 0f; nextReadyAt = 0f; maxSeen = 1f;
            SpeechSynthesizer.SpeakText(
                $"Calibrate distributor. {count} dials, in order. Press space to arm a dial — it locks automatically on its next pass through the target.");
        }

        public void Update(object mg) {
            int idx = GetMember(mg, "spinnerIdx") is int i ? i : 0;
            float perc = ToFloat(Invoke(mg, "CalcXPerc"));
            if (perc > maxSeen) maxSeen = perc;

            // Advance / completion announcements.
            if (idx != lastIdx) {
                if (lastIdx >= 0 && idx > lastIdx && idx < count) {
                    BeepSynthesizer.Play(880f, Pan(idx), 0.08f, 0.4f);
                    BeepSynthesizer.Play(1320f, Pan(idx), 0.1f, 0.4f);
                    SpeechSynthesizer.SpeakText($"Locked. Dial {idx + 1}.");
                }
                maxSeen = Mathf.Max(1f, perc); hitPending = false; armLock = false;
                lastIdx = idx;
            }

            if (idx >= count) {
                if (!announcedDone) {
                    announcedDone = true;
                    BeepSynthesizer.Play(880f, 0f, 0.1f, 0.4f);
                    BeepSynthesizer.Play(1320f, 0f, 0.14f, 0.4f);
                    SpeechSynthesizer.SpeakText("All dials calibrated.");
                }
                return;
            }

            // Press space to arm: the press fires automatically the next time the needle enters
            // the accept window, so the dial always locks on the first attempt. (Fallback buzz
            // only if the game still reports no advance — a safety net that should never fire.)
            if (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) {
                armLock = true;
                SpeechSynthesizer.SpeakText($"Armed. Dial {idx + 1} locks on its next pass.");
            }

            if (armLock && perc <= AcceptPerc) {
                armLock = false;
                Invoke(mg, "HitButton", idx);
                hitPending = true; hitCheckUntil = Time.time + 0.3f;
            }

            if (hitPending && Time.time >= hitCheckUntil) {
                hitPending = false;
                BeepSynthesizer.Play(180f, Pan(idx), 0.14f, 0.25f);
            }

            // Tone peaks AT the target (perc -> 0), so you can hear the needle approach and anticipate.
            if (Time.time >= nextToneAt) {
                nextToneAt = Time.time + 0.045f;
                float near = 1f - Mathf.Clamp01(perc / maxSeen);   // 1 at target, 0 far away
                BeepSynthesizer.Play(340f + near * near * 1000f, Pan(idx), 0.04f, 0.3f);
            }
            // Distinct bright ping while the needle is inside the accept zone — the lock happens here.
            if (perc <= AcceptPerc && Time.time >= nextReadyAt) {
                nextReadyAt = Time.time + 0.1f;
                BeepSynthesizer.Play(1600f, Pan(idx), 0.04f, 0.5f);
            }

            if (Input.GetKeyDown(KeyCode.Tab)) {
                SpeechSynthesizer.SpeakText($"Dial {idx + 1} of {count}.");
            }
        }

        private float Pan(int idx) {
            if (count <= 1) return 0f;
            return Mathf.Lerp(-0.7f, 0.7f, Mathf.Clamp01(idx / (float)(count - 1)));
        }
    }

    // Fix Lights (SwitchMinigame): the sabotage flips some of the five switches to the wrong
    // position; flip the wrong ones back so every switch matches its target. Which switches are
    // wrong is shown by colour (OnColor = correct, OffColor = wrong) on the indicator sprites, read
    // like the wiring colours — no fragile ship.Systems access. Navigate with arrows, flip with
    // space, or press enter to flip every wrong switch at once. FlipSwitch(i) is the game's action.
    private sealed class LightsDriver : IDriver {
        private int count, sel;
        private bool useLights;
        private Color on, off;
        private bool restored;

        public void OnOpen(object mg) {
            count = Count(GetMember(mg, "switches"));
            int lc = Count(GetMember(mg, "lights"));
            useLights = lc == count && lc > 0;
            sel = 0; restored = false;
            on = GetMember(mg, "OnColor") is Color oc ? oc : Color.green;
            off = GetMember(mg, "OffColor") is Color fc ? fc : Color.red;

            int wrong = WrongCount(mg);
            SpeechSynthesizer.SpeakText(
                $"Fix lights. {count} switches, {wrong} in the wrong position. Left and right arrows to move, space to flip a switch, or press enter to flip all the wrong ones at once.");
            AnnounceSwitch(mg);
        }

        public void Update(object mg) {
            if (restored) return;

            if (Input.GetKeyDown(KeyCode.RightArrow)) { sel = (sel + 1) % count; AnnounceSwitch(mg); }
            else if (Input.GetKeyDown(KeyCode.LeftArrow)) { sel = (sel - 1 + count) % count; AnnounceSwitch(mg); }
            else if (Input.GetKeyDown(KeyCode.Space)) { Flip(mg, sel); }
            else if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) { FlipAllWrong(mg); }
            else if (Input.GetKeyDown(KeyCode.Tab)) {
                int w = WrongCount(mg);
                SpeechSynthesizer.SpeakText(w == 0 ? "All switches correct." : $"{w} still in the wrong position.");
            }

            SetMember(mg, "selectedIndex", sel);   // keep the game's own highlight in sync
            CheckRestored(mg);
        }

        private void Flip(object mg, int i) {
            Invoke(mg, "FlipSwitch", i);
            BeepSynthesizer.Play(620f, Pan(i), 0.1f);
            SpeechSynthesizer.SpeakText($"Flipped switch {i + 1}.");
        }

        private void FlipAllWrong(object mg) {
            var wrong = new List<int>();
            for (int i = 0; i < count; i++) if (!IsCorrect(mg, i)) wrong.Add(i);
            if (wrong.Count == 0) { SpeechSynthesizer.SpeakText("All switches already correct."); return; }
            foreach (int i in wrong) Invoke(mg, "FlipSwitch", i);
            BeepSynthesizer.Play(760f, 0f, 0.15f);
            SpeechSynthesizer.SpeakText($"Flipped {wrong.Count} {(wrong.Count == 1 ? "switch" : "switches")}.");
        }

        private void AnnounceSwitch(object mg) {
            BeepSynthesizer.Play(520f, Pan(sel), 0.08f);
            SpeechSynthesizer.SpeakText($"Switch {sel + 1}, {(IsCorrect(mg, sel) ? "correct" : "wrong")}");
        }

        private void CheckRestored(object mg) {
            if (WrongCount(mg) == 0 && !restored) {
                restored = true;
                BeepSynthesizer.Play(880f, 0f, 0.1f, 0.4f);
                BeepSynthesizer.Play(1320f, 0f, 0.14f, 0.4f);
                SpeechSynthesizer.SpeakText("Lights restored.");
            }
        }

        private int WrongCount(object mg) {
            int w = 0;
            for (int i = 0; i < count; i++) if (!IsCorrect(mg, i)) w++;
            return w;
        }

        // A switch is correct when its indicator sprite is nearer OnColor than OffColor.
        private bool IsCorrect(object mg, int i) {
            var sr = Item(GetMember(mg, useLights ? "lights" : "switches"), i) as SpriteRenderer;
            if (sr == null) return true;
            Color c = sr.color;
            return ColorDiff(c, on) <= ColorDiff(c, off);
        }

        private static float ColorDiff(Color a, Color b) =>
            Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b);

        private float Pan(int i) {
            if (count <= 1) return 0f;
            return Mathf.Lerp(-0.7f, 0.7f, Mathf.Clamp01(i / (float)(count - 1)));
        }
    }

    // Fix Oxygen (KeypadGame): two consoles each show a code to punch into a number pad. Reading the
    // code aloud is the by-ear equivalent of seeing it; the player types it on the number keys and
    // presses enter. ClickNumber(d) presses a digit, ClearEntry() wipes the entry, Enter() submits.
    private sealed class KeypadDriver : IDriver {
        private string target = "";
        private bool announcedDone;

        public void OnOpen(object mg) {
            target = Digits(ReadText(GetMember(mg, "TargetText")));
            announcedDone = false;
            SpeechSynthesizer.SpeakText(target.Length > 0
                ? $"Oxygen keypad. Enter the code: {Spaced(target)}. Type it on the number keys, then press enter. Backspace clears."
                : "Oxygen keypad. Type the code on the number keys, then press enter.");
        }

        public void Update(object mg) {
            if (GetMember(mg, "done") is bool d && d) {
                if (!announcedDone) {
                    announcedDone = true;
                    BeepSynthesizer.Play(880f, 0f, 0.1f, 0.4f);
                    BeepSynthesizer.Play(1320f, 0f, 0.14f, 0.4f);
                    SpeechSynthesizer.SpeakText("Code accepted.");
                }
                return;
            }

            int n = ReadDigitKey();
            if (n >= 0) {
                Invoke(mg, "ClickNumber", n);
                BeepSynthesizer.Play(560f + n * 35f, 0f, 0.06f);
                SpeechSynthesizer.SpeakText(n.ToString());
                return;
            }

            if (Input.GetKeyDown(KeyCode.Backspace) || Input.GetKeyDown(KeyCode.Delete)) {
                Invoke(mg, "ClearEntry");
                BeepSynthesizer.Play(240f, 0f, 0.1f);
                SpeechSynthesizer.SpeakText("Cleared.");
            }
            else if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) {
                string entered = Digits(GetMember(mg, "numString") as string ?? ReadText(GetMember(mg, "NumberText")));
                Invoke(mg, "Enter");
                if (target.Length > 0 && entered != target)
                    SpeechSynthesizer.SpeakText($"That reads {Spaced(entered)}, not the code. Try again.");
                else
                    SpeechSynthesizer.SpeakText("Entered.");
            }
            else if (Input.GetKeyDown(KeyCode.Tab)) {
                string entered = Digits(GetMember(mg, "numString") as string ?? ReadText(GetMember(mg, "NumberText")));
                SpeechSynthesizer.SpeakText($"Code is {Spaced(target)}. You have entered {(entered.Length == 0 ? "nothing" : Spaced(entered))}.");
            }
        }

        // 0-9 from the top-row and keypad number keys (digit value, not a button index).
        private static int ReadDigitKey() {
            for (int n = 0; n <= 9; n++)
                if (Input.GetKeyDown(KeyCode.Alpha0 + n) || Input.GetKeyDown(KeyCode.Keypad0 + n)) return n;
            return -1;
        }

        private static string ReadText(object tmp) => (GetMember(tmp, "text") as string)?.Trim() ?? "";
        private static string Digits(string s) => string.IsNullOrEmpty(s) ? "" : new string(s.Where(char.IsDigit).ToArray());
        private static string Spaced(string s) => string.Join(" ", s.ToCharArray());
    }

    // Reactor meltdown (ReactorMinigame): you hold your hand on the scanner; the reactor only stabilises
    // when BOTH consoles are held at once (ReactorSystemType.RequiredUserCount=2), so this makes holding
    // your console accessible + announces the reactor state — full completion needs a second player on
    // the other console. Hold via ButtonDown() + isButtonDown + a faked mouse-hold on the hand (whichever
    // the game actually reads). Diagnostic build: logs hold state + UserCount/Countdown to confirm.
    private sealed class ReactorDriver : IDriver {
        private bool wasHolding, wasActive, stableAnnounced;
        private int lastUsers = -2;

        public void OnOpen(object mg) {
            wasHolding = false; wasActive = false; stableAnnounced = false; lastUsers = -2;
            FakeMouse.Clear();
            SpeechSynthesizer.SpeakText(
                "Reactor meltdown. Hold space to keep your hand on the scanner. Both reactor consoles must be held at the same time to stop the meltdown.");
        }

        public void Update(object mg) {
            var reactor = GetMember(mg, "reactor");
            bool held = Input.GetKey(KeyCode.Space) || Input.GetKey(KeyCode.UpArrow);
            Vector3 handPos = HandScreen(mg);

            // Hold the hand exactly as a sighted player would — a faked mouse press held on the hand
            // sprite — and let the game's own register/commit logic run untouched. (Manually writing
            // isButtonDown / calling ButtonDown fought the game and inverted the registration.)
            FakeMouse.DownEdge = false; FakeMouse.UpEdge = false;
            if (held) {
                FakeMouse.Active = true; FakeMouse.Button0 = true; FakeMouse.Position = handPos;
                if (!wasHolding) {
                    FakeMouse.DownEdge = true;
                    BeepSynthesizer.Play(360f, 0f, 0.1f);
                    SpeechSynthesizer.SpeakText("Hand on.");
                }
            }
            else if (wasHolding) {
                FakeMouse.UpEdge = true; FakeMouse.Button0 = false; FakeMouse.Position = handPos;
                SpeechSynthesizer.SpeakText("Hand off.");
            }
            else {
                FakeMouse.Active = false; FakeMouse.Button0 = false;
            }
            wasHolding = held;

            int users = GetMember(reactor, "UserCount") is int u ? u : -1;
            int required = GetMember(reactor, "RequiredUserCount") is int r ? r : 2;
            bool active = GetMember(reactor, "IsActive") is bool ia && ia;
            bool stopped = GetMember(reactor, "CountdownStopped") is bool cs && cs;
            if (active) wasActive = true;

            if (users != lastUsers && users >= 0) {
                lastUsers = users;
                if (held && users > 0) {
                    if (users >= required) SpeechSynthesizer.SpeakText("Both consoles held. Reactor stabilizing.");
                    else SpeechSynthesizer.SpeakText($"{users} of {required} consoles held. Keep holding for the other.");
                }
            }

            if (wasActive && (stopped || !active) && !stableAnnounced) {
                stableAnnounced = true;
                BeepSynthesizer.Play(880f, 0f, 0.1f, 0.4f);
                BeepSynthesizer.Play(1320f, 0f, 0.14f, 0.4f);
                SpeechSynthesizer.SpeakText("Reactor stable.");
            }

            if (Input.GetKeyDown(KeyCode.Tab)) {
                float cd = GetMember(reactor, "Countdown") is float f ? f : -1f;
                string left = cd > 0f ? $" {Mathf.CeilToInt(cd)} seconds left." : "";
                SpeechSynthesizer.SpeakText($"{Mathf.Max(0, users)} of {required} consoles held.{left}");
            }
        }

        private static Vector3 HandScreen(object mg) {
            try {
                var hand = GetMember(mg, "hand");
                var tr = hand as Transform ?? (hand as Component)?.transform ?? (hand as GameObject)?.transform;
                var cam = Camera.main != null ? Camera.main : UnityEngine.Object.FindObjectOfType<Camera>();
                if (tr != null && cam != null) return cam.WorldToScreenPoint(tr.position);
            }
            catch {
            }
            return new Vector3(Screen.width / 2f, Screen.height / 2f, 0f);
        }
    }

    // Fix Communications (TuneRadioMinigame): tune the dial to the target frequency and hold it steady.
    // The game already crossfades static->clear radio as you near the target (a natural audio cue); we
    // add a homing tone that peaks at the target and pans toward the way to turn. The dial is a
    // DialBehaviour with Value/SetValue, driven directly (like swipe's xPos); targetAngle is the goal,
    // Tolerance the accept band, and the game finishes once the signal is held in-band (steadyTimer).
    private sealed class CommsDriver : IDriver {
        private object dial;
        private float min, max, target, tol, span, step;
        private bool announcedDone;
        private float nextToneAt;

        public void OnOpen(object mg) {
            dial = GetMember(mg, "dial");
            var range = GetMember(dial, "DialRange");
            min = ToFloat(GetMember(range, "min")); max = ToFloat(GetMember(range, "max"));
            if (Mathf.Abs(max - min) < 0.001f) { min = 0f; max = 1f; }
            span = Mathf.Abs(max - min);
            target = ToFloat(GetMember(mg, "targetAngle"));
            tol = ToFloat(GetMember(mg, "Tolerance"));
            step = span / 2.2f;          // full sweep in ~2.2s of held arrow
            announcedDone = false; nextToneAt = 0f;
            SpeechSynthesizer.SpeakText(
                "Communications sabotaged. Turn the dial with the left and right arrows until the static clears and the tone peaks, then hold it there to lock the signal.");
        }

        public void Update(object mg) {
            if (GetMember(mg, "finished") is bool fin && fin) {
                if (!announcedDone) {
                    announcedDone = true;
                    BeepSynthesizer.Play(880f, 0f, 0.1f, 0.4f);
                    BeepSynthesizer.Play(1320f, 0f, 0.14f, 0.4f);
                    SpeechSynthesizer.SpeakText("Communications restored.");
                }
                return;
            }

            float cur = ToFloat(GetMember(dial, "Value"));
            float lo = Mathf.Min(min, max), hi = Mathf.Max(min, max);
            float dt = Time.deltaTime;
            bool moved = false;
            if (Input.GetKey(KeyCode.RightArrow)) { cur = Mathf.Clamp(cur + step * dt, lo, hi); moved = true; }
            else if (Input.GetKey(KeyCode.LeftArrow)) { cur = Mathf.Clamp(cur - step * dt, lo, hi); moved = true; }
            if (moved) { SetMember(dial, "Engaged", true); Invoke(dial, "SetValue", cur); }
            else SetMember(dial, "Engaged", false);

            float signal = GetMember(mg, "actualSignal") is float s ? s : cur;
            float err = signal - target;
            float half = Mathf.Max(tol * 4f, span * 0.5f);
            if (Time.time >= nextToneAt) {
                nextToneAt = Time.time + 0.06f;
                float near = 1f - Mathf.Clamp01(Mathf.Abs(err) / half);
                BeepSynthesizer.Play(320f + near * near * 1000f, Mathf.Clamp(err / half, -1f, 1f), 0.05f, 0.3f);
            }

            if (Input.GetKeyDown(KeyCode.Tab)) {
                SpeechSynthesizer.SpeakText(Mathf.Abs(err) <= Mathf.Max(tol, 0.01f) ? "On signal. Hold it steady." : (err > 0 ? "Turn left." : "Turn right."));
            }
        }
    }

    // ---- Reflection helpers (the version-trap firewall) --------------------------------

    private static float ToFloat(object o) {
        try { return o == null ? 0f : Convert.ToSingle(o); } catch { return 0f; }
    }

    // Screen position of a component/transform in the same space as Input.mousePosition,
    // for driving FakeMouse onto a specific minigame element.
    private static Vector3 ScreenPos(object obj) {
        try {
            var tr = obj as Transform ?? (obj as Component)?.transform ?? (obj as GameObject)?.transform;
            var cam = Camera.main != null ? Camera.main : UnityEngine.Object.FindObjectOfType<Camera>();
            if (tr != null && cam != null) return cam.WorldToScreenPoint(tr.position);
        }
        catch {
        }
        return new Vector3(Screen.width / 2f, Screen.height / 2f, 0f);
    }

    internal static object GetMember(object source, string name) {
        if (source == null) return null;
        var type = source.GetType();
        var prop = type.GetProperty(name, F);
        if (prop != null && prop.GetIndexParameters().Length == 0) {
            try { return prop.GetValue(source); } catch { }
        }
        var field = type.GetField(name, F);
        if (field != null) {
            try { return field.GetValue(source); } catch { }
        }
        return null;
    }

    internal static void SetMember(object source, string name, object value) {
        if (source == null) return;
        var type = source.GetType();
        var prop = type.GetProperty(name, F);
        if (prop != null && prop.CanWrite && prop.GetIndexParameters().Length == 0) {
            try { prop.SetValue(source, value); return; } catch { }
        }
        var field = type.GetField(name, F);
        if (field != null) {
            try { field.SetValue(source, value); } catch { }
        }
    }

    // Start a no-argument coroutine method (e.g. PopObjects) on an il2cpp MonoBehaviour by
    // reflection: fetch the IEnumerator it returns, then feed it to StartCoroutine.
    private static void StartGameCoroutine(object mg, string methodName) {
        try {
            if (mg == null) return;
            var mi = mg.GetType().GetMethod(methodName, F, null, Type.EmptyTypes, null);
            var enumerator = mi?.Invoke(mg, null);
            if (enumerator == null) return;
            var start = mg.GetType().GetMethods(F).FirstOrDefault(m =>
                m.Name == "StartCoroutine" && m.GetParameters().Length == 1 &&
                m.GetParameters()[0].ParameterType.Name.Contains("IEnumerator"));
            start?.Invoke(mg, new[] { enumerator });
        }
        catch {
        }
    }

    private static object Invoke(object target, string name, params object[] args) {
        if (target == null) return null;
        int n = args?.Length ?? 0;
        var method = target.GetType().GetMethods(F)
            .FirstOrDefault(m => m.Name == name && m.GetParameters().Length == n);
        if (method == null) return null;
        try { return method.Invoke(target, args) ?? (object)true; } catch { return null; }
    }

    // Invoke a static method on a type by name + argument count (e.g. AlignGame.IsSuccess/ToByte).
    private static object InvokeStatic(Type type, string name, params object[] args) {
        if (type == null) return null;
        int n = args?.Length ?? 0;
        var method = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .FirstOrDefault(m => m.Name == name && m.GetParameters().Length == n);
        if (method == null) return null;
        try { return method.Invoke(null, args); } catch { return null; }
    }

    // Length/count of an il2cpp array or list via reflection, with an enumeration fallback
    // for il2cpp arrays whose Length/Count members don't surface through plain reflection.
    private static int Count(object seq) {
        if (seq == null) return 0;
        var t = seq.GetType();
        var p = t.GetProperty("Length", F) ?? t.GetProperty("Count", F);
        if (p != null && p.GetIndexParameters().Length == 0) {
            try { return Convert.ToInt32(p.GetValue(seq)); } catch { }
        }
        var f = t.GetField("Length", F) ?? t.GetField("Count", F);
        if (f != null) {
            try { return Convert.ToInt32(f.GetValue(seq)); } catch { }
        }
        if (seq is System.Collections.IEnumerable en) {
            try { int n = 0; foreach (var _ in en) n++; return n; } catch { }
        }
        return 0;
    }

    // Element of an il2cpp array or list via reflection, with an enumeration fallback.
    private static object Item(object seq, int i) {
        if (seq == null) return null;
        var t = seq.GetType();
        var indexer = t.GetProperty("Item", F);
        if (indexer != null && indexer.GetIndexParameters().Length == 1) {
            try { return indexer.GetValue(seq, new object[] { i }); } catch { }
        }
        var getItem = t.GetMethods(F).FirstOrDefault(m => m.Name == "get_Item" && m.GetParameters().Length == 1);
        if (getItem != null) {
            try { return getItem.Invoke(seq, new object[] { i }); } catch { }
        }
        if (seq is System.Collections.IEnumerable en) {
            try { int n = 0; foreach (var o in en) { if (n++ == i) return o; } } catch { }
        }
        return null;
    }

    // MedBay vitals monitor (VitalsMinigame): a readout, not a task. Each VitalsPanel tracks one
    // player (IsDead / IsDiscon booleans, PlayerInfo exposing PlayerName). On open we announce who
    // is alive / dead / disconnected; Tab re-announces; a death while watching is called out at once.
    private sealed class VitalsDriver : IDriver {
        private readonly List<object> panels = new List<object>();
        private readonly List<string> names = new List<string>();
        private readonly List<bool> deadState = new List<bool>();
        private readonly List<bool> disconState = new List<bool>();
        private bool initial;

        public void OnOpen(object mg) {
            panels.Clear();
            names.Clear();
            deadState.Clear();
            disconState.Clear();
            object vitals = GetMember(mg, "vitals");
            if (vitals is VitalsPanel[] direct) {
                foreach (var p in direct) panels.Add(p);
            } else {
                int n = Count(vitals);
                for (int i = 0; i < n; i++) panels.Add(Item(vitals, i));
            }
            foreach (var p in panels) {
                names.Add(PanelName(p));
                deadState.Add(GetMember(p, "IsDead") is bool d && d);
                disconState.Add(GetMember(p, "IsDiscon") is bool dc && dc);
            }
            initial = false;
            Announce();
        }

        public void Update(object mg) {
            if (!initial) {
                initial = true;
                return;   // OnOpen already announced the starting state
            }

            if (!AccessibilityOptions.VitalsReadout.Value) return;

            // Status changes while watching: a death or a disconnect.
            for (int i = 0; i < panels.Count; i++) {
                bool dead = GetMember(panels[i], "IsDead") is bool d && d;
                bool discon = GetMember(panels[i], "IsDiscon") is bool dc && dc;
                if (dead != deadState[i]) {
                    deadState[i] = dead;
                    disconState[i] = discon;
                    BeepSynthesizer.Play(dead ? 220f : 660f, 0f, 0.12f, 0.3f);
                    SpeechSynthesizer.SpeakText(dead
                        ? $"{names[i]} died."
                        : $"{names[i]} is back.");
                    return;
                }
                if (discon != disconState[i]) {
                    disconState[i] = discon;
                    BeepSynthesizer.Play(discon ? 160f : 660f, 0f, 0.12f, 0.3f);
                    SpeechSynthesizer.SpeakText(discon
                        ? $"{names[i]} lost signal."
                        : $"{names[i]} reconnected.");
                    return;
                }
            }

            if (Input.GetKeyDown(KeyCode.Tab)) Announce();
        }

        private void Announce() {
            if (!AccessibilityOptions.VitalsReadout.Value) return;
            var alive = new List<string>();
            var dead = new List<string>();
            var gone = new List<string>();
            for (int i = 0; i < panels.Count; i++) {
                bool discon = disconState[i];
                if (deadState[i]) dead.Add(names[i]);
                else if (discon) gone.Add(names[i]);
                else alive.Add(names[i]);
            }
            string text = $"Vitals. {alive.Count} alive, {dead.Count} dead";
            if (gone.Count > 0) text += $", {gone.Count} offline";
            text += ".";
            if (alive.Count > 0) text += $" Alive: {string.Join(", ", alive)}.";
            if (dead.Count > 0) text += $" Dead: {string.Join(", ", dead)}.";
            SpeechSynthesizer.SpeakText(text);
        }

        private static string PanelName(object panel) {
            try {
                object info = GetMember(panel, "PlayerInfo");
                if (info == null) return "Unknown";
                string name = GetMember(info, "PlayerName")?.ToString() ?? "";
                return string.IsNullOrWhiteSpace(name) ? "Unknown" : TextHelpers.Clean(name);
            }
            catch {
                return "Unknown";
            }
        }
    }

    // The Shapeshifter's "who do you want to look like" picker. Vanilla is click-only;
    // we announce the targets and let arrows/enter drive the panels via ShapeShift().
    private sealed class ShapeshiftDriver : IDriver {
        private readonly List<object> panels = new List<object>();
        private int sel;
        private bool opened;

        public void OnOpen(object mg) {
            panels.Clear();
            sel = 0;
            object list = GetMember(mg, "potentialVictims");
            int n = Count(list);
            for (int i = 0; i < n; i++) {
                var panel = Item(list, i);
                if (panel != null) panels.Add(panel);
            }
            opened = false;
            AnnounceIntro();
        }

        public void Update(object mg) {
            if (!opened) {
                opened = true;
                return;   // OnOpen already spoke the starting state
            }

            if (panels.Count == 0) return;

            if (Input.GetKeyDown(KeyCode.LeftArrow)) { Select(sel - 1); return; }
            if (Input.GetKeyDown(KeyCode.RightArrow)) { Select(sel + 1); return; }
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)
                || Input.GetKeyDown(KeyCode.Space)) { Activate(); return; }
            if (Input.GetKeyDown(KeyCode.Tab)) AnnounceCurrent();
        }

        private void AnnounceIntro() {
            if (!AccessibilityOptions.ShapeshiftAnnouncements.Value) return;
            if (panels.Count == 0) {
                SpeechSynthesizer.SpeakText("No one to mimic.");
                return;
            }
            SpeechSynthesizer.SpeakText($"{panels.Count} players to mimic. Arrow keys to choose, enter or space to shapeshift.");
            AnnounceCurrent();
        }

        private void Select(int next) {
            sel = (next + panels.Count) % panels.Count;
            float pan = panels.Count > 1 ? (float)sel / (panels.Count - 1) * 2f - 1f : 0f;
            BeepSynthesizer.Play(660f, pan, 0.12f);
            AnnounceCurrent();
        }

        private void Activate() {
            var panel = panels[sel];
            if (Invoke(panel, "ShapeShift") != null) {
                if (AccessibilityOptions.ShapeshiftAnnouncements.Value) {
                    SpeechSynthesizer.SpeakText($"Shapeshifted into {PanelName(panel)}");
                }
            }
        }

        private void AnnounceCurrent() {
            if (!AccessibilityOptions.ShapeshiftAnnouncements.Value) return;
            SpeechSynthesizer.SpeakText($"{sel + 1} of {panels.Count}: {PanelName(panels[sel])}");
        }

        private static string PanelName(object panel) {
            try {
                object text = GetMember(panel, "NameText");
                string name = GetMember(text, "text")?.ToString() ?? "";
                return string.IsNullOrWhiteSpace(name) ? "Unknown" : TextHelpers.Clean(name);
            }
            catch {
                return "Unknown";
            }
        }
    }
}

// A synthetic mouse for minigames that poll the raw mouse (Empty Garbage's lever, and likely
// other drag tasks). A driver sets Position/Button0 in Unity screen space while its key is
// held; the Input patches below override the real mouse with these values. Scoped: Active is
// only true while a driver is pulling and a minigame is open, so normal play is unaffected.
public static class FakeMouse {
    public static bool Active;
    public static bool Button0;
    public static Vector3 Position;
    public static bool DownEdge; // true only on the frame the press begins
    public static bool UpEdge;   // true only on the frame of release

    public static void Clear() {
        Active = false;
        Button0 = false;
        DownEdge = false;
        UpEdge = false;
    }
}

// Audio for Start Reactor's Simon Says. Each button index maps to a fixed tone (pitch rising and
// stereo pan moving left-to-right with the index), so the flashed sequence is a recognisable
// melody and each key produces a matching tone. Records what the game flashes during a show so
// the driver can replay it on demand; presses are flagged so their feedback flash isn't recorded.
public static class SimonSaysAudio {
    // A spread-out, easily-distinguished set of pitches (roughly a major scale across an octave).
    private static readonly float[] Freqs = { 392f, 440f, 494f, 587f, 659f, 740f, 831f, 932f };

    public static readonly List<int> Shown = new List<int>();
    public static float LastShowFlash;

    private static int count = 5;
    private static float lastUserPress = -10f;
    private static bool startNewShow = true;

    public static void Reset(int buttonCount) {
        count = Mathf.Max(1, buttonCount);
        Shown.Clear();
        lastUserPress = -10f;
        startNewShow = true;
        LastShowFlash = 0f;
    }

    // Called by the driver just before it presses a button, so the resulting feedback flash is
    // treated as the player's press (audible but not part of a new shown sequence), and the next
    // game-driven flash begins a fresh recording (the next, longer sequence after a pass/fail).
    public static void NoteUserPress() {
        lastUserPress = Time.time;
        startNewShow = true;
    }

    // Invoked from the FlashButton Harmony patch for every flash the game performs.
    public static void OnFlash(int index) {
        PlayTone(index);
        bool pressFeedback = Time.time - lastUserPress < 0.3f;
        if (pressFeedback) return;
        if (startNewShow) { Shown.Clear(); startNewShow = false; }
        Shown.Add(index);
        LastShowFlash = Time.time;
    }

    public static void PlayTone(int index) {
        float f = Freqs[Mathf.Clamp(index, 0, Freqs.Length - 1)];
        float pan = count > 1 ? Mathf.Lerp(-0.8f, 0.8f, index / (float)(count - 1)) : 0f;
        BeepSynthesizer.Play(f, pan, 0.2f, 0.4f);
    }
}

// One tone per flashed Simon Says button. FlashButton(index, renderer, time) is called once per
// flash both while showing the sequence and as press feedback, so this single hook covers both.
[HarmonyPatch(typeof(SimonSaysGame), "FlashButton", new[] { typeof(int), typeof(SpriteRenderer), typeof(float) })]
public static class SimonFlashPatch {
    public static void Postfix(int __0) {
        try { SimonSaysAudio.OnFlash(__0); } catch { }
    }
}

// Synthetic drag for the Controller-driven minigames (Align Engine, and likely Stabilize Steering)
// whose handle collider sits off every camera, so a faked mouse can't reach it. While Active, the
// patches below make the game's input controller report a drag on the handle at DragWorld.
public static class DragInject {
    public static bool Active;
    public static bool Release;     // report Released instead of Dragging (for on-release completion)
    public static Vector2 DragWorld;
    public static Collider2D TargetCol;   // only override CheckDrag for THIS collider (the handle)
}

// Make the controller report an active drag on the handle while we're driving the align task, so
// the game runs its move + rotate + completion logic. Once aligned we switch to Released so a game
// that only completes on release will commit. Scoped to the handle collider ONLY — otherwise every
// CheckDrag (e.g. the settings button) would read as clicked.
[HarmonyPatch(typeof(Controller), nameof(Controller.CheckDrag))]
public static class AlignCheckDragPatch {
    public static void Postfix(Collider2D __0, ref DragState __result) {
        if (!DragInject.Active || DragInject.TargetCol == null || __0 == null) return;
        if (__0.GetInstanceID() != DragInject.TargetCol.GetInstanceID()) return;
        __result = DragInject.Release ? DragState.Released : DragState.Dragging;
    }
}

// Hand the game our chosen drag position (world space) instead of the real (off-screen) mouse.
[HarmonyPatch(typeof(Controller), nameof(Controller.DragPosition), MethodType.Getter)]
public static class AlignDragPositionPatch {
    public static void Postfix(ref Vector2 __result) {
        if (DragInject.Active) __result = DragInject.DragWorld;
    }
}

[HarmonyPatch(typeof(Input), "mousePosition", MethodType.Getter)]
public static class FakeMousePositionPatch {
    public static void Postfix(ref Vector3 __result) {
        if (FakeMouse.Active) __result = FakeMouse.Position;
    }
}

[HarmonyPatch(typeof(Input), nameof(Input.GetMouseButton))]
public static class FakeMouseButtonPatch {
    public static void Postfix(int button, ref bool __result) {
        if (FakeMouse.Active && button == 0 && FakeMouse.Button0) __result = true;
    }
}

[HarmonyPatch(typeof(Input), nameof(Input.GetMouseButtonDown))]
public static class FakeMouseDownPatch {
    public static void Postfix(int button, ref bool __result) {
        if (FakeMouse.Active && button == 0 && FakeMouse.DownEdge) __result = true;
    }
}

[HarmonyPatch(typeof(Input), nameof(Input.GetMouseButtonUp))]
public static class FakeMouseUpPatch {
    public static void Postfix(int button, ref bool __result) {
        if (FakeMouse.Active && button == 0 && FakeMouse.UpEdge) __result = true;
    }
}
