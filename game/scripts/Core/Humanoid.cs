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

    // ------------------------------------------------------------------ rigged path

    const string Dir = "res://assets/characters/mixamo/";
    AnimationPlayer? _anim;
    Node3D? _rig;
    string _current = "";
    bool _zombie;
    Skeleton3D? _skeleton;
    BoneAttachment3D? _hand;
    Node3D? _held;
    string _heldId = "";

    static readonly Dictionary<HumanoidStyle, string> RigFiles = new()
    {
        [HumanoidStyle.Survivor] = "survivor", [HumanoidStyle.Infected] = "zombie_common", [HumanoidStyle.InfectedRunner] = "zombie_runner",
        [HumanoidStyle.InfectedMilitary] = "zombie_military", [HumanoidStyle.InfectedBrute] = "zombie_brute",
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

    bool BuildRig(HumanoidStyle style, string? model)
    {
        var file = RigFiles[style];
        if (style == HumanoidStyle.Survivor && Survivors.IsValid(model) && ResourceLoader.Exists($"{Dir}characters/{model}.fbx")) file = model!;
        var path = $"{Dir}characters/{file}.fbx";
        if (!ResourceLoader.Exists(path)) return false;
        _rig = GD.Load<PackedScene>(path).Instantiate<Node3D>();
        _rig.RotationDegrees = new Vector3(0, 180, 0);    // Mixamo characters face +Z
        AddChild(_rig);
        foreach (var mi in _rig.FindChildren("*", "MeshInstance3D", true, false))
            if (mi is MeshInstance3D m) { m.VisibilityRangeEnd = 260; m.VisibilityRangeEndMargin = 20; }
        _anim = _rig.FindChildren("*", "AnimationPlayer", true, false) is { Count: > 0 } aps ? (AnimationPlayer)aps[0] : null;
        var skeleton = _rig.FindChildren("*", "Skeleton3D", true, false) is { Count: > 0 } sk ? (Skeleton3D)sk[0] : null;
        _skeleton = skeleton;
        if (_anim is null || skeleton is null) return true;   // static model is still better than the placeholder
        _zombie = style != HumanoidStyle.Survivor;
        if (!Libraries.TryGetValue(file, out var lib)) Libraries[file] = lib = Retarget(skeleton, _zombie ? ZombieClips : PlayerClips);
        if (lib is null) return true;
        _anim.Stop();   // the character files carry the clip they were downloaded with
        _anim.AddAnimationLibrary("rig", lib);
        Play("idle");
        // De-synchronise crowds.
        _anim.Seek(GD.Randf() * 2f, true);
        return true;
    }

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
            }
            a.LoopMode = loop ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None;
            lib.AddAnimation(name, a);
        }
        return lib;
    }

    static Animation? Source(string file)
    {
        if (Sources.TryGetValue(file, out var cached)) return cached;
        var path = $"{Dir}animations/{file}.fbx";
        Animation? found = null;
        if (ResourceLoader.Exists(path))
        {
            var root = GD.Load<PackedScene>(path).Instantiate();
            if (root.FindChildren("*", "AnimationPlayer", true, false) is { Count: > 0 } aps && aps[0] is AnimationPlayer ap)
                foreach (var n in ap.GetAnimationList())
                    if (ap.GetAnimation(n) is { } a && a.Length > 0.1f) { found = a; break; }
            root.Free();
        }
        return Sources[file] = found;
    }

    /// <summary>Puts the weapon model in the character's right hand (visible to everyone in third person).</summary>
    public void SetHeld(string weaponId)
    {
        if (weaponId == _heldId) return;
        _heldId = weaponId;
        _held?.QueueFree();
        _held = null;
        var look = WeaponModels.For(weaponId);
        if (look is null || _skeleton is null) return;
        if (_hand is null)
        {
            var bone = -1;
            for (var i = 0; i < _skeleton.GetBoneCount(); i++)
                if (_skeleton.GetBoneName(i).EndsWith("RightHand")) { bone = i; break; }
            if (bone < 0) return;
            _hand = new BoneAttachment3D { BoneIdx = bone };
            _skeleton.AddChild(_hand);
        }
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

    void Play(string clip, float blend = 0.25f)
    {
        if (_anim is null || _current == clip || !_anim.HasAnimation($"rig/{clip}")) return;
        _current = clip;
        _anim.Play($"rig/{clip}", blend);
    }

    void UpdateRig(float d)
    {
        if (_anim is null) return;
        var clips = _zombie ? ZombieClips : PlayerClips;
        string clip;
        if (Dead) clip = "death";
        else if (Attacking && _zombie) clip = "attack";
        else if (Crouching && !_zombie) clip = "crouch";
        else if (Speed > (_zombie ? 2.6f : 3.6f)) clip = "run";
        else if (Speed > 0.25f) clip = "walk";
        else clip = "idle";
        Play(clip, clip == "death" ? 0.15f : 0.25f);
        // Feet follow the actual movement speed; crouch holds still when not moving.
        var nominal = clips.TryGetValue(clip, out var c) ? c.Speed : 0;
        _anim.SpeedScale = nominal > 0 ? Mathf.Clamp(Speed / nominal, clip == "crouch" ? 0f : 0.5f, 1.8f) : 1f;
        // Hit reaction: brief lean back on top of the animation.
        if (_rig is not null) _rig.Rotation = _rig.Rotation with { X = Mathf.Lerp(_rig.Rotation.X, Staggering && !Dead ? -0.3f : 0f, d * 14f) };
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
        var d = (float)delta;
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
}
