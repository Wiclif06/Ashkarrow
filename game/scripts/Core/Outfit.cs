using System;
using System.Collections.Generic;
using Ashkarrow.World;
using Godot;

namespace Ashkarrow.Core;

/// <summary>
/// Makes worn clothing visible on rigged characters. Each garment is a skinned "shell" over the body: a copy of the
/// character mesh, pushed out along the normals, that only draws the body regions the garment covers (decided per
/// vertex from its dominant bone and its position along that bone). Backpacks and cap brims are attached props.
/// </summary>
public static class Outfit
{
    // Body regions, by dominant bone.
    const int Head = 0, Neck = 1, Torso = 2, UpperArm = 3, ForeArm = 4, Hand = 5, Hips = 6, Thigh = 7, Shin = 8, Foot = 9, Shoulder = 10;
    const int Regions = 12;

    /// <summary>Region coverage as (region, from, to) along the bone (0 = joint, 1 = bone end).</summary>
    record Garment((int Region, float From, float To)[] Cover, float Grow, float Roughness, int Pattern = 0);

    static readonly Dictionary<string, Garment> Garments = new()
    {
        ["cloth_tshirt"] = new([(Torso, 0, 1), (Shoulder, 0, 1), (Hips, 0.45f, 1), (UpperArm, 0, 0.45f), (Neck, 0, 0.15f)], 0.008f, 0.9f),
        ["cloth_flannel"] = new([(Torso, 0, 1), (Shoulder, 0, 1), (Hips, 0.3f, 1), (UpperArm, 0, 1), (ForeArm, 0, 0.92f), (Neck, 0, 0.25f)], 0.011f, 0.9f, 1),
        ["cloth_hoodie"] = new([(Torso, 0, 1), (Shoulder, 0, 1), (Hips, 0, 1), (UpperArm, 0, 1), (ForeArm, 0, 0.95f), (Neck, 0, 0.6f)], 0.016f, 0.95f, 2),
        ["cloth_jacket_leather"] = new([(Torso, 0, 1), (Shoulder, 0, 1), (Hips, 0.15f, 1), (UpperArm, 0, 1), (ForeArm, 0, 0.92f), (Neck, 0, 0.4f)], 0.016f, 0.55f, 3),
        ["cloth_raincoat"] = new([(Torso, 0, 1), (Shoulder, 0, 1), (Hips, 0, 1), (Thigh, 0, 0.3f), (UpperArm, 0, 1), (ForeArm, 0, 0.95f), (Neck, 0, 0.55f)], 0.02f, 0.35f, 4),
        ["cloth_parka"] = new([(Torso, 0, 1), (Shoulder, 0, 1), (Hips, 0, 1), (Thigh, 0, 0.32f), (UpperArm, 0, 1), (ForeArm, 0, 0.97f), (Neck, 0, 0.7f)], 0.028f, 0.95f, 2),
        ["cloth_jeans"] = new([(Hips, 0, 0.7f), (Thigh, 0, 1), (Shin, 0, 0.97f)], 0.009f, 0.9f, 5),
        ["cloth_cargo"] = new([(Hips, 0, 0.7f), (Thigh, 0, 1), (Shin, 0, 0.97f)], 0.012f, 0.95f, 2),
        ["cloth_beanie"] = new([(Head, 0.66f, 1)], 0.012f, 1f, 2),
        ["cloth_cap"] = new([(Head, 0.72f, 1)], 0.008f, 0.9f),
        ["mil_helmet"] = new([(Head, 0.6f, 1)], 0.03f, 0.75f, 2),
        ["cloth_sneakers"] = new([(Foot, 0, 1), (Shin, 0.9f, 1)], 0.007f, 0.8f),
        ["cloth_boots"] = new([(Foot, 0, 1), (Shin, 0.62f, 1)], 0.013f, 0.6f, 3),
        ["cloth_gloves"] = new([(Hand, 0, 1), (ForeArm, 0.93f, 1)], 0.004f, 0.8f),
        ["mil_vest_l3"] = new([(Torso, 0, 1), (Hips, 0.6f, 1)], 0.045f, 0.85f, 2),
    };

    static Shader? _shader;
    static readonly Dictionary<Mesh, ArrayMesh?> Masked = new();

    /// <summary>Dresses the character: returns the nodes created so they can be removed on the next change.</summary>
    public static List<Node> Dress(Node3D owner, Node3D rig, Skeleton3D skeleton, IEnumerable<string> defs)
    {
        var made = new List<Node>();
        var meshes = new List<MeshInstance3D>();
        foreach (var n in rig.FindChildren("*", "MeshInstance3D", true, false))
            if (n is MeshInstance3D { Skin: not null, Mesh: not null } mi && !mi.HasMeta("outfit")) meshes.Add(mi);
        foreach (var def in defs)
        {
            if (Garments.TryGetValue(def, out var g))
                foreach (var mi in meshes)
                    if (Shell(mi, def, g) is { } shell) made.Add(shell);
            if (def == "mil_backpack") made.Add(Backpack(owner, skeleton));
            if (def == "cloth_cap") made.Add(Brim(owner, skeleton, def));
        }
        return made;
    }

