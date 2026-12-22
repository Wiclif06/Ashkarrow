using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Godot;

namespace Ashkarrow.Core;

public enum HumanoidStyle { Survivor, Infected, InfectedRunner, InfectedMilitary, InfectedBrute }

/// <summary>
/// Character model. Uses rigged, animated Mixamo characters when the files exist in
/// res://assets/characters/mixamo (idle, walk, run, crouch, attack, death driven by <see cref="Speed"/> and the
/// state flags); otherwise falls back to a primitive placeholder with procedural animation. Origin is at the feet,
/// facing -Z.
/// </summary>
public partial class Humanoid : Node3D
{
    public float Speed { get; set; }
    public bool Dead { get; set; }
    public bool Attacking { get; set; }
    public bool Staggering { get; set; }
    public bool Crouching { get; set; }
    /// <summary>0 = weapon at the low ready, 1 = shouldered and aimed along <see cref="AimPitch"/>.</summary>
    public float Aiming { get; set; }
    /// <summary>Remote players: aim state from the network, eased into <see cref="Aiming"/>.</summary>
    public float AimTarget { set => _aimTarget = value; }
    float _aimTarget = -1;
    /// <summary>Look pitch in radians (up positive).</summary>
    public float AimPitch { get; set; }
    ArmPose? _pose;

    // ------------------------------------------------------------------ rigged path

    const string Dir = "res://assets/characters/mixamo/";
    AnimationPlayer? _anim;
    Node3D? _rig;
    string _current = "";
    bool _zombie;
    Skeleton3D? _skeleton;

    /// <summary>Test hook: world position of the first bone whose name ends with <paramref name="suffix"/>.</summary>
    public Vector3? DebugBone(string suffix)
    {
        if (_skeleton is null) return null;
        for (var i = 0; i < _skeleton.GetBoneCount(); i++)
            if (_skeleton.GetBoneName(i).EndsWith(suffix)) return _skeleton.GlobalTransform * _skeleton.GetBoneGlobalPose(i).Origin;
        return null;
    }
    /// <summary>Left foot as drawn, after the pose corrections (tests).</summary>
    public Vector3? DebugFoot { get; private set; }
    int[]? _hitBones;

    /// <summary>
    /// Where a ray meets the body as it is drawn this frame (bone capsules of the animated skeleton): distance along
    /// the ray and the part hit (0 head, 1 torso, 2 arm, 3 leg), or null for a miss. Shots are judged on what the
    /// shooter sees, not on a stand-in cylinder.
    /// </summary>
    public (float T, int Zone)? RayHit(Vector3 from, Vector3 dir, float maxT)
    {
        if (_skeleton is null || !IsVisibleInTree()) return null;
        if (_hitBones is null)
        {
            string[] names = ["Head", "Neck", "Hips", "Spine2", "LeftArm", "LeftForeArm", "LeftHand", "RightArm", "RightForeArm", "RightHand",
                "LeftUpLeg", "LeftLeg", "LeftFoot", "RightUpLeg", "RightLeg", "RightFoot"];
            _hitBones = new int[names.Length];
            for (var n = 0; n < names.Length; n++)
            {
                _hitBones[n] = -1;
                for (var b = 0; b < _skeleton.GetBoneCount(); b++)
                    if (_skeleton.GetBoneName(b).EndsWith(names[n]) && !_skeleton.GetBoneName(b).EndsWith("Top" + names[n])) { _hitBones[n] = b; break; }
            }
        }
        if (_hitBones.Any(b => b < 0)) return null;
        var gx = _skeleton.GlobalTransform;
        Vector3 P(int i) => gx * _skeleton.GetBoneGlobalPose(_hitBones[i]).Origin;
        var scale = _rig?.Scale.X ?? 1f;
        var head = P(0); var neck = P(1);
        var up = (head - neck).Normalized();
        var crown = head + up * 0.2f * scale;
        (float T, int Zone)? best = null;
        void Seg(Vector3 a, Vector3 b, float r, int zone)
        {
            if (RaySegment(from, dir, a, b, r * scale) is { } t && t < maxT && (best is null || t < best.Value.T)) best = (t, zone);
        }
        Seg(head - up * 0.03f * scale, crown, 0.11f, 0);
        // Torso: belly to chest, then a narrower upper chest that stops short of the neck (a shot at the jaw is a head shot).
        var chest = P(3);
        Seg(P(2), chest, 0.155f, 1);
        Seg(chest, neck - (neck - chest).Normalized() * 0.05f * scale, 0.12f, 1);
        Seg(P(4), P(5), 0.065f, 2); Seg(P(5), P(6), 0.055f, 2);
        Seg(P(7), P(8), 0.065f, 2); Seg(P(8), P(9), 0.055f, 2);
        Seg(P(10), P(11), 0.09f, 3); Seg(P(11), P(12), 0.065f, 3);
        Seg(P(13), P(14), 0.09f, 3); Seg(P(14), P(15), 0.065f, 3);
        return best;
    }

    /// <summary>Distance along a ray to a capsule (segment a-b, radius r), approximated at the closest approach.</summary>
    static float? RaySegment(Vector3 o, Vector3 d, Vector3 a, Vector3 b, float r)
    {
        var u = b - a;
        var w = o - a;
        var uu = u.Dot(u); var ud = u.Dot(d); var uw = u.Dot(w); var dw = d.Dot(w);
        var den = uu - ud * ud;
        float s;   // along the segment (0..1)
        float t;   // along the ray
        if (den < 1e-6f) { s = 0; t = -dw; }
        else
        {
            s = Mathf.Clamp((uw - ud * dw) / den, 0, 1);
            t = (a + u * s - o).Dot(d);
        }
        if (t < 0) return null;
        var p = a + u * s;
        var closest = o + d * t;
        var dist = closest.DistanceTo(p);
        if (dist > r) return null;
        return t - Mathf.Sqrt(r * r - dist * dist);
    }

    BoneAttachment3D? _hand;
    Node3D? _held;
    string _heldId = "";

    static readonly Dictionary<HumanoidStyle, string> RigFiles = new()
    {
        [HumanoidStyle.Survivor] = "survivor", [HumanoidStyle.Infected] = "zombie_common", [HumanoidStyle.InfectedRunner] = "zombie_common",   // lean, pale and bloody (the old parasite model was not believable)
        [HumanoidStyle.InfectedMilitary] = "zombie_military", [HumanoidStyle.InfectedBrute] = "zombie_common",   // a big, heavy man, not a monster
    };

    // clip name → (file, loops, nominal speed in m/s used to match the feet to the movement)
    static readonly Dictionary<string, (string File, bool Loop, float Speed)> ZombieClips = new()
    {
        ["idle"] = ("zombie_idle", true, 0), ["walk"] = ("zombie_walk", true, 1.1f), ["run"] = ("zombie_run", true, 4.2f),
        ["attack"] = ("zombie_attack", true, 0), ["death"] = ("zombie_death", false, 0),
    };
    static readonly Dictionary<string, (string File, bool Loop, float Speed)> PlayerClips = new()
    {
        ["idle"] = ("player_idle", true, 0), ["walk"] = ("player_walk", true, 1.45f), ["run"] = ("player_run", true, 5.2f),
        ["crouch"] = ("player_crouch_walk", true, 1.3f), ["death"] = ("player_death", false, 0),
    };

    // Retargeted libraries are shared by every instance of the same character.
    static readonly Dictionary<string, AnimationLibrary?> Libraries = new();
    static readonly Dictionary<string, Animation?> Sources = new();

    /// <param name="model">For survivors: one of the <see cref="Survivors.All"/> ids; falls back to the default survivor.</param>
    public static Humanoid Create(HumanoidStyle style, string? model = null)
    {
        var h = new Humanoid();
        if (!h.BuildRig(style, model)) h.BuildPrimitive(style);
        return h;
    }

    // Realistic Rocketbox bodies for the infected (decayed in the shader); the police one is the military/riot zombie.
    // Everyday Brazilians — jeans, T-shirts, work clothes — plus a few uniforms.
    static readonly string[] ZombieBodies = ["Male_Adult_04", "Male_Adult_08", "Male_Adult_12", "Male_Adult_01", "Female_Adult_01", "Female_Adult_03", "Female_Adult_07", "Female_Adult_12", "Construction_Male_02", "Construction_Male_02", "Medical_Male_02"];
    static readonly string[] BruteBodies = ["Construction_Male_02", "Male_Adult_08", "Male_Adult_12"];

    /// <summary>Test hook: force the infected body (Rocketbox avatar name) of the next zombies created.</summary>
    public static string? DebugZombieBody;

    static bool zombieLookEarly(HumanoidStyle s) => s != HumanoidStyle.Survivor;   // the infected show up in scopes far off

    bool BuildRig(HumanoidStyle style, string? model)
    {
        var file = RigFiles[style];
        var female = false;
        string? rocket = null;
        if (style == HumanoidStyle.Survivor && Survivors.IsValid(model))
        {
            var e = Survivors.All.First(s => s.Id == model);
            female = e.Female;
            if (e.Rocketbox is { } rb && RocketboxRig.Exists(rb)) rocket = rb;
            else if (ResourceLoader.Exists($"{Dir}characters/{model}.fbx")) file = model!;
        }
        else if (style == HumanoidStyle.Survivor && RocketboxRig.Exists("Male_Adult_01")) rocket = "Male_Adult_01";
        else if (style != HumanoidStyle.Survivor)
        {
            string[] pool = style switch
            {
                HumanoidStyle.InfectedMilitary => ["Police_Male_02"],
                HumanoidStyle.InfectedBrute => BruteBodies,
                _ => ZombieBodies,
            };
            var pick = DebugZombieBody ?? pool[(int)(GD.Randi() % (uint)pool.Length)];
            if (RocketboxRig.Exists(pick)) rocket = pick;
        }
        var path = rocket is not null ? RocketboxRig.PathOf(rocket) : $"{Dir}characters/{file}.fbx";
        if (rocket is not null) file = "rb:" + rocket;
        if (!ResourceLoader.Exists(path)) return false;
        _rig = GD.Load<PackedScene>(path).Instantiate<Node3D>();
        _rig.RotationDegrees = new Vector3(0, 180, 0);    // Mixamo and Rocketbox characters face +Z
        AddChild(_rig);
        var zombieLook = style != HumanoidStyle.Survivor;
        foreach (var mi in _rig.FindChildren("*", "MeshInstance3D", true, false))
            if (mi is MeshInstance3D m)
            {
                m.VisibilityRangeEnd = zombieLookEarly(style) ? 1000 : 260; m.VisibilityRangeEndMargin = 20;
                if (rocket is null) SkinLook.Apply(m, style);
            }
        if (rocket is not null)
        {
            var decay = !zombieLook ? 0 : style == HumanoidStyle.InfectedRunner ? 1f : 0.85f;
            var blood = !zombieLook ? 0 : style == HumanoidStyle.InfectedRunner ? 0.9f : 0.75f;
            RocketboxRig.Dress(_rig, rocket, decay, blood);
            female = rocket.StartsWith("Female");
        }
        if (style == HumanoidStyle.InfectedBrute) _rig.Scale = new Vector3(1.2f, 1.16f, 1.22f);
        else if (style == HumanoidStyle.InfectedRunner) _rig.Scale = new Vector3(0.94f, 1.01f, 0.94f);
        _anim = _rig.FindChildren("*", "AnimationPlayer", true, false) is { Count: > 0 } aps ? (AnimationPlayer)aps[0] : null;
        var skeleton = _rig.FindChildren("*", "Skeleton3D", true, false) is { Count: > 0 } sk ? (Skeleton3D)sk[0] : null;
        _skeleton = skeleton;
        if (skeleton is not null && rocket is not null)
        {
            RocketboxRig.Prepare(_rig, skeleton);
            if (OS.GetEnvironment("ASH_RBDEBUG") == "1")
            {
                var chain = "";
                for (Node? n = skeleton; n is not null && n != this; n = n.GetParent()) if (n is Node3D n3) chain += $" {n3.Name}:{n3.Transform.Origin:0.00}/{n3.Scale:0.00}/{n3.RotationDegrees:0}";
                GD.Print($"[autotest] rb {rocket} chain{chain} hipsRest={skeleton.GetBoneGlobalRest(skeleton.FindBone("Hips")).Origin:0.00} headRest={skeleton.GetBoneGlobalRest(skeleton.FindBone("Head")).Origin:0.00}");
            }
        }
        if (skeleton is not null && style == HumanoidStyle.Survivor) NormaliseHeight(skeleton, female);
        if (_anim is null || skeleton is null) return true;   // static model is still better than the placeholder
        _zombie = style != HumanoidStyle.Survivor;
        if (!Libraries.TryGetValue(file, out var lib))
        {
            Libraries[file] = lib = Retarget(skeleton, _zombie ? ZombieClips : PlayerClips);
            if (lib is not null) Gaits[file] = MeasureGaits(skeleton, lib, _zombie);
        }
        if (lib is null) return true;
        _gaits = Gaits[file];
        _anim.Stop();   // the character files carry the clip they were downloaded with
        _anim.AddAnimationLibrary("rig", lib);
        Play("idle");
        // De-synchronise crowds.
        _anim.Seek(GD.Randf() * 2f, true);
        if (!_zombie)
        {
            _stance = new StancePose { Owner = this };
            skeleton.AddChild(_stance);
            _stance.Bind(skeleton);
            // Arms pose after the stance: weapons, and the unarmed prone pose.
            _pose = new ArmPose { Owner = this };
            skeleton.AddChild(_pose);
            _pose.Bind(skeleton);
        }
        else
        {
            _shamble = new ShamblePose { Owner = this };
            skeleton.AddChild(_shamble);
            _shamble.Bind(skeleton);
        }
        return true;
    }

