using System.Collections.Generic;
using Godot;

namespace Ashkarrow.Core;

/// <summary>
/// Makes the imported character materials read as skin, cloth and hair instead of flat matte plastic: the importer
/// leaves every material fully rough with no subsurface. Skin gets subsurface scattering, a soft sheen and a rim of
/// light; eyes are glossy; hair and lashes sort properly; clothes stay matte. The infected also get their skin
/// drained to a grey-green pallor and blotches of grime and dried blood, a different mix for each kind.
/// Materials are shared between every character using them, so each variant is built once.
/// </summary>
public static class SkinLook
{
    static readonly Dictionary<(ulong, string), Material> Done = new();
    static NoiseTexture2D? _grime, _grimeMask, _blood, _bloodMask;

    enum Part { Skin, Cloth, Hair, Eyes }

    public static void Apply(MeshInstance3D mi, HumanoidStyle style)
    {
        if (mi.Mesh is null) return;
        var name = mi.Name.ToString().ToLowerInvariant();
        for (var s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
        {
            if (mi.GetActiveMaterial(s) is not StandardMaterial3D src) continue;
            var mat = src.ResourceName.ToLowerInvariant();
            var tex = src.AlbedoTexture?.ResourcePath.GetFile().ToLowerInvariant() ?? "";
            var part = name.Contains("eye") && !name.Contains("lash") ? Part.Eyes
                : name.Contains("hair") || name.Contains("lash") || name.Contains("brow") || mat.Contains("hair") || mat.Contains("lash") || tex.Contains("alpha") ? Part.Hair
                : name.Contains("body") || name.Contains("head") || name.Contains("hand") || style != HumanoidStyle.Survivor ? Part.Skin
                : Part.Cloth;
            var key = (src.GetInstanceId(), $"{part}/{style}");
            if (!Done.TryGetValue(key, out var made)) Done[key] = made = Build(src, part, style);
            mi.SetSurfaceOverrideMaterial(s, made);
        }
    }

    static Material Build(StandardMaterial3D src, Part part, HumanoidStyle style)
    {
        var m = (StandardMaterial3D)src.Duplicate();
        switch (part)
        {
            case Part.Eyes:
                m.Roughness = 0.08f;
                m.MetallicSpecular = 0.7f;
                break;
            case Part.Hair:
                m.Roughness = 0.55f;
                m.Transparency = BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass;
                m.CullMode = BaseMaterial3D.CullModeEnum.Disabled;
                m.MetallicSpecular = 0.35f;
                break;
            case Part.Cloth:
                m.Roughness = 0.9f;
                m.MetallicSpecular = 0.3f;
                break;
            case Part.Skin when style == HumanoidStyle.Survivor:
                m.Roughness = 0.58f;
                m.MetallicSpecular = 0.42f;
                m.SubsurfScatterEnabled = true;
                m.SubsurfScatterSkinMode = true;
                m.SubsurfScatterStrength = 0.22f;
                m.RimEnabled = true;
                m.Rim = 0.18f;
                m.RimTint = 0.6f;
                break;
            case Part.Skin:
                Infected(m, style);
                break;
        }
        return m;
    }

    /// <summary>Dead skin: pale grey-green, waxy where it is wet, crusted with grime and dried blood.</summary>
    static void Infected(StandardMaterial3D m, HumanoidStyle style)
    {
        m.Roughness = 0.66f;
        m.MetallicSpecular = 0.45f;
        m.SubsurfScatterEnabled = true;
        m.SubsurfScatterSkinMode = true;
        m.SubsurfScatterStrength = 0.08f;
        m.RimEnabled = true;
        m.Rim = 0.12f;
        m.RimTint = 0.8f;
        m.AlbedoColor = style switch
        {
            HumanoidStyle.InfectedRunner => new Color(1.0f, 0.98f, 0.95f),     // fresher: pale, bloodier
            HumanoidStyle.InfectedBrute => new Color(0.86f, 0.85f, 0.78f),     // filthier
            HumanoidStyle.InfectedMilitary => new Color(0.9f, 0.9f, 0.86f),
            _ => new Color(0.92f, 0.95f, 0.88f),
        };
        // Grime everywhere, blood in patches (more on the brute and the runner).
        var bloody = style is HumanoidStyle.InfectedBrute or HumanoidStyle.InfectedRunner;
        m.DetailEnabled = true;
        m.DetailBlendMode = BaseMaterial3D.BlendModeEnum.Mul;
        m.DetailUVLayer = BaseMaterial3D.DetailUV.UV1;
        m.DetailAlbedo = bloody ? Blood() : Grime();
        m.DetailMask = bloody ? BloodMask() : GrimeMask();
    }

    static NoiseTexture2D Noise(FastNoiseLite.NoiseTypeEnum type, float freq, int seed, Gradient? ramp, int octaves = 4) => new()
    {
        Width = 512, Height = 512, Seamless = true, GenerateMipmaps = true,
        Noise = new FastNoiseLite { NoiseType = type, Frequency = freq, Seed = seed, FractalOctaves = octaves },
        ColorRamp = ramp,
    };

    static Gradient Ramp(params (float At, Color C)[] stops)
    {
        var g = new Gradient();
        g.Offsets = [.. System.Linq.Enumerable.Select(stops, s => s.At)];
        g.Colors = [.. System.Linq.Enumerable.Select(stops, s => s.C)];
        return g;
    }

    // Multiply textures: white leaves the skin as it is, darker tones stain it.
    static NoiseTexture2D Grime() => _grime ??= Noise(FastNoiseLite.NoiseTypeEnum.SimplexSmooth, 0.012f, 11,
        Ramp((0f, new Color(0.42f, 0.36f, 0.28f)), (0.35f, new Color(0.7f, 0.66f, 0.58f)), (0.6f, new Color(0.95f, 0.95f, 0.92f)), (1f, Colors.White)), 6);
    static NoiseTexture2D GrimeMask() => _grimeMask ??= Noise(FastNoiseLite.NoiseTypeEnum.Cellular, 0.02f, 12,
        Ramp((0f, Colors.White), (0.5f, new Color(0.6f, 0.6f, 0.6f)), (1f, Colors.Black)), 3);
    static NoiseTexture2D Blood() => _blood ??= Noise(FastNoiseLite.NoiseTypeEnum.SimplexSmooth, 0.016f, 21,
        Ramp((0f, new Color(0.3f, 0.06f, 0.05f)), (0.3f, new Color(0.45f, 0.12f, 0.09f)), (0.5f, new Color(0.75f, 0.6f, 0.55f)), (0.65f, Colors.White), (1f, Colors.White)), 6);
    static NoiseTexture2D BloodMask() => _bloodMask ??= Noise(FastNoiseLite.NoiseTypeEnum.Cellular, 0.025f, 22,
        Ramp((0f, Colors.White), (0.45f, new Color(0.75f, 0.75f, 0.75f)), (1f, Colors.Black)), 3);
}