    static MeshInstance3D? Shell(MeshInstance3D body, string def, Garment g)
    {
        if (!Masked.TryGetValue(body.Mesh, out var mesh)) Masked[body.Mesh] = mesh = BuildMasked(body);
        if (mesh is null) return null;
        _shader ??= new Shader { Code = ShaderCode };
        var mat = new ShaderMaterial { Shader = _shader };
        var lo = new float[Regions];
        var hi = new float[Regions];
        Array.Fill(lo, 2f);
        Array.Fill(hi, -1f);
        foreach (var (r, from, to) in g.Cover) { lo[r] = from; hi[r] = to; }
        mat.SetShaderParameter("lo", lo);
        mat.SetShaderParameter("hi", hi);
        mat.SetShaderParameter("albedo", GroundItems.ClothColor(def));
        mat.SetShaderParameter("grow", g.Grow);
        mat.SetShaderParameter("rough", g.Roughness);
        mat.SetShaderParameter("pattern", g.Pattern);
        var shell = new MeshInstance3D
        {
            Mesh = mesh, Skin = body.Skin, MaterialOverride = mat, Transform = body.Transform,
            VisibilityRangeEnd = body.VisibilityRangeEnd, VisibilityRangeEndMargin = body.VisibilityRangeEndMargin, Layers = body.Layers,
        };
        shell.SetMeta("outfit", true);
        var skeleton = body.GetNodeOrNull(body.Skeleton);
        body.GetParent().AddChild(shell);
        if (skeleton is not null) shell.Skeleton = shell.GetPathTo(skeleton);
        return shell;
    }

