using System;
using System.Collections.Generic;
using Godot;

namespace Ashkarrow.Core;

/// <summary>Procedurally synthesised sound effects (no audio assets needed yet).</summary>
public static class Sfx
{
    const int Rate = 22050;
    static readonly Dictionary<string, AudioStreamWav> Cache = new();

    public const string WorldBus = "World";

    /// <summary>Audio routing: world sounds go through an outdoor reverb; the master bus has a limiter so
    /// gunfire never clips.</summary>
    public static void SetupBuses()
    {
        if (AudioServer.GetBusIndex(WorldBus) >= 0) return;
        var idx = AudioServer.BusCount;
        AudioServer.AddBus();
        AudioServer.SetBusName(idx, WorldBus);
        AudioServer.SetBusSend(idx, "Master");
        AudioServer.AddBusEffect(idx, new AudioEffectReverb { RoomSize = 0.7f, Damping = 0.55f, Spread = 1f, Wet = 0.18f, Dry = 0.92f, PredelayMsec = 40 });
        AudioServer.AddBusEffect(0, new AudioEffectLimiter { CeilingDb = -0.5f, ThresholdDb = -3f });
    }

    public static AudioStreamWav Get(string name)
    {
        if (Cache.TryGetValue(name, out var s)) return s;
        s = name switch
        {
            // Firearms: supersonic crack + muzzle body (low-passed noise) + low thump + decaying tail.
            "shot" => Gun(crack: 0.02f, body: 0.12f, thump: 62f, tail: 0.45f, seconds: 0.9f),
            "shot_heavy" => Gun(crack: 0.03f, body: 0.22f, thump: 45f, tail: 0.8f, seconds: 1.4f),
            "shotgun" => Gun(crack: 0.015f, body: 0.25f, thump: 50f, tail: 0.6f, seconds: 1.2f),
            "groan" => Groan(1.6f, 82f),
            "groan_low" => Groan(2.0f, 64f),
            "slash" => Make(0.22f, (t, r) => Noise(r) * Mathf.Pow(Mathf.Sin(Mathf.Clamp(t / 0.16f, 0, 1) * Mathf.Pi), 3) * 0.55f, lowpass: 0.5f),
            "click" => Make(0.06f, (t, r) => Noise(r) * Env(t, 0.0005f, 0.01f) * 0.5f, lowpass: 0.9f),
            "reload" => Make(0.5f, (t, r) => (Noise(r) * (Env(t, 0.001f, 0.02f) + Env(t - 0.3f, 0.001f, 0.03f))) * 0.6f, lowpass: 0.7f),
            "swing" => Make(0.25f, (t, r) => Noise(r) * Mathf.Sin(t / 0.25f * Mathf.Pi) * 0.35f, lowpass: 0.15f),
            "hit" => Make(0.15f, (t, r) => (Noise(r) * 0.5f + Mathf.Sin(t * 140f * Mathf.Tau)) * Env(t, 0.001f, 0.05f), lowpass: 0.3f),
            "step" => Make(0.12f, (t, r) => Noise(r) * Env(t, 0.002f, 0.03f) * 0.35f, lowpass: 0.2f),
            "eat" => Make(0.35f, (t, r) => Noise(r) * (0.5f + 0.5f * Mathf.Sin(t * 30f)) * 0.25f, lowpass: 0.25f),
            "hurt" => Make(0.3f, (t, r) => Mathf.Sin(t * 180f * Mathf.Tau) * Env(t, 0.005f, 0.12f) * 0.5f, lowpass: 0.5f),
            _ => throw new ArgumentException(name),
        };
        Cache[name] = s;
        return s;
    }

    static AudioStreamWav Gun(float crack, float body, float thump, float tail, float seconds)
    {
        float lp1 = 0, lp2 = 0;
        return Make(seconds, (t, r) =>
        {
            var n = Noise(r);
            lp1 += 0.18f * (n - lp1);          // body: mid-low noise
            lp2 += 0.04f * (n - lp2);          // tail: dark rumble
            return n * Env(t, 0.0005f, crack) * 1.3f
                 + lp1 * Env(t, 0.001f, body) * 2.4f
                 + Mathf.Sin(Mathf.Tau * thump * t * (1f - t * 0.6f)) * Env(t, 0.001f, 0.09f) * 0.9f
                 + lp2 * Env(t, 0.02f, tail) * 4f;
        }, lowpass: 0.85f);
    }

