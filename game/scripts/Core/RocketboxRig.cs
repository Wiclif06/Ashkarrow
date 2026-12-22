using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Ashkarrow.Core;

/// <summary>
/// Makes a Microsoft Rocketbox avatar (3ds Max Biped skeleton, A-pose; MIT licence, in assets/ext/rocketbox) behave
/// exactly like the Mixamo characters the game was built around, so every clip, the weapon poses, the hand IK and
/// the held items work unchanged:
/// <list type="bullet">
/// <item>bones get Mixamo names, and thighs/clavicles are re-parented the Mixamo way (Biped hangs them on the
/// spine and the neck);</item>
/// <item>the rest pose becomes a T-pose whose bone frames are those of a reference Mixamo skeleton, and the skin's
/// bind poses are rewritten so the mesh follows each bone without distortion.</item>
/// </list>
/// Its materials get the avatar's colour, normal and specular maps in a skin/cloth shader (with optional decay for
/// the infected).
/// </summary>
public static class RocketboxRig
{
    public const string Dir = "res://assets/ext/rocketbox/";

    public static bool Exists(string name) => ResourceLoader.Exists($"{Dir}{name}/{name}.fbx");
    public static string PathOf(string name) => $"{Dir}{name}/{name}.fbx";

    static readonly Dictionary<string, string> Map = BuildMap();

    static Dictionary<string, string> BuildMap()
    {
        var m = new Dictionary<string, string>
        {
            ["Bip01 Pelvis"] = "Hips", ["Bip01 Spine"] = "Spine", ["Bip01 Spine1"] = "Spine1", ["Bip01 Spine2"] = "Spine2",
            ["Bip01 Neck"] = "Neck", ["Bip01 Head"] = "Head",
        };
        foreach (var (b, s) in new[] { ("L", "Left"), ("R", "Right") })
        {
            m[$"Bip01 {b} Clavicle"] = $"{s}Shoulder"; m[$"Bip01 {b} UpperArm"] = $"{s}Arm"; m[$"Bip01 {b} Forearm"] = $"{s}ForeArm"; m[$"Bip01 {b} Hand"] = $"{s}Hand";
            m[$"Bip01 {b} Thigh"] = $"{s}UpLeg"; m[$"Bip01 {b} Calf"] = $"{s}Leg"; m[$"Bip01 {b} Foot"] = $"{s}Foot"; m[$"Bip01 {b} Toe0"] = $"{s}ToeBase";
            string[] fingers = ["Thumb", "Index", "Middle", "Ring", "Pinky"];
            for (var f = 0; f < 5; f++)
            {
                m[$"Bip01 {b} Finger{f}"] = $"{s}Hand{fingers[f]}1";
                m[$"Bip01 {b} Finger{f}1"] = $"{s}Hand{fingers[f]}2";
                m[$"Bip01 {b} Finger{f}2"] = $"{s}Hand{fingers[f]}3";
            }
        }
        return m;
    }

    // Mixamo parent for bones Biped hangs elsewhere.
    static readonly Dictionary<string, string> Reparent = new()
    {
        ["LeftUpLeg"] = "Hips", ["RightUpLeg"] = "Hips", ["LeftShoulder"] = "Spine2", ["RightShoulder"] = "Spine2",
    };

    // The bone each one points at (its direction is matched to the reference T-pose).
    static readonly Dictionary<string, string> Towards = BuildTowards();

    static Dictionary<string, string> BuildTowards()
    {
        var t = new Dictionary<string, string> { ["Spine"] = "Spine1", ["Spine1"] = "Spine2", ["Spine2"] = "Neck", ["Neck"] = "Head" };
        foreach (var s in new[] { "Left", "Right" })
        {
            t[$"{s}Shoulder"] = $"{s}Arm"; t[$"{s}Arm"] = $"{s}ForeArm"; t[$"{s}ForeArm"] = $"{s}Hand"; t[$"{s}Hand"] = $"{s}HandMiddle1";
            t[$"{s}UpLeg"] = $"{s}Leg"; t[$"{s}Leg"] = $"{s}Foot"; t[$"{s}Foot"] = $"{s}ToeBase";
            foreach (var f in new[] { "Thumb", "Index", "Middle", "Ring", "Pinky" })
            {
                t[$"{s}Hand{f}1"] = $"{s}Hand{f}2";
                t[$"{s}Hand{f}2"] = $"{s}Hand{f}3";
            }
        }
        return t;
    }

    static Dictionary<string, Transform3D>? _ref;