    /// <summary>Copy of the body mesh with each vertex's region (R) and position along its bone (G) in the colour channel.</summary>
    static ArrayMesh? BuildMasked(MeshInstance3D body)
    {
        var skin = body.Skin;
        var skeleton = body.GetNodeOrNull<Skeleton3D>(body.Skeleton);
        var src = body.Mesh;
        var bindRegion = new int[skin.GetBindCount()];
        for (var b = 0; b < bindRegion.Length; b++)
        {
            var name = skin.GetBindName(b).ToString();
            if (string.IsNullOrEmpty(name) && skeleton is not null && skin.GetBindBone(b) >= 0) name = skeleton.GetBoneName(skin.GetBindBone(b));
            bindRegion[b] = RegionOf(name);
        }
        var output = new ArrayMesh();
        for (var s = 0; s < src.GetSurfaceCount(); s++)
        {
            var arrays = src.SurfaceGetArrays(s);
            if (arrays[(int)Mesh.ArrayType.Bones].VariantType == Variant.Type.Nil) continue;
            var verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var bones = arrays[(int)Mesh.ArrayType.Bones].AsInt32Array();
            var weights = arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array();
            if (verts.Length == 0 || bones.Length == 0) continue;
            var stride = bones.Length / verts.Length;
            var dominant = new int[verts.Length];
            var along = new float[verts.Length];
            for (var v = 0; v < verts.Length; v++)
            {
                var best = 0;
                for (var k = 1; k < stride; k++)
                    if (weights[v * stride + k] > weights[v * stride + best]) best = k;
                var bind = Math.Clamp(bones[v * stride + best], 0, bindRegion.Length - 1);
                dominant[v] = bind;
                along[v] = (skin.GetBindPose(bind) * verts[v]).Y;
            }
            // Normalise the position along each bone to 0..1 over the vertices it owns.
            var min = new Dictionary<int, float>();
            var max = new Dictionary<int, float>();
            for (var v = 0; v < verts.Length; v++)
            {
                var b = dominant[v];
                min[b] = min.TryGetValue(b, out var m0) ? Math.Min(m0, along[v]) : along[v];
                max[b] = max.TryGetValue(b, out var m1) ? Math.Max(m1, along[v]) : along[v];
            }
            var colors = new Color[verts.Length];
            for (var v = 0; v < verts.Length; v++)
            {
                var b = dominant[v];
                var span = max[b] - min[b];
                var t = span > 1e-6f ? (along[v] - min[b]) / span : 0.5f;
                colors[v] = new Color(bindRegion[b] / 255f, t, 0, 1);
            }
            arrays[(int)Mesh.ArrayType.Color] = colors;
            var flags = stride == 8 ? Mesh.ArrayFormat.FlagUse8BoneWeights : 0;
            output.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, null, null, flags);
        }
        return output.GetSurfaceCount() > 0 ? output : null;
    }

    static int RegionOf(string bone)
    {
        if (bone.Contains("Hand")) return Hand;
        if (bone.EndsWith("ForeArm")) return ForeArm;
        if (bone.EndsWith("Arm")) return UpperArm;
        if (bone.Contains("Shoulder")) return Shoulder;
        if (bone.Contains("Spine")) return Torso;
        if (bone.Contains("Neck")) return Neck;
        if (bone.Contains("Head") || bone.Contains("Eye")) return Head;
        if (bone.EndsWith("Hips")) return Hips;
        if (bone.EndsWith("UpLeg")) return Thigh;
        if (bone.EndsWith("Leg")) return Shin;
        if (bone.Contains("Foot") || bone.Contains("Toe")) return Foot;
        return 11;
    }

    // ------------------------------------------------------------------ attached props

    static Node3D Attach(Node3D owner, Skeleton3D skeleton, string suffix, Node3D prop, Vector3 offset)
    {
        var bone = -1;
        for (var i = 0; i < skeleton.GetBoneCount(); i++)
            if (skeleton.GetBoneName(i).EndsWith(suffix)) { bone = i; break; }
        var at = new BoneAttachment3D { BoneIdx = Math.Max(bone, 0) };
        at.SetMeta("outfit", true);
        skeleton.AddChild(at);
        at.AddChild(prop);
        // Placed in the character's own frame (facing -Z) once the attachment has its pose.
        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(prop) || !prop.IsInsideTree()) return;
            var boneInOwner = owner.GlobalTransform.AffineInverse() * at.GlobalTransform;
            prop.GlobalTransform = owner.GlobalTransform * new Transform3D(Basis.Identity, boneInOwner.Origin + offset);
        }).CallDeferred();
        return at;
    }

    static StandardMaterial3D Cloth(Color c, float rough = 0.9f) => new() { AlbedoColor = c, Roughness = rough };

    static Node3D Backpack(Node3D owner, Skeleton3D skeleton)
    {
        var pack = new Node3D();
        var main = Cloth(new Color(0.26f, 0.29f, 0.2f));
        var dark = Cloth(new Color(0.15f, 0.16f, 0.12f));
        void Box(Vector3 size, Vector3 pos, Material m) =>
            pack.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size }, Position = pos, MaterialOverride = m });
        Box(new Vector3(0.34f, 0.46f, 0.2f), new Vector3(0, -0.04f, 0), main);          // body
        Box(new Vector3(0.36f, 0.09f, 0.22f), new Vector3(0, 0.21f, 0.005f), dark);     // lid
        Box(new Vector3(0.26f, 0.2f, 0.07f), new Vector3(0, -0.12f, 0.13f), main);      // front pocket
        Box(new Vector3(0.07f, 0.24f, 0.13f), new Vector3(0.2f, -0.1f, 0), dark);       // side pockets
        Box(new Vector3(0.07f, 0.24f, 0.13f), new Vector3(-0.2f, -0.1f, 0), dark);
        Box(new Vector3(0.05f, 0.42f, 0.02f), new Vector3(0.11f, 0, -0.11f), dark);     // straps
        Box(new Vector3(0.05f, 0.42f, 0.02f), new Vector3(-0.11f, 0, -0.11f), dark);
        return Attach(owner, skeleton, "Spine2", pack, new Vector3(0, -0.06f, 0.2f));
    }

    static Node3D Brim(Node3D owner, Skeleton3D skeleton, string def)
    {
        var brim = new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 0.075f, BottomRadius = 0.075f, Height = 0.012f, RadialSegments = 20 },
            MaterialOverride = Cloth(GroundItems.ClothColor(def)), Scale = new Vector3(1.1f, 1, 0.9f),
        };
        return Attach(owner, skeleton, "Head", brim, new Vector3(0, 0.155f, -0.1f));
    }

    const string ShaderCode = """
        shader_type spatial;
        render_mode cull_back, depth_draw_opaque;
        uniform vec4 albedo : source_color = vec4(0.5);
        uniform float grow = 0.01;
        uniform float rough = 0.9;
        uniform int pattern = 0;
        uniform float lo[12];
        uniform float hi[12];
        varying float cover;
        varying vec3 lp;

        float hash(vec3 p) { return fract(sin(dot(p, vec3(12.9898, 78.233, 37.719))) * 43758.5453); }

        void vertex() {
            int r = clamp(int(COLOR.r * 255.0 + 0.5), 0, 11);
            float g = COLOR.g;
            cover = (g >= lo[r] - 0.001 && g <= hi[r] + 0.001) ? 1.0 : 0.0;
            float s = max(length(MODEL_MATRIX[0].xyz), 1e-5);
            VERTEX += NORMAL * (grow / s) * cover;
            lp = VERTEX * s;
        }

        void fragment() {
            if (cover < 0.5) discard;
            vec3 c = albedo.rgb;
            float n = hash(floor(lp * 260.0)) * 0.06 - 0.03;     // weave grain
            if (pattern == 1) {                                  // tartan
                float a = step(0.5, fract(lp.x * 9.0)), b = step(0.5, fract(lp.y * 9.0));
                c *= 0.72 + 0.18 * a + 0.18 * b;
                c = mix(c, vec3(0.08), step(0.93, fract(lp.x * 9.0)) * 0.5 + step(0.93, fract(lp.y * 9.0)) * 0.5);
            } else if (pattern == 5) {                           // denim twill
                c *= 0.9 + 0.12 * step(0.5, fract((lp.x + lp.y) * 140.0));
            } else if (pattern == 3) {                           // leather sheen
                n *= 0.4;
            }
            ALBEDO = clamp(c + n, 0.0, 1.0);
            ROUGHNESS = rough;
            if (pattern == 4) SPECULAR = 0.6;                    // rubberised rain shell
        }
        """;
}
