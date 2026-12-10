using Godot;

namespace Ashkarrow.Core;

/// <summary>
/// A year after the end: every surface and object in the world is dusty, stained and faded. One dirt layer
/// (multiplied over the material's own colour) and a colour fade are shared by the world textures, the furniture
/// and the loot, so nothing looks freshly painted or straight off a shop shelf.
/// </summary>
public static class Decay
{
    static Texture2D? _dirt;

    /// <summary>Blotches of dust, damp and grease: mostly light, with darker patches here and there.</summary>
    public static Texture2D Dirt => _dirt ??= new NoiseTexture2D
    {
        Width = 512, Height = 512, Seamless = true,
        Noise = new FastNoiseLite { NoiseType = FastNoiseLite.NoiseTypeEnum.SimplexSmooth, Frequency = 0.032f, FractalOctaves = 5, FractalGain = 0.5f },
        ColorRamp = new Gradient
        {
            Offsets = [0f, 0.3f, 0.45f, 0.62f, 1f],
            Colors = [new Color(0.74f, 0.7f, 0.62f), new Color(0.86f, 0.83f, 0.78f), new Color(0.93f, 0.92f, 0.89f), new Color(0.98f, 0.97f, 0.96f), new Color(1f, 1f, 1f)],
        },
    };

    static readonly System.Collections.Generic.Dictionary<int, Texture2D> Masks = new();

    /// <summary>Lays the dirt over a material (multiplied, so it only ever darkens). <paramref name="amount"/> below 1
    /// blends it in partly (big flat surfaces such as walls, where full-strength blotches look like camouflage).</summary>
    public static void Apply(StandardMaterial3D m, float amount = 1f)
    {
        if (m.Transparency != BaseMaterial3D.TransparencyEnum.Disabled || m.ShadingMode == BaseMaterial3D.ShadingModeEnum.Unshaded) return;
        m.DetailEnabled = true;
        if (amount < 0.99f)
        {
            var key = (int)(amount * 100);
            if (!Masks.TryGetValue(key, out var mask))
            {
                var img = Image.CreateEmpty(4, 4, false, Image.Format.L8);
                img.Fill(new Color(amount, amount, amount));
                Masks[key] = mask = ImageTexture.CreateFromImage(img);
            }
            m.DetailMask = mask;
        }
        m.DetailAlbedo = Dirt;
        m.DetailBlendMode = BaseMaterial3D.BlendModeEnum.Mul;
        m.DetailUVLayer = BaseMaterial3D.DetailUV.UV1;
        // Dust dulls a shine.
        m.Roughness = Mathf.Max(m.Roughness, 0.45f);
        if (m.ClearcoatEnabled) m.ClearcoatRoughness = Mathf.Max(m.ClearcoatRoughness, 0.55f);
    }

    /// <summary>Sun-bleached, grimy version of a colour: less saturated, a little darker and browner.</summary>
    public static Color Fade(Color c, float k = 0.45f)
    {
        var l = c.R * 0.3f + c.G * 0.59f + c.B * 0.11f;
        var grey = new Color(l * 1.02f, l * 0.98f, l * 0.9f, c.A);
        var f = c.Lerp(grey, k);
        return new Color(f.R * 0.85f, f.G * 0.82f, f.B * 0.76f, c.A);
    }
}