    /// <summary>Global rest transforms of the reference Mixamo skeleton, by bone name without its prefix.</summary>
    static Dictionary<string, Transform3D> Reference()
    {
        if (_ref is not null) return _ref;
        _ref = new();
        const string path = "res://assets/characters/mixamo/characters/survivor.fbx";
        if (!ResourceLoader.Exists(path)) return _ref;
        var root = GD.Load<PackedScene>(path).Instantiate();
        if (root.FindChildren("*", "Skeleton3D", true, false) is { Count: > 0 } l && l[0] is Skeleton3D sk)
            for (var b = 0; b < sk.GetBoneCount(); b++)
                _ref[System.Text.RegularExpressions.Regex.Replace(sk.GetBoneName(b), @"^mixamorig\d*_", "")] = sk.GetBoneGlobalRest(b);
        root.Free();
        return _ref;
    }

    static readonly HashSet<ulong> PreparedSkins = new();

    /// <summary>Renames, re-parents and re-poses the skeleton; rewrites the skins' bind poses (once per skin resource).</summary>
    public static void Prepare(Node3D rig, Skeleton3D sk)
    {
        var refRest = Reference();
        var n = sk.GetBoneCount();
        // Original global rests (A-pose) and the Biped hierarchy.
        var orig = new Transform3D[n];
        for (var b = 0; b < n; b++) orig[b] = sk.GetBoneGlobalRest(b);
        var names = new string[n];
        for (var b = 0; b < n; b++)
        {
            var bn = sk.GetBoneName(b);
            names[b] = Map.TryGetValue(bn, out var mx) ? mx : bn;
        }
        int Find(string name) => System.Array.IndexOf(names, name);
        var parent = new int[n];
        for (var b = 0; b < n; b++)
        {
            parent[b] = sk.GetBoneParent(b);
            if (Reparent.TryGetValue(names[b], out var np) && Find(np) is >= 0 and var pi) parent[b] = pi;
        }
        // Order parents before children under the new hierarchy.
        var order = new List<int>();
        var placed = new bool[n];
        while (order.Count < n)
            for (var b = 0; b < n; b++)
                if (!placed[b] && (parent[b] < 0 || placed[parent[b]])) { placed[b] = true; order.Add(b); }

        // Accumulated world rotation that takes each bone (and what hangs from it) from the A-pose to the T-pose.
        var acc = new Basis[n];
        var pos = new Vector3[n];
        var glob = new Transform3D[n];
        foreach (var b in order)
        {
            var p = parent[b];
            var pAcc = p >= 0 ? acc[p] : Basis.Identity;
            pos[b] = p >= 0 ? pos[p] + pAcc * (orig[b].Origin - orig[p].Origin) : orig[b].Origin;
            var extra = Basis.Identity;
            if (Towards.TryGetValue(names[b], out var toName) && Find(toName) is >= 0 and var c
                && refRest.TryGetValue(names[b], out var rb) && refRest.TryGetValue(toName, out var rc))
            {
                var d = (pAcc * (orig[c].Origin - orig[b].Origin)).Normalized();
                var t = (rc.Origin - rb.Origin).Normalized();
                if (d.LengthSquared() > 0.5f && t.LengthSquared() > 0.5f && d.Dot(t) < 0.99999f) extra = new Basis(new Quaternion(d, t));
                // Hands: also match the roll (index to pinky across the palm).
                if (names[b].EndsWith("Hand") && Find(names[b] + "Index1") is >= 0 and var ix && Find(names[b] + "Pinky1") is >= 0 and var px
                    && refRest.TryGetValue(names[b] + "Index1", out var ri) && refRest.TryGetValue(names[b] + "Pinky1", out var rp))
                {
                    var across = extra * pAcc * (orig[px].Origin - orig[ix].Origin);
                    var want = rp.Origin - ri.Origin;
                    across -= t * across.Dot(t); want -= t * want.Dot(t);
                    if (across.LengthSquared() > 1e-6f && want.LengthSquared() > 1e-6f)
                    {
                        var ang = across.Normalized().SignedAngleTo(want.Normalized(), t);
                        extra = new Basis(t, ang) * extra;
                    }
                }
            }
            acc[b] = (extra * pAcc).Orthonormalized();
            // Mapped bones take the reference frame; the rest (face, twist) keep their own, carried along.
            var rot = refRest.TryGetValue(names[b], out var r) && Map.ContainsValue(names[b]) ? r.Basis.Orthonormalized() : (acc[b] * orig[b].Basis).Orthonormalized();
            // The Biped root sits at the hips: make it a plain identity root at the origin (its children keep their places).
            glob[b] = names[b] == "Bip01" ? Transform3D.Identity : new Transform3D(rot, pos[b]);
        }

        // Skins: vertex v bound to bone b must end at pos[b] + acc[b] (v - orig[b].origin) when the bone is at glob[b].
        foreach (var node in rig.FindChildren("*", "MeshInstance3D", true, false))
        {
            if (node is not MeshInstance3D mi || mi.Skin is not { } skin) continue;
            if (!PreparedSkins.Add(skin.GetInstanceId())) continue;
            for (var i = 0; i < skin.GetBindCount(); i++)
            {
                var bname = skin.GetBindName(i).ToString();
                var b = bname != "" ? System.Array.IndexOf(Enumerable.Range(0, n).Select(sk.GetBoneName).ToArray(), bname) : skin.GetBindBone(i);
                if (b < 0) continue;
                // bind_new = glob⁻¹ · T(pos) · acc · T(-origPos) · origGlobal · bind_old
                var move = new Transform3D(acc[b], pos[b]) * new Transform3D(Basis.Identity, -orig[b].Origin);
                skin.SetBindPose(i, glob[b].AffineInverse() * move * orig[b] * skin.GetBindPose(i));
                if (bname != "") skin.SetBindName(i, names[b]);
            }
        }
        // Rename and re-parent, then set the new local rests.
        for (var b = 0; b < n; b++) sk.SetBoneName(b, names[b]);
        for (var b = 0; b < n; b++) sk.SetBoneParent(b, parent[b]);
        for (var b = 0; b < n; b++)
        {
            var local = parent[b] >= 0 ? glob[parent[b]].AffineInverse() * glob[b] : glob[b];
            sk.SetBoneRest(b, local);
        }
        sk.ResetBonePoses();
    }

