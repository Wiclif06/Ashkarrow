using System;
using System.Collections.Generic;
using Godot;

namespace Ashkarrow.Core;

/// <summary>Procedurally synthesised sound effects (no audio assets needed yet).</summary>
public static class Sfx
{
    const int Rate = 22050;
    static readonly Dictionary<string, AudioStreamWav> Cache = new();

    public static AudioStreamWav Get(string name)
    {
        if (Cache.TryGetValue(name, out var s)) return s;
        s = name switch
        {
            "shot" => Make(0.45f, (t, r) => Noise(r) * Env(t, 0.002f, 0.09f) * 1.0f + Mathf.Sin(t * 90f * Mathf.Tau) * Env(t, 0.001f, 0.12f) * 0.8f, lowpass: 0.35f),
            "shot_heavy" => Make(0.8f, (t, r) => Noise(r) * Env(t, 0.002f, 0.18f) + Mathf.Sin(t * 55f * Mathf.Tau) * Env(t, 0.001f, 0.25f), lowpass: 0.25f),
            "shotgun" => Make(0.7f, (t, r) => Noise(r) * Env(t, 0.003f, 0.16f) * 1.2f, lowpass: 0.22f),
            "click" => Make(0.06f, (t, r) => Noise(r) * Env(t, 0.0005f, 0.01f) * 0.5f, lowpass: 0.9f),
            "reload" => Make(0.5f, (t, r) => (Noise(r) * (Env(t, 0.001f, 0.02f) + Env(t - 0.3f, 0.001f, 0.03f))) * 0.6f, lowpass: 0.7f),
            "swing" => Make(0.25f, (t, r) => Noise(r) * Mathf.Sin(t / 0.25f * Mathf.Pi) * 0.35f, lowpass: 0.15f),
            "hit" => Make(0.15f, (t, r) => (Noise(r) * 0.5f + Mathf.Sin(t * 140f * Mathf.Tau)) * Env(t, 0.001f, 0.05f), lowpass: 0.3f),
            "groan" => Make(1.4f, (t, r) => (Mathf.Sin(t * (78f + 10f * Mathf.Sin(t * 5f)) * Mathf.Tau) * 0.6f + Noise(r) * 0.25f) * Mathf.Sin(t / 1.4f * Mathf.Pi) * 0.5f, lowpass: 0.12f),
            "step" => Make(0.12f, (t, r) => Noise(r) * Env(t, 0.002f, 0.03f) * 0.35f, lowpass: 0.2f),
            "eat" => Make(0.35f, (t, r) => Noise(r) * (0.5f + 0.5f * Mathf.Sin(t * 30f)) * 0.25f, lowpass: 0.25f),
            "hurt" => Make(0.3f, (t, r) => Mathf.Sin(t * 180f * Mathf.Tau) * Env(t, 0.005f, 0.12f) * 0.5f, lowpass: 0.5f),
            _ => throw new ArgumentException(name),
        };
        Cache[name] = s;
        return s;
    }

    static float Env(float t, float attack, float decay) => t < 0 ? 0 : t < attack ? t / attack : Mathf.Exp(-(t - attack) / decay);
    static float Noise(Random r) => (float)(r.NextDouble() * 2 - 1);

    static AudioStreamWav Make(float seconds, Func<float, Random, float> f, float lowpass)
    {
        var n = (int)(seconds * Rate);
        var data = new byte[n * 2];
        var rng = new Random(n);
        float y = 0;
        for (var i = 0; i < n; i++)
        {
            var x = Mathf.Clamp(f(i / (float)Rate, rng), -1f, 1f);
            y += lowpass * (x - y); // one-pole low-pass
            var v = (short)(Mathf.Clamp(y, -1f, 1f) * 30000);
            data[i * 2] = (byte)(v & 0xff);
            data[i * 2 + 1] = (byte)((v >> 8) & 0xff);
        }
        return new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = Rate, Stereo = false, Data = data };
    }

    /// <summary>Plays a positional one-shot that frees itself.</summary>
    public static void PlayAt(Node parent, string name, Vector3 pos, float volumeDb = 0, float pitch = 1, float maxDistance = 120)
    {
        var p = new AudioStreamPlayer3D { Stream = Get(name), VolumeDb = volumeDb, PitchScale = pitch, MaxDistance = maxDistance, UnitSize = 6 };
        parent.AddChild(p);
        p.GlobalPosition = pos;
        p.Finished += p.QueueFree;
        p.Play();
    }

    public static void Play2D(Node parent, string name, float volumeDb = 0, float pitch = 1)
    {
        var p = new AudioStreamPlayer { Stream = Get(name), VolumeDb = volumeDb, PitchScale = pitch };
        parent.AddChild(p);
        p.Finished += p.QueueFree;
        p.Play();
    }
}