    // ------------------------------------------------------------------ gaits

    /// <summary>A walking or running clip as measured on this skeleton: the ground speed at which its planted foot does
    /// not slide, and where in the clip the left foot is furthest forward (0..1), used to change gait in step.</summary>
    record struct Gait(float Speed, float Phase);
    static readonly Dictionary<string, Dictionary<string, Gait>> Gaits = new();
    Dictionary<string, Gait>? _gaits;

    static Dictionary<string, Gait> MeasureGaits(Skeleton3D sk, AnimationLibrary lib, bool zombie)
    {
        var res = new Dictionary<string, Gait>();
        foreach (var name in new[] { "walk", "run", "crouch" })
            if (lib.HasAnimation(name) && Measure(sk, lib.GetAnimation(name)) is { } g) res[name] = g;
        // Between a stroll and a run people jog: a blend of both clips, matched foot by foot.
        if (!zombie && res.TryGetValue("walk", out var w) && res.TryGetValue("run", out var r))
        {
            lib.AddAnimation("jog", Blend(lib.GetAnimation("walk"), w.Phase, lib.GetAnimation("run"), r.Phase, 0.55f));
            if (Measure(sk, lib.GetAnimation("jog")) is { } j) res["jog"] = j;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "andar")
            GD.Print($"[autotest] gaits {(zombie ? "infected" : "survivor")}: " + string.Join("  ", res.Select(g => $"{g.Key} {g.Value.Speed:0.00} m/s phase {g.Value.Phase:0.00} len {lib.GetAnimation(g.Key).Length:0.00}")));
        return res;
    }

    static int Track(Animation a, string boneSuffix, Animation.TrackType type)
    {
        for (var t = 0; t < a.GetTrackCount(); t++)
            if (a.TrackGetType(t) == type && a.TrackGetPath(t).ToString() is var p && p[(p.IndexOf(':') + 1)..].EndsWith(boneSuffix)) return t;
        return -1;
    }

    /// <summary>Plays the legs of a clip through (forward kinematics) and measures them.</summary>
    static Gait? Measure(Skeleton3D sk, Animation a)
    {
        int Bone(string s) { for (var i = 0; i < sk.GetBoneCount(); i++) if (sk.GetBoneName(i).EndsWith(s)) return i; return -1; }
        int hips = Bone("Hips"), toe = Bone("LeftToeBase"), ankle = Bone("LeftFoot"), head = Bone("Head");
        if (hips < 0 || toe < 0 || ankle < 0 || head < 0) return null;
        var up = (sk.GetBoneGlobalRest(head).Origin - sk.GetBoneGlobalRest(hips).Origin).Normalized();
        var fwd = sk.GetBoneGlobalRest(toe).Origin - sk.GetBoneGlobalRest(ankle).Origin;
        fwd = (fwd - up * fwd.Dot(up)).Normalized();
        var metre = sk.GetBoneGlobalRest(hips).Origin.Dot(up) / 0.95f;
        var root = sk.GetBoneParent(hips) is >= 0 and var hp ? sk.GetBoneGlobalRest(hp) : Transform3D.Identity;
        Transform3D Local(string s, float t)
        {
            var rest = sk.GetBoneRest(Bone(s));
            var tr = Track(a, s, Animation.TrackType.Rotation3D);
            var tp = Track(a, s, Animation.TrackType.Position3D);
            return new Transform3D(tr >= 0 ? new Basis(a.RotationTrackInterpolate(tr, t)) : rest.Basis, tp >= 0 ? a.PositionTrackInterpolate(tp, t) : rest.Origin);
        }
        const int n = 48;
        var f = new float[2, n];
        var h = new float[2, n];
        for (var i = 0; i < n; i++)
        {
            var t = (float)a.Length * i / n;
            var g = root * Local("Hips", t);
            for (var s = 0; s < 2; s++)
            {
                var side = s == 0 ? "Left" : "Right";
                var foot = (g * Local(side + "UpLeg", t) * Local(side + "Leg", t) * Local(side + "Foot", t)).Origin;
                f[s, i] = foot.Dot(fwd) / metre;
                h[s, i] = foot.Dot(up) / metre;
            }
        }
        float sum = 0, cs = 0, sn = 0; var count = 0;
        var step = (float)a.Length / n;
        for (var s = 0; s < 2; s++)
        {
            var low = float.MaxValue;
            for (var i = 0; i < n; i++) low = Mathf.Min(low, h[s, i]);
            for (var i = 0; i < n; i++)
            {
                var v = -(f[s, (i + 1) % n] - f[s, (i + n - 1) % n]) / (2 * step);
                if (h[s, i] < low + 0.035f && v > 0.05f) { sum += v; count++; }
            }
        }
        for (var i = 0; i < n; i++)
        {
            var d = f[0, i] - f[1, i];
            cs += d * Mathf.Cos(Mathf.Tau * i / n); sn += d * Mathf.Sin(Mathf.Tau * i / n);
        }
        return count == 0 ? null : new Gait(sum / count, Mathf.PosMod(Mathf.Atan2(sn, cs) / Mathf.Tau, 1f));
    }

    static Animation Blend(Animation a, float phaseA, Animation b, float phaseB, float k)
    {
        var res = new Animation { Length = Mathf.Lerp((float)a.Length, (float)b.Length, k), LoopMode = Animation.LoopModeEnum.Linear };
        const int n = 32;
        for (var t = 0; t < a.GetTrackCount(); t++)
        {
            var type = a.TrackGetType(t);
            var o = b.FindTrack(a.TrackGetPath(t), type);
            if (o < 0 || type is not (Animation.TrackType.Rotation3D or Animation.TrackType.Position3D)) continue;
            var to = res.AddTrack(type);
            res.TrackSetPath(to, a.TrackGetPath(t));
            for (var i = 0; i <= n; i++)
            {
                var u = i / (float)n;
                double ta = Mathf.PosMod(u + phaseA, 1f) * a.Length, tb = Mathf.PosMod(u + phaseB, 1f) * b.Length;
                if (type == Animation.TrackType.Rotation3D) res.RotationTrackInsertKey(to, u * res.Length, a.RotationTrackInterpolate(t, ta).Normalized().Slerp(b.RotationTrackInterpolate(o, tb).Normalized(), k));
                else res.PositionTrackInsertKey(to, u * res.Length, a.PositionTrackInterpolate(t, ta).Lerp(b.PositionTrackInterpolate(o, tb), k));
            }
        }
        return res;
    }

    /// <summary>Where in its stride the body is (0 = left foot furthest forward), whatever the clip.</summary>
    float Stride => _anim is { CurrentAnimationLength: > 0 } && _gaits is not null && _gaits.TryGetValue(_current, out var g)
        ? Mathf.PosMod((float)(_anim.CurrentAnimationPosition / _anim.CurrentAnimationLength) - g.Phase, 1f) : 0;

    /// <summary>
    /// Mixamo clips downloaded "without skin" use their own bone prefix and proportions. Rename bones to this
    /// character's prefix, keep rotations, keep only the hips translation (scaled to this character's hip height)
    /// and drop tracks for bones the character does not have.
    /// </summary>
    static AnimationLibrary? Retarget(Skeleton3D skeleton, Dictionary<string, (string File, bool Loop, float Speed)> clips)
    {
        var hips = -1;
        for (var b = 0; b < skeleton.GetBoneCount(); b++)
            if (skeleton.GetBoneName(b).EndsWith("Hips")) { hips = b; break; }
        if (hips < 0) return null;
        var hipsName = skeleton.GetBoneName(hips);
        var prefix = hipsName[..^"Hips".Length];
        var hipsHeight = skeleton.GetBoneGlobalRest(hips).Origin.Y;
        var lib = new AnimationLibrary();
        foreach (var (name, (file, loop, _)) in clips)
        {
            var src = Source(file);
            if (src is null) continue;
            var a = (Animation)src.Duplicate(true);
            var srcHipsHeight = 0.97f;   // the clips were exported on the Warrok skeleton
            for (var t = a.GetTrackCount() - 1; t >= 0; t--)
            {
                var p = a.TrackGetPath(t).ToString();
                var colon = p.IndexOf(':');
                if (colon < 0) { a.RemoveTrack(t); continue; }
                var bone = Regex.Replace(p[(colon + 1)..], "^mixamorig\\d*_", prefix);
                if (skeleton.FindBone(bone) < 0) { a.RemoveTrack(t); continue; }
                a.TrackSetPath(t, $"{p[..colon]}:{bone}");
                var type = a.TrackGetType(t);
                if (type == Animation.TrackType.Position3D)
                {
                    if (bone != hipsName) { a.RemoveTrack(t); continue; }
                    var ratio = hipsHeight / srcHipsHeight;
                    var first = a.TrackGetKeyCount(t) > 0 ? (Vector3)a.TrackGetKeyValue(t, 0) : Vector3.Zero;
                    for (var k = 0; k < a.TrackGetKeyCount(t); k++)
                    {
                        var v = (Vector3)a.TrackGetKeyValue(t, k);
                        // Looping locomotion stays in place: movement comes from the game, not the clip.
                        if (loop) v = v with { X = first.X, Z = first.Z };
                        a.TrackSetKeyValue(t, k, v * ratio);
                    }
                }
                else if (type == Animation.TrackType.Scale3D) a.RemoveTrack(t);
                else if (type == Animation.TrackType.Rotation3D && SourceRests.TryGetValue(file, out var rests)
                         && rests.TryGetValue(Regex.Replace(bone, "^" + Regex.Escape(prefix), ""), out var srcRest))
                {
                    // The clip was made on another body (a broad-shouldered brute): copying its rotations as they are
                    // hunches the shoulders and bows the legs. Keep only the motion relative to its rest pose and
                    // apply that on this character's own rest pose.
                    var dstRest = skeleton.GetBoneRest(skeleton.FindBone(bone)).Basis.GetRotationQuaternion();
                    var inv = srcRest.Inverse();
                    for (var k = 0; k < a.TrackGetKeyCount(t); k++)
                    {
                        var q = (Quaternion)a.TrackGetKeyValue(t, k);
                        a.TrackSetKeyValue(t, k, (dstRest * (inv * q)).Normalized());
                    }
                }
            }
            a.LoopMode = loop ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None;
            lib.AddAnimation(name, a);
        }
        return lib;
    }

    /// <summary>Rest rotations of the skeleton each clip was exported on (bone name without its prefix).</summary>
    static readonly Dictionary<string, Dictionary<string, Quaternion>> SourceRests = new();

