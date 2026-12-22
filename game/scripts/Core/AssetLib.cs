using System.Collections.Generic;
using Godot;

namespace Ashkarrow.Core;

/// <summary>Loads imported glTF models (Poly Haven CC0 + generated LODs) as reusable meshes and PBR materials.</summary>
public static class AssetLib
{
    static readonly Dictionary<string, List<Mesh>> MeshCache = new();
    static readonly Dictionary<string, ShaderMaterial> MatCache = new();

    /// <summary>Every mesh inside a model file (Poly Haven packs several variants per file). Transparent
    /// foliage is converted to alpha-scissor so it sorts correctly and casts shadows.</summary>
    public static List<Mesh> Meshes(string path)
    {
        if (MeshCache.TryGetValue(path, out var cached)) return cached;
        var list = new List<Mesh>();
        if (!ResourceLoader.Exists(path))
        {
            GD.PushWarning($"[assets] missing {path} (run: node tools/fetch-assets.mjs && node tools/build-trees.mjs)");
            MeshCache[path] = list;
            return list;
        }
        var scene = GD.Load<PackedScene>(path).Instantiate();
        Collect(scene, list);
        // Deferred: an immediate Free() of this orphan scene once the big world is loaded spun at 100 % CPU while
        // eating memory without end (the client never finished loading).
        scene.QueueFree();
        MeshCache[path] = list;
        return list;
    }

    static void Collect(Node n, List<Mesh> list)
    {
        if (n is MeshInstance3D mi && mi.Mesh is { } mesh)
        {
            var copy = (Mesh)mesh.Duplicate();
            for (var s = 0; s < copy.GetSurfaceCount(); s++)
            {
                if (copy.SurfaceGetMaterial(s) is not StandardMaterial3D m) continue;
                if (m.Transparency == BaseMaterial3D.TransparencyEnum.Disabled)
                {
                    // Furniture and props from the scans: a year of dust and grime over them too.
                    var dusty = (StandardMaterial3D)m.Duplicate();
                    dusty.AlbedoColor = Decay.Fade(dusty.AlbedoColor, 0.35f);
                    Decay.Apply(dusty);
                    copy.SurfaceSetMaterial(s, dusty);
                    continue;
                }
                if (m.Transparency is BaseMaterial3D.TransparencyEnum.Alpha or BaseMaterial3D.TransparencyEnum.AlphaScissor)
                {
                    var fixedMat = (StandardMaterial3D)m.Duplicate();
                    fixedMat.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
                    fixedMat.AlphaScissorThreshold = 0.45f;
                    fixedMat.CullMode = BaseMaterial3D.CullModeEnum.Disabled;
                    fixedMat.AlphaAntialiasingMode = BaseMaterial3D.AlphaAntiAliasing.AlphaToCoverage;
                    // Thin foliage: let light through from behind instead of rendering black back faces.
                    fixedMat.BacklightEnabled = true;
                    fixedMat.Backlight = new Color(0.22f, 0.26f, 0.14f);
                    fixedMat.Roughness = 1f;
                    // No specular on foliage: glints on thousands of cut-out cards turned into glowing blobs in the bloom.
                    fixedMat.SpecularMode = BaseMaterial3D.SpecularModeEnum.Disabled;
                    fixedMat.MetallicSpecular = 0f;
                    copy.SurfaceSetMaterial(s, fixedMat);
                }
            }
            list.Add(copy);
        }
        foreach (var c in n.GetChildren()) Collect(c, list);
    }

    static readonly Dictionary<string, Mesh?> ModelCache = new();

    /// <summary>Whole multi-part model (e.g. crate + lid + latch) merged into one mesh with the parts' transforms
    /// baked in. Node names containing any <paramref name="exclude"/> text are skipped (alternate versions that
    /// Poly Haven stacks in the same place, such as "_rust" or "_aged").</summary>
    public static Mesh? Model(string path, params string[] exclude)
    {
        var key = path + "|" + string.Join(",", exclude);
        if (ModelCache.TryGetValue(key, out var cached)) return cached;
        if (!ResourceLoader.Exists(path)) { GD.PushWarning($"[assets] missing {path}"); return ModelCache[key] = null; }
        var root = GD.Load<PackedScene>(path).Instantiate<Node3D>();
        var merged = new ArrayMesh();
        Merge(root, root, merged, exclude);
        root.Free();
        return ModelCache[key] = merged.GetSurfaceCount() > 0 ? merged : null;
    }

    /// <summary>Only the parts whose node name contains <paramref name="include"/> (e.g. the scope of a rifle), in the
    /// model's own coordinates.</summary>
    public static Mesh? ModelPart(string path, string include)
    {
        var key = path + "|only:" + include;
        if (ModelCache.TryGetValue(key, out var cached)) return cached;
        if (!ResourceLoader.Exists(path)) return ModelCache[key] = null;
        var root = GD.Load<PackedScene>(path).Instantiate<Node3D>();
        var merged = new ArrayMesh();
        Merge(root, root, merged, [], include);
        root.Free();
        return ModelCache[key] = merged.GetSurfaceCount() > 0 ? merged : null;
    }

