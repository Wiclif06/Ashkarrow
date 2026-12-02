using System.Collections.Generic;
using Godot;

namespace Ashkarrow.Core;

/// <summary>Loads imported glTF models (Poly Haven CC0 + generated LODs) as reusable meshes and PBR materials.</summary>
public static class AssetLib
{
    static readonly Dictionary<string, List<Mesh>> MeshCache = new();
    static readonly Dictionary<string, StandardMaterial3D> MatCache = new();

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
        scene.Free();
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
                if (m.Transparency is BaseMaterial3D.TransparencyEnum.Alpha or BaseMaterial3D.TransparencyEnum.AlphaScissor)
                {
                    var fixedMat = (StandardMaterial3D)m.Duplicate();
                    fixedMat.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
                    fixedMat.AlphaScissorThreshold = 0.45f;
                    fixedMat.CullMode = BaseMaterial3D.CullModeEnum.Disabled;
                    fixedMat.AlphaAntialiasingMode = BaseMaterial3D.AlphaAntiAliasing.AlphaToCoverage;
                    // Thin foliage: let light through from behind instead of rendering black back faces.
                    fixedMat.BacklightEnabled = true;
                    fixedMat.Backlight = new Color(0.32f, 0.36f, 0.2f);
                    fixedMat.Roughness = 1f;
                    copy.SurfaceSetMaterial(s, fixedMat);
                }
            }
            list.Add(copy);
        }
        foreach (var c in n.GetChildren()) Collect(c, list);
    }

    /// <summary>World-space triplanar PBR material from a Poly Haven texture set (no UVs needed on boxes).</summary>
    public static StandardMaterial3D Surface(string textureId, float metresPerTile, Color? tint = null, float metallic = 0)
    {
        var key = $"{textureId}:{metresPerTile}:{tint}";
        if (MatCache.TryGetValue(key, out var m)) return m;
        var dir = $"res://assets/ph/textures/{textureId}/{textureId}";
        m = new StandardMaterial3D
        {
            AlbedoColor = tint ?? Colors.White, Metallic = metallic, Roughness = 1,
            Uv1Triplanar = true, Uv1WorldTriplanar = true, Uv1Scale = Vector3.One / metresPerTile, Uv1TriplanarSharpness = 4,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
        };
        if (ResourceLoader.Exists($"{dir}_diff.jpg")) m.AlbedoTexture = GD.Load<Texture2D>($"{dir}_diff.jpg");
        if (ResourceLoader.Exists($"{dir}_nor.jpg")) { m.NormalEnabled = true; m.NormalTexture = GD.Load<Texture2D>($"{dir}_nor.jpg"); }
        if (ResourceLoader.Exists($"{dir}_rough.jpg")) m.RoughnessTexture = GD.Load<Texture2D>($"{dir}_rough.jpg");
        MatCache[key] = m;
        return m;
    }

    public static Texture2D? Texture(string path) => ResourceLoader.Exists(path) ? GD.Load<Texture2D>(path) : null;
}