    static Animation? Source(string file)
    {
        if (Sources.TryGetValue(file, out var cached)) return cached;
        var path = $"{Dir}animations/{file}.fbx";
        Animation? found = null;
        if (ResourceLoader.Exists(path))
        {
            var root = GD.Load<PackedScene>(path).Instantiate();
            if (root.FindChildren("*", "Skeleton3D", true, false) is { Count: > 0 } sks && sks[0] is Skeleton3D sk)
            {
                var rests = new Dictionary<string, Quaternion>();
                for (var b = 0; b < sk.GetBoneCount(); b++)
                    rests[Regex.Replace(sk.GetBoneName(b), @"^mixamorig\d*_", "")] = sk.GetBoneRest(b).Basis.GetRotationQuaternion();
                SourceRests[file] = rests;
            }
            if (root.FindChildren("*", "AnimationPlayer", true, false) is { Count: > 0 } aps && aps[0] is AnimationPlayer ap)
                foreach (var n in ap.GetAnimationList())
                    if (ap.GetAnimation(n) is { } a && a.Length > 0.1f) { found = a; break; }
            root.Free();
        }
        return Sources[file] = found;
    }

    bool EnsureHand()
    {
        if (_hand is not null) return true;
        if (_skeleton is null) return false;
        var bone = -1;
        for (var i = 0; i < _skeleton.GetBoneCount(); i++)
            if (_skeleton.GetBoneName(i).EndsWith("RightHand")) { bone = i; break; }
        if (bone < 0) return false;
        _hand = new BoneAttachment3D { BoneIdx = bone };
        _skeleton.AddChild(_hand);
        return true;
    }

    Node3D? _consumeProp;

    /// <summary>0 = solid, towards 1 = see-through (admin invisibility: the player still sees a faint ghost of himself).</summary>
    public void SetGhost(float transparency)
    {
        foreach (var n in FindChildren("*", "GeometryInstance3D", true, false))
            if (n is GeometryInstance3D g)
            {
                g.Transparency = transparency;
                g.CastShadow = transparency > 0 ? GeometryInstance3D.ShadowCastingSetting.Off : GeometryInstance3D.ShadowCastingSetting.On;
            }
    }

    /// <summary>While eating, drinking or applying a medical item: that item in the right hand instead of the weapon (null puts the weapon back).</summary>
    public void ShowConsumeProp(string? def)
    {
        _consumeProp?.QueueFree();
        _consumeProp = null;
        if (_held is not null && IsInstanceValid(_held)) _held.Visible = def is null;
        if (def is null || !EnsureHand() || Props.Item(def) is not { } prop) return;
        foreach (var n in prop.FindChildren("*", "MeshInstance3D", true, false))
            if (n is MeshInstance3D m) m.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        var holder = new Node3D();
        holder.AddChild(prop);
        _hand!.AddChild(holder);
        _consumeProp = holder;
        Callable.From(() =>
        {
            if (!IsInstanceValid(holder) || !holder.IsInsideTree()) return;
            var inherited = Mathf.Max(_hand.GlobalBasis.Scale.X, 1e-4f);
            holder.Scale = Vector3.One / inherited;
            // In the palm: a little along the fingers and out of the palm, upright against the thumb.
            holder.Position = new Vector3(0.02f, 0.085f, 0.035f) / inherited;
            holder.RotationDegrees = new Vector3(0, 0, 90);
        }).CallDeferred();
    }

    /// <summary>Puts the weapon model in the character's right hand (visible to everyone in third person).</summary>
    public void SetHeld(string weaponId)
    {
        if (weaponId == _heldId) return;
        _heldId = weaponId;
        _held?.QueueFree();
        _held = null;
        var look = WeaponModels.For(weaponId);
        if (look is null && _pose is not null) { _pose.Look = null; _pose.Active = true; }
        if (look is null || !EnsureHand()) return;
        // Firearms are held with both arms (low ready / aimed); melee weapons follow the animation.
        var firearm = ItemRules.Weapons.TryGetValue(WeaponModels.Base(weaponId), out var wd) && wd.Mode != FireMode.Melee;
        if (firearm && _pose is null)
        {
            _pose = new ArmPose { Owner = this };
            _skeleton.AddChild(_pose);
            _pose.Bind(_skeleton);
        }
        if (_pose is not null) { _pose.Look = firearm ? look : null; _pose.Active = true; }
        _held = new Node3D();
        var mesh = new MeshInstance3D { Mesh = look.Mesh, RotationDegrees = look.HandRotation, VisibilityRangeEnd = 120 };
        _held.AddChild(mesh);
        _hand.AddChild(_held);
        // The rig is imported in centimetres under a scaled root: undo the inherited scale so the gun keeps its real size.
        Callable.From(() =>
        {
            if (_held is null || !IsInstanceValid(_held) || !_held.IsInsideTree()) return;
            var inherited = _hand.GlobalBasis.Scale.X;
            var k = inherited > 1e-4f ? look.HandScale / inherited : look.HandScale;
            _held.Scale = Vector3.One * k;
            _held.Position = look.HandOffset / Mathf.Max(inherited, 1e-4f);
        }).CallDeferred();
    }

    string _outfit = "";
    List<Node> _outfitNodes = new();

    /// <summary>Shows the worn clothing (comma-separated item definition ids) on the character.</summary>
    public void SetOutfit(string defs)
    {
        if (defs == _outfit) return;
        _outfit = defs;
        foreach (var n in _outfitNodes) if (IsInstanceValid(n)) n.QueueFree();
        _outfitNodes = new();
        if (_rig is null || _skeleton is null || defs == "") return;
        var all = defs.Split(',', System.StringSplitOptions.RemoveEmptyEntries);
        var worn = all.Where(d => !d.StartsWith('@')).ToArray();
        _outfitNodes = Outfit.Dress(this, _rig, _skeleton, worn);
        // Weapons carried on the body: long gun across the back, pistol in the thigh holster, blade or tool on the belt.
        var bag = worn.FirstOrDefault(d => ItemRules.BagRoom.ContainsKey(d) && d != "bag_waist");
        foreach (var token in all.Where(d => d.StartsWith('@')))
        {
            var colon = token.IndexOf(':');
            if (colon < 0) continue;
            if (Outfit.Slung(this, _skeleton, token[1..colon], token[(colon + 1)..], bag) is { } node) _outfitNodes.Add(node);
        }
    }

    void Play(string clip, float blend = 0.25f)
    {
        if (_anim is null || _current == clip || !_anim.HasAnimation($"rig/{clip}")) return;
        // From one gait to another the feet keep their place in the stride.
        var stride = _gaits is not null && _gaits.ContainsKey(_current) && _gaits.TryGetValue(clip, out var next) ? Mathf.PosMod(Stride + next.Phase, 1f) : -1;
        _current = clip;
        _anim.Play($"rig/{clip}", blend);
        if (stride >= 0) _anim.Seek(stride * _anim.CurrentAnimationLength);
    }

    /// <summary>Lying on the ground (survivors).</summary>
    public bool Prone { get; set; }
    /// <summary>Sitting at the controls of a vehicle: legs bent to the pedals (or footpegs), hands on the wheel
    /// (or the handlebars, leaning over the tank on a bike).</summary>
    public bool Seated { get; set; }
    public bool SeatedBike { get; set; }
    /// <summary>Seated driver: steering wheel / handlebar turn (-1..1, + = left), the right hand on the ignition key
    /// (0..1, turning it past 0.6) and the head folded away for the cockpit camera.</summary>
    public float SeatSteer { get; set; }
    public float KeyReach { get; set; }
    public bool HideHead { get; set; }
    /// <summary>Hurt leg (fracture or badly wounded): an uneven, limping gait.</summary>
    public bool Limp { get; set; }
    float _limpW, _land, _airT;
    bool _wasAir;
    /// <summary>World positions of the steering wheel grips and the ignition key (cars), when known.</summary>
    public Vector3? GripLeft { get; set; }
    public Vector3? GripRight { get; set; }
    public Vector3? KeyAt { get; set; }
    /// <summary>Off the ground (jumping or falling): legs tuck up.</summary>
    public bool Airborne { get; set; }
    /// <summary>Vaulting or climbing over a wall: hands planted on the top, the legs swing over beside them.</summary>
    public bool Vaulting { get; set; }
    float _vaultT, _vaultW;
    /// <summary>Weight of the vault pose (0..1, smoothed).</summary>
    public float VaultWeight => Mathf.SmoothStep(0, 1, _vaultW);
    /// <summary>How far through the vault the body is (0 = hands just planted, 1 = over).</summary>
    public float VaultPhase => _vaultT;
    StancePose? _stance;
    float _proneW, _crawl;
    /// <summary>0 = standing, 1 = fully lying down (smoothed).</summary>
    public float ProneWeight => Mathf.SmoothStep(0, 1, _proneW);
    /// <summary>0 = standing, 1 = kneeling at rest (smoothed).</summary>
    public float CrouchWeight => _stance is null ? 0 : Mathf.SmoothStep(0, 1, _stance.Crouch);

    float _slashT;
    /// <summary>Melee strike in progress: 0 → 1 over the swing (0 when idle).</summary>
    public float SlashPhase => _slashT > 0 ? 1 - _slashT : 0;
    /// <summary>Start a melee strike (knife / machete / axe / fists): wind-up over the right shoulder, diagonal cut.</summary>
    public void TriggerSlash() => _slashT = 1;
    /// <summary>Hand-to-mouth weight while eating or drinking (0..1, set by the owner).</summary>
    public float Consume { get; set; }

