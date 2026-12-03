using System;
using System.Collections.Generic;
using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.World;

/// <summary>
/// Procedural shop and office fittings: each one is merged into a single mesh (a few surfaces: matte, glossy,
/// metal, glass, lit) with per-part vertex colours, cached and instanced, so a whole street of furnished shops
/// costs little. Origin at the floor, centred on the footprint, front facing +Z.
/// </summary>
public static class Fixtures
{
    static readonly Dictionary<string, Mesh> Cache = new();
    static readonly Dictionary<string, Material> Materials = new();

    public enum M { Matte, Gloss, Metal, Glass, Lit, Fabric, Wood }

    static Material Mat(M kind) => Materials.TryGetValue(kind.ToString(), out var m) ? m : Materials[kind.ToString()] = kind switch
    {
        M.Gloss => new StandardMaterial3D { VertexColorUseAsAlbedo = true, Roughness = 0.28f },
        M.Metal => new StandardMaterial3D { VertexColorUseAsAlbedo = true, Metallic = 0.85f, Roughness = 0.32f },
        M.Glass => new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, Roughness = 0.04f, Metallic = 0.2f,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        },
        M.Lit => new StandardMaterial3D { VertexColorUseAsAlbedo = true, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded },
        M.Fabric => new StandardMaterial3D { VertexColorUseAsAlbedo = true, Roughness = 0.95f, NormalEnabled = true, NormalTexture = FabricNormal, Uv1Triplanar = true, Uv1Scale = new Vector3(6, 6, 6) },
        M.Wood => new StandardMaterial3D { VertexColorUseAsAlbedo = true, Roughness = 0.7f, NormalEnabled = true, NormalTexture = WoodNormal, NormalScale = 0.6f, Uv1Triplanar = true, Uv1Scale = new Vector3(2, 8, 2) },
        _ => new StandardMaterial3D { VertexColorUseAsAlbedo = true, Roughness = 0.85f },
    };

    static Texture2D? _fabricN, _woodN;
    static Texture2D FabricNormal => _fabricN ??= new NoiseTexture2D
    {
        Width = 128, Height = 128, Seamless = true, AsNormalMap = true, BumpStrength = 1.6f,
        Noise = new FastNoiseLite { NoiseType = FastNoiseLite.NoiseTypeEnum.Cellular, Frequency = 0.2f },
    };
    static Texture2D WoodNormal => _woodN ??= new NoiseTexture2D
    {
        Width = 64, Height = 256, Seamless = true, AsNormalMap = true, BumpStrength = 1.0f,
        Noise = new FastNoiseLite { NoiseType = FastNoiseLite.NoiseTypeEnum.Perlin, Frequency = 0.08f, FractalOctaves = 3 },
    };

    /// <summary>Collects coloured parts per material and commits them as one mesh.</summary>
    public sealed class Kit
    {
        readonly Dictionary<M, SurfaceTool> _st = new();
        static readonly Dictionary<string, (Vector3[] V, Vector3[] N, int[] I)> Arrays = new();

        SurfaceTool St(M m)
        {
            if (_st.TryGetValue(m, out var st)) return st;
            st = new SurfaceTool();
            st.Begin(Mesh.PrimitiveType.Triangles);
            return _st[m] = st;
        }

        void Append(string key, Func<Mesh> make, Transform3D xf, Color c, M m)
        {
            if (!Arrays.TryGetValue(key, out var a))
            {
                var arr = make().SurfaceGetArrays(0);
                var v = (Vector3[])arr[(int)Mesh.ArrayType.Vertex];
                var n = (Vector3[])arr[(int)Mesh.ArrayType.Normal];
                var idx = arr[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.Nil ? null : (int[])arr[(int)Mesh.ArrayType.Index];
                if (idx is null || idx.Length == 0) { idx = new int[v.Length]; for (var i = 0; i < idx.Length; i++) idx[i] = i; }
                Arrays[key] = a = (v, n, idx);
            }
            var st = St(m);
            var nb = xf.Basis.Inverse().Transposed();
            foreach (var i in a.I)
            {
                st.SetColor(c);
                st.SetNormal((nb * a.N[i]).Normalized());
                st.AddVertex(xf * a.V[i]);
            }
        }

        public Kit Box(Vector3 center, Vector3 size, Color c, M m = M.Matte, Basis? rot = null)
        {
            Append("box", () => new BoxMesh { Size = Vector3.One }, new Transform3D((rot ?? Basis.Identity) * Basis.FromScale(size), center), c, m);
            return this;
        }

        /// <summary>Soft-edged box (cushions, counters, appliances).</summary>
        public Kit Round(Vector3 center, Vector3 size, float radius, Color c, M m = M.Matte, Basis? rot = null)
        {
            var mesh = Props.RoundedBox(size, radius, 0, 4);
            Append($"rb{size}{radius}", () => mesh, new Transform3D(rot ?? Basis.Identity, center), c, m);
            return this;
        }

        /// <summary>Vertical cylinder (or along <paramref name="rot"/>).</summary>
        public Kit Cyl(Vector3 center, float radius, float height, Color c, M m = M.Matte, Basis? rot = null, int seg = 12, float top = -1)
        {
            var tr = top < 0 ? 1f : top / Mathf.Max(radius, 1e-4f);
            Append($"cy{seg}{tr:0.00}", () => new CylinderMesh { TopRadius = 0.5f * tr, BottomRadius = 0.5f, Height = 1, RadialSegments = seg, Rings = 1 },
                new Transform3D((rot ?? Basis.Identity) * Basis.FromScale(new Vector3(radius * 2, height, radius * 2)), center), c, m);
            return this;
        }

        public Kit Ball(Vector3 center, Vector3 size, Color c, M m = M.Matte)
        {
            Append("ball", () => new SphereMesh { Radius = 0.5f, Height = 1, RadialSegments = 10, Rings = 6 }, new Transform3D(Basis.FromScale(size), center), c, m);
            return this;
        }

        public Mesh Commit()
        {
            var mesh = new ArrayMesh();
            foreach (var (m, st) in _st)
            {
                st.Commit(mesh);
                mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, Mat(m));
            }
            return mesh;
        }
    }

    public static Mesh Get(string key, Action<Kit> build)
    {
        if (Cache.TryGetValue(key, out var m)) return m;
        var kit = new Kit();
        build(kit);
        return Cache[key] = kit.Commit();
    }

    // ------------------------------------------------------------------ palette

    static readonly Color Chrome = new(0.78f, 0.79f, 0.82f), Steel = new(0.45f, 0.47f, 0.5f), Black = new(0.06f, 0.06f, 0.065f);
    static readonly Color White = new(0.9f, 0.9f, 0.88f), Oak = new(0.55f, 0.38f, 0.22f), DarkWood = new(0.3f, 0.19f, 0.11f);
    static readonly Color[] ProductColors =
    [
        new(0.85f, 0.15f, 0.12f), new(0.95f, 0.75f, 0.1f), new(0.15f, 0.45f, 0.8f), new(0.2f, 0.62f, 0.3f), new(0.95f, 0.95f, 0.92f),
        new(0.9f, 0.45f, 0.1f), new(0.55f, 0.2f, 0.55f), new(0.35f, 0.25f, 0.15f), new(0.7f, 0.85f, 0.2f), new(0.1f, 0.1f, 0.12f),
    ];

    static Color Product(int i) => ProductColors[Math.Abs(i * 7 + i / 3) % ProductColors.Length];

    /// <summary>Rows of boxes / bottles on a shelf board (deterministic pattern).</summary>
    static void Goods(Kit k, float x0, float x1, float y, float z, float depth, float maxH, int seed, bool bottles = false)
    {
        var i = Math.Abs(seed) % 997;   // a negative seed would give zero/negative widths and never advance
        for (var x = x0 + 0.06f; x < x1 - 0.05f; i++)
        {
            var wdt = bottles ? 0.07f : 0.08f + (i * 37 % 9) * 0.012f;
            var h = maxH * (0.55f + (i * 53 % 7) * 0.065f);
            var c = Product(i);
            if (bottles)
            {
                k.Cyl(new Vector3(x + wdt / 2, y + h * 0.4f, z), 0.032f, h * 0.8f, c with { A = 0.85f }, M.Glass, seg: 8);
                k.Cyl(new Vector3(x + wdt / 2, y + h * 0.9f, z), 0.012f, h * 0.2f, c.Darkened(0.3f), M.Gloss, seg: 6);
            }
            else
            {
                k.Box(new Vector3(x + wdt / 2, y + h / 2, z), new Vector3(wdt * 0.92f, h, depth), c, M.Gloss);
                k.Box(new Vector3(x + wdt / 2, y + h * 0.6f, z + depth / 2 + 0.001f), new Vector3(wdt * 0.7f, h * 0.3f, 0.002f), White, M.Matte);
            }
            x += wdt;
        }
    }

    // ------------------------------------------------------------------ fittings

    /// <summary>Wall shelving unit full of products (pharmacy, grocery, stationery). Width 2 m, depth 0.45 m.</summary>
    public static Mesh WallShelf(Color frame, bool bottles = false, int seed = 0) => Get($"wallshelf{frame.ToHtml()}{bottles}{seed}", k =>
    {
        const float w = 2f, d = 0.45f, h = 2.1f;
        k.Box(new Vector3(0, h / 2, -d / 2 + 0.01f), new Vector3(w, h, 0.02f), frame.Lightened(0.25f));
        foreach (var sx in new[] { -1f, 1f }) k.Box(new Vector3(sx * (w / 2 - 0.02f), h / 2, 0), new Vector3(0.04f, h, d), frame);
        k.Box(new Vector3(0, 0.06f, 0), new Vector3(w, 0.12f, d), frame.Darkened(0.2f));
        for (var y = 0.12f; y < h - 0.2f; y += 0.4f)
        {
            k.Box(new Vector3(0, y, 0), new Vector3(w - 0.06f, 0.025f, d), frame);
            k.Box(new Vector3(0, y - 0.02f, d / 2 - 0.005f), new Vector3(w - 0.06f, 0.04f, 0.01f), White);   // price strip
            Goods(k, -w / 2 + 0.04f, w / 2 - 0.04f, y + 0.0125f, 0, d * 0.6f, 0.3f, seed + (int)(y * 10), bottles);
        }
        k.Box(new Vector3(0, h - 0.02f, 0), new Vector3(w, 0.04f, d), frame);
    });

    /// <summary>Supermarket gondola: double-sided, 1.5 m tall, products on both faces. 2.4 x 0.9 m.</summary>
    public static Mesh Gondola(int seed) => Get($"gondola{seed}", k =>
    {
        const float w = 2.4f, d = 0.9f, h = 1.5f;
        var frame = new Color(0.82f, 0.82f, 0.8f);
        k.Box(new Vector3(0, h / 2, 0), new Vector3(w, h, 0.04f), frame);
        k.Box(new Vector3(0, 0.07f, 0), new Vector3(w, 0.14f, d), frame.Darkened(0.35f));
        foreach (var sx in new[] { -1f, 1f }) k.Box(new Vector3(sx * w / 2, h / 2, 0), new Vector3(0.04f, h, d), frame);
        foreach (var side in new[] { -1f, 1f })
            for (var y = 0.14f; y < h - 0.2f; y += 0.42f)
            {
                k.Box(new Vector3(0, y, side * d / 4), new Vector3(w - 0.05f, 0.02f, d / 2 - 0.04f), frame);
                Goods(k, -w / 2 + 0.03f, w / 2 - 0.03f, y + 0.01f, side * d / 4, d / 2 - 0.12f, 0.32f, seed * 13 + (int)(y * 20) + (side > 0 ? 5 : 0));
            }
        k.Box(new Vector3(0, h + 0.15f, 0), new Vector3(0.9f, 0.25f, 0.02f), ProductColors[Math.Abs(seed) % ProductColors.Length]);   // aisle sign
    });

    /// <summary>Upright drinks / dairy fridge with glass doors, lit inside. 2.0 x 0.8 m.</summary>
    public static Mesh Fridge(int seed) => Get($"fridge{seed}", k =>
    {
        const float w = 2.0f, d = 0.8f, h = 2.05f;
        var body = new Color(0.88f, 0.88f, 0.9f);
        k.Box(new Vector3(0, h / 2, -d / 2 + 0.03f), new Vector3(w, h, 0.06f), body);
        foreach (var sx in new[] { -1f, 1f }) k.Box(new Vector3(sx * (w / 2 - 0.03f), h / 2, 0), new Vector3(0.06f, h, d), body);
        k.Box(new Vector3(0, 0.1f, 0), new Vector3(w, 0.2f, d), Black);
        k.Box(new Vector3(0, h - 0.08f, 0), new Vector3(w, 0.16f, d), body);
        k.Box(new Vector3(0, h - 0.08f, d / 2 + 0.002f), new Vector3(w - 0.2f, 0.1f, 0.004f), new Color(0.15f, 0.4f, 0.8f), M.Lit);
        k.Box(new Vector3(0, h / 2, -d / 2 + 0.065f), new Vector3(w - 0.14f, h - 0.4f, 0.01f), new Color(0.92f, 0.95f, 1f), M.Lit);  // lit back
        for (var y = 0.25f; y < h - 0.3f; y += 0.38f)
        {
            k.Box(new Vector3(0, y, 0), new Vector3(w - 0.12f, 0.015f, d - 0.12f), Chrome, M.Metal);
            Goods(k, -w / 2 + 0.06f, w / 2 - 0.06f, y + 0.01f, 0, 0.3f, 0.28f, seed + (int)(y * 31), bottles: true);
        }
        for (var i = 0; i < 3; i++)
        {
            var x = -w / 2 + w / 6 + i * w / 3;
            k.Box(new Vector3(x, h / 2, d / 2 - 0.02f), new Vector3(w / 3 - 0.02f, h - 0.3f, 0.01f), new Color(0.75f, 0.85f, 0.95f, 0.18f), M.Glass);
            k.Box(new Vector3(x + w / 6 - 0.07f, h / 2, d / 2 + 0.02f), new Vector3(0.025f, 0.6f, 0.03f), Chrome, M.Metal);
            foreach (var sx in new[] { -1f, 1f }) k.Box(new Vector3(x + sx * (w / 6 - 0.01f), h / 2, d / 2 - 0.02f), new Vector3(0.025f, h - 0.3f, 0.04f), Black);
        }
    });

    /// <summary>Checkout: counter with a conveyor belt, till and card reader; a chair behind. 2.2 x 0.8 m.</summary>
    public static Mesh Checkout => Get("checkout", k =>
    {
        k.Round(new Vector3(0, 0.45f, 0), new Vector3(2.2f, 0.9f, 0.8f), 0.03f, new Color(0.2f, 0.35f, 0.55f), M.Gloss);
        k.Box(new Vector3(-0.3f, 0.905f, 0), new Vector3(1.4f, 0.02f, 0.5f), Black, M.Gloss);
        k.Round(new Vector3(0.75f, 1.02f, -0.1f), new Vector3(0.38f, 0.2f, 0.32f), 0.02f, new Color(0.2f, 0.2f, 0.22f), M.Gloss);   // till
        k.Box(new Vector3(0.75f, 1.25f, -0.18f), new Vector3(0.3f, 0.22f, 0.03f), new Color(0.15f, 0.5f, 0.6f), M.Lit, new Basis(Vector3.Right, -0.25f));
        k.Round(new Vector3(0.45f, 0.97f, 0.15f), new Vector3(0.08f, 0.04f, 0.14f), 0.01f, Black, M.Gloss);
        k.Cyl(new Vector3(0.6f, 0.25f, -0.75f), 0.2f, 0.06f, Black, M.Gloss, seg: 14);
        k.Round(new Vector3(0.6f, 0.5f, -0.75f), new Vector3(0.42f, 0.08f, 0.42f), 0.03f, new Color(0.15f, 0.15f, 0.16f), M.Gloss);
        k.Cyl(new Vector3(0.6f, 0.13f, -0.75f), 0.03f, 0.3f, Chrome, M.Metal);
    });

    /// <summary>Shopping cart. 0.9 x 0.55 m.</summary>
    public static Mesh Cart => Get("cart", k =>
    {
        foreach (var sx in new[] { -1f, 1f })
        {
            k.Box(new Vector3(sx * 0.27f, 0.6f, 0), new Vector3(0.015f, 0.45f, 0.85f), Chrome, M.Metal);
            for (var z = -0.4f; z <= 0.41f; z += 0.1f) k.Box(new Vector3(sx * 0.27f, 0.6f, z), new Vector3(0.01f, 0.45f, 0.008f), Chrome, M.Metal);
            foreach (var sz in new[] { -0.38f, 0.38f }) k.Cyl(new Vector3(sx * 0.24f, 0.06f, sz), 0.05f, 0.03f, Black, M.Gloss, new Basis(Vector3.Back, Mathf.Pi / 2), 10);
        }
        k.Box(new Vector3(0, 0.38f, 0), new Vector3(0.55f, 0.015f, 0.85f), Chrome, M.Metal);
        k.Box(new Vector3(0, 0.12f, 0), new Vector3(0.5f, 0.02f, 0.8f), Chrome, M.Metal);
        k.Box(new Vector3(0, 0.6f, -0.42f), new Vector3(0.55f, 0.45f, 0.01f), Chrome, M.Metal);
        k.Box(new Vector3(0, 0.6f, 0.42f), new Vector3(0.55f, 0.45f, 0.01f), Chrome, M.Metal);
        k.Cyl(new Vector3(0, 0.95f, 0.5f), 0.018f, 0.6f, new Color(0.8f, 0.1f, 0.1f), M.Gloss, new Basis(Vector3.Back, Mathf.Pi / 2), 8);
    });

    /// <summary>Service counter (pharmacy, bank, police reception, hotel). Width w, 1.05 m tall, 0.65 m deep.</summary>
    public static Mesh Counter(float w, Color front, bool glassScreen = false) => Get($"counter{w}{front.ToHtml()}{glassScreen}", k =>
    {
        k.Round(new Vector3(0, 0.5f, 0), new Vector3(w, 1.0f, 0.6f), 0.02f, front, M.Gloss);
        k.Box(new Vector3(0, 1.02f, 0.02f), new Vector3(w + 0.04f, 0.04f, 0.68f), new Color(0.85f, 0.83f, 0.78f), M.Gloss);
        k.Box(new Vector3(0, 0.08f, 0.31f), new Vector3(w, 0.16f, 0.02f), front.Darkened(0.4f));
        k.Round(new Vector3(w / 2 - 0.4f, 1.12f, -0.12f), new Vector3(0.34f, 0.16f, 0.3f), 0.02f, new Color(0.15f, 0.15f, 0.16f), M.Gloss);   // till / pc
        k.Box(new Vector3(-w / 2 + 0.5f, 1.3f, -0.18f), new Vector3(0.5f, 0.32f, 0.03f), Black, M.Gloss);                                   // monitor
        k.Box(new Vector3(-w / 2 + 0.5f, 1.3f, -0.162f), new Vector3(0.46f, 0.28f, 0.002f), new Color(0.2f, 0.35f, 0.5f), M.Lit);
        k.Box(new Vector3(-w / 2 + 0.5f, 1.1f, -0.2f), new Vector3(0.06f, 0.12f, 0.06f), Black, M.Gloss);
        if (glassScreen)
        {
            k.Box(new Vector3(0, 1.55f, 0.05f), new Vector3(w, 1.0f, 0.012f), new Color(0.8f, 0.9f, 0.95f, 0.2f), M.Glass);
            for (var x = -w / 2; x <= w / 2 + 0.01f; x += w / 3) k.Box(new Vector3(x, 1.55f, 0.05f), new Vector3(0.04f, 1.0f, 0.04f), Chrome, M.Metal);
            k.Box(new Vector3(0, 2.07f, 0.05f), new Vector3(w, 0.04f, 0.05f), Chrome, M.Metal);
        }
    });

    /// <summary>Barber chair: chrome pedestal, padded leather seat, back and headrest, armrests, foot rest. 0.7 x 0.9 m, facing +Z.</summary>
    public static Mesh BarberChair => Get("barberchair", k =>
    {
        var leather = new Color(0.45f, 0.08f, 0.07f);
        k.Cyl(new Vector3(0, 0.03f, 0), 0.32f, 0.06f, Chrome, M.Metal, seg: 20);
        k.Cyl(new Vector3(0, 0.25f, 0), 0.08f, 0.4f, Chrome, M.Metal, seg: 14);
        k.Round(new Vector3(0, 0.52f, 0.02f), new Vector3(0.56f, 0.14f, 0.56f), 0.05f, leather, M.Gloss);
        k.Round(new Vector3(0, 0.92f, -0.27f), new Vector3(0.54f, 0.7f, 0.12f), 0.05f, leather, M.Gloss, new Basis(Vector3.Right, -0.18f));
        k.Round(new Vector3(0, 1.36f, -0.36f), new Vector3(0.28f, 0.16f, 0.1f), 0.04f, leather, M.Gloss);
        k.Cyl(new Vector3(0, 1.25f, -0.36f), 0.015f, 0.2f, Chrome, M.Metal);
        foreach (var sx in new[] { -1f, 1f })
        {
            k.Round(new Vector3(sx * 0.32f, 0.72f, 0.02f), new Vector3(0.08f, 0.06f, 0.5f), 0.025f, leather, M.Gloss);
            k.Box(new Vector3(sx * 0.32f, 0.62f, 0.2f), new Vector3(0.03f, 0.18f, 0.03f), Chrome, M.Metal);
        }
        k.Box(new Vector3(0, 0.22f, 0.42f), new Vector3(0.42f, 0.03f, 0.2f), Chrome, M.Metal, new Basis(Vector3.Right, 0.3f));
        k.Box(new Vector3(0, 0.36f, 0.31f), new Vector3(0.04f, 0.3f, 0.04f), Chrome, M.Metal, new Basis(Vector3.Right, 0.5f));
    });

    /// <summary>Barber station on the wall: big mirror with a frame, a shelf with bottles and a sink. 1.4 m wide, back on the wall (−Z).</summary>
    public static Mesh BarberStation => Get("barberstation", k =>
    {
        k.Box(new Vector3(0, 1.55f, -0.02f), new Vector3(1.1f, 1.2f, 0.04f), DarkWood, M.Wood);
        k.Box(new Vector3(0, 1.55f, 0.002f), new Vector3(1.0f, 1.1f, 0.01f), new Color(0.75f, 0.8f, 0.85f), M.Metal);
        k.Round(new Vector3(0, 0.85f, 0.15f), new Vector3(1.3f, 0.08f, 0.32f), 0.02f, new Color(0.88f, 0.86f, 0.82f), M.Gloss);
        k.Box(new Vector3(0, 0.42f, 0.12f), new Vector3(1.3f, 0.8f, 0.26f), DarkWood, M.Wood);
        for (var i = 0; i < 5; i++)
        {
            var c = Product(i + 3);
            k.Cyl(new Vector3(-0.5f + i * 0.12f, 0.98f, 0.18f), 0.03f, 0.18f, c, M.Gloss, seg: 8);
        }
        k.Ball(new Vector3(0.38f, 0.91f, 0.18f), new Vector3(0.3f, 0.06f, 0.22f), White, M.Gloss);    // basin
        k.Cyl(new Vector3(0.38f, 1.0f, 0.06f), 0.012f, 0.16f, Chrome, M.Metal);
        k.Box(new Vector3(0, 2.25f, 0.06f), new Vector3(0.9f, 0.05f, 0.1f), new Color(1f, 0.95f, 0.8f), M.Lit);
    });

    /// <summary>Barber's pole: a glass cylinder with red, white and blue spiral bands, chrome caps. Mounted on a wall bracket.</summary>
    public static Mesh BarberPole => Get("barberpole", k =>
    {
        Color[] bands = [new(0.85f, 0.1f, 0.1f), White, new(0.12f, 0.25f, 0.7f), White];
        const float h = 0.9f, r = 0.09f;
        for (var i = 0; i < 24; i++)
        {
            var y = 0.15f + i * (h / 24);
            k.Cyl(new Vector3(0, y + h / 48, 0), r, h / 24, bands[i % 4], M.Gloss, new Basis(Vector3.Up, i * 0.5f) * new Basis(Vector3.Back, 0.25f), 12);
        }
        k.Cyl(new Vector3(0, 0.13f, 0), r + 0.02f, 0.06f, Chrome, M.Metal, seg: 14);
        k.Cyl(new Vector3(0, h + 0.2f, 0), r + 0.02f, 0.06f, Chrome, M.Metal, seg: 14);
        k.Ball(new Vector3(0, h + 0.27f, 0), new Vector3(0.12f, 0.1f, 0.12f), Chrome, M.Metal);
        k.Box(new Vector3(0, h / 2 + 0.15f, -0.14f), new Vector3(0.05f, 0.05f, 0.2f), Chrome, M.Metal);
    });

    /// <summary>Waiting bench (padded). 1.6 x 0.5 m.</summary>
    public static Mesh Bench(Color pad) => Get($"bench{pad.ToHtml()}", k =>
    {
        k.Round(new Vector3(0, 0.45f, 0), new Vector3(1.6f, 0.1f, 0.48f), 0.04f, pad, M.Fabric);
        k.Round(new Vector3(0, 0.75f, -0.22f), new Vector3(1.6f, 0.5f, 0.08f), 0.04f, pad, M.Fabric, new Basis(Vector3.Right, -0.12f));
        foreach (var sx in new[] { -0.72f, 0.72f })
            foreach (var sz in new[] { -0.18f, 0.18f })
                k.Box(new Vector3(sx, 0.2f, sz), new Vector3(0.04f, 0.4f, 0.04f), Chrome, M.Metal);
    });

    /// <summary>Glass display counter (bakery / butcher): stainless base, curved glass, goods inside. 2.0 x 0.9 m.</summary>
    public static Mesh DisplayCounter(bool meat) => Get($"display{meat}", k =>
    {
        const float w = 2.0f;
        k.Round(new Vector3(0, 0.42f, 0), new Vector3(w, 0.84f, 0.9f), 0.02f, meat ? new Color(0.85f, 0.85f, 0.86f) : DarkWood, meat ? M.Metal : M.Wood);
        k.Box(new Vector3(0, 0.86f, -0.05f), new Vector3(w - 0.06f, 0.03f, 0.75f), meat ? Chrome : new Color(0.85f, 0.8f, 0.7f), meat ? M.Metal : M.Gloss);
        k.Box(new Vector3(0, 1.12f, 0.36f), new Vector3(w, 0.55f, 0.012f), new Color(0.85f, 0.92f, 0.95f, 0.16f), M.Glass, new Basis(Vector3.Right, -0.35f));
        k.Box(new Vector3(0, 1.4f, 0.0f), new Vector3(w, 0.012f, 0.6f), new Color(0.85f, 0.92f, 0.95f, 0.16f), M.Glass);
        foreach (var sx in new[] { -1f, 1f }) k.Box(new Vector3(sx * w / 2, 1.12f, 0.05f), new Vector3(0.02f, 0.55f, 0.75f), new Color(0.85f, 0.92f, 0.95f, 0.18f), M.Glass);
        k.Box(new Vector3(0, 1.4f, -0.3f), new Vector3(w, 0.03f, 0.05f), new Color(1f, 0.96f, 0.85f), M.Lit);
        for (var i = 0; i < 9; i++)
        {
            var x = -w / 2 + 0.18f + i * 0.205f;
            for (var row = 0; row < 2; row++)
            {
                var z = -0.25f + row * 0.28f;
                if (meat)
                {
                    var c = (i + row) % 3 == 0 ? new Color(0.6f, 0.08f, 0.08f) : (i + row) % 3 == 1 ? new Color(0.72f, 0.2f, 0.18f) : new Color(0.85f, 0.6f, 0.55f);
                    k.Round(new Vector3(x, 0.91f, z), new Vector3(0.17f, 0.06f, 0.2f), 0.025f, c, M.Gloss);
                }
                else
                {
                    var c = (i + row) % 2 == 0 ? new Color(0.78f, 0.52f, 0.22f) : new Color(0.65f, 0.38f, 0.15f);
                    k.Ball(new Vector3(x, 0.93f, z), new Vector3(0.17f, 0.1f, (i + row) % 3 == 0 ? 0.3f : 0.17f), c, M.Matte);
                }
            }
        }
    });

    /// <summary>Wall rack of bread baskets (bakery). 2 x 0.45 m.</summary>
    public static Mesh BreadRack => Get("breadrack", k =>
    {
        const float w = 2f;
        k.Box(new Vector3(0, 1.0f, -0.2f), new Vector3(w, 2.0f, 0.04f), DarkWood, M.Wood);
        for (var y = 0.5f; y < 2.0f; y += 0.45f)
        {
            k.Box(new Vector3(0, y, 0), new Vector3(w, 0.03f, 0.42f), Oak, M.Wood, new Basis(Vector3.Right, 0.15f));
            for (var x = -w / 2 + 0.15f; x < w / 2 - 0.1f; x += 0.22f)
                k.Ball(new Vector3(x, y + 0.08f, 0.02f), new Vector3(0.2f, 0.1f, 0.32f), new Color(0.75f, 0.5f, 0.22f), M.Matte);
        }
    });

    /// <summary>Hanging rail with meat hooks (butcher). 2 m.</summary>
    public static Mesh MeatHooks => Get("meathooks", k =>
    {
        k.Cyl(new Vector3(0, 2.3f, 0), 0.02f, 2.0f, Chrome, M.Metal, new Basis(Vector3.Back, Mathf.Pi / 2), 8);
        for (var x = -0.8f; x <= 0.81f; x += 0.4f)
        {
            k.Box(new Vector3(x, 2.18f, 0), new Vector3(0.01f, 0.22f, 0.01f), Chrome, M.Metal);
            k.Ball(new Vector3(x, 1.85f, 0), new Vector3(0.24f, 0.5f, 0.16f), new Color(0.62f, 0.12f, 0.1f), M.Gloss);
            k.Ball(new Vector3(x + 0.03f, 1.95f, 0.05f), new Vector3(0.12f, 0.2f, 0.08f), new Color(0.92f, 0.85f, 0.75f), M.Gloss);
        }
    });

    /// <summary>Bar counter with a foot rail and bottles on the back shelf. Width w, front facing +Z.</summary>
    public static Mesh Bar(float w) => Get($"bar{w}", k =>
    {
        k.Box(new Vector3(0, 0.55f, 0), new Vector3(w, 1.1f, 0.6f), DarkWood, M.Wood);
        k.Round(new Vector3(0, 1.12f, 0.03f), new Vector3(w + 0.1f, 0.06f, 0.72f), 0.02f, new Color(0.35f, 0.2f, 0.1f), M.Gloss);
        k.Cyl(new Vector3(0, 0.22f, 0.4f), 0.025f, w, new Color(0.7f, 0.55f, 0.3f), M.Metal, new Basis(Vector3.Back, Mathf.Pi / 2), 8);
        for (var x = -w / 2 + 0.3f; x < w / 2; x += 1.2f)
        {
            k.Cyl(new Vector3(x, 1.25f, -0.1f), 0.03f, 0.2f, new Color(0.9f, 0.75f, 0.2f), M.Metal);   // beer tap
            k.Ball(new Vector3(x + 0.4f, 1.2f, 0.1f), new Vector3(0.08f, 0.1f, 0.08f), new Color(0.9f, 0.7f, 0.2f, 0.6f), M.Glass);
        }
    });

    /// <summary>Back-bar: shelves of bottles under a lit strip, on the wall. Width w.</summary>
    public static Mesh BackBar(float w) => Get($"backbar{w}", k =>
    {
        k.Box(new Vector3(0, 1.4f, -0.16f), new Vector3(w, 1.8f, 0.03f), new Color(0.12f, 0.1f, 0.09f));
        k.Box(new Vector3(0, 1.4f, -0.14f), new Vector3(w - 0.2f, 1.6f, 0.005f), new Color(0.55f, 0.6f, 0.65f), M.Metal);
        for (var y = 0.95f; y < 2.2f; y += 0.42f)
        {
            k.Box(new Vector3(0, y, 0), new Vector3(w, 0.03f, 0.3f), new Color(0.4f, 0.3f, 0.2f), M.Wood);
            Goods(k, -w / 2 + 0.05f, w / 2 - 0.05f, y + 0.015f, 0, 0.2f, 0.3f, (int)(y * 17 + w), bottles: true);
        }
        k.Box(new Vector3(0, 2.35f, 0.05f), new Vector3(w, 0.04f, 0.06f), new Color(1f, 0.7f, 0.35f), M.Lit);
        k.Box(new Vector3(0, 0.45f, 0), new Vector3(w, 0.9f, 0.5f), DarkWood, M.Wood);
    });

    /// <summary>Bar stool. Ø 0.4 m.</summary>
    public static Mesh Stool => Get("stool", k =>
    {
        k.Cyl(new Vector3(0, 0.02f, 0), 0.2f, 0.04f, Black, M.Metal, seg: 14);
        k.Cyl(new Vector3(0, 0.38f, 0), 0.025f, 0.72f, Chrome, M.Metal);
        k.Cyl(new Vector3(0, 0.32f, 0), 0.16f, 0.02f, Chrome, M.Metal, seg: 14, top: 0.16f);
        k.Cyl(new Vector3(0, 0.76f, 0), 0.19f, 0.08f, new Color(0.45f, 0.08f, 0.07f), M.Gloss, seg: 16);
    });

    /// <summary>Café table with two chairs. 1.4 x 0.8 m.</summary>
    public static Mesh CafeSet(Color chair) => Get($"cafeset{chair.ToHtml()}", k =>
    {
        k.Cyl(new Vector3(0, 0.74f, 0), 0.38f, 0.03f, new Color(0.85f, 0.83f, 0.78f), M.Gloss, seg: 20);
        k.Cyl(new Vector3(0, 0.37f, 0), 0.03f, 0.72f, Black, M.Metal);
        k.Cyl(new Vector3(0, 0.02f, 0), 0.22f, 0.03f, Black, M.Metal, seg: 14);
        foreach (var sx in new[] { -1f, 1f })
        {
            var c = new Vector3(sx * 0.6f, 0, 0);
            k.Round(c + new Vector3(0, 0.46f, 0), new Vector3(0.42f, 0.05f, 0.42f), 0.02f, chair, M.Gloss);
            k.Round(c + new Vector3(sx * 0.2f, 0.72f, 0), new Vector3(0.04f, 0.5f, 0.4f), 0.02f, chair, M.Gloss);
            foreach (var ox in new[] { -0.17f, 0.17f })
                foreach (var oz in new[] { -0.17f, 0.17f })
                    k.Box(c + new Vector3(ox, 0.22f, oz), new Vector3(0.025f, 0.44f, 0.025f), Black, M.Metal);
        }
        k.Cyl(new Vector3(0.1f, 0.8f, 0.1f), 0.04f, 0.09f, White, M.Gloss, seg: 10);
    });

    /// <summary>Workshop bench with a vice, tools on a pegboard, a toolbox. 2.2 x 0.75 m.</summary>
    public static Mesh WorkBench => Get("workbench", k =>
    {
        k.Box(new Vector3(0, 0.88f, 0), new Vector3(2.2f, 0.06f, 0.75f), Oak, M.Wood);
        foreach (var sx in new[] { -1.02f, 1.02f }) foreach (var sz in new[] { -0.3f, 0.3f }) k.Box(new Vector3(sx, 0.43f, sz), new Vector3(0.07f, 0.86f, 0.07f), Steel, M.Metal);
        k.Box(new Vector3(0, 0.2f, 0), new Vector3(2.1f, 0.03f, 0.7f), Oak, M.Wood);
        k.Box(new Vector3(0, 1.55f, -0.35f), new Vector3(2.2f, 1.2f, 0.03f), new Color(0.6f, 0.5f, 0.35f));
        for (var i = 0; i < 9; i++)
        {
            var x = -0.9f + i * 0.22f;
            k.Box(new Vector3(x, 1.45f + (i % 3) * 0.2f, -0.32f), new Vector3(0.03f, 0.28f, 0.02f), i % 2 == 0 ? Steel : new Color(0.75f, 0.1f, 0.08f), i % 2 == 0 ? M.Metal : M.Gloss);
        }
        k.Round(new Vector3(0.75f, 1.0f, 0.05f), new Vector3(0.18f, 0.16f, 0.2f), 0.02f, new Color(0.2f, 0.35f, 0.6f), M.Metal);   // vice
        k.Round(new Vector3(-0.6f, 1.02f, 0.0f), new Vector3(0.5f, 0.22f, 0.25f), 0.02f, new Color(0.75f, 0.1f, 0.08f), M.Gloss);  // toolbox
    });

    /// <summary>Stack of tyres. Ø 0.65 m.</summary>
    public static Mesh Tyres => Get("tyres", k =>
    {
        for (var i = 0; i < 4; i++) k.Cyl(new Vector3(0, 0.11f + i * 0.21f, 0), 0.32f, 0.2f, new Color(0.07f, 0.07f, 0.07f), M.Matte, seg: 18);
    });

    /// <summary>Clothes rack with hanging shirts and jackets. 1.6 x 0.5 m.</summary>
    public static Mesh ClothesRack(int seed) => Get($"rack{seed}", k =>
    {
        k.Cyl(new Vector3(0, 1.55f, 0), 0.015f, 1.6f, Chrome, M.Metal, new Basis(Vector3.Back, Mathf.Pi / 2), 8);
        foreach (var sx in new[] { -0.8f, 0.8f })
        {
            k.Cyl(new Vector3(sx, 0.78f, 0), 0.015f, 1.55f, Chrome, M.Metal);
            k.Box(new Vector3(sx, 0.02f, 0), new Vector3(0.05f, 0.03f, 0.5f), Chrome, M.Metal);
        }
        for (var i = 0; i < 12; i++)
        {
            var x = -0.7f + i * 0.125f;
            var c = Product(i + seed * 3).Darkened(0.15f);
            k.Round(new Vector3(x, 1.18f, 0), new Vector3(0.05f, 0.66f, 0.46f), 0.02f, c, M.Fabric);
            k.Box(new Vector3(x, 1.52f, 0), new Vector3(0.01f, 0.05f, 0.3f), Chrome, M.Metal);
        }
    });

    /// <summary>Shop mannequin wearing an outfit.</summary>
    public static Mesh Mannequin(int seed) => Get($"mannequin{seed}", k =>
    {
        var skin = new Color(0.92f, 0.9f, 0.86f);
        var top = Product(seed + 2);
        k.Cyl(new Vector3(0, 0.02f, 0), 0.2f, 0.03f, Black, M.Metal, seg: 14);
        k.Cyl(new Vector3(0, 0.5f, 0), 0.015f, 0.95f, Chrome, M.Metal);
        k.Round(new Vector3(0, 1.0f, 0), new Vector3(0.34f, 0.22f, 0.2f), 0.08f, new Color(0.2f, 0.25f, 0.35f), M.Fabric);
        k.Round(new Vector3(0, 1.32f, 0), new Vector3(0.4f, 0.5f, 0.22f), 0.09f, top, M.Fabric);
        k.Cyl(new Vector3(0, 1.62f, 0), 0.05f, 0.1f, skin, M.Gloss);
        k.Ball(new Vector3(0, 1.77f, 0), new Vector3(0.18f, 0.23f, 0.2f), skin, M.Gloss);
        foreach (var sx in new[] { -1f, 1f })
            k.Round(new Vector3(sx * 0.25f, 1.3f, 0), new Vector3(0.09f, 0.48f, 0.1f), 0.04f, top, M.Fabric, new Basis(Vector3.Back, sx * 0.1f));
    });

    /// <summary>Office desk with a computer, chair and papers (police, city hall). 1.6 x 0.8 m, chair on −Z side.</summary>
    public static Mesh OfficeDesk => Get("officedesk", k =>
    {
        k.Box(new Vector3(0, 0.74f, 0), new Vector3(1.6f, 0.04f, 0.8f), new Color(0.6f, 0.5f, 0.38f), M.Wood);
        k.Box(new Vector3(-0.6f, 0.37f, 0), new Vector3(0.4f, 0.72f, 0.75f), new Color(0.35f, 0.36f, 0.38f), M.Metal);
        k.Box(new Vector3(0.77f, 0.37f, 0), new Vector3(0.04f, 0.72f, 0.75f), new Color(0.35f, 0.36f, 0.38f), M.Metal);
        k.Box(new Vector3(0.2f, 0.98f, 0.2f), new Vector3(0.52f, 0.34f, 0.03f), Black, M.Gloss);
        k.Box(new Vector3(0.2f, 0.98f, 0.185f), new Vector3(0.48f, 0.3f, 0.002f), new Color(0.2f, 0.32f, 0.5f), M.Lit);
        k.Box(new Vector3(0.2f, 0.8f, 0.22f), new Vector3(0.2f, 0.02f, 0.14f), Black, M.Gloss);
        k.Box(new Vector3(0.2f, 0.77f, -0.08f), new Vector3(0.45f, 0.02f, 0.15f), new Color(0.15f, 0.15f, 0.16f), M.Gloss);
        k.Box(new Vector3(-0.45f, 0.77f, -0.05f), new Vector3(0.21f, 0.03f, 0.3f), White, M.Matte, new Basis(Vector3.Up, 0.3f));
        k.Cyl(new Vector3(-0.2f, 0.81f, 0.15f), 0.04f, 0.1f, new Color(0.15f, 0.3f, 0.6f), M.Gloss, seg: 10);
        // Office chair.
        var c = new Vector3(0.15f, 0, -0.65f);
        k.Cyl(c + new Vector3(0, 0.05f, 0), 0.28f, 0.03f, Black, M.Metal, seg: 5);
        k.Cyl(c + new Vector3(0, 0.25f, 0), 0.025f, 0.4f, Chrome, M.Metal);
        k.Round(c + new Vector3(0, 0.47f, 0), new Vector3(0.48f, 0.08f, 0.46f), 0.03f, Black, M.Fabric);
        k.Round(c + new Vector3(0, 0.82f, -0.22f), new Vector3(0.44f, 0.55f, 0.06f), 0.03f, Black, M.Fabric, new Basis(Vector3.Right, -0.1f));
    });

    /// <summary>Row of grey steel lockers. 1.8 x 0.5 m.</summary>
    public static Mesh Lockers => Get("lockers", k =>
    {
        for (var i = 0; i < 5; i++)
        {
            var x = -0.72f + i * 0.36f;
            k.Box(new Vector3(x, 0.95f, 0), new Vector3(0.35f, 1.9f, 0.5f), new Color(0.42f, 0.46f, 0.5f), M.Metal);
            for (var v = 0; v < 4; v++) k.Box(new Vector3(x, 1.65f + v * 0.04f, 0.252f), new Vector3(0.2f, 0.012f, 0.005f), Black);
            k.Box(new Vector3(x + 0.12f, 1.0f, 0.26f), new Vector3(0.02f, 0.12f, 0.02f), Chrome, M.Metal);
        }
    });

    /// <summary>Holding cell front: steel bars with a barred door, 3 m wide, 2.6 m tall.</summary>
    public static Mesh CellBars => Get("cellbars", k =>
    {
        const float w = 3f, h = 2.6f;
        for (var x = -w / 2; x <= w / 2 + 0.01f; x += 0.14f) k.Cyl(new Vector3(x, h / 2, 0), 0.016f, h, Steel, M.Metal, seg: 6);
        foreach (var y in new[] { 0.06f, 1.1f, h - 0.06f }) k.Box(new Vector3(0, y, 0), new Vector3(w, 0.06f, 0.06f), Steel, M.Metal);
        k.Box(new Vector3(0.9f, 1.15f, 0.06f), new Vector3(0.12f, 0.16f, 0.06f), Black, M.Metal);   // lock
    });

    /// <summary>Filing cabinet. 0.5 x 0.6 m.</summary>
    public static Mesh FilingCabinet => Get("filing", k =>
    {
        k.Box(new Vector3(0, 0.66f, 0), new Vector3(0.48f, 1.32f, 0.6f), new Color(0.5f, 0.52f, 0.5f), M.Metal);
        for (var i = 0; i < 4; i++) k.Box(new Vector3(0, 0.2f + i * 0.32f, 0.305f), new Vector3(0.18f, 0.025f, 0.02f), Chrome, M.Metal);
    });

    /// <summary>Cash machine set into a stand. 0.6 x 0.6 m.</summary>
    public static Mesh Atm => Get("atm", k =>
    {
        k.Round(new Vector3(0, 0.8f, 0), new Vector3(0.6f, 1.6f, 0.55f), 0.03f, new Color(0.15f, 0.25f, 0.45f), M.Gloss);
        k.Box(new Vector3(0, 1.25f, 0.24f), new Vector3(0.34f, 0.26f, 0.05f), Black, M.Gloss, new Basis(Vector3.Right, -0.3f));
        k.Box(new Vector3(0, 1.25f, 0.27f), new Vector3(0.3f, 0.22f, 0.002f), new Color(0.3f, 0.55f, 0.75f), M.Lit, new Basis(Vector3.Right, -0.3f));
        k.Box(new Vector3(0, 0.98f, 0.27f), new Vector3(0.3f, 0.03f, 0.12f), Chrome, M.Metal);
        k.Box(new Vector3(0, 1.75f, 0.2f), new Vector3(0.6f, 0.2f, 0.2f), new Color(0.95f, 0.75f, 0.15f), M.Lit);
    });

    /// <summary>Hospital curtain on a ceiling rail around a bed (2.2 x 1.4 m, open on +Z).</summary>
    public static Mesh BedCurtain => Get("bedcurtain", k =>
    {
        var cloth = new Color(0.6f, 0.75f, 0.8f);
        k.Box(new Vector3(0, 2.6f, -0.7f), new Vector3(2.2f, 0.03f, 0.03f), Chrome, M.Metal);
        k.Box(new Vector3(-1.1f, 2.6f, 0), new Vector3(0.03f, 0.03f, 1.4f), Chrome, M.Metal);
        k.Box(new Vector3(-1.1f, 1.5f, -0.25f), new Vector3(0.02f, 2.1f, 0.9f), cloth, M.Fabric);
        k.Box(new Vector3(-0.5f, 1.5f, -0.7f), new Vector3(1.2f, 2.1f, 0.02f), cloth, M.Fabric);
        // IV stand.
        k.Cyl(new Vector3(0.9f, 0.9f, -0.5f), 0.012f, 1.8f, Chrome, M.Metal, seg: 6);
        k.Cyl(new Vector3(0.9f, 0.03f, -0.5f), 0.22f, 0.04f, Chrome, M.Metal, seg: 5);
        k.Round(new Vector3(0.9f, 1.65f, -0.45f), new Vector3(0.12f, 0.2f, 0.03f), 0.01f, new Color(0.85f, 0.9f, 0.95f, 0.6f), M.Glass);
    });

    /// <summary>Hotel / lobby sofa. 2 x 0.85 m.</summary>
    public static Mesh Sofa(Color c) => Get($"sofa{c.ToHtml()}", k =>
    {
        k.Round(new Vector3(0, 0.25f, 0), new Vector3(2.0f, 0.3f, 0.85f), 0.06f, c.Darkened(0.15f), M.Fabric);
        for (var i = -1; i <= 1; i += 2) k.Round(new Vector3(i * 0.45f, 0.47f, 0.05f), new Vector3(0.88f, 0.16f, 0.7f), 0.07f, c, M.Fabric);
        k.Round(new Vector3(0, 0.7f, -0.33f), new Vector3(1.9f, 0.55f, 0.2f), 0.08f, c, M.Fabric, new Basis(Vector3.Right, -0.12f));
        foreach (var sx in new[] { -1f, 1f }) k.Round(new Vector3(sx * 0.95f, 0.5f, 0), new Vector3(0.18f, 0.5f, 0.85f), 0.07f, c.Darkened(0.1f), M.Fabric);
        foreach (var sx in new[] { -0.9f, 0.9f }) foreach (var sz in new[] { -0.35f, 0.35f }) k.Cyl(new Vector3(sx, 0.05f, sz), 0.025f, 0.1f, DarkWood, M.Wood);
    });

    /// <summary>Potted plant: a terracotta pot with a soil top and a clump of leaves (light, unlike the scanned model).</summary>
    public static Mesh PottedPlant => Get("pottedplant", k =>
    {
        k.Cyl(new Vector3(0, 0.18f, 0), 0.17f, 0.36f, new Color(0.62f, 0.33f, 0.2f), M.Matte, seg: 14, top: 0.2f);
        k.Cyl(new Vector3(0, 0.35f, 0), 0.18f, 0.02f, new Color(0.22f, 0.15f, 0.1f), M.Matte, seg: 14);
        for (var i = 0; i < 9; i++)
        {
            var a = i * 2.4f;
            var lean = 0.35f + (i % 3) * 0.2f;
            var b = new Basis(Vector3.Up, a) * new Basis(Vector3.Right, lean);
            k.Round(new Vector3(0, 0.36f, 0) + b * new Vector3(0, 0.3f, 0), new Vector3(0.1f, 0.6f, 0.02f), 0.01f, new Color(0.18f, 0.38f + (i % 3) * 0.05f, 0.14f), M.Gloss, b);
        }
    });

    /// <summary>Striped canvas awning over a shop front (sloping out and down from the wall). Width w, 1.3 m deep.</summary>
    public static Mesh Awning(float w, Color a, Color b) => Get($"awning{w}{a.ToHtml()}{b.ToHtml()}", k =>
    {
        const float depth = 1.3f, drop = 0.55f;
        var tilt = Mathf.Atan2(drop, depth);
        var len = Mathf.Sqrt(depth * depth + drop * drop);
        var stripes = Mathf.Max(4, Mathf.RoundToInt(w / 0.35f));
        var sw = w / stripes;
        for (var i = 0; i < stripes; i++)
        {
            var x = -w / 2 + sw * (i + 0.5f);
            var c = i % 2 == 0 ? a : b;
            k.Box(new Vector3(x, -drop / 2, depth / 2), new Vector3(sw, 0.02f, len), c, M.Fabric, new Basis(Vector3.Right, tilt));
            k.Box(new Vector3(x, -drop - 0.12f, depth), new Vector3(sw, 0.24f, 0.015f), c, M.Fabric);   // valance
        }
        foreach (var sx in new[] { -1f, 1f })
            k.Box(new Vector3(sx * (w / 2 - 0.02f), -drop / 2, depth / 2), new Vector3(0.025f, 0.025f, len), Steel, M.Metal, new Basis(Vector3.Right, tilt));
    });

    /// <summary>Illuminated pharmacy cross (green) on a bracket, sticking out from the wall.</summary>
    public static Mesh PharmacyCross => Get("pharmacross", k =>
    {
        var g = new Color(0.1f, 0.85f, 0.3f);
        k.Box(new Vector3(0, 0, 0.45f), new Vector3(0.75f, 0.25f, 0.12f), g, M.Lit);
        k.Box(new Vector3(0, 0, 0.45f), new Vector3(0.25f, 0.75f, 0.12f), g, M.Lit);
        k.Box(new Vector3(0, 0, 0.45f), new Vector3(0.8f, 0.8f, 0.08f), new Color(0.9f, 0.9f, 0.9f), M.Gloss);
        k.Box(new Vector3(0, 0, 0.2f), new Vector3(0.06f, 0.06f, 0.4f), Steel, M.Metal);
    });

    /// <summary>Glowing neon tube lettering background (bars, cafés): a dark board with a coloured rim.</summary>
    public static Mesh NeonRim(float w, Color c) => Get($"neon{w}{c.ToHtml()}", k =>
    {
        k.Box(Vector3.Zero, new Vector3(w, 0.8f, 0.06f), new Color(0.05f, 0.05f, 0.06f), M.Gloss);
        foreach (var y in new[] { -0.36f, 0.36f }) k.Box(new Vector3(0, y, 0.04f), new Vector3(w - 0.06f, 0.035f, 0.03f), c, M.Lit);
        foreach (var x in new[] { -1f, 1f }) k.Box(new Vector3(x * (w / 2 - 0.03f), 0, 0.04f), new Vector3(0.035f, 0.75f, 0.03f), c, M.Lit);
    });

    /// <summary>Police light bar mounted over the entrance and a blue lamp.</summary>
    public static Mesh PoliceLamp => Get("policelamp", k =>
    {
        k.Box(new Vector3(0, 0, 0.12f), new Vector3(0.08f, 0.08f, 0.25f), Steel, M.Metal);
        k.Round(new Vector3(0, 0.0f, 0.3f), new Vector3(0.42f, 0.42f, 0.18f), 0.06f, new Color(0.15f, 0.35f, 0.95f), M.Lit);
        k.Round(new Vector3(0, 0.0f, 0.3f), new Vector3(0.46f, 0.46f, 0.14f), 0.06f, White, M.Gloss);
    });

    /// <summary>Flag on a pole (police / city hall): plain green-yellow-blue civic flag.</summary>
    public static Mesh FlagPole => Get("flagpole", k =>
    {
        k.Cyl(new Vector3(0, 4f, 0), 0.04f, 8f, Chrome, M.Metal, seg: 8);
        k.Ball(new Vector3(0, 8.05f, 0), new Vector3(0.12f, 0.12f, 0.12f), new Color(0.85f, 0.7f, 0.2f), M.Metal);
        k.Box(new Vector3(0.75f, 7.3f, 0), new Vector3(1.5f, 1.0f, 0.02f), new Color(0.1f, 0.5f, 0.25f), M.Fabric);
        k.Box(new Vector3(0.75f, 7.3f, 0.012f), new Vector3(0.9f, 0.6f, 0.005f), new Color(0.95f, 0.8f, 0.1f), M.Fabric, new Basis(Vector3.Back, 0.0f));
        k.Ball(new Vector3(0.75f, 7.3f, 0.016f), new Vector3(0.36f, 0.36f, 0.005f), new Color(0.15f, 0.2f, 0.6f), M.Fabric);
    });

    /// <summary>Lobby staircase going up along −Z (apartments): treads, stringers and a hand rail. 1.2 m wide, 4 m run.</summary>
    public static Mesh Stairs => Get("stairs", k =>
    {
        const int steps = 16;
        for (var i = 0; i < steps; i++)
        {
            var y = 0.18f * (i + 0.5f);
            k.Box(new Vector3(0, y / 2, -0.25f * i), new Vector3(1.2f, y, 0.26f), new Color(0.7f, 0.68f, 0.64f));
            k.Box(new Vector3(0, y + 0.012f, -0.25f * i + 0.02f), new Vector3(1.2f, 0.025f, 0.3f), new Color(0.45f, 0.42f, 0.38f), M.Gloss);
        }
        var len = Mathf.Sqrt(16 + 2.9f * 2.9f);
        k.Cyl(new Vector3(0.62f, 1.45f + 0.9f, -1.9f), 0.025f, len, DarkWood, M.Wood, new Basis(Vector3.Right, Mathf.Pi / 2 - Mathf.Atan2(2.9f, 4f)), 8);
        for (var i = 0; i < steps; i += 3) k.Cyl(new Vector3(0.62f, 0.18f * i + 0.6f, -0.25f * i), 0.012f, 0.9f, Steel, M.Metal, seg: 6);
    });

    /// <summary>Apartment mailboxes on the wall. 1.4 m.</summary>
    public static Mesh Mailboxes => Get("mailboxes", k =>
    {
        for (var r = 0; r < 3; r++)
            for (var c = 0; c < 5; c++)
            {
                var p = new Vector3(-0.56f + c * 0.28f, 1.2f + r * 0.24f, 0);
                k.Box(p, new Vector3(0.26f, 0.22f, 0.3f), new Color(0.55f, 0.5f, 0.35f), M.Metal);
                k.Box(p + new Vector3(0, 0.05f, 0.152f), new Vector3(0.16f, 0.02f, 0.005f), Black);
            }
    });
}
