using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using BepInEx.Logging;
using UnityEngine;

namespace AmongUsAccessibilityMod.Speech;

// Handles text-to-speech functionality using the Tolk library
public static class SpeechSynthesizer {
    // DLL file names for required libraries
    private const string TolkDllName = "Tolk.dll";
    private const string TolkDotNetDllName = "TolkDotNet.dll";
    private const string DolapiDllName = "dolapi32.dll";
    private const string NvdaClientDllName = "nvdaControllerClient32.dll";
    private const string SapiDllName = "SAAPI32.dll";

    private static Dictionary<string, IntPtr> loadedDlls = new Dictionary<string, IntPtr>();
    private static string tempDirectory;
    private static ManualLogSource logger;

    // Native methods for DLL handling
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibrary(string lpFileName);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

    [DllImport("kernel32.dll")]
    private static extern bool FreeLibrary(IntPtr hModule);

    // Function delegate types for Tolk methods
    private delegate void LoadDelegate();
    private delegate void UnloadDelegate();
    private delegate bool OutputDelegate([MarshalAs(UnmanagedType.LPWStr)] string str, bool interrupt);
    private delegate IntPtr DetectScreenReaderDelegate();

    // Tolk function pointers
    private static LoadDelegate Tolk_Load;
    private static UnloadDelegate Tolk_Unload;
    private static OutputDelegate Tolk_Output;
    private static DetectScreenReaderDelegate Tolk_DetectScreenReader;

    // Initializes the speech synthesizer and loads required DLLs
    public static void Initialize(ManualLogSource logSource) {
        logger = logSource;
        try {
            // Set up DLL directory
            string assemblyLocation = Assembly.GetExecutingAssembly().Location;
            string pluginPath = Path.GetDirectoryName(assemblyLocation);
            tempDirectory = Path.Combine(pluginPath, "SpeechLibs");
            Directory.CreateDirectory(tempDirectory);

            // Extract and load dependencies before Tolk so screen reader bridges resolve correctly.
            ExtractAndLoadDll(DolapiDllName);
            ExtractAndLoadDll(NvdaClientDllName);
            ExtractAndLoadDll(SapiDllName);
            ExtractAndLoadDll(TolkDotNetDllName);
            ExtractAndLoadDll(TolkDllName);

            // Initialize Tolk if main DLL loaded successfully
            if (loadedDlls.ContainsKey(TolkDllName)) {
                InitializeTolk(loadedDlls[TolkDllName]);
            }
            else {
                logger.LogError("Failed to initialize Tolk. Speech synthesis will not be available.");
            }
        }
        catch (Exception e) {
            logger.LogError($"Error initializing speech synthesizer: {e.Message}");
            logger.LogError($"Stack trace: {e.StackTrace}");
        }
    }

    // Extracts embedded DLL resources and loads them
    private static void ExtractAndLoadDll(string dllName) {
        string resourceName = $"AmongUsAccessibilityMod.{dllName}";

        using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)) {
            if (stream == null) {
                logger.LogError($"Failed to find embedded resource: {resourceName}");
                return;
            }

            // Extract DLL to temp directory
            string tempFilePath = Path.Combine(tempDirectory, dllName);
            using (FileStream fileStream = new FileStream(tempFilePath, FileMode.Create, FileAccess.Write)) {
                stream.CopyTo(fileStream);
            }

            // Load the extracted DLL
            IntPtr dllHandle = LoadLibrary(tempFilePath);
            if (dllHandle != IntPtr.Zero) {
                loadedDlls[dllName] = dllHandle;
            }
            else {
                int errorCode = Marshal.GetLastWin32Error();
                logger.LogWarning($"Failed to load {dllName}. Error code: {errorCode}");
            }
        }
    }

    // Gets a function pointer from a DLL and converts it to a delegate
    private static T GetDelegate<T>(IntPtr module, string procName) where T : class {
        IntPtr pAddressOfFunctionToCall = GetProcAddress(module, procName);
        if (pAddressOfFunctionToCall == IntPtr.Zero) {
            throw new Exception($"Failed to get address of {procName}");
        }
        return Marshal.GetDelegateForFunctionPointer(pAddressOfFunctionToCall, typeof(T)) as T;
    }

    // Sets up Tolk function pointers and initializes the library
    private static void InitializeTolk(IntPtr tolkDllHandle) {
        // Get function pointers
        Tolk_Load = GetDelegate<LoadDelegate>(tolkDllHandle, "Tolk_Load");
        Tolk_Unload = GetDelegate<UnloadDelegate>(tolkDllHandle, "Tolk_Unload");
        Tolk_Output = GetDelegate<OutputDelegate>(tolkDllHandle, "Tolk_Output");
        Tolk_DetectScreenReader = GetDelegate<DetectScreenReaderDelegate>(tolkDllHandle, "Tolk_DetectScreenReader");

        // Initialize Tolk
        Tolk_Load();

        // Log detected screen reader
        IntPtr pScreenReader = Tolk_DetectScreenReader();
        string detectedReader = pScreenReader != IntPtr.Zero ? Marshal.PtrToStringUni(pScreenReader) : "None";
        logger.LogInfo($"Tolk initialized. Detected screen reader: {detectedReader}");
    }

    // Ring buffer of everything spoken, so the player can re-hear past announcements
    // (Ctrl+, / Ctrl+. = previous / next). Recorded only when the screen reader
    // actually accepted the text.
    private static readonly List<string> history = new List<string>();
    private const int MaxHistory = 50;
    private static int cursor;

    private static void RecordHistory(string text) {
        if (history.Count == 0 || history[history.Count - 1] != text) {
            history.Add(text);
            if (history.Count > MaxHistory) history.RemoveAt(0);
        }
        cursor = history.Count;   // browsing starts from the most recent item
    }

    // Re-speaks the previous/next recorded announcement (Ctrl+, / Ctrl+.).
    private static void ReSpeak(int direction) {
        if (history.Count == 0) return;
        cursor = Mathf.Clamp(cursor + direction, 0, history.Count - 1);
        Tolk_Output?.Invoke(history[cursor], true);
    }

    public static void SpeakPrevious() => ReSpeak(-1);
    public static void SpeakNext() => ReSpeak(1);

    // Speaks text using the initialized screen reader. Suppressed while the player has
    // temporarily muted announcements (AccessibilityOptions.IsMuted).
    public static void SpeakText(string text, bool interrupt = false) {
        if (string.IsNullOrEmpty(text)) return;
        if (AccessibilityOptions.IsMuted) return;

        if (Tolk_Output != null) {
            bool result = Tolk_Output(text, interrupt);
            logger.LogInfo($"Speech output: {text} (success: {result})");
            if (result) RecordHistory(text);
        }
    }

    // Bypasses the temporary mute — used only for the mute toggle's own confirmation.
    public static void SpeakUnmuted(string text) {
        if (string.IsNullOrEmpty(text)) return;
        if (Tolk_Output != null) {
            bool result = Tolk_Output(text, true);
            logger.LogInfo($"Speech output: {text} (success: {result})");
            if (result) RecordHistory(text);
        }
    }

    // Cleans up resources and unloads DLLs
    public static void Shutdown() {
        if (Tolk_Unload != null) {
            Tolk_Unload();
            logger.LogInfo("Tolk unloaded.");
        }

        foreach (var dll in loadedDlls.Values) {
            FreeLibrary(dll);
        }
        loadedDlls.Clear();
    }
}