    void UpdateRig(float d)
    {
        _slashT = Mathf.MoveToward(_slashT, 0, d * 2.3f);
        _reloadT = Mathf.MoveToward(_reloadT, 0, d);
        _recoilKick = Mathf.MoveToward(_recoilKick, 0, d * 9f);
        _vaultW = Mathf.MoveToward(_vaultW, Vaulting && !Dead ? 1f : 0f, d * (Vaulting ? 9f : 5f));
        _vaultT = Vaulting ? Mathf.Min(1, _vaultT + d / 0.6f) : _vaultW < 0.01f ? 0 : _vaultT;
        if (_anim is null) return;
        var clips = _zombie ? ZombieClips : PlayerClips;
        string clip;
        var crouchMoving = Crouching && !Prone && Speed > 0.25f;
        if (Dead) clip = "death";
        else if (Attacking && _zombie) clip = "attack";
        else if (Prone && !_zombie) clip = "idle";
        else if (crouchMoving && !_zombie) clip = "crouch";
        else if (Speed > (_zombie ? 2.6f : _current == "run" ? 4.2f : 4.8f)) clip = "run";
        else if (!_zombie && _anim.HasAnimation("rig/jog") && !(Limp && Speed < 2.4f) && Speed > (_current == "jog" ? 2f : 2.4f)) clip = "jog";
        else if (Speed > 0.25f) clip = "walk";
        else clip = "idle";
        Play(clip, clip == "death" ? 0.15f : 0.25f);
        // Feet follow the actual movement speed.
        var nominal = clips.TryGetValue(clip, out var c) ? c.Speed : 0;
        if (!_zombie && _gaits is not null && _gaits.TryGetValue(clip, out var gait)) nominal = gait.Speed * (clip == "jog" ? StancePose.JogStride : 1f);
        Travel(d);
        // The infected shamble: their walk clip is hurried into a lurch instead of a sprint.
        _anim.SpeedScale = nominal > 0 ? Mathf.Clamp(Speed / nominal, 0.5f, _zombie && clip == "walk" ? 2.4f : 1.8f) : 1f;
        // A limp hurries off the bad leg: that half of the stride plays faster.
        if (_limpW > 0.01f && clip == "walk" && _anim.CurrentAnimationLength > 0)
            _anim.SpeedScale *= 1f + 0.8f * _limpW * Mathf.Max(0, Mathf.Sin((float)(_anim.CurrentAnimationPosition / _anim.CurrentAnimationLength) * Mathf.Tau));
        // Walking backwards the same steps are taken in reverse.
        if (_backwards && nominal > 0 && !_zombie) _anim.SpeedScale = -_anim.SpeedScale;
        // Procedural stances on top of the clips: crouched at rest (hips down, knees bent, feet planted), legs tucked
        // in the air; lying flat on the belly when prone.
        if (_stance is not null)
        {
            var alive = !Dead;
            _stance.Crouch = Mathf.MoveToward(_stance.Crouch, alive && Crouching && !Prone && !crouchMoving ? 1f : 0f, d * 5f);
            _stance.Air = Mathf.MoveToward(_stance.Air, alive && Airborne && !Prone && !Vaulting && !Seated ? 1f : 0f, d * (Airborne ? 7f : 10f));
            _stance.Seat = Mathf.MoveToward(_stance.Seat, alive && Seated ? 1f : 0f, d * 6f);
            _stance.Bike = SeatedBike;
            _stance.Steer = SeatSteer;
            _stance.Key = KeyReach;
            _stance.NoHead = HideHead && Seated;
            // Landing: the longer the fall, the deeper the knees give.
            if (Airborne) _airT += d;
            if (_wasAir && !Airborne && !Seated && !Prone) _land = Mathf.Clamp(_airT * 1.4f, 0.3f, 1f);
            if (!Airborne) _airT = 0;
            _wasAir = Airborne;
            _land = Mathf.MoveToward(_land, 0, d * 3.2f);
            _stance.Land = alive ? Mathf.SmoothStep(0, 1, _land) : 0;
            _limpW = Mathf.MoveToward(_limpW, alive && Limp && !Seated && !Prone ? 1f : 0f, d * 2f);
            _stance.Limp = _limpW * Mathf.Clamp(Speed / 0.8f, 0, 1);
            _stance.Run = alive && !Crouching && !Seated ? Mathf.SmoothStep(3.8f, 5.6f, Speed) : 0;
            _stance.Phase = _anim.CurrentAnimationLength > 0 ? (float)(_anim.CurrentAnimationPosition / _anim.CurrentAnimationLength) : 0;
            _stance.Life = alive && !_firstPerson && !Seated && _near;
            _stance.Stride = Stride * Mathf.Tau;
            _stance.Step = d;
            _stance.MoveW = Mathf.MoveToward(_stance.MoveW, Mathf.Clamp(Speed / 1.4f, 0, 1), d * 5f);
            _stance.MoveYaw = _moveYaw;
            _stance.Short = Mathf.MoveToward(_stance.Short, _current == "jog" ? 1 : 0, d * 6f);
            _stance.LeanSide = _leanSide;
            _stance.LeanFwd = _leanFwd;
            _stance.Time += d;
        }
        if (_shamble is not null)
        {
            _shamble.Near = _near && !Dead;
            _shamble.Time += d;
            _shamble.Hunting = Mathf.MoveToward(_shamble.Hunting, Speed > 1.6f || Attacking ? 1 : 0, d * 2f);
            _shamble.MoveW = Mathf.Clamp(Speed, 0, 1);
            _shamble.Stride = Stride * Mathf.Tau;
            _shamble.Hit = Mathf.MoveToward(_shamble.Hit, Staggering && !Dead ? 1 : 0, d * (Staggering ? 12f : 3f));
        }
        _proneW = Mathf.MoveToward(_proneW, Prone && !Dead && !_zombie ? 1f : 0f, d * 3f);
        var p = Mathf.SmoothStep(0, 1, _proneW);
        if (_stance is not null) { _stance.Prone = p; _stance.Crawl = Prone ? _crawl : 0; _stance.Moving = Mathf.Clamp(Speed, 0, 1); _stance.Vault = VaultWeight; _stance.VaultPhase = _vaultT; }
        _crawl += d * Mathf.Clamp(Speed, 0, 2) * 6f;
        var wiggle = Prone ? Mathf.Sin(_crawl) * Mathf.Clamp(Speed, 0, 1) * 0.07f : 0f;
        if (_rig is not null)
        {
            // Hit reaction: brief lean back on top of the animation. Prone: pitched forward onto the belly, the body
            // centred over the player's position (head forward), just above the ground.
            var lean = Mathf.Lerp(_rig.Rotation.X - _proneTilt, Staggering && !Dead ? -0.3f : 0f, d * 14f);
            _proneTilt = p * Mathf.Pi / 2;
            _rig.Rotation = new Vector3(lean + _proneTilt, Mathf.Pi, wiggle);
            _rig.Position = new Vector3(0, 0.14f * p, 0.82f * p);
        }
    }

    float _proneTilt;

    // ------------------------------------------------------------------ travel: which way the body is really going

    ShamblePose? _shamble;
    Vector3 _lastAt, _vel, _lastVel;
    float _moveYaw, _leanSide, _leanFwd, _lastYaw, _yawRate, _nearCheck;
    bool _backwards, _near = true, _hasLast;
    /// <summary>Direction the legs walk in relative to the body (radians, right positive) and whether they step backwards (tests).</summary>
    public (float Yaw, bool Backwards) DebugTravel => (_moveYaw, _backwards);

    /// <summary>Velocity from the actual motion (works the same for the player, other players and test puppets): the
    /// hips turn towards it when strafing, the steps reverse when backing off, and the body leans into turns and starts.</summary>
    void Travel(float d)
    {
        _nearCheck -= d;
        if (_nearCheck <= 0 && IsInsideTree())
        {
            _nearCheck = 0.3f + GD.Randf() * 0.1f;
            _near = GetViewport().GetCamera3D() is not { } cam || cam.GlobalPosition.DistanceSquaredTo(GlobalPosition) < (_zombie ? 38f * 38f : 70f * 70f);
        }
        if (_zombie || _firstPerson || d <= 0) return;
        var at = GlobalPosition;
        var v = _hasLast ? (at - _lastAt) / d : Vector3.Zero;
        _lastAt = at; _hasLast = true;
        v.Y = 0;
        if (v.LengthSquared() > 400) v = Vector3.Zero;   // teleported
        _vel = _vel.Lerp(v, 1 - Mathf.Exp(-d * 9f));
        var local = GlobalBasis.Orthonormalized().Inverse() * _vel;
        var acc = GlobalBasis.Orthonormalized().Inverse() * ((_vel - _lastVel) / d);
        _lastVel = _vel;
        var target = 0f;
        if (_vel.Length() > 0.35f && !Prone && !Airborne)
        {
            var ang = Mathf.Atan2(local.X, -local.Z);
            // Past the side the legs go backwards (with some slack, so a pure strafe does not flicker between the two).
            if (Mathf.Abs(ang) > (_backwards ? 1.5f : 1.85f)) { _backwards = true; ang -= Mathf.Sign(ang) * Mathf.Pi; }
            else _backwards = false;
            target = Mathf.Clamp(ang, -1.2f, 1.2f);
        }
        else if (_vel.Length() <= 0.35f) _backwards = false;
        _moveYaw = Mathf.Lerp(_moveYaw, target, 1 - Mathf.Exp(-d * 9f));
        var yaw = GlobalRotation.Y;
        _yawRate = Mathf.Lerp(_yawRate, Mathf.Clamp(Mathf.AngleDifference(_lastYaw, yaw) / d, -8, 8), 1 - Mathf.Exp(-d * 8f));
        _lastYaw = yaw;
        // Turning at speed leans inwards (positive yaw rate = turning left); starting off leans forward, stopping back.
        _leanSide = Mathf.Lerp(_leanSide, Mathf.Clamp(-_yawRate * _vel.Length() * 0.012f + acc.X * 0.012f, -0.16f, 0.16f), 1 - Mathf.Exp(-d * 6f));
        _leanFwd = Mathf.Lerp(_leanFwd, Mathf.Clamp(-acc.Z * 0.014f, -0.12f, 0.14f), 1 - Mathf.Exp(-d * 6f));
    }

    float _reloadT, _reloadDur = 2;
    /// <summary>Reload in progress as others see it: 0 → 1 (0 when idle).</summary>
    public float ReloadPhase => _reloadT > 0 ? 1 - _reloadT / _reloadDur : 0;
    public void TriggerReload(float seconds) { _reloadDur = Mathf.Max(0.4f, seconds); _reloadT = _reloadDur; }

    float _recoilKick;
    /// <summary>Shot recoil on the body (0..1): the gun punches back into the shoulder.</summary>
    public float RecoilKick => _recoilKick;
    public void TriggerRecoil() => _recoilKick = 1;

    /// <summary>
    /// Makes the infected individuals instead of copies of one clip: each has its own hunch, a head hanging to a side,
    /// one dead arm, a dragging gait and the odd spasm; hunting, the good arm reaches out.
    /// </summary>
    public partial class ShamblePose : SkeletonModifier3D
    {
        public Humanoid Owner = null!;
        public bool Near = true;
        public float Time, Hunting, MoveW, Stride, Hit;
        int _spine = -1, _spine2 = -1, _neck = -1, _head = -1, _hips = -1;
        readonly int[] _arm = [-1, -1], _fore = [-1, -1], _hand = [-1, -1];
        float _tilt, _hunch, _twist, _drag, _rate; int _good;

        public void Bind(Skeleton3D sk)
        {
            int Find(string s) { for (var i = 0; i < sk.GetBoneCount(); i++) if (sk.GetBoneName(i).EndsWith(s)) return i; return -1; }
            _hips = Find("Hips"); _spine = Find("Spine"); _spine2 = Find("Spine2"); _neck = Find("Neck"); _head = Find("Head");
            for (var s = 0; s < 2; s++)
            {
                var side = s == 0 ? "Left" : "Right";
                _arm[s] = Find(side + "Arm"); _fore[s] = Find(side + "ForeArm"); _hand[s] = Find(side + "Hand");
            }
            _tilt = (float)GD.RandRange(-0.42, 0.42);
            _hunch = (float)GD.RandRange(0.04, 0.3);
            _twist = (float)GD.RandRange(-0.22, 0.22);
            _drag = GD.Randf() < 0.5f ? (float)GD.RandRange(0.05, 0.13) : 0.02f;
            _rate = (float)GD.RandRange(0.7, 1.4);
            _good = GD.RandRange(0, 1);
            Time = GD.Randf() * 50;
        }

        public override void _ProcessModificationWithDelta(double delta)
        {
            if (!Near || _hips < 0 || _spine < 0 || _head < 0) return;
            var sk = GetSkeleton();
            if (sk is null) return;
            var toSkel = sk.GlobalTransform.AffineInverse() * Owner.GlobalTransform;
            var metre = (toSkel.Basis * Vector3.Up).Length();
            var up = (toSkel.Basis * Vector3.Up).Normalized();
            var fwd = (toSkel.Basis * Vector3.Forward).Normalized();
            var right = (toSkel.Basis * Vector3.Right).Normalized();
            var t = Time * _rate;
            var calm = 1 - Hunting * 0.6f;
            // Lurch: the trunk falls over the bad leg at every other step.
            var lurch = Mathf.Sin(Stride) * _drag * MoveW;
            StancePose.Bend(sk, _spine, right, -_hunch * (1 - 0.35f * Hunting) - 0.05f * Mathf.Sin(t * 0.8f) + Hit * 0.45f);
            StancePose.Bend(sk, _spine, fwd, lurch + 0.05f * Mathf.Sin(t * 0.53f) * calm);
            StancePose.Bend(sk, _spine2, up, _twist * calm + 0.06f * Mathf.Sin(t * 0.41f) + Hit * _twist * 2);
            // Head hangs, rolls slowly and jerks now and then.
            var spasm = Mathf.Max(0, Mathf.Sin(t * 1.7f) * Mathf.Sin(t * 0.61f + 1) - 0.82f) * 5.5f * Mathf.Sin(t * 34f);
            StancePose.Bend(sk, _neck, right, _hunch * 0.6f * Hunting - 0.12f * calm);
            StancePose.Bend(sk, _head, fwd, _tilt * calm + 0.08f * Mathf.Sin(t * 0.7f) + spasm * 0.16f);
            StancePose.Bend(sk, _head, up, 0.14f * Mathf.Sin(t * 0.37f) * calm + spasm * 0.1f);
            if (Hunting < 0.01f || Owner.Attacking) return;
            // Reaching for the prey with the good arm; the other trails.
            var a = _good;
            if (_arm[a] < 0 || _fore[a] < 0 || _hand[a] < 0) return;
            var sh = sk.GetBoneGlobalPose(_arm[a]).Origin;
            var sg = a == 0 ? -1f : 1f;
            var now = sk.GetBoneGlobalPose(_hand[a]).Origin;
            var reach = sh + (fwd * (0.44f + 0.04f * Mathf.Sin(t * 3.1f)) + up * (0.02f + 0.07f * Mathf.Sin(t * 2.3f)) - right * sg * 0.08f) * metre;
            ArmPose.Solve(sk, _arm[a], _fore[a], _hand[a], now.Lerp(reach, Hunting * 0.8f), sh + (right * sg * 0.4f - up * 0.4f) * metre);
        }
    }