    // ------------------------------------------------------------------ materials

    const string ShaderCode = """
        shader_type spatial;
        render_mode depth_prepass_alpha, cull_back;
        uniform sampler2D albedo_tex : source_color, filter_linear_mipmap_anisotropic;
        uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap_anisotropic;
        uniform sampler2D spec_tex : hint_default_black, filter_linear_mipmap;
        uniform bool has_spec = false;
        uniform float skin_sss = 0.0;
        uniform float alpha_cut = -1.0;
        uniform float decay = 0.0;       // infected: pallor, rot and blood
        uniform float blood = 0.0;
        uniform float is_skin_part = 1.0;
        uniform vec3 decay_tint : source_color = vec3(0.62, 0.66, 0.55);
        float hash(vec2 p) { return fract(sin(dot(p, vec2(12.9898, 78.233))) * 43758.5453); }
        float vnoise(vec2 p) {
            vec2 i = floor(p); vec2 f = fract(p); f = f * f * (3.0 - 2.0 * f);
            return mix(mix(hash(i), hash(i + vec2(1, 0)), f.x), mix(hash(i + vec2(0, 1)), hash(i + vec2(1, 1)), f.x), f.y);
        }
        float fbm(vec2 p) { float v = 0.0; float a = 0.5; for (int i = 0; i < 5; i++) { v += a * vnoise(p); p *= 2.03; a *= 0.5; } return v; }
        void fragment() {
            vec4 c = texture(albedo_tex, UV);
            vec3 col = c.rgb;
            float spec = has_spec ? texture(spec_tex, UV).r : 0.25;
            float rough = mix(0.9, 0.38, clamp(spec * 1.6, 0.0, 1.0));
            if (decay > 0.0) {
                vec3 src = col;
                float lum = dot(col, vec3(0.3, 0.59, 0.11));
                // Skin: warm, moderately saturated texels. It turns a waxy grey-green with purple bruising and dark veins.
                float sat = max(max(col.r, col.g), col.b) - min(min(col.r, col.g), col.b);
                float skin = smoothstep(0.03, 0.1, col.r - col.b) * step(col.b, col.g + 0.02) * smoothstep(0.05, 0.14, sat) * (1.0 - smoothstep(0.55, 0.75, sat)) * is_skin_part;
                vec3 dead = vec3(0.38, 0.4, 0.31) * (lum * 0.9 + 0.16);
                float bruise = smoothstep(0.5, 0.78, fbm(UV * 7.0 + 21.0));
                dead = mix(dead, vec3(0.28, 0.2, 0.26) * (0.6 + lum), bruise * 0.6);
                float vein = 1.0 - smoothstep(0.0, 0.035, abs(fbm(UV * 22.0 + 4.0) - 0.5));
                dead = mix(dead, vec3(0.2, 0.22, 0.25), vein * 0.4);
                // Cloth: faded, filthy and blotchy (white clothes most of all).
                float dirt = fbm(UV * 3.5 + 7.0);
                vec3 cloth = mix(col, decay_tint * (lum * 1.1 + 0.05), 0.45);
                cloth /= 1.0 + 2.2 * lum * lum;   // nothing stays white after a year outdoors
                cloth *= 0.42 + 0.4 * dirt;
                float grime = smoothstep(0.4, 0.66, fbm(UV * 17.0 + 9.0));
                cloth = mix(cloth, vec3(0.13, 0.1, 0.065), grime * 0.62);
                cloth = mix(cloth, vec3(0.22, 0.18, 0.12) * (0.6 + dirt * 0.6), smoothstep(0.42, 0.7, fbm(UV * 11.0 + 1.3)) * 0.6);
                col = mix(src, mix(cloth, dead, skin), decay);
                float rot = smoothstep(0.58, 0.82, fbm(UV * 9.0 + 3.1));
                col = mix(col, col * vec3(0.3, 0.26, 0.2), rot * decay * 0.8);
                // Blood: dried brown-red stains, fresher drips running down; wet where fresh.
                float b = smoothstep(0.55, 0.62, fbm(UV * 13.0 + 11.7)) * blood;
                float drip = smoothstep(0.6, 0.68, fbm(vec2(UV.x * 34.0, UV.y * 3.0) + 5.0)) * smoothstep(0.4, 0.6, fbm(UV * 4.0 + 2.0)) * blood;
                col = mix(col, vec3(0.09, 0.02, 0.015), b * 0.75);
                col = mix(col, vec3(0.16, 0.01, 0.008), drip * 0.8);
                rough = mix(rough, 0.92, decay * 0.5);
                rough = mix(rough, 0.25, drip * 0.8);
            }
            ALBEDO = col;
            NORMAL_MAP = texture(normal_tex, UV).rgb;
            NORMAL_MAP_DEPTH = 1.0;
            ROUGHNESS = rough;
            SPECULAR = 0.25 + 0.35 * spec;
            if (skin_sss > 0.0) { SSS_STRENGTH = skin_sss; }
            if (alpha_cut >= 0.0) { ALPHA = c.a; ALPHA_SCISSOR_THRESHOLD = alpha_cut; }
        }
        """;
    static Shader? _shader;
    static readonly Dictionary<string, Material> Mats = new();

