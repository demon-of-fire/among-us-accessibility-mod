using System;
using UnityEngine;

namespace AmongUsAccessibilityMod.Audio;

public static class BeepSynthesizer {
    private const int SampleRate = 44100;

    public static void Play(float frequency, float pan, float duration = 0.18f, float volume = 0.35f) {
        try {
            int sampleCount = Mathf.Max(1, Mathf.RoundToInt(SampleRate * duration));
            var clip = AudioClip.Create("accessibility_beep", sampleCount, 2, SampleRate, false);
            var samples = new float[sampleCount * 2];
            float leftGain = Mathf.Clamp01(1f - Mathf.Max(0f, pan));
            float rightGain = Mathf.Clamp01(1f + Mathf.Min(0f, pan));

            for (int i = 0; i < sampleCount; i++) {
                float t = i / (float)SampleRate;
                float envelope = Mathf.Sin(Mathf.PI * i / sampleCount);
                float value = Mathf.Sin(2f * Mathf.PI * frequency * t) * envelope * volume;
                samples[i * 2] = value * leftGain;
                samples[i * 2 + 1] = value * rightGain;
            }

            clip.SetData(samples, 0);
            var source = new GameObject("accessibility_beep_source").AddComponent<AudioSource>();
            source.clip = clip;
            source.spatialBlend = 0f;
            source.Play();
            UnityEngine.Object.Destroy(source.gameObject, duration + 0.1f);
        }
        catch {
            // Audio feedback is best-effort and must never break gameplay.
        }
    }

    public static float PanFromPositions(Vector2 from, Vector2 to) {
        float xDelta = Mathf.Clamp(to.x - from.x, -8f, 8f);
        return xDelta / 8f;
    }
}