    /// <summary>
    /// Crouch at rest and jump poses: the hips drop (crouch) or the feet lift (air), and two-bone IK keeps the feet
    /// where the stance wants them with the knees forward. Runs before the weapon pose.
    /// </summary>
    public partial class StancePose : SkeletonModifier3D
    {
        public Humanoid Owner = null!;
        public float Crouch, Air, Prone, Crawl, Moving, Vault, VaultPhase, Seat, Steer, Key, Limp, Run, Land, Phase;
        public bool Bike, NoHead;
        /// <summary>Everything that makes a standing body look alive: strafing hips, feet on the real ground, breathing,
        /// leaning, looking where it aims. Off for far bodies and the first-person arms.</summary>
        public bool Life;
        /// <summary>The blended jog reaches as far as a run; people jog in shorter, quicker steps.</summary>
        public const float JogStride = 0.7f;
        public float Short;
        public float Stride, MoveW, MoveYaw, LeanSide, LeanFwd, Time, Step;
        float _gl, _gr;
        Vector3 _nl = Vector3.Up, _nr = Vector3.Up;
        int _spine2 = -1;
        int _hips = -1, _spine = -1, _neck = -1, _head = -1, _lu = -1, _ll = -1, _lf = -1, _ru = -1, _rl = -1, _rf = -1;
        int _la = -1, _lfa = -1, _lh = -1, _ra = -1, _rfa = -1, _rh = -1;

        public void Bind(Skeleton3D sk)
        {
            int Find(string suffix)
            {
                for (var i = 0; i < sk.GetBoneCount(); i++)
                    if (sk.GetBoneName(i).EndsWith(suffix)) return i;
                return -1;
            }
            _hips = Find("Hips"); _spine = Find("Spine"); _spine2 = Find("Spine2"); _neck = Find("Neck"); _head = Find("Head");
            _lu = Find("LeftUpLeg"); _ll = Find("LeftLeg"); _lf = Find("LeftFoot");
            _ru = Find("RightUpLeg"); _rl = Find("RightLeg"); _rf = Find("RightFoot");
            _la = Find("LeftArm"); _lfa = Find("LeftForeArm"); _lh = Find("LeftHand");
            _ra = Find("RightArm"); _rfa = Find("RightForeArm"); _rh = Find("RightHand");
        }

        public override void _ProcessModificationWithDelta(double delta)
        {
            if (!Life && Crouch < 0.005f && Air < 0.005f && Prone < 0.005f && Vault < 0.005f && Seat < 0.005f && Limp < 0.005f && Run < 0.005f && Land < 0.005f) return;
            var sk = GetSkeleton();
            if (sk is null || _hips < 0 || _lu < 0 || _ll < 0 || _lf < 0 || _ru < 0 || _rl < 0 || _rf < 0) return;
            var toSkel = sk.GlobalTransform.AffineInverse() * Owner.GlobalTransform;
            var up = (toSkel.Basis * Vector3.Up).Normalized();
            var fwd = (toSkel.Basis * Vector3.Forward).Normalized();
            var right = (toSkel.Basis * Vector3.Right).Normalized();
            var lu = sk.GetBoneGlobalPose(_lu).Origin;
            var legLen = lu.DistanceTo(sk.GetBoneGlobalPose(_ll).Origin) + sk.GetBoneGlobalPose(_ll).Origin.DistanceTo(sk.GetBoneGlobalPose(_lf).Origin);
            var lFoot = sk.GetBoneGlobalPose(_lf);
            var rFoot = sk.GetBoneGlobalPose(_rf);
            var c = Mathf.SmoothStep(0, 1, Crouch);
            var a = Mathf.SmoothStep(0, 1, Air);
            var p = Prone;

            if (Seat > 0.005f)
            {
                // Seated driver: thighs forward from the hips (car: knees up to the pedals; bike: knees gripping the
                // tank, feet on the pegs below), torso upright (car) or leaning over the tank (bike), hands forward on
                // the wheel or out to the grips. The owner's origin is placed so the hips sit on the seat.
                var s = Mathf.SmoothStep(0, 1, Seat);
                var lHip = sk.GetBoneGlobalPose(_lu).Origin;
                var rHip = sk.GetBoneGlobalPose(_ru).Origin;
                if (_spine >= 0) Bend(sk, _spine, right, (Bike ? -0.62f : 0.06f) * s);
                if (_neck >= 0 && Bike) Bend(sk, _neck, right, 0.32f * s);   // eyes up the road
                Vector3 Foot(Vector3 hip, float side) => Bike
                    ? hip - fwd * legLen * 0.02f - up * legLen * 0.6f + right * side * legLen * 0.2f
                    : hip + fwd * legLen * 0.78f - up * legLen * 0.5f + right * side * legLen * 0.03f;
                Leg(sk, _lu, _ll, _lf, lFoot, lFoot.Origin.Lerp(Foot(lHip, -1), s), fwd + up * 0.6f, legLen);
                Leg(sk, _ru, _rl, _rf, rFoot, rFoot.Origin.Lerp(Foot(rHip, 1), s), fwd + up * 0.6f, legLen);
                if (_la >= 0 && _lfa >= 0 && _lh >= 0 && _ra >= 0 && _rfa >= 0 && _rh >= 0)
                {
                    var hipMid = (lHip + rHip) / 2;
                    // The wheel's column leans back towards the driver; the hands turn round it with the steering.
                    var wheelC = hipMid + fwd * legLen * 0.52f + up * legLen * 0.52f;
                    var column = (fwd * 0.45f + up).Normalized();
                    var key = Bike ? 0 : Mathf.Clamp(Key, 0, 1);
                    foreach (var (arm, fore, hand, side) in new[] { (_la, _lfa, _lh, -1f), (_ra, _rfa, _rh, 1f) })
                    {
                        var sh = sk.GetBoneGlobalPose(arm).Origin;
                        Vector3 grip;
                        if (Bike)
                        {
                            // Handlebars swing about the head stock: one grip forward, the other back.
                            grip = hipMid + fwd * legLen * (0.72f - side * Steer * 0.12f) + up * legLen * 0.16f + right * side * legLen * 0.32f;
                        }
                        else if ((side < 0 ? Owner.GripLeft : Owner.GripRight) is { } gw)
                        {
                            // The real rim and key of this car.
                            var inv = sk.GlobalTransform.AffineInverse();
                            grip = inv * gw;
                            if (side > 0 && key > 0 && Owner.KeyAt is { } kw)
                                grip = grip.Lerp(inv * kw, Mathf.SmoothStep(0, 1, Mathf.Min(key * 1.6f, 1)));
                        }
                        else
                        {
                            var rim = right * side * legLen * 0.2f;
                            grip = wheelC + new Basis(column, Steer * 1.6f) * rim;
                            // The right hand leaves the wheel for the key on the right of the column.
                            if (side > 0 && key > 0)
                                grip = grip.Lerp(wheelC + right * legLen * 0.3f - up * legLen * 0.16f + fwd * legLen * 0.04f, Mathf.SmoothStep(0, 1, Mathf.Min(key * 1.6f, 1)));
                        }
                        var handNow = sk.GetBoneGlobalPose(hand).Origin;
                        ArmPose.Solve(sk, arm, fore, hand, handNow.Lerp(grip, s), sh - up * legLen * 0.5f + right * side * legLen * 0.35f);
                        if (side > 0 && key > 0.6f)
                        {
                            // Turning the key: the wrist rolls clockwise.
                            var hg = sk.GetBoneGlobalPose(hand);
                            hg.Basis = new Basis(new Quaternion(fwd, -1.1f * (key - 0.6f) / 0.4f)) * hg.Basis;
                            sk.SetBoneGlobalPose(hand, hg);
                        }
                    }
                }
                if (NoHead && _head >= 0)
                {
                    // Cockpit camera sits where the eyes are: fold the head (and hair, hat) away.
                    var hd = sk.GetBoneGlobalPose(_head);
                    hd.Basis = hd.Basis.Scaled(Vector3.One * 0.01f);
                    sk.SetBoneGlobalPose(_head, hd);
                }
                return;
            }

            if (p > 0.005f)
            {
                // Lying on the belly (the whole rig is pitched forward): raise the head to look ahead, spread the
                // legs a little with the toes on the ground, and paddle them while crawling.
                Bend(sk, _neck, right, 0.62f * p);
                Bend(sk, _head, right, 0.55f * p);
                var paddle = Mathf.Sin(Crawl) * Moving;
                foreach (var (bone, side, ph) in new[] { (_lu, -1f, 1f), (_ru, 1f, -1f) })
                {
                    var g = sk.GetBoneGlobalPose(bone);
                    g.Basis = new Basis(new Quaternion(up, (side * 0.14f + 0.2f * paddle * ph) * p)) * g.Basis;
                    sk.SetBoneGlobalPose(bone, g);
                }
                foreach (var bone in new[] { _ll, _rl })
                {
                    var g = sk.GetBoneGlobalPose(bone);
                    g.Basis = new Basis(new Quaternion(right, 0.75f * p)) * g.Basis;   // legs straight, toes on the ground
                    sk.SetBoneGlobalPose(bone, g);
                }
                return;
            }

            if (Vault > 0.005f)
            {
                // Speed vault (as a free-runner does it over a waist-high wall): the left hand plants on the top, the
                // body leans onto it and the hips roll towards that side while both knees vTuck up together and swing
                // over beside the hand, then the legs reach down ahead for the landing and the body straightens.
                var v = Vault;
                var ph = Mathf.Clamp(VaultPhase, 0, 1);
                var vTuck = Mathf.SmoothStep(0, 0.35f, ph) * (1 - Mathf.SmoothStep(0.72f, 1, ph));
                var over = Mathf.Sin(Mathf.Clamp((ph - 0.1f) / 0.75f, 0, 1) * Mathf.Pi);
                var land = Mathf.SmoothStep(0.7f, 1, ph);
                var hp = sk.GetBoneGlobalPose(_hips);
                hp.Basis = new Basis(new Quaternion(fwd, -0.42f * over * v)) * new Basis(new Quaternion(up, 0.25f * over * v)) * hp.Basis;
                hp.Origin += right * legLen * 0.12f * over * v;
                sk.SetBoneGlobalPose(_hips, hp);
                Bend(sk, _spine, right, -0.5f * v * (1 - 0.6f * land));
                Bend(sk, _spine, fwd, 0.3f * over * v);       // the shoulders lean onto the planted hand
                Bend(sk, _neck, right, 0.35f * v);            // head up, eyes on the landing
                Bend(sk, _neck, fwd, -0.25f * over * v);
                var lift = up * legLen * (0.12f + 0.6f * vTuck) * v;
                var side = right * legLen * 0.8f * over * v;
                var ahead = fwd * legLen * (-0.05f + 0.55f * ph) * v;
                Leg(sk, _lu, _ll, _lf, lFoot, lFoot.Origin + lift + side + ahead, fwd, legLen);
                Leg(sk, _ru, _rl, _rf, rFoot, rFoot.Origin + lift * 0.92f + side * 1.1f + ahead * 0.9f, fwd, legLen);
                return;
            }

            if (Life)
            {
                var metre = (toSkel.Basis * Vector3.Up).Length();
                var grounded = 1 - a;
                // Strafing: the hips and legs turn to where the body goes, the trunk keeps facing the aim.
                if (Mathf.Abs(MoveYaw) > 0.01f)
                {
                    Bend(sk, _hips, up, -MoveYaw);
                    Bend(sk, _spine, up, MoveYaw * 0.5f);
                    Bend(sk, _spine2, up, MoveYaw * 0.5f);
                    lFoot = sk.GetBoneGlobalPose(_lf);
                    rFoot = sk.GetBoneGlobalPose(_rf);
                }
                if (Short > 0.01f)
                {
                    var going = new Basis(new Quaternion(up, -MoveYaw)) * fwd;
                    var mid = (sk.GetBoneGlobalPose(_lu).Origin + sk.GetBoneGlobalPose(_ru).Origin) * 0.5f;
                    var pull = (1 - JogStride) * Short;
                    lFoot.Origin -= going * (lFoot.Origin - mid).Dot(going) * pull;
                    rFoot.Origin -= going * (rFoot.Origin - mid).Dot(going) * pull;
                }
                // Feet on the real ground: slopes, kerbs and steps under each foot.
                var gt = sk.GlobalTransform;
                var baseY = Owner.GlobalPosition.Y;
                var space = Owner.GetWorld3D().DirectSpaceState;
                var ease = 1 - Mathf.Exp(-Step * 13f);
                void Under(Vector3 foot, ref float g, ref Vector3 n)
                {
                    var w = gt * foot;
                    var hit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(w with { Y = baseY + 0.5f }, w with { Y = baseY - 0.42f }, Ashkarrow.World.WorldGen.LayerWorld));
                    var (h, m) = hit.Count > 0 ? ((Vector3)hit["position"], (Vector3)hit["normal"]) : (w with { Y = baseY }, Vector3.Up);
                    if (m.Y < 0.6f) m = Vector3.Up;
                    g = Mathf.Lerp(g, Mathf.Clamp(h.Y - baseY, -0.34f, 0.34f), ease);
                    n = n.Lerp(m, ease).Normalized();
                }
                Under(lFoot.Origin, ref _gl, ref _nl);
                Under(rFoot.Origin, ref _gr, ref _nr);
                Basis Sole(Vector3 n) => new(new Quaternion(up, (toSkel.Basis * (Owner.GlobalBasis.Inverse() * n)).Normalized()));
                lFoot = new Transform3D(Sole(_nl) * lFoot.Basis, lFoot.Origin + up * _gl * metre * grounded);
                rFoot = new Transform3D(Sole(_nr) * rFoot.Basis, rFoot.Origin + up * _gr * metre * grounded);
                // The pelvis goes down to the lower foot, and shifts its weight from leg to leg when standing about.
                var body = sk.GetBoneGlobalPose(_hips);
                body.Origin += up * Mathf.Min(0, Mathf.Min(_gl, _gr)) * metre * grounded
                    + right * (Mathf.Sin(Time * 0.43f) * 0.016f * (1 - MoveW) + LeanSide * 0.12f) * metre + up * (Mathf.Sin(Time * 1.5f) - 1) * 0.003f * metre * (1 - MoveW);
                sk.SetBoneGlobalPose(_hips, body);
                // Leaning into turns and starts, breathing, and the trunk and head following the aim.
                var breath = Mathf.Sin(Time * 1.5f) * 0.014f * (1 - 0.6f * MoveW);
                var look = Mathf.Clamp(Owner.AimPitch, -0.9f, 0.9f);
                Bend(sk, _spine, fwd, LeanSide + Mathf.Sin(Time * 0.43f) * 0.012f * (1 - MoveW));
                Bend(sk, _spine, right, -LeanFwd - 0.03f * MoveW + look * (0.12f + 0.16f * Owner.Aiming));
                Bend(sk, _spine2, right, breath + look * 0.1f);
                Bend(sk, _spine2, up, Mathf.Sin(Stride) * 0.05f * MoveW);
                Bend(sk, _neck, right, LeanFwd * 0.6f - breath + look * 0.22f);
                Bend(sk, _head, right, look * 0.24f);
                Bend(sk, _head, up, Mathf.Sin(Time * 0.31f) * Mathf.Sin(Time * 0.17f + 2) * 0.22f * (1 - MoveW) * (1 - Owner.Aiming));   // glancing around
                Bend(sk, _head, fwd, -LeanSide * 0.6f);
            }