    static readonly Dictionary<string, ArrayMesh> Composed = new();
    static ArrayMesh? _syncMesh;

    /// <summary>
    /// Makes the GPU catch up now. The world is built in one go, and every mesh and instance group queues an upload
    /// in the same frame; the renderer resolves that queue recursively the first time something reads from the GPU,
    /// and with a big enough world it overflowed the main thread's stack. Builders call this every few hundred
    /// uploads so the queue stays short (a tiny read-back forces the flush).
    /// </summary>
    public static void GpuSync()
    {
        if (_syncMesh is null)
        {
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.Right, Vector3.Up };
            _syncMesh = new ArrayMesh();
            _syncMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        }
        _syncMesh.SurfaceGetArrays(0);
    }

    /// <summary>Several meshes baked into one (each moved by its transform), e.g. a table with its chairs.</summary>
    public static ArrayMesh Compose(string key, params (Mesh? Mesh, Transform3D At)[] parts)
    {
        if (Composed.TryGetValue(key, out var done)) return done;
        var outMesh = new ArrayMesh();
        foreach (var (mesh, at) in parts)
        {
            if (mesh is null) continue;
            for (var s = 0; s < mesh.GetSurfaceCount(); s++)
            {
                var arrays = mesh.SurfaceGetArrays(s);
                var verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                for (var i = 0; i < verts.Length; i++) verts[i] = at * verts[i];
                arrays[(int)Mesh.ArrayType.Vertex] = verts;
                if (arrays[(int)Mesh.ArrayType.Normal].VariantType != Variant.Type.Nil)
                {
                    var n = arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
                    for (var i = 0; i < n.Length; i++) n[i] = (at.Basis * n[i]).Normalized();
                    arrays[(int)Mesh.ArrayType.Normal] = n;
                }
                if (arrays[(int)Mesh.ArrayType.Tangent].VariantType != Variant.Type.Nil)
                {
                    var tg = arrays[(int)Mesh.ArrayType.Tangent].AsFloat32Array();
                    for (var i = 0; i + 3 < tg.Length; i += 4)
                    {
                        var v = (at.Basis * new Vector3(tg[i], tg[i + 1], tg[i + 2])).Normalized();
                        tg[i] = v.X; tg[i + 1] = v.Y; tg[i + 2] = v.Z;
                    }
                    arrays[(int)Mesh.ArrayType.Tangent] = tg;
                }
                // LOD index arrays would no longer match the moved vertices' bounds: dropped.
                outMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
                outMesh.SurfaceSetMaterial(outMesh.GetSurfaceCount() - 1, mesh.SurfaceGetMaterial(s));
            }
        }
        return Composed[key] = outMesh;
    }

    /// <summary>A single named part of a model file (keeps the importer's automatic LODs).</summary>
    public static Mesh? Part(string path, string nodeName)
    {
        if (!ResourceLoader.Exists(path)) return null;
        var root = GD.Load<PackedScene>(path).Instantiate();
        var mi = root.FindChild(nodeName, true, false) as MeshInstance3D;
        var mesh = mi?.Mesh is { } m ? FixMaterials((Mesh)m.Duplicate()) : null;
        root.Free();
        return mesh;
    }

    static Transform3D RelativeTransform(Node3D node, Node3D root)
    {
        var t = Transform3D.Identity;
        for (Node? n = node; n is not null && n != root; n = n.GetParent())
            if (n is Node3D n3) t = n3.Transform * t;
        return t;
    }

    static void Merge(Node n, Node3D root, ArrayMesh target, string[] exclude, string? include = null)
    {
        if (n is MeshInstance3D mi && mi.Mesh is { } mesh && !Excluded(mi.Name, exclude) && (include is null || mi.Name.ToString().Contains(include)))
        {
            var t = RelativeTransform(mi, root);
            for (var s = 0; s < mesh.GetSurfaceCount(); s++)
            {
                var arrays = mesh.SurfaceGetArrays(s);
                var verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                for (var i = 0; i < verts.Length; i++) verts[i] = t * verts[i];
                arrays[(int)Mesh.ArrayType.Vertex] = verts;
                if (arrays[(int)Mesh.ArrayType.Normal].VariantType != Variant.Type.Nil)
                {
                    var normals = arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
                    for (var i = 0; i < normals.Length; i++) normals[i] = (t.Basis * normals[i]).Normalized();
                    arrays[(int)Mesh.ArrayType.Normal] = normals;
                }
                if (arrays[(int)Mesh.ArrayType.Tangent].VariantType != Variant.Type.Nil)
                {
                    var tan = arrays[(int)Mesh.ArrayType.Tangent].AsFloat32Array();
                    for (var i = 0; i + 3 < tan.Length; i += 4)
                    {
                        var v = (t.Basis * new Vector3(tan[i], tan[i + 1], tan[i + 2])).Normalized();
                        tan[i] = v.X; tan[i + 1] = v.Y; tan[i + 2] = v.Z;
                    }
                    arrays[(int)Mesh.ArrayType.Tangent] = tan;
                }
                target.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
                target.SurfaceSetMaterial(target.GetSurfaceCount() - 1, FixMaterial(mesh.SurfaceGetMaterial(s)));
            }
        }
        foreach (var c in n.GetChildren()) Merge(c, root, target, exclude, include);
    }

    static bool Excluded(string name, string[] exclude)
    {
        foreach (var e in exclude) if (name.Contains(e)) return true;
        return false;
    }

    static Mesh FixMaterials(Mesh mesh)
    {
        for (var s = 0; s < mesh.GetSurfaceCount(); s++) mesh.SurfaceSetMaterial(s, FixMaterial(mesh.SurfaceGetMaterial(s)));
        return mesh;
    }

    /// <summary>Transparent foliage/meshes → alpha scissor (sorts correctly, casts shadows).</summary>
    static Material? FixMaterial(Material? mat)
    {
        if (mat is not StandardMaterial3D m || m.Transparency is not (BaseMaterial3D.TransparencyEnum.Alpha or BaseMaterial3D.TransparencyEnum.AlphaScissor)) return mat;
        var f = (StandardMaterial3D)m.Duplicate();
        f.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
        f.AlphaScissorThreshold = 0.45f;
        f.CullMode = BaseMaterial3D.CullModeEnum.Disabled;
        f.AlphaAntialiasingMode = BaseMaterial3D.AlphaAntiAliasing.AlphaToCoverage;
        f.BacklightEnabled = true;
        f.Backlight = new Color(0.22f, 0.26f, 0.14f);
        f.Roughness = 1f;
        f.SpecularMode = BaseMaterial3D.SpecularModeEnum.Disabled;
        f.MetallicSpecular = 0f;
        return f;
    }

    /// <summary>World-space triplanar PBR material from a Poly Haven texture set (no UVs needed on boxes).</summary>
    public static Material Surface(string textureId, float metresPerTile, Color? tint = null, float metallic = 0)
    {
        var key = $"{textureId}:{metresPerTile}:{tint}";
        if (MatCache.TryGetValue(key, out var m)) return m;
        _aged ??= GD.Load<Shader>("res://shaders/aged.gdshader");
        var dir = $"res://assets/ph/textures/{textureId}/{textureId}";
        m = new ShaderMaterial { Shader = _aged };
        m.SetShaderParameter("tint", tint is { } t ? Decay.Fade(t, 0.3f) : new Color(0.92f, 0.9f, 0.85f));
        m.SetShaderParameter("metres", metresPerTile);
        m.SetShaderParameter("metallic", metallic);
        if (Texture($"{dir}_diff.jpg") is { } d) m.SetShaderParameter("albedo_tex", d);
        if (Texture($"{dir}_nor.jpg") is { } n) m.SetShaderParameter("normal_tex", n);
        if (Texture($"{dir}_rough.jpg") is { } r) m.SetShaderParameter("rough_tex", r);
        m.SetShaderParameter("noise_tex", Decay.Noise);
        // Walls lose their plaster; small trims (tight tiling) only fade.
        var plaster = metresPerTile > 1.6f && (textureId.Contains("plaster") || textureId.Contains("beige_wall"));
        m.SetShaderParameter("peel", plaster ? 1f : 0f);
        m.SetShaderParameter("road", textureId.StartsWith("asphalt") ? 1f : 0f);
        m.SetShaderParameter("streaks", textureId.Contains("wood") || textureId.Contains("plank") ? 0.4f : 1f);
        if (plaster)
        {
            m.SetShaderParameter("under_tex", Texture("res://assets/ph/textures/brick_4/brick_4_diff.jpg") ?? default(Variant));
            m.SetShaderParameter("under_nor", Texture("res://assets/ph/textures/brick_4/brick_4_nor.jpg") ?? default(Variant));
        }
        MatCache[key] = m;
        return m;
    }
    static Shader? _aged;

    /// <summary>The same texture sets as an ordinary material, for things that move or are small (chests).</summary>
    public static StandardMaterial3D PlainSurface(string textureId, float metresPerTile, Color? tint = null, float metallic = 0)
    {
        var dir = $"res://assets/ph/textures/{textureId}/{textureId}";
        var m = new StandardMaterial3D
        {
            AlbedoColor = tint is { } t ? Decay.Fade(t, 0.3f) : new Color(0.92f, 0.9f, 0.85f), Metallic = metallic, Roughness = 1,
            Uv1Triplanar = true, Uv1WorldTriplanar = true, Uv1Scale = Vector3.One / metresPerTile, Uv1TriplanarSharpness = 4,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
        };
        if (Texture($"{dir}_diff.jpg") is { } d) m.AlbedoTexture = d;
        if (Texture($"{dir}_nor.jpg") is { } n) { m.NormalEnabled = true; m.NormalTexture = n; }
        if (Texture($"{dir}_rough.jpg") is { } r) m.RoughnessTexture = r;
        Decay.Apply(m, 0.72f);
        return m;
    }

    public static Texture2D? Texture(string path) => ResourceLoader.Exists(path) ? GD.Load<Texture2D>(path) : null;
}
