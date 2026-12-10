using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Ashkarrow.Core;

/// <summary>Procedurally synthesised sound effects (no audio assets needed yet).</summary>
public static class Sfx
{
    const int Rate = 22050;
    static readonly Dictionary<string, AudioStreamWav> Cache = new();

    public const string WorldBus = "World";
    public const string MuffledBus = "Muffled";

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
        // Suppressed shots: a hard low-pass so only the dull "thup" and the action noise remain.
        var m = AudioServer.BusCount;
        AudioServer.AddBus();
        AudioServer.SetBusName(m, MuffledBus);
        AudioServer.SetBusSend(m, WorldBus);
        AudioServer.AddBusEffect(m, new AudioEffectLowPassFilter { CutoffHz = 1500, Resonance = 0.5f });
        // Gunshots are driven hot into this: it keeps them from clipping while letting them sound as loud as they are.
        AudioServer.AddBusEffect(0, new AudioEffectHardLimiter { CeilingDb = -0.3f, PreGainDb = 0, Release = 0.12f });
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
            "thunder_near" => Thunder(9f, near: true, seed: 11),
            "thunder_near2" => Thunder(8f, near: true, seed: 23),
            "thunder_far" => Thunder(10f, near: false, seed: 37),
            "thunder_far2" => Thunder(11f, near: false, seed: 53),
            "boom" => Boom(4.5f),
            "boom_crack" => Gun(crack: 0.05f, body: 0.3f, thump: 38f, tail: 0.9f, seconds: 1.6f),
            "groan" => Groan(1.6f, 82f),
            "groan_low" => Groan(2.0f, 64f),
            "slash" => Make(0.22f, (t, r) => Noise(r) * Mathf.Pow(Mathf.Sin(Mathf.Clamp(t / 0.16f, 0, 1) * Mathf.Pi), 3) * 0.55f, lowpass: 0.5f),
            // Gearbox: a short mechanical clunk; a grinding rasp when the clutch was not pressed; a switch.
            "gear_shift" => Make(0.16f, (t, r) => (Noise(r) * 0.6f + Mathf.Sin(t * 95f * Mathf.Tau) * 0.8f) * (Env(t, 0.001f, 0.025f) + 0.6f * Env(t - 0.07f, 0.001f, 0.03f)) * 0.55f, lowpass: 0.35f),
            "gear_grind" => Make(0.5f, (t, r) => Noise(r) * (0.55f + 0.45f * Mathf.Sin(t * 210f * Mathf.Tau)) * Mathf.Sin(Mathf.Clamp(t / 0.5f, 0, 1) * Mathf.Pi) * 0.5f, lowpass: 0.6f),
            "ui_click" => Make(0.05f, (t, r) => (Noise(r) * 0.4f + Mathf.Sin(t * 1800f * Mathf.Tau) * 0.5f) * Env(t, 0.0005f, 0.008f), lowpass: 0.8f),
            "beep" => Make(0.09f, (t, r) => Mathf.Sin(t * 2900f * Mathf.Tau) * Env(t, 0.002f, 0.06f) * 0.45f, lowpass: 0.95f),
            "click" => Make(0.06f, (t, r) => Noise(r) * Env(t, 0.0005f, 0.01f) * 0.5f, lowpass: 0.9f),
            "reload" => Make(0.5f, (t, r) => (Noise(r) * (Env(t, 0.001f, 0.02f) + Env(t - 0.3f, 0.001f, 0.03f))) * 0.6f, lowpass: 0.7f),
            "swing" => Make(0.25f, (t, r) => Noise(r) * Mathf.Sin(t / 0.25f * Mathf.Pi) * 0.35f, lowpass: 0.15f),
            "hit" => Make(0.15f, (t, r) => (Noise(r) * 0.5f + Mathf.Sin(t * 140f * Mathf.Tau)) * Env(t, 0.001f, 0.05f), lowpass: 0.3f),
            "step" => Make(0.12f, (t, r) => Noise(r) * Env(t, 0.002f, 0.03f) * 0.35f, lowpass: 0.2f),
            "eat" => Make(0.35f, (t, r) => Noise(r) * (0.5f + 0.5f * Mathf.Sin(t * 30f)) * 0.25f, lowpass: 0.25f),
            "hurt" => Make(0.3f, (t, r) => Mathf.Sin(t * 180f * Mathf.Tau) * Env(t, 0.005f, 0.12f) * 0.5f, lowpass: 0.5f),
            "glass_crack" => Glass(0.45f, 9, 1, 7),
            "glass_break" => Glass(1.8f, 60, 0, 3),
            _ => throw new ArgumentException(name),
        };
        Cache[name] = s;
        return s;
    }

    /// <summary>Glass: a hard click/burst, then bright decaying partials (shards ringing and tinkling as they land).</summary>
    static AudioStreamWav Glass(float seconds, int tinkles, int crackOnly, int seed)
    {
        var r = new Random(seed);
        var on = new float[tinkles]; var fq = new float[tinkles]; var dc = new float[tinkles]; var am = new float[tinkles];
        for (var i = 0; i < tinkles; i++)
        {
            var u = (float)r.NextDouble();
            on[i] = crackOnly == 1 ? (float)r.NextDouble() * 0.02f : 0.02f + u * u * (seconds - 0.35f);
            fq[i] = 2200f + (float)r.NextDouble() * 6800f;
            dc[i] = 0.015f + (float)r.NextDouble() * (crackOnly == 1 ? 0.12f : 0.08f);
            am[i] = 0.12f + (float)r.NextDouble() * 0.33f;
        }
        return Make(seconds, (t, rr) =>
        {
            var burst = Noise(rr) * Env(t, 0.0005f, crackOnly == 1 ? 0.012f : 0.07f) * (crackOnly == 1 ? 0.8f : 0.95f);
            float ring = 0;
            for (var i = 0; i < tinkles; i++)
            {
                var dt = t - on[i];
                if (dt < 0 || dt > dc[i] * 7) continue;
                ring += Mathf.Sin(dt * fq[i] * Mathf.Tau) * Mathf.Exp(-dt / dc[i]) * am[i] * (0.7f + 0.3f * Noise(rr));
            }
            return burst + ring * 0.6f;
        }, lowpass: 0.97f);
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

    /// <summary>Thunder: a close strike opens with a ripping crack, then rolling rumble made of several overlapping
    /// swells (sound from different parts of the bolt arriving at different times) that slowly dies away.</summary>
    static AudioStreamWav Thunder(float seconds, bool near, int seed)
    {
        var rnd = new Random(seed);
        var count = near ? 7 : 5;
        var at = new float[count]; var width = new float[count]; var amp = new float[count];
        for (var i = 0; i < count; i++)
        {
            at[i] = i == 0 ? (near ? 0.05f : 0.6f) : (float)(rnd.NextDouble() * seconds * 0.55);
            width[i] = (float)(0.25 + rnd.NextDouble() * (near ? 0.9 : 1.6));
            amp[i] = (float)(0.45 + rnd.NextDouble() * 0.55);
        }
        float lp1 = 0, lp2 = 0, lp3 = 0;
        return Make(seconds, (t, r) =>
        {
            var n = Noise(r);
            lp1 += 0.10f * (n - lp1);
            lp2 += 0.022f * (n - lp2);
            lp3 += 0.006f * (n - lp3);
            var swell = 0f;
            for (var i = 0; i < count; i++) { var x = (t - at[i]) / width[i]; swell += amp[i] * Mathf.Exp(-x * x); }
            swell += Env(t, 0.4f, seconds * 0.3f) * 0.5f;
            var fade = Mathf.Clamp((seconds - t) / 1.5f, 0, 1);
            var crack = near ? n * Env(t, 0.003f, 0.06f) * 0.9f + lp1 * Env(t, 0.01f, 0.35f) * 4f : 0f;
            var rumble = lp2 * swell * (near ? 6f : 4.5f) + lp3 * swell * 14f + lp1 * swell * (near ? 1.2f : 0.3f);
            return (crack + rumble) * fade;
        }, lowpass: near ? 0.55f : 0.22f);
    }

    /// <summary>Explosion: a pressure thump (sub-bass drop), a burst of broadband blast noise, then the rumble of the
    /// fireball and debris that rolls on for seconds, darkened as it fades.</summary>
    static AudioStreamWav Boom(float seconds)
    {
        float lp1 = 0, lp2 = 0, lp3 = 0;
        return Make(seconds, (t, r) =>
        {
            var n = Noise(r);
            lp1 += 0.2f * (n - lp1);
            lp2 += 0.03f * (n - lp2);
            lp3 += 0.008f * (n - lp3);
            var thump = Mathf.Sin(Mathf.Tau * 34f * t * (1f - t * 0.35f)) * Env(t, 0.004f, 0.32f) * 1.1f;
            var blast = n * Env(t, 0.001f, 0.05f) * 0.9f + lp1 * Env(t, 0.003f, 0.25f) * 3.2f;
            var rumble = lp2 * Env(t, 0.05f, 1.2f) * 6f + lp3 * Env(t, 0.1f, 1.8f) * 16f;
            var crackle = (r.NextDouble() < 0.0015 * Env(t, 0.2f, 1.0f) ? Noise(r) * 0.8f : 0f);
            return (thump + blast + rumble + crackle) * Mathf.Clamp((seconds - t) / 1.2f, 0, 1);
        }, lowpass: 0.5f);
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

    static readonly AudioStreamWav?[] Coughs = new AudioStreamWav?[3];

    /// <summary>
    /// A fit of coughing, synthesised: each cough is a sharp burst of breath noise shaped by two throat resonances,
    /// with a rough voiced buzz under it, decaying fast; two or three of them in a row, each weaker.
    /// </summary>
    static AudioStreamWav CoughStream(int variant)
    {
        const int rate = 22050;
        var rng = new RandomNumberGenerator { Seed = (ulong)(7919 + variant * 104729) };
        var count = 2 + variant % 2;
        var total = (int)(rate * (0.32f * count + 0.15f));
        var samples = new float[total];
        var t0 = 0;
        for (var c = 0; c < count; c++)
        {
            var len = (int)(rate * rng.RandfRange(0.2f, 0.28f));
            var gain = 1f - c * 0.22f;
            var f1 = rng.RandfRange(420, 560) * (1 + variant * 0.04f);
            var f2 = rng.RandfRange(1250, 1700);
            // Two band-pass resonators (biquad, constant 0 dB peak) on white noise.
            (float b0, float a1, float a2) Bp(float f, float q)
            {
                var w = Mathf.Tau * f / rate; var alpha = Mathf.Sin(w) / (2 * q); var a0 = 1 + alpha;
                return (alpha / a0, -2 * Mathf.Cos(w) / a0, (1 - alpha) / a0);
            }
            var (b0a, a1a, a2a) = Bp(f1, 2.2f);
            var (b0b, a1b, a2b) = Bp(f2, 3f);
            float xa1 = 0, xa2 = 0, ya1 = 0, ya2 = 0, yb1 = 0, yb2 = 0;
            var phase = 0f;
            var f0 = rng.RandfRange(105, 135);
            for (var i = 0; i < len && t0 + i < total; i++)
            {
                var t = i / (float)rate;
                var env = Mathf.Min(1, t / 0.006f) * Mathf.Exp(-t / (0.045f + 0.05f * (1 - c * 0.3f)));
                var x = rng.RandfRange(-1, 1);
                var ya = b0a * x - b0a * xa2 - a1a * ya1 - a2a * ya2;
                var yb = b0b * x - b0b * xa2 - a1b * yb1 - a2b * yb2;
                xa2 = xa1; xa1 = x; ya2 = ya1; ya1 = ya; yb2 = yb1; yb1 = yb;
                phase += (f0 * (1 - t * 0.6f) + rng.RandfRange(-8, 8)) / rate;
                var buzz = (phase % 1f) * 2 - 1;
                samples[t0 + i] += gain * env * (ya * 2.6f + yb * 1.4f + buzz * 0.18f * Mathf.Exp(-t / 0.05f));
            }
            t0 += len + (int)(rate * rng.RandfRange(0.07f, 0.13f));
        }
        var peak = 0.001f;
        foreach (var v in samples) peak = Mathf.Max(peak, Mathf.Abs(v));
        var data = new byte[total * 2];
        for (var i = 0; i < total; i++)
        {
            var v = (short)(Mathf.Clamp(samples[i] / peak * 0.9f, -1, 1) * 32767);
            data[i * 2] = (byte)(v & 0xff);
            data[i * 2 + 1] = (byte)((v >> 8) & 0xff);
        }
        return new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = rate, Stereo = false, Data = data };
    }

    /// <summary>Someone coughing at <paramref name="pos"/> (feverish): carries ~30 m. Pitch 1 = male voice, higher = female.</summary>
    public static void Cough(Node parent, Vector3 pos, float pitch)
    {
        var v = GD.RandRange(0, Coughs.Length - 1);
        var stream = Coughs[v] ??= CoughStream(v);
        var p = new AudioStreamPlayer3D
        {
            Stream = stream, VolumeDb = 2, PitchScale = pitch * (float)GD.RandRange(0.95, 1.05), MaxDistance = 32, UnitSize = 5,
            Bus = WorldBus, AttenuationFilterCutoffHz = 4000, AttenuationFilterDb = -12,
        };
        parent.AddChild(p);
        p.GlobalPosition = pos;
        p.Finished += p.QueueFree;
        p.Play();
    }

    // ------------------------------------------------------------------ recorded one-shots (OpenGameArt, CC0)

    static string[] Numbered(string prefix, int count, string ext, string fmt = "0") =>
        Enumerable.Range(1, count).Select(i => prefix + i.ToString(fmt) + ext).ToArray();

    /// <summary>Recorded variants of a sound (one picked at random) and the gain that matches them to the mix;
    /// the synthesized sound in <see cref="Fallback"/> is used when the files are missing.</summary>
    static readonly Dictionary<string, (string[] Files, float Gain)> Recorded = new()
    {
        ["step_dirt"] = (Numbered("steps/dirt_", 6, ".ogg"), 2),
        ["step_stone"] = (Numbered("steps/stone_", 6, ".ogg"), 0),
        ["step_concrete"] = (Numbered("steps/concrete_", 6, ".ogg"), 4),
        ["door_open"] = (Numbered("doors/open", 8, ".ogg", "00"), -2),
        ["door_close"] = (Numbered("doors/close", 10, ".ogg", "00"), -2),
        ["impact_meat"] = (["impacts/meat01.ogg", "impacts/meat02.ogg"], 0),
        ["impact_stone"] = (["impacts/stone.ogg"], -2),
        ["impact_wood"] = (["impacts/wood.ogg"], -2),
        ["impact_metal"] = (["impacts/metal.ogg"], -4),
        ["reload_pistol"] = (["reload/pistol.wav"], 0),
        ["reload_rifle"] = (["reload/rifle.wav"], 0),
        ["reload_smg"] = (["reload/smg.wav"], 0),
        ["reload_shotgun"] = (["reload/shotgun_shell.mp3"], 2),
        ["reload_bolt"] = (["reload/shotgun_cock.wav"], 0),
        ["shotgun_rack"] = (["reload/shotgun_rack.mp3"], 0),
        ["ambient_birds"] = (["ambient/birds.ogg"], 0),
        ["ambient_crickets"] = (["ambient/crickets.mp3"], 0),
        ["ambient_wind"] = (["ambient/wind.wav"], 0),
    };

    static string Fallback(string name) => name switch
    {
        _ when name.StartsWith("step_") => "step",
        _ when name.StartsWith("door_") => "click",
        _ when name.StartsWith("impact_") => "hit",
        _ when name.StartsWith("reload_") || name == "shotgun_rack" => "reload",
        _ => name,
    };

    static readonly Dictionary<string, AudioStream?> RecCache = new();

    /// <summary>A recorded file under res://assets/audio (cached; null when it is not installed).</summary>
    public static AudioStream? Recording(string file)
    {
        var path = "res://assets/audio/" + file;
        if (!RecCache.TryGetValue(path, out var s))
            RecCache[path] = s = ResourceLoader.Exists(path) ? GD.Load<AudioStream>(path) : null;
        return s;
    }

    /// <summary>Stream for a sound name: a random recorded variant when there is one, else the synthesized sound.</summary>
    static AudioStream Stream(string name, ref float volumeDb)
    {
        if (Recorded.TryGetValue(name, out var set))
        {
            var s = Recording(set.Files[Random.Shared.Next(set.Files.Length)]) ?? Recording(set.Files[0]);
            if (s is not null) { volumeDb += set.Gain; return s; }
        }
        return Get(Fallback(name));
    }

    public static bool HasRecording(string name) => Recorded.TryGetValue(name, out var set) && Recording(set.Files[0]) is not null;

    /// <summary>Plays a positional one-shot that frees itself.</summary>
    public static void PlayAt(Node parent, string name, Vector3 pos, float volumeDb = 0, float pitch = 1, float maxDistance = 120)
    {
        var stream = Stream(name, ref volumeDb);
        var p = new AudioStreamPlayer3D
        {
            Stream = stream, VolumeDb = volumeDb, PitchScale = pitch, MaxDistance = maxDistance, UnitSize = 6,
            Bus = WorldBus, AttenuationFilterCutoffHz = 3500, AttenuationFilterDb = -18,   // distant sounds get muffled
        };
        parent.AddChild(p);
        p.GlobalPosition = pos;
        p.Finished += p.QueueFree;
        p.Play();
    }

    // ------------------------------------------------------------------ recorded gunshots (The Free Firearm Sound Library, CC0)

    const string Guns = "res://assets/audio/guns/";
    static readonly Dictionary<string, AudioStream?> GunCache = new();

    static AudioStream? GunStream(string file)
    {
        var path = Guns + file + ".wav";
        if (!GunCache.TryGetValue(path, out var s))
            GunCache[path] = s = ResourceLoader.Exists(path) ? GD.Load<AudioStream>(path) : null;
        return s;
    }

    public static bool GunLoaded(string file) => GunStream(file) is not null;

    /// <summary>Real gunshot. Close by you hear the full recording; far away a muffled distant take that arrives
    /// late (sound travels ~343 m/s), so a sniper 300 m off is seen before it is heard.</summary>
    /// <summary>
    /// A recorded gunshot. Unsuppressed fire is LOUD: the clip is driven ~12 dB into the master limiter (real shots
    /// are 150–165 dB; the limiter squeezes the transient so the body and echo come through at full level), carries
    /// for hundreds of metres, and briefly ducks the rain/wind like your ears do. A suppressed shot is the same weapon
    /// through a low-pass "can": a muffled crack roughly 25 dB quieter that fades out within ~70 m.
    /// </summary>
    public static void PlayGun(Node parent, string sound, Vector3 pos, Vector3 listener, bool suppressed = false)
    {
        var dist = pos.DistanceTo(listener);
        var heavy = sound is "sniper" or "sniper_heavy" or "shotgun" or "shotgun_pump" or "rifle_762" or "rifle_3006" or "rifle_sks";
        // Full-power sniper calibres (.308 / .30-06 / .50): a much bigger crack and boom than anything else.
        var sniper = sound is "sniper" or "sniper_heavy" or "rifle_3006";
        var boost = sniper ? 6f : 0f;
        var pistol = sound.StartsWith("pistol") || sound.StartsWith("smg");
        var shotgun = sound.StartsWith("shotgun");
        // Far-field take of the same family: pistol, shotgun, 7.62 / full-power rifle, or 5.56.
        var farName = pistol ? "distant_pistol" : shotgun ? "distant_shotgun" : heavy ? "distant_762" : "distant_rifle";
        var near = GunStream(sound);
        if (near is null) { PlayAt(parent, sound == "shotgun" ? "shotgun" : heavy ? "shot_heavy" : "shot", pos, heavy ? 8 : 5, (float)GD.RandRange(0.93, 1.07), 600); return; }
        var pitch = (float)GD.RandRange(0.96, 1.04);
        if (suppressed)
        {
            if (dist > 110) return;
            var q = new AudioStreamPlayer3D
            {
                Stream = near, VolumeDb = pistol ? 2 : 5, MaxDb = 12, PitchScale = pitch * 1.12f, MaxDistance = 110, UnitSize = 8,
                Bus = MuffledBus, AttenuationFilterCutoffHz = 2500, AttenuationFilterDb = -18,
            };
            parent.AddChild(q);
            q.GlobalPosition = pos;
            q.Finished += q.QueueFree;
            q.Play();
            return;
        }
        // How far a shot carries (open ground): pistols ~1 km, rifles ~1.4 km, full-power rifles and shotguns ~2 km.
        var range = sniper ? 2800f : heavy ? 2000f : pistol ? 1000f : 1400f;
        if (dist > range) return;
        if (dist < 25) Deafen(parent, Mathf.Lerp(sniper ? 22f : heavy ? 16f : 12f, 4f, dist / 25f));
        if (dist < 120)
        {
            var p = new AudioStreamPlayer3D
            {
                // The .50 uses the .30-06 recording pitched down: a deeper, longer boom.
                Stream = near, VolumeDb = (heavy ? 24 : pistol ? 21 : 23) + boost, MaxDb = 34 + boost, PitchScale = pitch * (sound == "rifle_3006" ? 0.82f : 1f), MaxDistance = 600, UnitSize = 40,
                Bus = WorldBus, AttenuationFilterCutoffHz = 9000, AttenuationFilterDb = -8,
            };
            parent.AddChild(p);
            p.GlobalPosition = pos;
            p.Finished += p.QueueFree;
            p.Play();
            // The pressure wave: the same shot an octave down under it, the chest thump of a rifle or shotgun.
            if (!pistol)
            {
                var thump = new AudioStreamPlayer3D { Stream = near, VolumeDb = (heavy ? 15 : 11) + boost, MaxDb = 26 + boost, PitchScale = pitch * 0.55f, MaxDistance = 300, UnitSize = 30, Bus = WorldBus };
                parent.AddChild(thump);
                thump.GlobalPosition = pos;
                thump.Finished += thump.QueueFree;
                thump.Play();
            }
            // Echo off the surroundings: the far-field take arriving a moment later from the same place.
            if ((GunStream(farName) ?? GunStream(pistol ? "distant_pistol" : "distant_rifle")) is { } echo)
            {
                var e = new AudioStreamPlayer3D { Stream = echo, VolumeDb = (heavy ? 8 : 4) + boost, MaxDb = 18 + boost, PitchScale = pitch, MaxDistance = 900, UnitSize = 60, Bus = WorldBus };
                parent.AddChild(e);
                e.GlobalPosition = pos;
                e.Finished += e.QueueFree;
                parent.GetTree().CreateTimer(0.09 + dist / 900f).Timeout += () => { if (GodotObject.IsInstanceValid(e)) e.Play(); };
            }
            return;
        }
        // Distant: the far-field recording, darker with range, delayed by the speed of sound — still clearly audible.
        var far = GunStream(farName) ?? GunStream(pistol ? "distant_pistol" : "distant_rifle") ?? near;
        var fall = Mathf.Clamp((dist - 120) / (range - 120), 0, 1);
        var d = new AudioStreamPlayer3D
        {
            Stream = far, VolumeDb = (heavy ? 25 : 21) + boost - fall * 14, MaxDb = 31 + boost, PitchScale = pitch * (heavy ? 0.9f : 1f) * (sound == "rifle_3006" ? 0.86f : 1f), MaxDistance = range + 100,
            UnitSize = 160, AttenuationModel = AudioStreamPlayer3D.AttenuationModelEnum.Logarithmic,
            Bus = WorldBus, AttenuationFilterCutoffHz = 3000, AttenuationFilterDb = -18,
        };
        parent.AddChild(d);
        d.GlobalPosition = pos;
        d.Finished += d.QueueFree;
        parent.GetTree().CreateTimer(dist / 343f).Timeout += () => { if (GodotObject.IsInstanceValid(d)) d.Play(); };
    }

    static Tween? _duck;
    /// <summary>A close gunshot leaves the ears "closed" for a moment: rain, wind and other weather sounds dip and come back.</summary>
    static void Deafen(Node parent, float db)
    {
        var bus = AudioServer.GetBusIndex("Weather");
        if (bus < 0) return;
        _duck?.Kill();
        AudioServer.SetBusVolumeDb(bus, -db);
        _duck = parent.GetTree().CreateTween();
        _duck.TweenMethod(Callable.From<float>(v => AudioServer.SetBusVolumeDb(bus, v)), -db, 0f, 1.8f).SetEase(Tween.EaseType.In).SetTrans(Tween.TransitionType.Quad);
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
        var stream = Stream(name, ref volumeDb);
        var p = new AudioStreamPlayer { Stream = stream, VolumeDb = volumeDb, PitchScale = pitch };
        parent.AddChild(p);
        p.Finished += p.QueueFree;
        p.Play();
    }
}