            // Gait on top of the clips. Sprint: the body leans into the run, head up. Landing: the knees soak up the
            // drop (hips sink, torso folds forward, feet stay planted). Limp: the body drops and lurches over the
            // bad leg while it carries the weight, and shifts towards the good one.
            if (Run > 0.005f || Limp > 0.005f || Land > 0.005f)
            {
                var inj = Mathf.Max(0, Mathf.Sin(Phase * Mathf.Tau));
                var hp = sk.GetBoneGlobalPose(_hips);
                var drop = legLen * (0.09f * Land + 0.05f * Limp * inj - 0.07f * Run);
                hp.Origin += -up * drop - right * legLen * 0.04f * Limp;
                sk.SetBoneGlobalPose(_hips, hp);
                if (_spine >= 0)
                {
                    Bend(sk, _spine, right, -0.07f * Run - 0.14f * Land);
                    Bend(sk, _spine, fwd, 0.13f * Limp * (inj - 0.3f));
                }
                if (_neck >= 0) Bend(sk, _neck, right, 0.05f * Run + 0.08f * Land);
            }

            // Kneel (crouch at rest): hips drop to knee height, the left foot steps forward flat on the ground and
            // the right knee goes down with the shin along the ground behind; the torso leans a little forward.
            var hips = sk.GetBoneGlobalPose(_hips);
            hips.Origin += -up * legLen * 0.45f * c - fwd * legLen * 0.04f * c;
            sk.SetBoneGlobalPose(_hips, hips);
            if (_spine >= 0 && c > 0) Bend(sk, _spine, right, -0.22f * c);
            // In the air the body leans in a little and the legs split like a real stride-jump: the left knee
            // drives up and forward, the right leg trails behind, only slightly bent (not both tucked like a frog).
            if (_spine >= 0 && a > 0) Bend(sk, _spine, right, -0.1f * a);
            if (c < 0.01f)
            {
                // Targets from the hips, not from the clip's feet: the run clip may already have a foot high up
                // mid-stride, and adding the jump on top of it drove the knee into the belly.
                var lHip = sk.GetBoneGlobalPose(_lu).Origin;
                var rHip = sk.GetBoneGlobalPose(_ru).Origin;
                var lAir = lHip - up * legLen * 0.8f + fwd * legLen * 0.16f;    // leading knee up, shin hanging
                var rAir = rHip - up * legLen * 0.88f - fwd * legLen * 0.2f;    // trailing leg back, slightly bent
                Leg(sk, _lu, _ll, _lf, lFoot, lFoot.Origin.Lerp(lAir, a), fwd, legLen);
                Leg(sk, _ru, _rl, _rf, rFoot, rFoot.Origin.Lerp(rAir, a), fwd, legLen);
                Owner.DebugFoot = sk.GlobalTransform * sk.GetBoneGlobalPose(_lf).Origin;
                return;
            }
            var tuck = up * legLen * 0.1f * a;
            var lead = up * legLen * 0.2f * a + fwd * legLen * 0.2f * a;
            var trail = -fwd * legLen * 0.2f * a + up * legLen * 0.05f * a;
            Leg(sk, _lu, _ll, _lf, lFoot, lFoot.Origin + tuck + lead + fwd * legLen * 0.30f * c + right * legLen * 0.03f * c, fwd, legLen);
            if (c > 0.01f)
            {
                var hip = sk.GetBoneGlobalPose(_ru).Origin;
                var kneeDown = rFoot.Origin - fwd * legLen * 0.46f * c + up * legLen * 0.05f * c;
                ArmPose.Solve(sk, _ru, _rl, _rf, kneeDown + tuck, hip + fwd * legLen * 0.6f - up * legLen);
                var g = sk.GetBoneGlobalPose(_rf);
                g.Basis = new Basis(new Quaternion(right, -1.1f * c)) * rFoot.Basis;   // toes tucked under
                sk.SetBoneGlobalPose(_rf, g);
            }
            else Leg(sk, _ru, _rl, _rf, rFoot, rFoot.Origin + tuck + trail, fwd, legLen);
            Owner.DebugFoot = sk.GlobalTransform * sk.GetBoneGlobalPose(_lf).Origin;
        }

        internal static void Bend(Skeleton3D sk, int bone, Vector3 axis, float angle)
        {
            if (bone < 0) return;
            var g = sk.GetBoneGlobalPose(bone);
            g.Basis = new Basis(new Quaternion(axis, angle)) * g.Basis;
            sk.SetBoneGlobalPose(bone, g);
        }