    /// <summary>Guttural voice: sawtooth with wandering pitch, rough amplitude and breath, heavily darkened.</summary>
    static AudioStreamWav Groan(float seconds, float pitch)
    {
        float phase = 0, breath = 0;
        return Make(seconds, (t, r) =>
        {
            var f0 = pitch * (1f + 0.12f * Mathf.Sin(t * 2.3f) + 0.05f * Mathf.Sin(t * 13f)) + Noise(r) * 4f;
            phase = (phase + f0 / Rate) % 1f;
            var saw = phase * 2f - 1f;
            var rough = 0.65f + 0.35f * Mathf.Sin(t * 37f + Mathf.Sin(t * 9f) * 2f);
            breath += 0.05f * (Noise(r) - breath);
            var shape = Mathf.Sin(Mathf.Clamp(t / seconds, 0, 1) * Mathf.Pi);
            return (saw * rough * 0.55f + breath * 2.5f) * shape * 0.8f;
        }, lowpass: 0.09f);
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
        var p = new AudioStreamPlayer3D
        {
            Stream = Get(name), VolumeDb = volumeDb, PitchScale = pitch, MaxDistance = maxDistance, UnitSize = 6,
            Bus = WorldBus, AttenuationFilterCutoffHz = 3500, AttenuationFilterDb = -18,   // distant sounds get muffled
        };
        parent.AddChild(p);
        p.GlobalPosition = pos;
        p.Finished += p.QueueFree;
        p.Play();
    }

    // ------------------------------------------------------------------ recorded zombie voices (OpenGameArt, CC0)

    const string Voices = "res://assets/audio/zombies/";
    static readonly string[] MoanFiles =
    [
        "darsycho__zombie-moans_0.ogg", "noises/zombienoise1.ogg", "noises/zombienoise2.ogg", "noises/zombienoise3.ogg",
        "pack/zombie-1.wav", "pack/zombie-2.wav", "pack/zombie-4.wav", "pack/zombie-8.wav", "pack/zombie-9.wav", "pack/zombie-10.wav",
        "pack/zombie-12.wav", "pack/zombie-14.wav", "pack/zombie-15.wav", "pack/zombie-18.wav", "pack/zombie-19.wav", "pack/zombie-20.wav",
        "pack/zombie-21.wav", "pack/zombie-22.wav", "pack/zombie-23.wav",
    ];
    static readonly string[] AttackFiles = ["pack/zombie-3.wav", "pack/zombie-5.wav", "pack/zombie-6.wav", "pack/zombie-7.wav", "pack/zombie-11.wav", "pack/zombie-13.wav", "pack/zombie-24.wav", "noises/fastzombie1.ogg"];
    static readonly string[] DeathFiles = ["pack/zombie-16.wav", "pack/zombie-17.wav"];
    static readonly Dictionary<string, AudioStream?> VoiceCache = new();

    /// <summary>Random recorded voice for "moan", "attack" or "death"; null when the audio pack is missing.</summary>
    public static AudioStream? Voice(string kind)
    {
        var list = kind switch { "attack" => AttackFiles, "death" => DeathFiles, _ => MoanFiles };
        var file = Voices + list[Random.Shared.Next(list.Length)];
        if (!VoiceCache.TryGetValue(file, out var s))
            VoiceCache[file] = s = ResourceLoader.Exists(file) ? GD.Load<AudioStream>(file) : null;
        return s;
    }

    /// <summary>Plays a zombie voice at a position, falling back to the synthesized groan.</summary>
    public static void PlayVoice(Node parent, string kind, Vector3 pos, float pitch, float volumeDb = 0, float maxDistance = 55)
    {
        var stream = Voice(kind);
        if (stream is null) { PlayAt(parent, pitch < 0.9f ? "groan_low" : "groan", pos, volumeDb - 4, pitch, maxDistance); return; }
        var p = new AudioStreamPlayer3D
        {
            Stream = stream, VolumeDb = volumeDb, PitchScale = pitch, MaxDistance = maxDistance, UnitSize = 7,
            Bus = WorldBus, AttenuationFilterCutoffHz = 3500, AttenuationFilterDb = -18,
        };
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