    /// <summary>Gives every surface of the avatar its maps. <paramref name="decay"/> 0 for the living, ~1 for the infected.</summary>
    public static void Dress(Node3D rig, string name, float decay = 0, float blood = 0)
    {
        _shader ??= new Shader { Code = ShaderCode };
        foreach (var node in rig.FindChildren("*", "MeshInstance3D", true, false))
        {
            if (node is not MeshInstance3D mi || mi.Mesh is null) continue;
            for (var s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
            {
                var src = mi.Mesh.SurfaceGetMaterial(s)?.ResourceName ?? "";
                if (!ResourceLoader.Exists($"{Dir}{name}/{src}_color.png") && mi.Mesh is ArrayMesh am) src = am.SurfaceGetName(s);
                if (src == "") continue;
                var key = $"{name}/{src}/{decay:0.00}/{blood:0.00}";
                if (!Mats.TryGetValue(key, out var mat))
                {
                    var tex = $"{Dir}{name}/{src}";
                    var m = new ShaderMaterial { Shader = _shader };
                    if (ResourceLoader.Exists($"{tex}_color.png")) m.SetShaderParameter("albedo_tex", GD.Load<Texture2D>($"{tex}_color.png"));
                    if (ResourceLoader.Exists($"{tex}_normal.png")) m.SetShaderParameter("normal_tex", GD.Load<Texture2D>($"{tex}_normal.png"));
                    if (ResourceLoader.Exists($"{tex}_specular.png")) { m.SetShaderParameter("spec_tex", GD.Load<Texture2D>($"{tex}_specular.png")); m.SetShaderParameter("has_spec", true); }
                    var opacity = src.EndsWith("_opacity");
                    if (opacity) { m.SetShaderParameter("alpha_cut", 0.4f); m.SetShaderParameter("is_skin_part", 0f); }
                    if (src.EndsWith("_helmet") || src.EndsWith("_equipment") || src.EndsWith("_pistol")) m.SetShaderParameter("is_skin_part", 0f);
                    if (src.EndsWith("_head")) m.SetShaderParameter("skin_sss", decay > 0 ? 0.08f : 0.35f);
                    else if (src.EndsWith("_body")) m.SetShaderParameter("skin_sss", decay > 0 ? 0.04f : 0.12f);
                    if (decay > 0) { m.SetShaderParameter("decay", decay); m.SetShaderParameter("blood", blood); }
                    Mats[key] = mat = m;
                }
                mi.SetSurfaceOverrideMaterial(s, mat);
            }
        }
    }
}