        static void Leg(Skeleton3D sk, int upper, int lower, int foot, Transform3D footBefore, Vector3 target, Vector3 fwd, float legLen)
        {
            var hip = sk.GetBoneGlobalPose(upper).Origin;
            var pole = (hip + target) / 2 + fwd * legLen;
            ArmPose.Solve(sk, upper, lower, foot, target, pole);
            // Keep the sole flat as it was in the clip.
            var f = sk.GetBoneGlobalPose(foot);
            f.Basis = footBefore.Basis;
            sk.SetBoneGlobalPose(foot, f);
        }
    }

    // ------------------------------------------------------------------ first-person arms

    /// <summary>
    /// First-person arms: this character's own arms (same model and sleeves), hands placed by IK on the targets the
    /// view model gives (grip and handguard of the gun in the camera's space). Head and legs are folded away; nothing
    /// casts shadows.
    /// </summary>
    public void MakeFirstPersonArms(System.Func<(Vector3 Right, Vector3 Left, Vector3 Dir, Vector3 RightX, Vector3 LeftX, bool LeftHand, Vector3 LeftDir)?> targets)
    {
        if (_skeleton is null || _rig is null) return;
        foreach (var n in _rig.FindChildren("*", "MeshInstance3D", true, false))
            if (n is MeshInstance3D m)
            {
                m.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                m.VisibilityRangeEnd = 0;
                m.ExtraCullMargin = 2;
            }
        _arms = new HandTargets { Owner = this, Targets = targets };
        _skeleton.AddChild(_arms);
        _arms.Bind(_skeleton);
        _firstPerson = true;
    }

    HandTargets? _arms;
    bool _firstPerson;

    /// <summary>
    /// Character files come at different scales (one survivor imported about 40 % too tall): scale the rig so the head
    /// bone sits at a normal adult height — 1.60 m for men, 1.50 m for women (eyes about 9 cm above it).
    /// </summary>
    void NormaliseHeight(Skeleton3D skeleton, bool female)
    {
        var head = -1;
        for (var i = 0; i < skeleton.GetBoneCount(); i++)
            if (skeleton.GetBoneName(i).ToString().EndsWith("Head")) { head = i; break; }
        if (head < 0) return;
        var t = skeleton.Transform;
        for (var n = skeleton.GetParent(); n is not null && n != _rig; n = n.GetParent())
            if (n is Node3D n3) t = n3.Transform * t;
        var y = (t * skeleton.GetBoneGlobalRest(head).Origin).Y;
        var target = female ? 1.50f : 1.60f;
        if (y > 0.5f && Mathf.Abs(y / target - 1) > 0.06f) _rig!.Scale = Vector3.One * (target / y);
        HeadRestHeight = y * _rig!.Scale.Y;
    }

    /// <summary>Head bone height at rest after <see cref="NormaliseHeight"/> (tests).</summary>
    public float HeadRestHeight { get; private set; }

    /// <summary>Eye height of this model above its feet (metres), from the head bone.</summary>
    public float EyeHeight()
    {
        if (_skeleton is null || !_skeleton.IsInsideTree()) return 1.62f;
        for (var i = 0; i < _skeleton.GetBoneCount(); i++)
            if (_skeleton.GetBoneName(i).EndsWith("Head"))
                return ToLocal(_skeleton.GlobalTransform * _skeleton.GetBoneGlobalRest(i).Origin).Y + 0.09f;
        return 1.62f;
    }

    public partial class HandTargets : SkeletonModifier3D
    {
        public Humanoid Owner = null!;
        public System.Func<(Vector3 Right, Vector3 Left, Vector3 Dir, Vector3 RightX, Vector3 LeftX, bool LeftHand, Vector3 LeftDir)?>? Targets;
        int _ra = -1, _rf = -1, _rh = -1, _la = -1, _lf = -1, _lh = -1, _neck = -1, _lu = -1, _ru = -1;
        /// <summary>Finger joints and how far each bends (radians) to close the hands around a grip.</summary>
        readonly List<(int Bone, float Angle, float Fist)> _curl = new();
        /// <summary>0 = holding something, 1 = empty hands closed into fists (set by the local player).</summary>
        public static float FistAmount;
        /// <summary>Sign of the finger bend about the bone's own X axis (rig convention).</summary>
        public static float CurlSign = 1f;
        /// <summary>Test hook: world positions of the hand bones after the last solve (modifier results are not readable outside).</summary>
        public static readonly System.Collections.Generic.Dictionary<string, Vector3> Solved = new();
        static readonly string[] Watch = { "RightForeArm", "RightHand", "RightHandIndex1", "RightHandMiddle1", "RightHandPinky1", "RightHandMiddle3", "RightHandThumb2", "LeftArm", "LeftHand", "LeftHandMiddle1", "LeftHandMiddle3", "LeftHandIndex1", "LeftHandPinky1", "LeftHandThumb2" };

        public void Bind(Skeleton3D sk)
        {
            int Find(string suffix)
            {
                for (var i = 0; i < sk.GetBoneCount(); i++)
                    if (sk.GetBoneName(i).EndsWith(suffix)) return i;
                return -1;
            }
            _ra = Find("RightArm"); _rf = Find("RightForeArm"); _rh = Find("RightHand");
            _la = Find("LeftArm"); _lf = Find("LeftForeArm"); _lh = Find("LeftHand");
            _neck = Find("Neck"); _lu = Find("LeftUpLeg"); _ru = Find("RightUpLeg");
            // Fingers: a firm grip; the right index rests along the trigger guard, the thumbs close less.
            _curl.Clear();
            foreach (var hand in new[] { "RightHand", "LeftHand" })
                foreach (var finger in new[] { "Index", "Middle", "Ring", "Pinky", "Thumb" })
                    for (var j = 1; j <= 3; j++)
                    {
                        var b = Find(hand + finger + j);
                        if (b < 0) continue;
                        var a = finger switch
                        {
                            "Thumb" => j == 1 ? 0.35f : 0.75f,
                            "Index" when hand == "RightHand" => j == 1 ? 0.75f : j == 2 ? 0.9f : 0.5f,   // on the trigger
                            _ => j == 1 ? 1.05f : j == 2 ? 1.2f : 0.7f,
                        };
                        var fist = finger == "Thumb" ? (j == 1 ? 0.45f : 0.9f) : j == 1 ? 1.45f : j == 2 ? 1.65f : 1.1f;
                        _curl.Add((b, a, fist));
                    }
        }

        public override void _ProcessModificationWithDelta(double delta)
        {
            var sk = GetSkeleton();
            if (sk is null) return;
            // Fold away what the camera must not see from inside the head.
            foreach (var b in new[] { _neck, _lu, _ru })
            {
                if (b < 0) continue;
                var g = sk.GetBoneGlobalPose(b);
                g.Basis = g.Basis.Scaled(Vector3.One * 0.001f);
                sk.SetBoneGlobalPose(b, g);
            }
            if (Targets?.Invoke() is not { } t || _ra < 0 || _rh < 0 || _la < 0 || _lh < 0) return;
            foreach (var (b, a, fist) in _curl)
                sk.SetBonePoseRotation(b, sk.GetBoneRest(b).Basis.GetRotationQuaternion() * new Quaternion(Vector3.Right, Mathf.Lerp(a, fist, FistAmount) * CurlSign));
            var toSkel = sk.GlobalTransform.AffineInverse() * Owner.GlobalTransform;
            var toLocal = toSkel.AffineInverse();
            var rs = toLocal * sk.GetBoneGlobalPose(_ra).Origin;
            var ls = toLocal * sk.GetBoneGlobalPose(_la).Origin;
            ArmPose.Solve(sk, _ra, _rf, _rh, toSkel * t.Right, toSkel * (rs + Vector3.Right * 0.3f - Vector3.Up * 0.45f + Vector3.Back * 0.05f));
            Orient(sk, _rh, toSkel, t.Dir, t.RightX);
            if (t.LeftHand)
            {
                ArmPose.Solve(sk, _la, _lf, _lh, toSkel * t.Left, toSkel * (ls - Vector3.Right * 0.3f - Vector3.Up * 0.45f + Vector3.Back * 0.05f));
                Orient(sk, _lh, toSkel, t.LeftDir, t.LeftX);
            }
            foreach (var name in Watch)
                for (var i = 0; i < sk.GetBoneCount(); i++)
                    if (sk.GetBoneName(i).EndsWith(name)) { Solved[name] = sk.GlobalTransform * sk.GetBoneGlobalPose(i).Origin; break; }
        }

        /// <summary>Hand bone: fingers (+Y) along <paramref name="along"/>, its X axis along <paramref name="xAxis"/>.</summary>
        static void Orient(Skeleton3D sk, int bone, Transform3D toSkel, Vector3 along, Vector3 xAxis)
        {
            var hand = sk.GetBoneGlobalPose(bone);
            var scale = hand.Basis.Scale;
            var y = (toSkel.Basis * along).Normalized();
            var x = (toSkel.Basis * xAxis).Normalized();
            x = (x - y * x.Dot(y)).Normalized();
            var z = x.Cross(y).Normalized();
            hand.Basis = new Basis(x * scale.X, y * scale.Y, z * scale.Z);
            sk.SetBoneGlobalPose(bone, hand);
        }
    }

    // ------------------------------------------------------------------ primitive fallback

    Node3D? _legL, _legR, _armL, _armR, _torso, _head;
    float _phase, _deadT;

    static StandardMaterial3D M(Color c, float rough = 0.9f) => new() { AlbedoColor = c, Roughness = rough };

    void BuildPrimitive(HumanoidStyle style)
    {
        var (skin, top, bottom, scale) = style switch
        {
            HumanoidStyle.Survivor => (new Color(0.50f, 0.40f, 0.33f), new Color(0.22f, 0.25f, 0.17f), new Color(0.15f, 0.15f, 0.16f), 1f),
            HumanoidStyle.InfectedRunner => (new Color(0.42f, 0.45f, 0.38f), new Color(0.30f, 0.26f, 0.22f), new Color(0.20f, 0.19f, 0.18f), 0.95f),
            HumanoidStyle.InfectedMilitary => (new Color(0.40f, 0.43f, 0.37f), new Color(0.24f, 0.27f, 0.19f), new Color(0.20f, 0.22f, 0.16f), 1.02f),
            HumanoidStyle.InfectedBrute => (new Color(0.38f, 0.40f, 0.35f), new Color(0.18f, 0.16f, 0.15f), new Color(0.14f, 0.13f, 0.12f), 1.3f),
            _ => (new Color(0.45f, 0.48f, 0.41f), new Color(0.27f, 0.24f, 0.22f), new Color(0.18f, 0.17f, 0.17f), 1f),
        };
        Scale = Vector3.One * scale;
        var skinM = M(skin, 0.7f);
        var topM = M(top);
        var bottomM = M(bottom);
        _torso = Part(new Vector3(0, 1.22f, 0), new CapsuleMesh { Radius = 0.21f, Height = 0.72f }, topM);
        _head = Part(new Vector3(0, 1.70f, 0), new SphereMesh { Radius = 0.105f, Height = 0.25f }, skinM);
        _legL = Limb(new Vector3(-0.11f, 0.9f, 0), 0.085f, 0.86f, bottomM);
        _legR = Limb(new Vector3(0.11f, 0.9f, 0), 0.085f, 0.86f, bottomM);
        _armL = Limb(new Vector3(-0.29f, 1.48f, 0), 0.065f, 0.66f, topM);
        _armR = Limb(new Vector3(0.29f, 1.48f, 0), 0.065f, 0.66f, topM);
        if (style != HumanoidStyle.Survivor)
        {
            _torso.RotationDegrees = new Vector3(-14, 0, 0);
            _head.Position += new Vector3(0, -0.06f, -0.12f);
            _armL.RotationDegrees = new Vector3(-75, 0, 4);
            _armR.RotationDegrees = new Vector3(-70, 0, -4);
        }
    }

    Node3D Part(Vector3 pos, Mesh mesh, Material mat)
    {
        var mi = new MeshInstance3D { Mesh = mesh, MaterialOverride = mat, Position = pos };
        AddChild(mi);
        return mi;
    }

    Node3D Limb(Vector3 joint, float radius, float length, Material mat)
    {
        var pivot = new Node3D { Position = joint };
        pivot.AddChild(new MeshInstance3D { Mesh = new CapsuleMesh { Radius = radius, Height = length }, MaterialOverride = mat, Position = new Vector3(0, -length / 2, 0) });
        AddChild(pivot);
        return pivot;
    }

    public override void _Process(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("Humanoid.I");
        var d = (float)delta;
        if (_aimTarget >= 0) Aiming = Mathf.MoveToward(Aiming, _aimTarget, d * 6f);
        if (_rig is not null) { UpdateRig(d); return; }
        if (_legL is null || _legR is null || _armL is null || _armR is null) return;
        if (Dead)
        {
            _deadT = Mathf.Min(1f, _deadT + d * 2.5f);
            Rotation = Rotation with { X = Mathf.Lerp(0, -Mathf.Pi / 2, _deadT) };
            return;
        }
        _deadT = 0;
        Rotation = Rotation with { X = Mathf.Lerp(Rotation.X, Staggering ? 0.32f : 0f, d * 14f) };
        _phase += d * Mathf.Clamp(Speed, 0, 8) * 2.2f;
        var swing = Mathf.Sin(_phase) * Mathf.Clamp(Speed / 4f, 0, 1) * 0.7f;
        _legL.Rotation = _legL.Rotation with { X = swing };
        _legR.Rotation = _legR.Rotation with { X = -swing };
        var baseArm = _armL.RotationDegrees.X < -40 ? -72f : 0f;
        var attack = Attacking ? Mathf.Sin(Time.GetTicksMsec() / 90f) * 25f : 0f;
        _armL.RotationDegrees = _armL.RotationDegrees with { X = baseArm - swing * 25f + attack };
        _armR.RotationDegrees = _armR.RotationDegrees with { X = baseArm + swing * 25f - attack };
        Scale = Scale with { Y = Mathf.Lerp(Scale.Y, (Crouching ? 0.72f : 1f) * Scale.X, d * 10f) };
    }

    /// <summary>
    /// Two-handed weapon pose on top of the body animation: two-bone IK puts the right hand on the grip and the left
    /// hand on the handguard (or around the pistol grip), the gun pointing at the low ready or along the aim.
    /// </summary>
    public partial class ArmPose : SkeletonModifier3D
    {
        public Humanoid Owner = null!;
        public WeaponModels.Look? Look;
        int _ra = -1, _rf = -1, _rh = -1, _la = -1, _lf = -1, _lh = -1;

        public void Bind(Skeleton3D sk)
        {
            int Find(string suffix)
            {
                for (var i = 0; i < sk.GetBoneCount(); i++)
                    if (sk.GetBoneName(i).EndsWith(suffix)) return i;
                return -1;
            }
            _ra = Find("RightArm"); _rf = Find("RightForeArm"); _rh = Find("RightHand");
            _la = Find("LeftArm"); _lf = Find("LeftForeArm"); _lh = Find("LeftHand");
        }

        public override void _ProcessModificationWithDelta(double delta)
        {
            var sk = GetSkeleton();
            if (sk is null || Owner.Dead || _ra < 0 || _rh < 0 || _la < 0 || _lh < 0) return;
            // Work in the character's own space (feet at the origin, facing -Z, right = +X), then convert.
            var toSkel = sk.GlobalTransform.AffineInverse() * Owner.GlobalTransform;
            var toLocal = toSkel.AffineInverse();
            var rs = toLocal * sk.GetBoneGlobalPose(_ra).Origin;
            var ls = toLocal * sk.GetBoneGlobalPose(_la).Origin;
            var prone = Owner.ProneWeight;
            var kneel = Owner.CrouchWeight;
            // Elbows: out and down beside the body standing; on the ground under the shoulders lying down.
            Vector3 PoleR(Vector3 s) => s + Vector3.Right * 0.35f + (Vector3.Down * 0.5f + Vector3.Back * 0.15f).Lerp(Vector3.Down * 0.6f + Vector3.Forward * 0.05f, prone);
            Vector3 PoleL(Vector3 s) => s - Vector3.Right * 0.35f + (Vector3.Down * 0.5f + Vector3.Back * 0.1f).Lerp(Vector3.Down * 0.6f + Vector3.Forward * 0.05f, prone);
            var chestC = (rs + ls) / 2;
            if (Owner.Consume > 0.01f)
            {
                // Eating / drinking: the right hand brings the item up to the mouth, elbow down and forward.
                var k = Mathf.SmoothStep(0, 1, Owner.Consume);
                var mouth = chestC + new Vector3(0.02f, 0.2f, -0.17f);
                var rest0 = rs + new Vector3(0.05f, -0.45f, -0.12f);
                Solve(sk, _ra, _rf, _rh, toSkel * rest0.Lerp(mouth, k), toSkel * (rs + new Vector3(0.25f, -0.45f, -0.15f)));
                return;
            }
            if (Owner.VaultWeight > 0.01f)
            {
                // Vaulting: both hands go to the top of the wall; the left one stays planted and takes the weight while
                // the body passes over it, the right one lets go after the push and swings out ahead for balance.
                var vw = Owner.VaultWeight;
                var vph = Owner.VaultPhase;
                var vz = Mathf.Lerp(-0.45f, 0.05f, vph);
                var vy = Mathf.Max(0.35f, Mathf.Min(rs.Y, ls.Y) - 0.6f);
                var free = Mathf.SmoothStep(0.3f, 0.6f, vph);
                var rH = new Vector3(rs.X + 0.03f, vy, vz).Lerp(rs + new Vector3(0.22f, -0.12f, -0.38f), free);
                var lH = new Vector3(ls.X + 0.08f, vy, vz);
                Solve(sk, _ra, _rf, _rh, toSkel * rs.Lerp(rH, vw), toSkel * (rs + new Vector3(0.4f, 0.1f, 0.25f)));
                Solve(sk, _la, _lf, _lh, toSkel * ls.Lerp(lH, vw), toSkel * (ls + new Vector3(-0.4f, 0.1f, 0.25f)));
                return;
            }
            if (Look is null && Owner.SlashPhase > 0)
            {
                // Melee strike: raise the hand behind the right shoulder, cut diagonally down across the body to the
                // left hip, then come back. The other arm pulls in for balance.
                var ph = Owner.SlashPhase;
                var raised = rs + new Vector3(0.12f, 0.22f, 0.08f);
                var cutEnd = chestC + new Vector3(-0.32f, -0.3f, -0.42f);
                var restH = rs + new Vector3(0.04f, -0.42f, -0.18f);
                Vector3 target;
                if (ph < 0.3f) target = restH.Lerp(raised, Mathf.SmoothStep(0, 1, ph / 0.3f));
                else if (ph < 0.55f)
                {
                    var q = (ph - 0.3f) / 0.25f;
                    // Through a point in front of the face so the cut is an arc, not a straight line.
                    var mid = chestC + new Vector3(0.0f, 0.12f, -0.55f);
                    var a1 = raised.Lerp(mid, q);
                    var a2 = mid.Lerp(cutEnd, q);
                    target = a1.Lerp(a2, q);
                }
                else target = cutEnd.Lerp(restH, Mathf.SmoothStep(0, 1, (ph - 0.55f) / 0.45f));
                Solve(sk, _ra, _rf, _rh, toSkel * target, toSkel * (rs + new Vector3(0.45f, -0.2f, 0.2f)));
                var bal = Mathf.Sin(ph * Mathf.Pi);
                Solve(sk, _la, _lf, _lh, toSkel * (ls + new Vector3(-0.05f, -0.35f, -0.2f - 0.12f * bal)), toSkel * PoleL(ls));
                return;
            }
            if (Look is null)
            {
                // Unarmed and lying down: forearms on the ground in front, hands under the chin.
                if (prone < 0.01f) return;
                var ground = Mathf.Min(rs.Y, ls.Y) - 0.16f;
                var rHand = new Vector3(rs.X - 0.12f, ground, rs.Z - 0.32f);
                var lHand = new Vector3(ls.X + 0.12f, ground, ls.Z - 0.32f);
                Solve(sk, _ra, _rf, _rh, toSkel * rs.Lerp(rHand, prone), toSkel * PoleR(rs));
                Solve(sk, _la, _lf, _lh, toSkel * ls.Lerp(lHand, prone), toSkel * PoleL(ls));
                return;
            }
            var a = Mathf.Clamp(Owner.Aiming, 0, 1);
            // At rest the muzzle points down; kneeling a little less, lying down almost level (not into the ground).
            var rest = Mathf.Lerp(Mathf.Lerp(Look.TwoHanded ? -0.55f : -0.75f, -0.32f, kneel), -0.08f, prone);
            var aimPitch = Mathf.Clamp(Owner.AimPitch, Mathf.Lerp(-1.2f, -0.3f, prone), Mathf.Lerp(1.2f, 0.45f, prone));
            var pitch = Mathf.Lerp(rest, aimPitch, a);
            var dir = new Vector3(0, Mathf.Sin(pitch), -Mathf.Cos(pitch));
            // Running: a long gun is carried across the chest, muzzle up to the left; walking it rides with the steps.
            var run = Owner._stance is { } st ? Mathf.Clamp(st.Run * 1.4f, 0, 1) * (1 - a) * (1 - prone) : 0;
            var stride = Owner._stance?.Stride ?? 0;
            var moving = (Owner._stance?.MoveW ?? 0) * (1 - 0.75f * a) * (1 - prone);
            var rl = Owner.ReloadPhase;
            var rlW = rl > 0 ? Mathf.SmoothStep(0, 0.12f, rl) * (1 - Mathf.SmoothStep(0.86f, 1, rl)) : 0;
            if (Look.TwoHanded && run > 0) dir = dir.Lerp(new Vector3(-0.72f, 0.42f, -0.42f), run).Normalized();
            dir = (dir + new Vector3(Mathf.Sin(stride) * 0.05f, Mathf.Cos(stride * 2) * 0.03f, 0) * moving + new Vector3(-0.12f, 0.38f, 0) * rlW * (1 - run) + new Vector3(0, 0.05f, 0) * Owner.RecoilKick).Normalized();
            var right = dir.Cross(Vector3.Up).Normalized();
            var up = right.Cross(dir).Normalized();   // perpendicular to the aim, pointing up
            Vector3 grip, support;
            if (Look.TwoHanded)
            {
                // Stock in the shoulder: the grip sits a forearm's length ahead of the right shoulder.
                grip = rs + dir * Mathf.Lerp(0.22f, 0.26f, a) - right * Mathf.Lerp(0.0f, 0.06f, a) - up * Mathf.Lerp(0.12f, 0.07f, a);
                if (run > 0) grip = grip.Lerp(rs + new Vector3(-0.05f, -0.3f, -0.24f), run);
                support = grip + dir * Mathf.Min(0.34f, Look.Support.X) + up * 0.01f - right * 0.02f;
            }
            else
            {
                var chest = (rs + ls) / 2;
                grip = chest + dir * Mathf.Lerp(0.36f, 0.5f, a) + right * 0.03f - up * Mathf.Lerp(0.1f, 0.06f, a);
                support = grip - right * 0.045f - up * 0.025f + dir * 0.01f;
            }
            grip += new Vector3(Mathf.Sin(stride) * 0.014f, -Mathf.Cos(stride * 2) * 0.012f, 0) * moving * (1 + run) - dir * 0.045f * Owner.RecoilKick;
            support += new Vector3(Mathf.Sin(stride) * 0.014f, -Mathf.Cos(stride * 2) * 0.012f, 0) * moving * (1 + run) - dir * 0.045f * Owner.RecoilKick;
            if (rlW > 0)
            {
                // Magazine change: down to the well, to the pouch on the belt, back up with a fresh one, seat it.
                static float Seg(float t, float from, float to) => Mathf.SmoothStep(0, 1, Mathf.Clamp((t - from) / (to - from), 0, 1));
                var well = grip + dir * (Look.TwoHanded ? 0.12f : 0.01f) - up * 0.13f;
                var pouch = ls + new Vector3(0.02f, -0.46f, -0.12f);
                var hold = support.Lerp(well, Seg(rl, 0.08f, 0.2f));
                hold = hold.Lerp(pouch, Seg(rl, 0.25f, 0.42f)).Lerp(well - up * 0.07f, Seg(rl, 0.46f, 0.6f)).Lerp(well, Seg(rl, 0.6f, 0.65f));
                support = hold.Lerp(support, Seg(rl, 0.74f, 0.9f));
            }
            if (prone > 0.01f)
            {
                // Lying down the gun rests just above the ground: never let the hands sink below it.
                var floor = Mathf.Min(rs.Y, ls.Y) - 0.12f;
                grip.Y = Mathf.Max(grip.Y, Mathf.Lerp(grip.Y, floor, prone));
                support.Y = Mathf.Max(support.Y, Mathf.Lerp(support.Y, floor + 0.02f, prone));
            }
            Solve(sk, _ra, _rf, _rh, toSkel * grip, toSkel * PoleR(rs));
            Solve(sk, _la, _lf, _lh, toSkel * support, toSkel * PoleL(ls));
            // Point the gun: the held mesh maps the barrel to the hand's +Y and the top to the hand's -X.
            var hand = sk.GetBoneGlobalPose(_rh);
            var scale = hand.Basis.Scale;
            var y = (toSkel.Basis * dir).Normalized();
            var x = -(toSkel.Basis * up).Normalized();
            x = (x - y * x.Dot(y)).Normalized();
            var z = x.Cross(y).Normalized();
            hand.Basis = new Basis(x * scale.X, y * scale.Y, z * scale.Z);
            sk.SetBoneGlobalPose(_rh, hand);
        }

        internal static void Solve(Skeleton3D sk, int upper, int lower, int hand, Vector3 target, Vector3 pole)
        {
            if (upper < 0 || lower < 0 || hand < 0) return;
            var gu = sk.GetBoneGlobalPose(upper);
            var gl = sk.GetBoneGlobalPose(lower);
            var gh = sk.GetBoneGlobalPose(hand);
            var s = gu.Origin;
            float l1 = s.DistanceTo(gl.Origin), l2 = gl.Origin.DistanceTo(gh.Origin);
            if (l1 < 1e-4f || l2 < 1e-4f) return;
            var toT = target - s;
            var dist = Mathf.Clamp(toT.Length(), Mathf.Abs(l1 - l2) + 1e-3f, (l1 + l2) * 0.999f);
            var dir = toT.Normalized();
            var along = (l1 * l1 - l2 * l2 + dist * dist) / (2 * dist);
            var height = Mathf.Sqrt(Mathf.Max(l1 * l1 - along * along, 0));
            var pd = pole - s;
            pd = (pd - dir * pd.Dot(dir)).Normalized();
            var elbow = s + dir * along + pd * height;
            gu.Basis = new Basis(new Quaternion((gl.Origin - s).Normalized(), (elbow - s).Normalized())) * gu.Basis;
            sk.SetBoneGlobalPose(upper, gu);
            gl = sk.GetBoneGlobalPose(lower);
            gh = sk.GetBoneGlobalPose(hand);
            var wrist = s + dir * dist;
            gl.Basis = new Basis(new Quaternion((gh.Origin - gl.Origin).Normalized(), (wrist - gl.Origin).Normalized())) * gl.Basis;
            sk.SetBoneGlobalPose(lower, gl);
        }
    }
}
