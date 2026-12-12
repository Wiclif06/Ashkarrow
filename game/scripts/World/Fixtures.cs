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

    static Material Mat(M kind)
    {
        if (Materials.TryGetValue(kind.ToString(), out var m)) return m;
        var sm = kind switch
        {
            M.Gloss => new StandardMaterial3D { Roughness = 0.3f, ClearcoatEnabled = true, Clearcoat = 0.4f, ClearcoatRoughness = 0.25f },
            M.Metal => new StandardMaterial3D { Metallic = 0.8f, Roughness = 0.42f },
            M.Glass => new StandardMaterial3D
            {
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha, Roughness = 0.04f, Metallic = 0.2f,
                CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            },
            M.Lit => new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded },
            M.Fabric => new StandardMaterial3D { Roughness = 0.95f, NormalEnabled = true, NormalTexture = FabricNormal, Uv1Triplanar = true, Uv1Scale = new Vector3(6, 6, 6) },
            M.Wood => new StandardMaterial3D { Roughness = 0.68f, NormalEnabled = true, NormalTexture = WoodNormal, NormalScale = 0.6f, Uv1Triplanar = true, Uv1Scale = new Vector3(2, 8, 2), AlbedoTexture = WoodGrain },
            _ => new StandardMaterial3D { Roughness = 0.85f },
        };
        // Colours are authored in sRGB (as picked); without this they were read as linear and came out washed-out pastel.
        sm.VertexColorUseAsAlbedo = true;
        sm.VertexColorIsSrgb = true;
        sm.TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic;
        // Real surface: the roughness and relief of scanned materials (projected, no UVs needed) and a little grime.
        if (kind is M.Matte or M.Gloss or M.Metal)
        {
            var src = kind == M.Metal ? "rusty_metal_02" : "brushed_concrete";
            var dir = $"res://assets/ph/textures/{src}/{src}";
            sm.Uv1Triplanar = true;
            sm.Uv1Scale = Vector3.One * (kind == M.Metal ? 1.2f : 0.9f);
            sm.AlbedoTexture = Grime;
            if (kind != M.Gloss && ResourceLoader.Exists($"{dir}_rough.jpg")) sm.RoughnessTexture = GD.Load<Texture2D>($"{dir}_rough.jpg");
            if (ResourceLoader.Exists($"{dir}_nor.jpg")) { sm.NormalEnabled = true; sm.NormalTexture = GD.Load<Texture2D>($"{dir}_nor.jpg"); sm.NormalScale = kind == M.Gloss ? 0.12f : 0.35f; }
            if (kind == M.Metal) sm.Roughness = 0.75f;   // multiplied by the scanned roughness
        }
        Ashkarrow.Core.Decay.Apply(sm);
        return Materials[kind.ToString()] = sm;
    }

    static Texture2D? _grime, _grain;
    /// <summary>Soft, mostly-white blotches: dust and wear multiplied over the paint.</summary>
    static Texture2D Grime => _grime ??= new NoiseTexture2D
    {
        Width = 256, Height = 256, Seamless = true,
        Noise = new FastNoiseLite { NoiseType = FastNoiseLite.NoiseTypeEnum.SimplexSmooth, Frequency = 0.02f, FractalOctaves = 5 },
        ColorRamp = new Gradient { Offsets = [0f, 0.4f, 1f], Colors = [new Color(0.9f, 0.89f, 0.86f), new Color(0.97f, 0.965f, 0.955f), Colors.White] },
    };
    /// <summary>Wood grain: streaks along the length.</summary>
    static Texture2D WoodGrain => _grain ??= new NoiseTexture2D
    {
        Width = 64, Height = 256, Seamless = true,
        Noise = new FastNoiseLite { NoiseType = FastNoiseLite.NoiseTypeEnum.Perlin, Frequency = 0.06f, FractalOctaves = 4 },
        ColorRamp = new Gradient { Offsets = [0f, 0.5f, 1f], Colors = [new Color(0.72f, 0.68f, 0.64f), new Color(0.95f, 0.93f, 0.9f), new Color(1.05f, 1.02f, 1f)] },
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

        void Append(string key, Func<Godot.Collections.Array> make, Transform3D xf, Color c, M m)
        {
            if (!Arrays.TryGetValue(key, out var a))
            {
                var arr = make();   // CPU-side arrays: never read a mesh back from the GPU here
                var v = (Vector3[])arr[(int)Mesh.ArrayType.Vertex];
                var n = (Vector3[])arr[(int)Mesh.ArrayType.Normal];
                var idx = arr[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.Nil ? null : (int[])arr[(int)Mesh.ArrayType.Index];
                if (idx is null || idx.Length == 0) { idx = new int[v.Length]; for (var i = 0; i < idx.Length; i++) idx[i] = i; }
                Arrays[key] = a = (v, n, idx);
            }
            var st = St(m);
            if (m is not (M.Lit or M.Glass)) c = Ashkarrow.Core.Decay.Fade(c);   // faded, grimy paint and plastic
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
            Append("box", () => new BoxMesh { Size = Vector3.One }.GetMeshArrays(), new Transform3D((rot ?? Basis.Identity) * Basis.FromScale(size), center), c, m);
            return this;
        }

        /// <summary>Soft-edged box (cushions, counters, appliances).</summary>
        public Kit Round(Vector3 center, Vector3 size, float radius, Color c, M m = M.Matte, Basis? rot = null)
        {
            Append($"rb{size}{radius}", () => Props.RoundedBoxArrays(size, radius, 0, 4), new Transform3D(rot ?? Basis.Identity, center), c, m);
            return this;
        }

        /// <summary>Vertical cylinder (or along <paramref name="rot"/>).</summary>
        public Kit Cyl(Vector3 center, float radius, float height, Color c, M m = M.Matte, Basis? rot = null, int seg = 12, float top = -1)
        {
            var tr = top < 0 ? 1f : top / Mathf.Max(radius, 1e-4f);
            Append($"cy{seg}{tr:0.00}", () => new CylinderMesh { TopRadius = 0.5f * tr, BottomRadius = 0.5f, Height = 1, RadialSegments = seg, Rings = 1 }.GetMeshArrays(),
                new Transform3D((rot ?? Basis.Identity) * Basis.FromScale(new Vector3(radius * 2, height, radius * 2)), center), c, m);
            return this;
        }

        public Kit Ball(Vector3 center, Vector3 size, Color c, M m = M.Matte)
        {
            Append("ball", () => new SphereMesh { Radius = 0.5f, Height = 1, RadialSegments = 10, Rings = 6 }.GetMeshArrays(), new Transform3D(Basis.FromScale(size), center), c, m);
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

    public static Mesh Get(string key, Action<Kit> build, Func<Mesh, Mesh>? tag = null)
    {
        if (Cache.TryGetValue(key, out var m)) return m;
        var kit = new Kit();
        build(kit);
        var mesh = kit.Commit();
        return Cache[key] = tag is null ? mesh : tag(mesh);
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
            // Looted: about half the shelf is bare, and some of what is left has been knocked over.
            if ((i / 4) * 7919 % 100 < 55 || i * 7919 % 100 < 15) { x += wdt; continue; }   // whole stretches cleared out
            var tipped = i * 31 % 9 == 0;
            if (tipped && !bottles)
            {
                k.Box(new Vector3(x + h / 2, y + wdt * 0.46f, z), new Vector3(h, wdt * 0.92f, depth), c, M.Gloss);
                x += Mathf.Max(wdt, h);
                continue;
            }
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
    /// <summary>Shop shelving (wall units, gondolas): looters leave a mess on the floor in front of them.</summary>
    public static readonly HashSet<Mesh> Shelving = [];
    static Mesh Shelf(Mesh m) { Shelving.Add(m); return m; }

    /// <summary>What looters knocked off a shelf, about 2 m along its front: tipped boxes, rolled cans, torn packets,
    /// a smashed bottle with its dried puddle. Centred on the strip, lying on the floor.</summary>
    public static Mesh ShelfSpill(int seed) => Get($"spill{Math.Abs(seed) % 8}", k =>
    {
        var r = new Random(Math.Abs(seed) % 8 * 6007 + 31);
        float F(float a, float b) => a + (float)r.NextDouble() * (b - a);
        Basis Yaw() => new(Vector3.Up, F(0, Mathf.Tau));
        for (var i = 0; i < 3 + r.Next(5); i++)
        {
            // A box on its side or face down.
            var c = Decay.Fade(Product(r.Next(100)));
            var s = new Vector3(F(0.08f, 0.2f), F(0.2f, 0.32f), F(0.06f, 0.14f));
            var lie = r.Next(2) == 0 ? new Basis(Vector3.Forward, Mathf.Pi / 2) : new Basis(Vector3.Right, Mathf.Pi / 2);
            var size = lie * s;
            k.Box(new Vector3(F(-0.9f, 0.9f), Mathf.Abs(size.Y) / 2, F(-0.25f, 0.25f)), s, c, M.Gloss, Yaw() * lie);
        }
        for (var i = 0; i < 2 + r.Next(4); i++)
            k.Cyl(new Vector3(F(-1f, 1f), 0.033f, F(-0.35f, 0.35f)), 0.033f, 0.11f, Decay.Fade(Product(r.Next(100))), M.Metal, Yaw() * new Basis(Vector3.Right, Mathf.Pi / 2), 10);
        for (var i = 0; i < 2 + r.Next(3); i++)   // torn, flattened packets
            k.Box(new Vector3(F(-0.9f, 0.9f), 0.004f + i * 0.002f, F(-0.3f, 0.3f)), new Vector3(F(0.1f, 0.22f), 0.006f, F(0.12f, 0.25f)), Decay.Fade(Product(r.Next(100))), M.Matte, Yaw());
        if (r.Next(3) > 0)
        {
            // Smashed bottle: neck, curved shards, and the dried sticky puddle under it.
            var glass = new[] { new Color(0.16f, 0.32f, 0.12f), new Color(0.38f, 0.22f, 0.08f), new Color(0.7f, 0.75f, 0.72f) }[r.Next(3)];
            var at = new Vector3(F(-0.6f, 0.6f), 0, F(-0.2f, 0.25f));
            k.Cyl(at + new Vector3(0, 0.001f, 0), F(0.18f, 0.32f), 0.002f, new Color(0.24f, 0.17f, 0.1f), M.Gloss, null, 14);
            k.Cyl(at + new Vector3(0.05f, 0.016f, 0.02f), 0.016f, 0.09f, glass with { A = 0.85f }, M.Glass, Yaw() * new Basis(Vector3.Right, Mathf.Pi / 2), 8);
            for (var j = 0; j < 7; j++)
                k.Box(at + new Vector3(F(-0.22f, 0.22f), 0.005f, F(-0.22f, 0.22f)), new Vector3(F(0.02f, 0.06f), 0.004f, F(0.015f, 0.045f)), glass with { A = 0.85f }, M.Glass, Yaw() * new Basis(Vector3.Right, F(-0.4f, 0.4f)));
        }
    });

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
    }, Shelf);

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
    }, Shelf);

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

    /// <summary>Butcher's rail: steel tube on brackets, S-hooks on chains, a couple of hams and a string of
    /// sausages left hanging (dried, dark). 2 m.</summary>
    public static Mesh MeatHooks => Get("meathooks2", k =>
    {
        var steel = new Color(0.62f, 0.63f, 0.64f);
        k.Cyl(new Vector3(0, 2.3f, 0), 0.022f, 2.1f, steel, M.Metal, new Basis(Vector3.Back, Mathf.Pi / 2), 10);
        foreach (var bx in new[] { -1.0f, 1.0f }) k.Box(new Vector3(bx, 2.42f, -0.06f), new Vector3(0.04f, 0.26f, 0.16f), steel, M.Metal);
        var i = 0;
        for (var x = -0.8f; x <= 0.81f; x += 0.4f, i++)
        {
            var len = 0.12f + (i % 3) * 0.06f;
            k.Box(new Vector3(x, 2.3f - len / 2, 0), new Vector3(0.008f, len, 0.008f), steel, M.Metal);
            var hy = 2.3f - len;
            k.Cyl(new Vector3(x, hy - 0.04f, 0.02f), 0.035f, 0.006f, steel, M.Metal, new Basis(Vector3.Right, Mathf.Pi / 2), 10);   // hook curve
            if (i == 1 || i == 3)
            {
                // Cured ham: dark, tapering to the bone.
                k.Ball(new Vector3(x, hy - 0.32f, 0.02f), new Vector3(0.2f, 0.36f, 0.15f), new Color(0.33f, 0.13f, 0.09f), M.Matte);
                k.Ball(new Vector3(x, hy - 0.16f, 0.02f), new Vector3(0.11f, 0.16f, 0.09f), new Color(0.38f, 0.17f, 0.12f), M.Matte);
                k.Cyl(new Vector3(x, hy - 0.06f, 0.02f), 0.022f, 0.1f, new Color(0.85f, 0.8f, 0.7f), M.Matte, null, 8);
            }
            else if (i == 2)
                for (var s = 0; s < 5; s++)
                    k.Cyl(new Vector3(x + (s % 2 == 0 ? -0.025f : 0.025f), hy - 0.07f - s * 0.13f, 0.02f), 0.024f, 0.13f, new Color(0.42f, 0.16f, 0.11f), M.Matte, new Basis(Vector3.Back, s % 2 == 0 ? 0.25f : -0.25f), 8);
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

    /// <summary>Round bistro table alone (marble-look top, black pedestal), with a cup on it.</summary>
    public static Mesh CafeTable => Get("cafetable", k =>
    {
        k.Cyl(new Vector3(0, 0.74f, 0), 0.38f, 0.03f, new Color(0.85f, 0.83f, 0.78f), M.Gloss, seg: 24);
        k.Cyl(new Vector3(0, 0.37f, 0), 0.03f, 0.72f, Black, M.Metal);
        k.Cyl(new Vector3(0, 0.02f, 0), 0.22f, 0.03f, Black, M.Metal, seg: 16);
        k.Cyl(new Vector3(0.1f, 0.8f, 0.1f), 0.04f, 0.09f, White, M.Gloss, seg: 12);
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

    /// <summary>Stack of worn car tyres (one leaning against it). Ø 0.62 m.</summary>
    public static Mesh Tyres => Get("tyres2", k =>
    {
        var rubber = new Color(0.075f, 0.072f, 0.07f);
        var worn = new Color(0.13f, 0.125f, 0.12f);
        var inside = new Color(0.02f, 0.02f, 0.02f);
        void Tyre(Vector3 at, Basis b)
        {
            // Tread band, rounded shoulders, sidewalls and the dark hole where the rim was.
            k.Cyl(at, 0.31f, 0.19f, rubber, M.Matte, b, 24);
            k.Cyl(at + b * new Vector3(0, 0.1f, 0), 0.29f, 0.012f, worn, M.Matte, b, 24);
            k.Cyl(at - b * new Vector3(0, 0.1f, 0), 0.29f, 0.012f, worn, M.Matte, b, 24);
            k.Cyl(at, 0.2f, 0.215f, inside, M.Matte, b, 20);
            for (var g = 0; g < 18; g++)
            {
                var a = g * Mathf.Tau / 18;
                k.Box(at + b * new Vector3(Mathf.Cos(a) * 0.312f, 0, Mathf.Sin(a) * 0.312f), new Vector3(0.012f, 0.17f, 0.05f), worn, M.Matte, b * new Basis(Vector3.Up, -a));
            }
        }
        for (var i = 0; i < 4; i++) Tyre(new Vector3(i % 2 * 0.03f, 0.1f + i * 0.2f, i * 0.02f), new Basis(Vector3.Up, i * 0.7f));
        Tyre(new Vector3(0.5f, 0.33f, 0.1f), new Basis(Vector3.Forward, Mathf.Pi / 2 - 0.25f));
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

    /// <summary>
    /// Military ridge tent, 4 m wide and <paramref name="len"/> long along Z, door at +Z: low side walls, a 45° canvas
    /// roof meeting at a ridge pole (3 m), closed back gable, front gable with the door flap rolled up, guy ropes and pegs.
    /// </summary>
    public static Mesh Tent(float len, Color canvas, bool medical) => Get($"tent{len}{canvas.ToHtml()}{medical}", k =>
    {
        const float hw = 2f, wallH = 1f, ridge = 3f;
        var dark = canvas.Darkened(0.25f);
        var slab = Mathf.Sqrt(2) * hw;
        foreach (var s in new[] { -1f, 1f })
        {
            k.Box(new Vector3(s * hw, wallH / 2, 0), new Vector3(0.04f, wallH, len), dark, M.Fabric);                                   // side wall
            k.Box(new Vector3(s * hw / 2, wallH + hw / 2, 0), new Vector3(slab + 0.12f, 0.04f, len + 0.3f), canvas, M.Fabric,
                new Basis(Vector3.Back, -s * Mathf.Pi / 4));                                                                       // roof
            foreach (var z in new[] { -len / 2 + 0.3f, 0f, len / 2 - 0.3f })
            {
                k.Box(new Vector3(s * (hw + 0.75f), 0.55f, z), new Vector3(0.012f, 0.012f, 1.75f), new Color(0.75f, 0.72f, 0.6f), M.Matte,
                    new Basis(Vector3.Back, -s * 0.62f) * new Basis(Vector3.Up, Mathf.Pi / 2));                                       // guy rope
                k.Box(new Vector3(s * (hw + 1.4f), 0.05f, z), new Vector3(0.04f, 0.14f, 0.04f), Steel, M.Metal);                    // peg
            }
        }
        // Gables: a square turned 45° fills the triangle; the part below the eaves sits behind the end wall / underground.
        var gable = new Basis(Vector3.Back, Mathf.Pi / 4);
        foreach (var z in new[] { -len / 2, len / 2 })
        {
            k.Box(new Vector3(0, wallH, z), new Vector3(slab, slab, 0.04f), dark, M.Fabric, gable);
            k.Box(new Vector3(0, wallH / 2, z), new Vector3(2 * hw, wallH, 0.04f), dark, M.Fabric);
        }
        // Door at the front: a dark opening with the flap rolled up above it and its ties.
        k.Box(new Vector3(0, 0.95f, len / 2 + 0.025f), new Vector3(1.1f, 1.9f, 0.01f), new Color(0.04f, 0.04f, 0.035f), M.Matte);
        k.Cyl(new Vector3(0, 1.98f, len / 2 + 0.08f), 0.1f, 1.2f, dark.Darkened(0.15f), M.Fabric, new Basis(Vector3.Back, Mathf.Pi / 2));
        foreach (var x in new[] { -0.4f, 0.4f }) k.Box(new Vector3(x, 1.98f, len / 2 + 0.13f), new Vector3(0.03f, 0.24f, 0.02f), new Color(0.75f, 0.72f, 0.6f), M.Matte);
        k.Cyl(new Vector3(0, ridge + 0.02f, 0), 0.035f, len + 0.4f, new Color(0.35f, 0.25f, 0.15f), M.Wood, new Basis(Vector3.Right, Mathf.Pi / 2), 8);
        foreach (var z in new[] { -len / 2, len / 2 }) k.Box(new Vector3(0, ridge / 2, z), new Vector3(0.06f, ridge, 0.06f), new Color(0.35f, 0.25f, 0.15f), M.Wood);
        if (medical)
            foreach (var s in new[] { -1f, 1f })
            {
                // Red cross on a white disc on each roof side.
                var rot = new Basis(Vector3.Back, -s * Mathf.Pi / 4);
                var at = new Vector3(s * hw / 2, wallH + hw / 2, 0) + rot * new Vector3(0, 0.03f, 0);
                k.Box(at, new Vector3(1.5f, 0.01f, 1.5f), White, M.Fabric, rot);
                k.Box(at + rot * new Vector3(0, 0.01f, 0), new Vector3(1.1f, 0.01f, 0.35f), new Color(0.8f, 0.08f, 0.08f), M.Fabric, rot);
                k.Box(at + rot * new Vector3(0, 0.01f, 0), new Vector3(0.35f, 0.01f, 1.1f), new Color(0.8f, 0.08f, 0.08f), M.Fabric, rot);
            }
    });

    /// <summary>
    /// Market stall, <paramref name="w"/> wide, customers at +Z: wooden counter with a plank top, four posts, a striped
    /// canvas roof sloping to the front, a back wall of planks with shelves.
    /// </summary>
    public static Mesh Stall(float w, Color a, Color b) => Get($"stall{w}{a.ToHtml()}{b.ToHtml()}", k =>
    {
        var wood = new Color(0.42f, 0.3f, 0.2f);
        var dark = new Color(0.28f, 0.2f, 0.13f);
        const float front = 1.2f, back = -1.6f;
        k.Box(new Vector3(0, 0.5f, front - 0.3f), new Vector3(w - 0.4f, 1f, 0.5f), wood, M.Wood);                            // counter
        k.Box(new Vector3(0, 1.03f, front - 0.25f), new Vector3(w - 0.2f, 0.06f, 0.7f), dark, M.Wood);                         // counter top
        for (var i = 0; i < 5; i++) k.Box(new Vector3(-w / 2 + 0.6f + i * (w - 1.2f) / 4, 0.5f, front - 0.04f), new Vector3(0.05f, 0.95f, 0.02f), dark, M.Wood);
        k.Box(new Vector3(0, 1.2f, back), new Vector3(w, 2.4f, 0.08f), dark, M.Wood);                                         // back wall
        foreach (var y in new[] { 0.9f, 1.55f }) k.Box(new Vector3(0, y, back + 0.25f), new Vector3(w - 0.4f, 0.05f, 0.45f), wood, M.Wood);
        foreach (var sx in new[] { -1f, 1f })
        {
            k.Box(new Vector3(sx * (w / 2 - 0.08f), 1.35f, front), new Vector3(0.12f, 2.7f, 0.12f), dark, M.Wood);
            k.Box(new Vector3(sx * (w / 2 - 0.08f), 1.25f, back), new Vector3(0.12f, 2.5f, 0.12f), dark, M.Wood);
            k.Box(new Vector3(sx * (w / 2 - 0.08f), 0.9f, (front + back) / 2), new Vector3(0.06f, 1.8f, front - back), wood.Darkened(0.1f), M.Wood);   // side panel
        }
        // Striped canvas roof, high at the front.
        var run = front - back + 0.9f;
        var tilt = Mathf.Atan2(0.35f, run);
        var stripes = Mathf.Max(4, Mathf.RoundToInt(w / 0.5f));
        var sw = w / stripes;
        for (var i = 0; i < stripes; i++)
        {
            var x = -w / 2 + sw * (i + 0.5f);
            var c = i % 2 == 0 ? a : b;
            k.Box(new Vector3(x, 2.65f, (front + back) / 2 + 0.3f), new Vector3(sw, 0.03f, run), c, M.Fabric, new Basis(Vector3.Right, -tilt));
            k.Box(new Vector3(x, 2.68f, front + 0.75f), new Vector3(sw, 0.3f, 0.02f), c, M.Fabric);                             // valance
        }
    });

    /// <summary>Broad shade tree for a town square (low-poly: trunk and a few overlapping crowns).</summary>
    public static Mesh ParkTree(int seed) => Get($"parktree{Math.Abs(seed) % 4}", k =>
    {
        var v = Math.Abs(seed) % 4;
        var bark = new Color(0.33f, 0.25f, 0.18f);
        var leaf = new[] { new Color(0.24f, 0.4f, 0.16f), new Color(0.3f, 0.45f, 0.18f), new Color(0.2f, 0.36f, 0.17f), new Color(0.34f, 0.42f, 0.15f) }[v];
        var hgt = 3.2f + v * 0.4f;
        k.Cyl(new Vector3(0, hgt / 2, 0), 0.18f, hgt, bark, M.Wood, seg: 8, top: 0.12f);
        k.Ball(new Vector3(0, hgt + 1.3f, 0), new Vector3(4.2f, 3.0f, 4.2f), leaf, M.Fabric);
        k.Ball(new Vector3(1.1f, hgt + 0.8f, 0.5f), new Vector3(2.6f, 2.0f, 2.6f), leaf.Darkened(0.08f), M.Fabric);
        k.Ball(new Vector3(-0.9f, hgt + 0.9f, -0.7f), new Vector3(2.8f, 2.2f, 2.8f), leaf.Lightened(0.06f), M.Fabric);
        k.Ball(new Vector3(-0.2f, hgt + 2.3f, 0.6f), new Vector3(2.4f, 1.8f, 2.4f), leaf, M.Fabric);
    });

    /// <summary>
    /// Royal palm (palmeira-imperial), the tree of Brazilian squares: a smooth grey trunk with growth rings, swollen
    /// at the base and gently leaning, a green crownshaft, and a crown of arching fronds whose leaflets hang from both
    /// sides of the rib. Three variants by height and lean.
    /// </summary>
    public static Mesh Palm(int seed) => Get($"palm{Math.Abs(seed) % 3}", k =>
    {
        var v = Math.Abs(seed) % 3;
        var rng = new RandomNumberGenerator { Seed = (ulong)(911 + v * 37) };
        var trunkC = new Color(0.26f, 0.25f, 0.23f);
        var ring = new Color(0.17f, 0.16f, 0.15f);
        var shaft = new Color(0.2f, 0.3f, 0.12f);
        var height = 9f + v * 1.6f;
        var lean = new Vector3(0.25f + v * 0.12f, 0, 0.1f * (v - 1));
        Vector3 At(float y) => new Vector3(0, y, 0) + lean * (y / height) * (y / height);
        const int segs = 14;
        for (var i = 0; i < segs; i++)
        {
            var y0 = height * i / segs;
            var y1 = height * (i + 1) / segs;
            var a = At(y0); var b = At(y1);
            var dir = (b - a).Normalized();
            var rot = new Basis(new Quaternion(Vector3.Up, dir));
            var r0 = i == 0 ? 0.42f : 0.27f - 0.05f * i / segs;
            var r1 = i == 0 ? 0.3f : 0.27f - 0.05f * (i + 1) / segs;
            k.Cyl((a + b) / 2, r0, (b - a).Length() + 0.01f, trunkC, M.Matte, rot, 12, r1);
            k.Cyl(b, r1 + 0.008f, 0.03f, ring, M.Matte, rot, 12);
        }
        var top = At(height);
        k.Cyl(top + Vector3.Up * 1.0f, 0.3f, 2.0f, shaft, M.Gloss, null, 12, 0.24f);
        var crown = top + Vector3.Up * 2.0f;
        var fronds = 17;
        for (var f = 0; f < fronds; f++)
        {
            var yaw = f * Mathf.Tau / fronds + rng.RandfRange(-0.15f, 0.15f);
            var lift = rng.RandfRange(0.2f, 1.0f);              // young fronds stand up, old ones droop
            var len = rng.RandfRange(3.2f, 4.0f);
            var outDir = new Vector3(Mathf.Sin(yaw), 0, Mathf.Cos(yaw));
            var side = outDir.Cross(Vector3.Up).Normalized();
            var green = new Color(0.1f, 0.2f, 0.05f).Lerp(new Color(0.18f, 0.27f, 0.07f), rng.Randf());
            var prev = crown;
            const int n = 16;
            for (var s = 1; s <= n; s++)
            {
                var u = s / (float)n;
                // Arching rib: rises, then bends down under its own weight.
                var p = crown + outDir * (len * u) + Vector3.Up * (lift * 1.6f * u - (1.3f + (1 - lift)) * u * u * 1.4f);
                var seg = p - prev;
                var rot = new Basis(new Quaternion(Vector3.Forward, seg.Normalized()));
                k.Box((p + prev) / 2, new Vector3(0.05f, 0.04f, seg.Length() + 0.02f), green.Darkened(0.15f), M.Matte, rot);
                // Leaflets: long thin blades hanging down and out from both sides, shorter at the tip.
                var leaf = 0.95f * (1 - u * 0.55f);
                foreach (var sd in new[] { -1f, 1f })
                {
                    var tip = (p + prev) / 2 + side * sd * leaf * 0.7f + Vector3.Down * leaf * 0.62f;
                    var mid = (p + prev) / 2;
                    var blade = tip - mid;
                    var brot = new Basis(new Quaternion(Vector3.Forward, blade.Normalized()));
                    k.Box(mid + blade / 2, new Vector3(0.07f, 0.012f, blade.Length()), green, M.Matte, brot);
                }
                prev = p;
            }
        }
    });

    /// <summary>Bandstand (coreto): octagonal base on two steps, eight white cast-iron columns, a railing and a
    /// pointed roof with a finial.</summary>
    public static Mesh Coreto => Get("coreto", k =>
    {
        var stone = new Color(0.78f, 0.76f, 0.72f);
        var white = new Color(0.92f, 0.92f, 0.9f);
        var roof = new Color(0.55f, 0.22f, 0.15f);
        k.Cyl(new Vector3(0, 0.2f, 0), 3.6f, 0.4f, stone, M.Matte, null, 8);
        k.Cyl(new Vector3(0, 0.6f, 0), 3.2f, 0.4f, stone, M.Matte, null, 8);
        k.Cyl(new Vector3(0, 0.81f, 0), 3.15f, 0.02f, new Color(0.55f, 0.42f, 0.3f), M.Wood, null, 8);
        for (var i = 0; i < 8; i++)
        {
            var a = i * Mathf.Tau / 8 + Mathf.Tau / 16;
            var p = new Vector3(Mathf.Sin(a), 0, Mathf.Cos(a)) * 2.9f;
            k.Cyl(p + Vector3.Up * 2.35f, 0.07f, 3.1f, white, M.Gloss, null, 8);
            var a2 = (i + 1) * Mathf.Tau / 8 + Mathf.Tau / 16;
            var q = new Vector3(Mathf.Sin(a2), 0, Mathf.Cos(a2)) * 2.9f;
            var mid = (p + q) / 2;
            var rot = new Basis(Vector3.Up, Mathf.Atan2(q.X - p.X, q.Z - p.Z));
            if (i != 0) k.Box(mid + Vector3.Up * 1.75f, new Vector3(0.05f, 0.05f, p.DistanceTo(q)), white, M.Gloss, rot);   // railing (open at the steps)
            k.Box(mid + Vector3.Up * 3.85f, new Vector3(0.12f, 0.22f, p.DistanceTo(q)), white, M.Gloss, rot);
        }
        k.Cyl(new Vector3(0, 4.6f, 0), 3.5f, 1.3f, roof, M.Matte, null, 8, 0.15f);
        k.Cyl(new Vector3(0, 5.5f, 0), 0.05f, 0.7f, white, M.Metal, null, 6);
        k.Ball(new Vector3(0, 5.9f, 0), new Vector3(0.18f, 0.18f, 0.18f), white, M.Metal);
    });

    /// <summary>Four-sided pyramid roof (tower caps), base centred on the origin.</summary>
    public static Mesh Pyramid(float w, float h, Color c) => Get($"pyr{w}{h}{c.ToHtml()}", k => k.Cyl(new Vector3(0, h / 2, 0), w * 0.7071f, h, c, M.Matte, new Basis(Vector3.Up, Mathf.Pi / 4), 4, 0f));

    /// <summary>Twin-hose fuel pump: white cabinet with a brand-coloured head, two lit displays, nozzles in their
    /// holsters and hoses curling down the sides.</summary>
    /// <summary>Cylinder from <paramref name="a"/> to <paramref name="b"/> (hoses, rails, pipes).</summary>
    static void Tube(Kit k, Vector3 a, Vector3 b, float r, Color c, M m, int seg = 8)
    {
        var d = b - a;
        var len = d.Length();
        if (len < 1e-4f) return;
        var dir = d / len;
        var rot = Mathf.Abs(dir.Dot(Vector3.Up)) > 0.9999f ? (dir.Y > 0 ? Basis.Identity : new Basis(Vector3.Right, Mathf.Pi)) : new Basis(new Quaternion(Vector3.Up, dir));
        k.Cyl((a + b) / 2, r, len, c, m, rot, seg);
    }

    /// <summary>
    /// Modern multi-product fuel dispenser (2.3 m): stainless plinth, louvred hydraulic cabinet, electronics column with
    /// two LCD totals per face, product buttons and card terminal, lit brand header, and on each end three nozzles in
    /// their boots with rubber hoses sagging from the top outlets. Faces ±Z, origin on the island top.
    /// </summary>
    public static Mesh FuelPump(Color brand) => Get($"pump3{brand.ToHtml()}", k =>
    {
        var white = new Color(0.9f, 0.9f, 0.88f);
        var steel = new Color(0.62f, 0.63f, 0.64f);
        var dark = new Color(0.07f, 0.075f, 0.08f);
        var rubber = new Color(0.05f, 0.05f, 0.055f);
        k.Box(new Vector3(0, 0.07f, 0), new Vector3(1.2f, 0.14f, 0.66f), steel, M.Metal);                              // plinth
        k.Round(new Vector3(0, 0.6f, 0), new Vector3(1.08f, 0.92f, 0.52f), 0.025f, white, M.Gloss);                   // hydraulics
        foreach (var sz in new[] { -1f, 1f })
        {
            for (var l = 0; l < 7; l++)                                                                                  // louvres
                k.Box(new Vector3(0, 0.3f + l * 0.08f, sz * 0.262f), new Vector3(0.8f, 0.018f, 0.012f), new Color(0.55f, 0.56f, 0.56f), M.Metal);
            k.Box(new Vector3(0, 0.95f, sz * 0.262f), new Vector3(0.96f, 0.02f, 0.01f), dark, M.Matte);                 // panel seam
            // Electronics column face: bezel, two totals (R$ and litres), unit price.
            k.Box(new Vector3(0, 1.45f, sz * 0.25f), new Vector3(0.84f, 0.66f, 0.03f), dark, M.Gloss);
            k.Box(new Vector3(-0.08f, 1.62f, sz * 0.267f), new Vector3(0.5f, 0.11f, 0.008f), new Color(0.75f, 0.9f, 0.8f), M.Lit);
            k.Box(new Vector3(-0.08f, 1.47f, sz * 0.267f), new Vector3(0.5f, 0.11f, 0.008f), new Color(0.75f, 0.9f, 0.8f), M.Lit);
            k.Box(new Vector3(-0.08f, 1.33f, sz * 0.267f), new Vector3(0.32f, 0.08f, 0.008f), new Color(0.75f, 0.9f, 0.8f), M.Lit);
            k.Box(new Vector3(0.27f, 1.47f, sz * 0.267f), new Vector3(0.18f, 0.3f, 0.01f), new Color(0.2f, 0.21f, 0.23f), M.Metal);   // card terminal
            k.Box(new Vector3(0.27f, 1.55f, sz * 0.273f), new Vector3(0.12f, 0.07f, 0.004f), new Color(0.35f, 0.55f, 0.75f), M.Lit);
            Color[] product = [new(0.1f, 0.55f, 0.2f), new(0.85f, 0.65f, 0.1f), new(0.15f, 0.15f, 0.15f)];
            for (var b = 0; b < 3; b++)
                k.Box(new Vector3(-0.28f + b * 0.2f, 1.2f, sz * 0.268f), new Vector3(0.14f, 0.07f, 0.01f), product[b], M.Gloss);
            k.Box(new Vector3(0, 2.1f, sz * 0.287f), new Vector3(0.96f, 0.07f, 0.006f), new Color(1, 0.98f, 0.94f), M.Lit);   // header light bar
        }
        k.Round(new Vector3(0, 1.45f, 0), new Vector3(1.02f, 0.72f, 0.48f), 0.03f, white, M.Gloss);                     // column
        k.Round(new Vector3(0, 2.05f, 0), new Vector3(1.12f, 0.46f, 0.56f), 0.05f, brand, M.Gloss);                    // brand header
        k.Box(new Vector3(0, 1.83f, 0), new Vector3(1.13f, 0.03f, 0.57f), steel, M.Metal);
        // Nozzles and hoses on both ends.
        Color[] grip = [new(0.1f, 0.5f, 0.18f), new(0.85f, 0.62f, 0.08f), new(0.08f, 0.08f, 0.08f)];
        foreach (var sx in new[] { -1f, 1f })
            for (var n = 0; n < 3; n++)
            {
                var z = (n - 1) * 0.15f;
                var boot = new Vector3(sx * 0.56f, 1.12f, z);
                k.Box(boot, new Vector3(0.07f, 0.2f, 0.1f), dark, M.Matte);                                               // boot
                k.Box(boot + new Vector3(sx * 0.05f, 0.08f, 0), new Vector3(0.05f, 0.18f, 0.06f), grip[n], M.Gloss);     // grip
                Tube(k, boot + new Vector3(sx * 0.05f, -0.02f, 0), boot + new Vector3(sx * 0.02f, -0.16f, 0.0f), 0.012f, steel, M.Metal, 6);   // spout
                // Hose: from the top outlet, sagging down the side and back up into the nozzle.
                var top = new Vector3(sx * 0.5f, 1.95f, z);
                var p1 = new Vector3(sx * 0.66f, 1.55f, z);
                var p2 = new Vector3(sx * 0.72f, 0.72f + n * 0.05f, z);
                var p3 = new Vector3(sx * 0.68f, 0.5f + n * 0.05f, z);
                var p4 = new Vector3(sx * 0.63f, 0.85f, z);
                var end = boot + new Vector3(sx * 0.07f, 0.17f, 0);
                Tube(k, top, p1, 0.016f, rubber, M.Matte); Tube(k, p1, p2, 0.016f, rubber, M.Matte); Tube(k, p2, p3, 0.016f, rubber, M.Matte);
                Tube(k, p3, p4, 0.016f, rubber, M.Matte); Tube(k, p4, end, 0.016f, rubber, M.Matte);
                k.Ball(top, new Vector3(0.05f, 0.05f, 0.05f), steel, M.Metal);
            }
    });

    /// <summary>Steel bollard filled with concrete, yellow with black hazard bands.</summary>
    public static Mesh Bollard => Get("bollard2", k =>
    {
        var y = new Color(0.92f, 0.72f, 0.08f);
        k.Cyl(new Vector3(0, 0.5f, 0), 0.085f, 1.0f, y, M.Gloss, null, 14);
        foreach (var h in new[] { 0.62f, 0.82f })
            k.Cyl(new Vector3(0, h, 0), 0.087f, 0.08f, new Color(0.05f, 0.05f, 0.05f), M.Gloss, null, 14);
        k.Ball(new Vector3(0, 1.0f, 0), new Vector3(0.17f, 0.08f, 0.17f), y, M.Gloss);
    });

    /// <summary>Dark, glossy oil and fuel stain soaked into the concrete (decal, ~2 cm above it).</summary>
    public static Mesh OilStain(int seed) => Get($"oil{Math.Abs(seed) % 3}", k =>
    {
        var r = new Godot.RandomNumberGenerator { Seed = (ulong)(Math.Abs(seed) % 3 + 11) };
        for (var i = 0; i < 6; i++)
        {
            var c = new Color(0.14f, 0.13f, 0.12f).Lerp(new Color(0.3f, 0.29f, 0.27f), r.Randf());
            var at = new Vector3(r.RandfRange(-0.5f, 0.5f), 0.004f + i * 0.0015f, r.RandfRange(-0.7f, 0.7f));
            k.Ball(at, new Vector3(r.RandfRange(0.4f, 1.1f), 0.004f, r.RandfRange(0.5f, 1.4f)), c, M.Gloss);
        }
    });

    /// <summary>Island kit: steel waste bin, squeegee bucket on a post, paper towel box and a fire extinguisher.</summary>
    public static Mesh PumpIslandKit => Get("islandkit", k =>
    {
        var steel = new Color(0.55f, 0.56f, 0.57f);
        k.Cyl(new Vector3(0, 0.38f, 0), 0.2f, 0.76f, steel, M.Metal, null, 16);
        k.Cyl(new Vector3(0, 0.78f, 0), 0.21f, 0.05f, new Color(0.15f, 0.15f, 0.15f), M.Matte, null, 16);
        k.Cyl(new Vector3(0.38f, 0.5f, 0), 0.025f, 1.0f, steel, M.Metal, null, 8);
        k.Cyl(new Vector3(0.38f, 0.85f, 0.12f), 0.12f, 0.24f, new Color(0.15f, 0.35f, 0.6f), M.Gloss, null, 12);   // squeegee bucket
        k.Box(new Vector3(0.38f, 1.08f, 0), new Vector3(0.26f, 0.2f, 0.12f), new Color(0.85f, 0.85f, 0.83f), M.Gloss); // towels
        k.Cyl(new Vector3(-0.32f, 0.3f, 0), 0.075f, 0.52f, new Color(0.75f, 0.06f, 0.04f), M.Gloss, null, 12);      // extinguisher
        k.Cyl(new Vector3(-0.32f, 0.6f, 0), 0.03f, 0.08f, new Color(0.1f, 0.1f, 0.1f), M.Matte, null, 8);
    });

    /// <summary>Abandoned car: the body of a hatchback, dusty, glass gone dark, sitting low on flat tyres.</summary>
    public static Mesh WreckCar(int seed) => Get($"wreck{Math.Abs(seed) % 4}", k =>
    {
        var paints = new[] { new Color(0.55f, 0.12f, 0.1f), new Color(0.2f, 0.3f, 0.45f), new Color(0.75f, 0.75f, 0.72f), new Color(0.25f, 0.32f, 0.2f) };
        var p = paints[Math.Abs(seed) % 4].Lerp(new Color(0.45f, 0.4f, 0.33f), 0.3f);
        var glass = new Color(0.08f, 0.09f, 0.1f);
        var rubber = new Color(0.06f, 0.06f, 0.06f);
        k.Round(new Vector3(0, 0.55f, 0), new Vector3(1.7f, 0.65f, 4.0f), 0.12f, p, M.Gloss);
        k.Round(new Vector3(0, 1.08f, -0.2f), new Vector3(1.5f, 0.55f, 2.1f), 0.12f, p, M.Gloss);
        k.Box(new Vector3(0, 1.08f, 0.87f), new Vector3(1.38f, 0.45f, 0.05f), glass, M.Glass, new Basis(Vector3.Right, -0.5f));
        k.Box(new Vector3(0, 1.08f, -1.27f), new Vector3(1.38f, 0.42f, 0.05f), glass, M.Glass, new Basis(Vector3.Right, 0.4f));
        foreach (var sx in new[] { -1f, 1f })
            k.Box(new Vector3(sx * 0.76f, 1.1f, -0.2f), new Vector3(0.03f, 0.38f, 1.9f), glass, M.Glass);
        foreach (var (sx, sz) in new[] { (-1f, 1.25f), (1f, 1.25f), (-1f, -1.3f), (1f, -1.3f) })
            k.Cyl(new Vector3(sx * 0.72f, 0.26f, sz), 0.3f, 0.2f, rubber, M.Matte, new Basis(Vector3.Forward, Mathf.Pi / 2), 12);
        k.Box(new Vector3(0, 0.45f, 2.01f), new Vector3(1.5f, 0.18f, 0.06f), new Color(0.3f, 0.3f, 0.3f), M.Metal);
        k.Box(new Vector3(0, 0.45f, -2.01f), new Vector3(1.5f, 0.18f, 0.06f), new Color(0.3f, 0.3f, 0.3f), M.Metal);
    });

    /// <summary>Crashed helicopter: fuselage on its side, tail boom broken off, rotor blades bent, skids torn.</summary>
    public static Mesh WreckHeli => Get("wreckheli2", k =>
    {
        var olive = new Color(0.27f, 0.31f, 0.22f);
        var burnt = new Color(0.12f, 0.11f, 0.1f);
        var glass = new Color(0.1f, 0.12f, 0.12f);
        var tilt = new Basis(Vector3.Forward, 0.55f) * new Basis(Vector3.Right, 0.08f);
        // Scorched ground under the wreck.
        k.Cyl(new Vector3(0, 0.02f, -1), 5.5f, 0.03f, new Color(0.07f, 0.065f, 0.06f), M.Matte, null, 16);
        // (The fuselage itself is the real helicopter body, rolled on its side, placed by the world.)
        k.Box(new Vector3(2.2f, 0.04f, 1.0f), new Vector3(0.05f, 1.1f, 1.4f), olive, M.Matte, new Basis(Vector3.Forward, Mathf.Pi / 2 - 0.1f) * new Basis(Vector3.Up, 0.5f));   // torn-off door
        k.Box(new Vector3(-0.9f, 1.4f, 0.3f), new Vector3(0.3f, 0.05f, 6.5f), burnt, M.Metal, new Basis(Vector3.Up, 0.4f) * new Basis(Vector3.Right, 0.2f));
        k.Box(new Vector3(-3.4f, 0.6f, 0.4f), new Vector3(5.5f, 0.05f, 0.3f), burnt, M.Metal, new Basis(Vector3.Forward, 0.25f));
        k.Box(new Vector3(2.6f, 0.25f, 1.6f), new Vector3(4.5f, 0.05f, 0.3f), burnt, M.Metal, new Basis(Vector3.Up, 0.9f));
        foreach (var sz in new[] { -1.2f, 1.2f })
            k.Box(new Vector3(1.5f, 0.12f, sz), new Vector3(0.1f, 0.1f, 2.2f), burnt, M.Metal, new Basis(Vector3.Up, 0.2f));
    });

    /// <summary>20-foot shipping container with ribbed sides, corner castings and door bars. Origin on the ground.</summary>
    public static Mesh ShipContainer(Color c) => Get($"cont{c.ToHtml()}", k =>
    {
        k.Box(new Vector3(0, 1.3f, 0), new Vector3(2.44f, 2.59f, 6.06f), c, M.Matte);
        for (var z = -2.8f; z <= 2.81f; z += 0.28f)
            foreach (var sx in new[] { -1f, 1f })
                k.Box(new Vector3(sx * 1.23f, 1.3f, z), new Vector3(0.04f, 2.3f, 0.12f), c.Darkened(0.12f), M.Matte);
        foreach (var (sx, sy, sz) in new[] { (-1f, 0f, -1f), (1f, 0f, -1f), (-1f, 0f, 1f), (1f, 0f, 1f), (-1f, 1f, -1f), (1f, 1f, -1f), (-1f, 1f, 1f), (1f, 1f, 1f) })
            k.Box(new Vector3(sx * 1.13f, 0.08f + sy * 2.44f, sz * 2.94f), new Vector3(0.2f, 0.16f, 0.2f), c.Darkened(0.4f), M.Metal);
        foreach (var x in new[] { -0.8f, -0.3f, 0.3f, 0.8f })
            k.Box(new Vector3(x, 1.3f, 3.05f), new Vector3(0.04f, 2.3f, 0.04f), new Color(0.3f, 0.3f, 0.3f), M.Metal);
    });

    /// <summary>
    /// Box truck (caminhão baú, 3/4 size): ladder chassis, cab-over with a raked windscreen, side windows, door seams,
    /// grille, bumper, lamps, mirrors and a step; a ribbed aluminium box with rear doors, hinges and locking bars, mud
    /// flaps, fuel tank, and wheels with steel rims (twin at the back). Origin on the ground, front towards +Z.
    /// </summary>
    public static Mesh BoxTruck(int seed) => Get($"truck2_{Math.Abs(seed) % 3}", k =>
    {
        var cab = new[] { new Color(0.86f, 0.86f, 0.84f), new Color(0.13f, 0.27f, 0.52f), new Color(0.58f, 0.09f, 0.07f) }[Math.Abs(seed) % 3];
        var dark = new Color(0.08f, 0.08f, 0.085f);
        var chassis = new Color(0.12f, 0.12f, 0.12f);
        var glass = new Color(0.12f, 0.15f, 0.17f, 0.85f);
        var alu = new Color(0.82f, 0.83f, 0.82f);
        var rubber = new Color(0.07f, 0.07f, 0.07f);
        var rim = new Color(0.62f, 0.62f, 0.6f);
        // Chassis rails and cross members.
        foreach (var sx in new[] { -0.45f, 0.45f }) k.Box(new Vector3(sx, 0.78f, -0.6f), new Vector3(0.12f, 0.24f, 6.4f), chassis, M.Metal);
        for (var z = -3.4f; z < 2.4f; z += 1.1f) k.Box(new Vector3(0, 0.8f, z), new Vector3(0.9f, 0.1f, 0.1f), chassis, M.Metal);
        // Cab: lower body, upper part tapering back, roof.
        k.Round(new Vector3(0, 1.45f, 2.15f), new Vector3(2.2f, 1.1f, 1.7f), 0.08f, cab, M.Gloss);
        k.Round(new Vector3(0, 2.32f, 2.05f), new Vector3(2.16f, 0.7f, 1.5f), 0.1f, cab, M.Gloss);
        k.Round(new Vector3(0, 2.72f, 2.0f), new Vector3(2.1f, 0.14f, 1.4f), 0.06f, cab, M.Gloss);
        // Raked windscreen and side windows, with black rubber surrounds.
        k.Box(new Vector3(0, 2.3f, 2.83f), new Vector3(2.0f, 0.62f, 0.04f), dark, M.Matte, new Basis(Vector3.Right, -0.12f));
        k.Box(new Vector3(0, 2.3f, 2.85f), new Vector3(1.9f, 0.55f, 0.03f), glass, M.Glass, new Basis(Vector3.Right, -0.12f));
        foreach (var sx in new[] { -1.085f, 1.085f })
        {
            k.Box(new Vector3(sx, 2.3f, 2.1f), new Vector3(0.02f, 0.5f, 0.9f), glass, M.Glass);
            k.Box(new Vector3(sx * 1.005f, 1.6f, 2.55f), new Vector3(0.01f, 1.3f, 0.015f), dark, M.Matte);   // door seams
            k.Box(new Vector3(sx * 1.005f, 1.6f, 1.6f), new Vector3(0.01f, 1.3f, 0.015f), dark, M.Matte);
            k.Box(new Vector3(sx * 1.01f, 1.95f, 2.35f), new Vector3(0.02f, 0.03f, 0.14f), dark, M.Metal);     // handle
            // Mirror on an arm.
            k.Box(new Vector3(sx * 1.2f, 2.3f, 2.75f), new Vector3(0.24f, 0.03f, 0.03f), dark, M.Metal);
            k.Round(new Vector3(sx * 1.32f, 2.2f, 2.72f), new Vector3(0.06f, 0.36f, 0.2f), 0.02f, dark, M.Gloss);
            // Step under the door.
            k.Box(new Vector3(sx * 0.95f, 0.72f, 2.1f), new Vector3(0.3f, 0.05f, 0.5f), chassis, M.Metal);
        }
        // Front: grille, bumper, headlights, indicators, number plate.
        k.Box(new Vector3(0, 1.35f, 3.01f), new Vector3(1.3f, 0.5f, 0.03f), dark, M.Matte);
        for (var y = 1.15f; y < 1.6f; y += 0.08f) k.Box(new Vector3(0, y, 3.03f), new Vector3(1.26f, 0.02f, 0.02f), new Color(0.25f, 0.25f, 0.26f), M.Metal);
        k.Round(new Vector3(0, 0.86f, 3.02f), new Vector3(2.24f, 0.3f, 0.18f), 0.05f, new Color(0.2f, 0.2f, 0.21f), M.Matte);
        foreach (var sx in new[] { -0.82f, 0.82f })
        {
            k.Round(new Vector3(sx, 1.3f, 3.0f), new Vector3(0.34f, 0.2f, 0.06f), 0.03f, new Color(0.85f, 0.87f, 0.88f), M.Glass);
            k.Box(new Vector3(sx * 1.12f, 1.3f, 2.97f), new Vector3(0.1f, 0.12f, 0.05f), new Color(0.95f, 0.55f, 0.1f), M.Gloss);
        }
        k.Box(new Vector3(0, 0.9f, 3.12f), new Vector3(0.4f, 0.13f, 0.01f), new Color(0.85f, 0.85f, 0.82f), M.Matte);
        // Cargo box: floor, panels with vertical ribs, roof rail, rear frame and doors.
        var bz = -1.35f;
        k.Box(new Vector3(0, 1.0f, bz), new Vector3(2.4f, 0.12f, 4.9f), chassis, M.Metal);
        k.Box(new Vector3(0, 2.3f, bz), new Vector3(2.42f, 2.5f, 4.9f), alu, M.Metal);
        foreach (var sx in new[] { -1.215f, 1.215f })
        {
            for (var z = bz - 2.3f; z <= bz + 2.31f; z += 0.46f) k.Box(new Vector3(sx, 2.3f, z), new Vector3(0.025f, 2.46f, 0.05f), alu.Darkened(0.08f), M.Metal);
            k.Box(new Vector3(sx, 1.1f, bz), new Vector3(0.04f, 0.12f, 4.92f), alu.Darkened(0.2f), M.Metal);
            k.Box(new Vector3(sx, 3.52f, bz), new Vector3(0.05f, 0.08f, 4.92f), alu.Darkened(0.12f), M.Metal);
            // Side under-run guard.
            k.Box(new Vector3(sx * 0.95f, 0.72f, bz - 0.4f), new Vector3(0.05f, 0.1f, 2.4f), chassis, M.Metal);
        }
        var rz = bz - 2.46f;
        k.Box(new Vector3(0, 2.3f, rz), new Vector3(2.42f, 2.5f, 0.04f), alu.Darkened(0.05f), M.Metal);
        k.Box(new Vector3(0, 2.3f, rz - 0.025f), new Vector3(0.02f, 2.4f, 0.02f), dark, M.Matte);            // door split
        foreach (var dx in new[] { -0.6f, 0.6f })
        {
            k.Cyl(new Vector3(dx, 2.3f, rz - 0.05f), 0.018f, 2.4f, new Color(0.7f, 0.7f, 0.7f), M.Metal, null, 8);   // locking bars
            k.Box(new Vector3(dx, 1.9f, rz - 0.07f), new Vector3(0.18f, 0.05f, 0.04f), new Color(0.6f, 0.6f, 0.6f), M.Metal);
        }
        foreach (var hx in new[] { -1.18f, 1.18f }) foreach (var hy in new[] { 1.5f, 2.3f, 3.1f })
            k.Box(new Vector3(hx, hy, rz - 0.04f), new Vector3(0.1f, 0.14f, 0.04f), new Color(0.55f, 0.55f, 0.55f), M.Metal);   // hinges
        // Rear bumper, tail lights, mud flaps.
        k.Box(new Vector3(0, 0.82f, rz - 0.1f), new Vector3(2.2f, 0.14f, 0.12f), chassis, M.Metal);
        foreach (var sx in new[] { -0.95f, 0.95f })
        {
            k.Box(new Vector3(sx, 0.95f, rz - 0.12f), new Vector3(0.22f, 0.1f, 0.03f), new Color(0.7f, 0.06f, 0.05f), M.Gloss);
            k.Box(new Vector3(sx, 0.55f, -3.1f), new Vector3(0.45f, 0.5f, 0.02f), rubber, M.Matte);
        }
        // Fuel tank on the side rail.
        k.Cyl(new Vector3(-0.85f, 0.8f, 0.4f), 0.24f, 0.9f, new Color(0.55f, 0.56f, 0.57f), M.Metal, new Basis(Vector3.Right, Mathf.Pi / 2), 14);
        // Wheels: tyre, rim and hub; twin rear wheels.
        void Wheel(float x, float z)
        {
            var axis = new Basis(Vector3.Forward, Mathf.Pi / 2);
            k.Cyl(new Vector3(x, 0.47f, z), 0.47f, 0.28f, rubber, M.Matte, axis, 22);
            k.Cyl(new Vector3(x + Math.Sign(x) * 0.02f, 0.47f, z), 0.29f, 0.27f, rim, M.Metal, axis, 16);
            k.Cyl(new Vector3(x + Math.Sign(x) * 0.13f, 0.47f, z), 0.1f, 0.04f, rim.Darkened(0.3f), M.Metal, axis, 10);
        }
        foreach (var sx in new[] { -1f, 1f })
        {
            Wheel(sx * 0.95f, 2.15f);
            Wheel(sx * 0.95f, -2.45f);
            Wheel(sx * 0.66f, -2.45f);
            // Wheel arch over the front wheel.
            k.Round(new Vector3(sx * 1.0f, 0.98f, 2.15f), new Vector3(0.3f, 0.08f, 1.1f), 0.03f, chassis, M.Matte);
        }
    });


    /// <summary>
    /// Corrugated fibre-cement roof (telha ondulada): overlapping sheets about 1.1 m wide with a real wave profile,
    /// stained darker towards the low edge, a few sheets a shade different (replaced ones). w across the waves (X),
    /// d down the slope (Z, low edge at +Z). Origin at the centre; the caller tilts it.
    /// </summary>
    public static Mesh CorrugatedRoof(float w, float d, int seed)
    {
        w = Mathf.Snapped(w, 0.1f); d = Mathf.Snapped(d, 0.1f);
        var key = $"corr{w:0.0}x{d:0.0}_{Math.Abs(seed) % 4}";
        if (Cache.TryGetValue(key, out var have)) return have;
        var rng = new RandomNumberGenerator { Seed = (ulong)(Math.Abs(seed) % 4 + 77) };
        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        const float wave = 0.177f, amp = 0.028f, sheetW = 1.06f;
        var cols = (int)Mathf.Ceil(w / wave * 6);
        var sheets = (int)Mathf.Ceil(w / sheetW);
        var tones = new Color[sheets];
        for (var i = 0; i < sheets; i++) tones[i] = (rng.Randf() < 0.2f ? new Color(0.68f, 0.68f, 0.66f) : new Color(0.56f, 0.56f, 0.54f)) * rng.RandfRange(0.92f, 1.04f);
        float Y(float x) => amp * Mathf.Sin(x / wave * Mathf.Tau);
        Vector3 N(float x) => new Vector3(-amp * Mathf.Tau / wave * Mathf.Cos(x / wave * Mathf.Tau), 1, 0).Normalized();
        for (var side = 0; side < 2; side++)
        for (var i = 0; i < cols; i++)
        {
            var x0 = -w / 2 + w * i / cols;
            var x1 = -w / 2 + w * (i + 1) / cols;
            var sheet = Mathf.Clamp((int)((x0 + w / 2) / sheetW), 0, sheets - 1);
            // Each sheet overlaps the next a little higher up: a small step at every sheet edge.
            var lift = (sheet % 2) * 0.012f;
            foreach (var (za, zb) in new[] { (-d / 2, 0f), (0f, d / 2) })
            {
                // Darker and greener towards the low (wet) edge.
                Color Tone(float z) => tones[sheet].Lerp(new Color(0.33f, 0.34f, 0.3f), Mathf.Clamp((z + d / 2) / d, 0, 1) * 0.45f);
                var y0 = Y(x0) + lift; var y1 = Y(x1) + lift;
                var n0 = N(x0); var n1 = N(x1);
                if (side == 1) { y0 -= 0.006f; y1 -= 0.006f; n0 = -n0; n1 = -n1; }
                var q = new[] { new Vector3(x0, y0, za), new Vector3(x1, y1, za), new Vector3(x1, y1, zb), new Vector3(x0, y0, zb) };
                var nn = new[] { n0, n1, n1, n0 };
                var zz = new[] { za, za, zb, zb };
                int[] order = side == 0 ? [0, 2, 1, 0, 3, 2] : [0, 1, 2, 0, 2, 3];
                foreach (var o in order)
                {
                    st.SetColor(side == 0 ? Tone(zz[o]) : new Color(0.45f, 0.45f, 0.43f));
                    st.SetNormal(nn[o]);
                    st.AddVertex(q[o]);
                }
            }
        }
        var mesh = st.Commit();
        mesh.SurfaceSetMaterial(0, Mat(M.Matte));
        return Cache[key] = mesh;
    }

    /// <summary>Steel water tank on top of a tower (the legs are separate). Origin at the tank's bottom.</summary>
    public static Mesh WaterTank => Get("watertank", k =>
    {
        var steel = new Color(0.7f, 0.72f, 0.74f);
        k.Box(new Vector3(0, 0.1f, 0), new Vector3(4.4f, 0.2f, 4.4f), new Color(0.4f, 0.4f, 0.4f), M.Metal);
        k.Cyl(new Vector3(0, 2.3f, 0), 2.3f, 4.2f, steel, M.Metal, null, 20);
        k.Cyl(new Vector3(0, 4.9f, 0), 2.35f, 1.0f, steel.Darkened(0.1f), M.Metal, null, 20, 0.2f);
    });

    /// <summary>Round town fountain: a stepped base, a basin of stone blocks with a coping round the rim, water a
    /// hand below the rim (never level with the stone, which flickered), a pedestal and an upper bowl with its own water.</summary>
    public static Mesh Fountain => Get("fountain2", k =>
    {
        var stone = new Color(0.72f, 0.7f, 0.66f);
        var coping = new Color(0.8f, 0.78f, 0.74f);
        var water = new Color(0.26f, 0.44f, 0.52f);
        k.Cyl(new Vector3(0, 0.06f, 0), 2.95f, 0.12f, stone.Darkened(0.12f), M.Matte, seg: 36);        // base step
        k.Cyl(new Vector3(0, 0.22f, 0), 2.36f, 0.2f, stone.Darkened(0.25f), M.Matte, seg: 32);         // basin floor (top 0.32)
        const int n = 36;
        for (var i = 0; i < n; i++)
        {
            var ang = i * Mathf.Tau / n;
            var rot = new Basis(Vector3.Up, ang);
            var dir = rot * Vector3.Back;
            var chord = 2 * 2.5f * Mathf.Sin(Mathf.Pi / n) * 1.04f;
            k.Box(dir * 2.5f + Vector3.Up * 0.39f, new Vector3(chord, 0.54f, 0.26f), stone, M.Matte, rot);      // wall, top 0.66
            k.Box(dir * 2.52f + Vector3.Up * 0.695f, new Vector3(chord * 1.02f, 0.07f, 0.4f), coping, M.Matte, rot);   // coping, top 0.73
        }
        k.Cyl(new Vector3(0, 0.53f, 0), 2.4f, 0.04f, water, M.Glass, seg: 36);                          // water surface 0.55
        k.Cyl(new Vector3(0, 1.02f, 0), 0.34f, 1.4f, stone, M.Matte, seg: 14);                           // pedestal
        k.Cyl(new Vector3(0, 1.84f, 0), 0.5f, 0.24f, stone, M.Matte, seg: 24, top: 1.0f);                 // upper bowl flaring out, top 1.96
        k.Cyl(new Vector3(0, 1.94f, 0), 0.86f, 0.06f, water, M.Glass, seg: 24);                          // its water, top 1.97
        k.Cyl(new Vector3(0, 2.26f, 0), 0.12f, 0.6f, stone, M.Matte, seg: 10);
        k.Ball(new Vector3(0, 2.62f, 0), new Vector3(0.3f, 0.3f, 0.3f), coping, M.Matte);
    });

    /// <summary>
    /// Brazilian street pole (poste de concreto): tapered concrete post, a crossarm with three porcelain insulators
    /// for the medium-voltage lines, a rack of low-voltage insulators, a curved arm with a cobra-head street light
    /// reaching over the road (+Z), and now and then a grey transformer drum. Local +Z points at the street.
    /// </summary>
    public static Mesh UtilityPole(bool transformer) => Get($"upole{transformer}", k =>
    {
        var concrete = new Color(0.5f, 0.49f, 0.47f);
        var dark = new Color(0.16f, 0.16f, 0.17f);
        var porcelain = new Color(0.55f, 0.42f, 0.32f);
        k.Box(new Vector3(0, 2.6f, 0), new Vector3(0.26f, 5.2f, 0.2f), concrete);
        k.Box(new Vector3(0, 7.4f, 0), new Vector3(0.2f, 4.4f, 0.16f), concrete);
        k.Box(new Vector3(0, 9.65f, 0), new Vector3(0.17f, 0.1f, 0.14f), concrete.Darkened(0.1f));
        // Crossarm (cruzeta) and the three medium-voltage insulators.
        k.Box(new Vector3(0, 9.0f, 0.12f), new Vector3(2.0f, 0.1f, 0.1f), concrete.Darkened(0.05f));
        foreach (var x in new[] { -0.85f, 0f, 0.85f })
        {
            k.Cyl(new Vector3(x, 9.13f, 0.12f), 0.06f, 0.16f, porcelain, M.Gloss, seg: 8);
            k.Cyl(new Vector3(x, 9.2f, 0.12f), 0.08f, 0.03f, porcelain, M.Gloss, seg: 8);
        }
        // Low-voltage rack (armação secundária) on the street side.
        k.Box(new Vector3(0, 7.2f, 0.11f), new Vector3(0.06f, 0.9f, 0.04f), dark, M.Metal);
        for (var i = 0; i < 3; i++) k.Cyl(new Vector3(0, 6.9f + i * 0.28f, 0.17f), 0.05f, 0.09f, porcelain, M.Gloss, seg: 8, rot: new Basis(Vector3.Right, Mathf.Pi / 2));
        // Light arm and cobra-head luminaire.
        k.Box(new Vector3(0, 7.85f, 0.45f), new Vector3(0.06f, 0.06f, 0.9f), dark, M.Metal, new Basis(Vector3.Right, -0.25f));
        k.Box(new Vector3(0, 8.0f, 1.25f), new Vector3(0.06f, 0.06f, 0.8f), dark, M.Metal);
        k.Round(new Vector3(0, 7.98f, 1.75f), new Vector3(0.32f, 0.14f, 0.6f), 0.06f, new Color(0.5f, 0.52f, 0.54f), M.Metal);
        k.Box(new Vector3(0, 7.9f, 1.8f), new Vector3(0.24f, 0.03f, 0.4f), new Color(1f, 0.85f, 0.6f), M.Lit);
        if (transformer)
        {
            k.Cyl(new Vector3(0, 8.15f, -0.45f), 0.32f, 0.95f, new Color(0.47f, 0.5f, 0.52f), M.Metal, seg: 14);
            k.Box(new Vector3(0, 8.15f, -0.18f), new Vector3(0.12f, 0.5f, 0.14f), dark, M.Metal);
            foreach (var x in new[] { -0.15f, 0f, 0.15f }) k.Cyl(new Vector3(x, 8.72f, -0.45f), 0.03f, 0.18f, porcelain, M.Gloss, seg: 6);
        }
        // Street number plate and a faded poster.
        k.Box(new Vector3(0, 2.4f, 0.11f), new Vector3(0.14f, 0.22f, 0.01f), new Color(0.9f, 0.88f, 0.8f));
        k.Box(new Vector3(0, 1.6f, -0.105f), new Vector3(0.22f, 0.32f, 0.01f), new Color(0.85f, 0.75f, 0.3f));
    });

    /// <summary>
    /// Police car (viatura): compact sedan in white with a black bonnet and roof stripe, blue doors with POLÍCIA bands,
    /// light bar (giroflex), push bar, dark glass and four wheels. Length along +Z (front), sits on the ground.
    /// </summary>
    public static Mesh PoliceCar(bool civil) => Get($"policecar{civil}", k =>
    {
        var white = new Color(0.9f, 0.9f, 0.88f);
        var black = new Color(0.05f, 0.05f, 0.06f);
        var accent = civil ? black : new Color(0.08f, 0.2f, 0.55f);
        var glass = new Color(0.12f, 0.14f, 0.17f);
        var tyre = new Color(0.04f, 0.04f, 0.04f);
        var rim = new Color(0.55f, 0.56f, 0.58f);
        // Lower body, bonnet, boot and cabin.
        k.Round(new Vector3(0, 0.62f, 0), new Vector3(1.74f, 0.62f, 4.25f), 0.12f, white, M.Gloss);
        k.Round(new Vector3(0, 0.96f, 1.45f), new Vector3(1.66f, 0.12f, 1.3f), 0.05f, civil ? black : white, M.Gloss);
        k.Round(new Vector3(0, 1.22f, -0.25f), new Vector3(1.58f, 0.6f, 2.1f), 0.14f, white, M.Gloss);
        k.Box(new Vector3(0, 1.53f, -0.25f), new Vector3(1.3f, 0.03f, 1.7f), civil ? black : white, M.Gloss);
        // Glass all round.
        k.Box(new Vector3(0, 1.24f, 0.83f), new Vector3(1.42f, 0.44f, 0.05f), glass, M.Glass, new Basis(Vector3.Right, -0.55f));
        k.Box(new Vector3(0, 1.24f, -1.31f), new Vector3(1.42f, 0.4f, 0.05f), glass, M.Glass, new Basis(Vector3.Right, 0.5f));
        foreach (var sx in new[] { -1f, 1f })
        {
            k.Box(new Vector3(sx * 0.795f, 1.27f, -0.2f), new Vector3(0.02f, 0.36f, 1.75f), glass, M.Glass);
            // Door band with the lettering stripe.
            k.Box(new Vector3(sx * 0.875f, 0.7f, -0.05f), new Vector3(0.01f, 0.36f, 2.1f), accent, M.Gloss);
            k.Box(new Vector3(sx * 0.88f, 0.7f, -0.05f), new Vector3(0.01f, 0.08f, 1.6f), white, M.Matte);
            // Mirrors and wheels.
            k.Box(new Vector3(sx * 0.93f, 1.08f, 0.62f), new Vector3(0.12f, 0.1f, 0.06f), black, M.Gloss);
            foreach (var z in new[] { 1.35f, -1.3f })
            {
                k.Cyl(new Vector3(sx * 0.78f, 0.32f, z), 0.32f, 0.22f, tyre, M.Matte, new Basis(Vector3.Forward, Mathf.Pi / 2), seg: 16);
                k.Cyl(new Vector3(sx * 0.895f, 0.32f, z), 0.2f, 0.02f, rim, M.Metal, new Basis(Vector3.Forward, Mathf.Pi / 2), seg: 12);
            }
            // Head and tail lights.
            k.Box(new Vector3(sx * 0.6f, 0.78f, 2.12f), new Vector3(0.36f, 0.12f, 0.02f), new Color(0.95f, 0.95f, 0.9f), M.Gloss);
            k.Box(new Vector3(sx * 0.62f, 0.8f, -2.12f), new Vector3(0.3f, 0.14f, 0.02f), new Color(0.6f, 0.05f, 0.05f), M.Gloss);
        }
        // Push bar (quebra-mato), grille, number plates.
        k.Box(new Vector3(0, 0.55f, 2.2f), new Vector3(1.3f, 0.06f, 0.06f), black, M.Metal);
        k.Box(new Vector3(0, 0.75f, 2.2f), new Vector3(1.3f, 0.06f, 0.06f), black, M.Metal);
        foreach (var sx in new[] { -0.5f, 0.5f }) k.Box(new Vector3(sx, 0.62f, 2.16f), new Vector3(0.06f, 0.4f, 0.12f), black, M.Metal);
        k.Box(new Vector3(0, 0.45f, 2.14f), new Vector3(0.4f, 0.13f, 0.02f), new Color(0.92f, 0.92f, 0.92f));
        k.Box(new Vector3(0, 0.55f, -2.14f), new Vector3(0.4f, 0.13f, 0.02f), new Color(0.92f, 0.92f, 0.92f));
        // Light bar.
        k.Box(new Vector3(0, 1.6f, -0.05f), new Vector3(1.2f, 0.1f, 0.26f), black, M.Gloss);
        k.Box(new Vector3(-0.32f, 1.64f, -0.05f), new Vector3(0.52f, 0.1f, 0.22f), new Color(0.9f, 0.08f, 0.08f), M.Lit);
        k.Box(new Vector3(0.32f, 1.64f, -0.05f), new Vector3(0.52f, 0.1f, 0.22f), new Color(0.1f, 0.25f, 0.95f), M.Lit);
    });

    /// <summary>Two-metre section of a steel fence (gradil): posts and close vertical bars on a low base. Along +X.</summary>
    // ------------------------------------------------------------------ house exterior details (local +Z = away from the wall)

    /// <summary>Iron window grille (grade): flat bars in a frame, standing a few centimetres off the facade.</summary>
    public static Mesh WindowGrille(float w, float h, Color paint, int style) => Get($"grille{w}{h}{paint.ToHtml()}{style}", k =>
    {
        const float b = 0.022f;
        k.Box(new Vector3(0, h / 2, 0), new Vector3(w, b, b), paint, M.Metal);
        k.Box(new Vector3(0, -h / 2, 0), new Vector3(w, b, b), paint, M.Metal);
        k.Box(new Vector3(-w / 2, 0, 0), new Vector3(b, h, b), paint, M.Metal);
        k.Box(new Vector3(w / 2, 0, 0), new Vector3(b, h, b), paint, M.Metal);
        var n = Mathf.Max(3, (int)(w / 0.12f));
        for (var i = 1; i < n; i++) k.Box(new Vector3(-w / 2 + w * i / n, 0, 0), new Vector3(0.014f, h, 0.014f), paint, M.Metal);
        k.Box(new Vector3(0, style == 0 ? 0 : h * 0.18f, 0), new Vector3(w, 0.03f, 0.012f), paint, M.Metal);
        if (style == 1)   // a band of diamonds across the top
            for (var i = 0; i < n; i++)
                k.Box(new Vector3(-w / 2 + w * (i + 0.5f) / n, h * 0.34f, 0), new Vector3(0.055f, 0.055f, 0.01f), paint, M.Metal, new Basis(Vector3.Back, Mathf.Pi / 4));
        foreach (var y in new[] { -h / 2 + 0.06f, h / 2 - 0.06f })
            foreach (var x in new[] { -w / 2 - 0.04f, w / 2 + 0.04f })
                k.Box(new Vector3(x, y, -0.03f), new Vector3(0.07f, 0.02f, 0.05f), paint, M.Metal);   // wall anchors
    });

    /// <summary>Outdoor unit of a split air conditioner on wall brackets, with the copper pipes going into the wall.</summary>
    public static Mesh AcUnit() => Get("acunit", k =>
    {
        var white = new Color(0.86f, 0.86f, 0.83f);
        k.Round(new Vector3(0, 0, 0.2f), new Vector3(0.8f, 0.55f, 0.28f), 0.025f, white, M.Gloss);
        k.Cyl(new Vector3(-0.1f, 0, 0.345f), 0.2f, 0.01f, new Color(0.12f, 0.12f, 0.12f), M.Matte, new Basis(Vector3.Right, Mathf.Pi / 2), 20);
        for (var i = -3; i <= 3; i++) k.Box(new Vector3(-0.1f + i * 0.05f, 0, 0.352f), new Vector3(0.012f, 0.4f, 0.008f), new Color(0.75f, 0.75f, 0.72f), M.Metal);
        k.Box(new Vector3(0.29f, -0.05f, 0.343f), new Vector3(0.13f, 0.32f, 0.008f), new Color(0.78f, 0.78f, 0.75f));          // side vents
        foreach (var x in new[] { -0.3f, 0.3f })
        {
            k.Box(new Vector3(x, -0.3f, 0.2f), new Vector3(0.035f, 0.035f, 0.42f), new Color(0.3f, 0.3f, 0.3f), M.Metal);         // brackets
            k.Box(new Vector3(x, -0.13f, 0.02f), new Vector3(0.035f, 0.36f, 0.035f), new Color(0.3f, 0.3f, 0.3f), M.Metal);
        }
        k.Cyl(new Vector3(0.36f, 0.05f, 0.02f), 0.012f, 0.9f, new Color(0.7f, 0.45f, 0.25f), M.Metal, null, 6);                    // pipes up the wall
        k.Cyl(new Vector3(0.39f, 0.05f, 0.02f), 0.018f, 0.9f, new Color(0.15f, 0.15f, 0.15f), M.Matte, null, 6);                    // insulated
        k.Cyl(new Vector3(-0.35f, -0.55f, 0.06f), 0.008f, 0.5f, new Color(0.9f, 0.9f, 0.9f), M.Matte, null, 6);                     // drain hose
    });

    /// <summary>Botijão: 13 kg LPG cylinder with its regulator and hose.</summary>
    public static Mesh GasCylinder(Color paint) => Get($"gas{paint.ToHtml()}", k =>
    {
        k.Cyl(new Vector3(0, 0.29f, 0), 0.18f, 0.48f, paint, M.Gloss, null, 18);
        k.Ball(new Vector3(0, 0.53f, 0), new Vector3(0.36f, 0.12f, 0.36f), paint, M.Gloss);
        k.Cyl(new Vector3(0, 0.025f, 0), 0.165f, 0.05f, paint.Darkened(0.4f), M.Metal, null, 18);
        k.Cyl(new Vector3(0, 0.6f, 0), 0.05f, 0.08f, paint, M.Metal, null, 12);
        k.Cyl(new Vector3(0, 0.66f, 0), 0.028f, 0.05f, new Color(0.7f, 0.65f, 0.3f), M.Metal, null, 10);
        k.Box(new Vector3(0.06f, 0.68f, 0), new Vector3(0.12f, 0.04f, 0.04f), new Color(0.2f, 0.2f, 0.2f));
        k.Cyl(new Vector3(0.12f, 0.5f, -0.1f), 0.011f, 0.45f, new Color(0.65f, 0.6f, 0.2f), M.Matte, new Basis(Vector3.Right, 0.6f), 6);
    });

    /// <summary>Electricity meter box with a little window over the dial, and the conduit up to the eaves.</summary>
    public static Mesh MeterBox() => Get("meterbox", k =>
    {
        var grey = new Color(0.6f, 0.61f, 0.6f);
        k.Box(new Vector3(0, 0, 0.07f), new Vector3(0.32f, 0.44f, 0.14f), grey, M.Metal);
        k.Box(new Vector3(0, 0.06f, 0.142f), new Vector3(0.14f, 0.14f, 0.006f), new Color(0.15f, 0.18f, 0.2f), M.Glass);
        k.Box(new Vector3(0.12f, -0.12f, 0.145f), new Vector3(0.02f, 0.05f, 0.01f), new Color(0.2f, 0.2f, 0.2f), M.Metal);
        k.Cyl(new Vector3(0, 0.9f, 0.04f), 0.02f, 1.4f, new Color(0.2f, 0.2f, 0.2f), M.Matte, null, 8);
    });

    /// <summary>Satellite dish on a wall bracket, aimed up at the sky.</summary>
    public static Mesh SatelliteDish() => Get("satdish", k =>
    {
        var white = new Color(0.82f, 0.82f, 0.8f);
        var aim = new Basis(Vector3.Right, -0.85f) * new Basis(Vector3.Right, Mathf.Pi / 2);
        k.Cyl(new Vector3(0, 0.1f, 0.35f), 0.32f, 0.04f, white, M.Matte, aim, 24, 0.27f);
        k.Box(new Vector3(0, -0.12f, 0.2f), new Vector3(0.04f, 0.04f, 0.4f), new Color(0.35f, 0.35f, 0.35f), M.Metal);
        k.Box(new Vector3(0, -0.12f, 0.0f), new Vector3(0.12f, 0.2f, 0.02f), new Color(0.35f, 0.35f, 0.35f), M.Metal);
        k.Box(new Vector3(0, 0.0f, 0.62f), new Vector3(0.02f, 0.3f, 0.02f), new Color(0.3f, 0.3f, 0.3f), M.Metal, new Basis(Vector3.Right, 0.85f));
        k.Ball(new Vector3(0, 0.12f, 0.72f), new Vector3(0.07f, 0.06f, 0.09f), new Color(0.2f, 0.2f, 0.2f));
    });

    public static Mesh Railing(Color paint) => Get($"railing{paint.ToHtml()}", k =>
    {
        k.Box(new Vector3(1f, 1.75f, 0), new Vector3(2f, 0.05f, 0.05f), paint, M.Metal);
        k.Box(new Vector3(1f, 0.62f, 0), new Vector3(2f, 0.05f, 0.05f), paint, M.Metal);
        k.Box(new Vector3(0.03f, 0.95f, 0), new Vector3(0.07f, 1.9f, 0.07f), paint, M.Metal);
        for (var x = 0.12f; x < 1.97f; x += 0.12f) k.Box(new Vector3(x, 1.15f, 0), new Vector3(0.022f, 1.2f, 0.022f), paint, M.Metal);
    });

    /// <summary>Framed wall picture/poster, hung flat on a wall (local +Z out of the wall).</summary>
    public static Mesh WallPicture(float w, float h, Color art) => Get($"pic{w}{h}{art.ToHtml()}", k =>
    {
        k.Box(new Vector3(0, 0, 0.01f), new Vector3(w + 0.06f, h + 0.06f, 0.02f), new Color(0.08f, 0.08f, 0.08f), M.Gloss);
        k.Box(new Vector3(0, 0, 0.022f), new Vector3(w, h, 0.005f), art, M.Matte);
        k.Box(new Vector3(0, h * 0.15f, 0.026f), new Vector3(w * 0.7f, h * 0.35f, 0.003f), art.Lightened(0.45f), M.Matte);
        k.Box(new Vector3(0, -h * 0.3f, 0.026f), new Vector3(w * 0.6f, h * 0.06f, 0.003f), art.Darkened(0.5f), M.Matte);
    });

    /// <summary>Row of three linked waiting-room seats (longarina) on a steel beam. Facing +Z.</summary>
    public static Mesh Longarina => Get("longarina", k =>
    {
        var steel = new Color(0.25f, 0.25f, 0.27f);
        var seat = new Color(0.1f, 0.18f, 0.38f);
        k.Box(new Vector3(0, 0.36f, 0), new Vector3(1.75f, 0.05f, 0.06f), steel, M.Metal);
        foreach (var x in new[] { -0.75f, 0.75f }) k.Box(new Vector3(x, 0.18f, 0), new Vector3(0.05f, 0.36f, 0.45f), steel, M.Metal);
        for (var i = -1; i <= 1; i++)
        {
            k.Round(new Vector3(i * 0.56f, 0.44f, 0.02f), new Vector3(0.5f, 0.06f, 0.46f), 0.03f, seat, M.Gloss);
            k.Round(new Vector3(i * 0.56f, 0.72f, -0.2f), new Vector3(0.5f, 0.5f, 0.05f), 0.03f, seat, M.Gloss, new Basis(Vector3.Right, -0.12f));
        }
    });

    /// <summary>Iron gate leaf (portão): frame with vertical bars and a sheet panel at the bottom. Hinge at x = 0, leaf along +X.</summary>
    public static Mesh IronGate(float w, float h, Color paint) => Get($"gate{w}{h}{paint.ToHtml()}", k =>
    {
        k.Box(new Vector3(w / 2, h - 0.03f, 0), new Vector3(w, 0.05f, 0.04f), paint, M.Metal);
        k.Box(new Vector3(w / 2, 0.08f, 0), new Vector3(w, 0.05f, 0.04f), paint, M.Metal);
        k.Box(new Vector3(0.02f, h / 2, 0), new Vector3(0.05f, h, 0.05f), paint, M.Metal);
        k.Box(new Vector3(w - 0.02f, h / 2, 0), new Vector3(0.05f, h, 0.05f), paint, M.Metal);
        k.Box(new Vector3(w / 2, 0.45f, 0), new Vector3(w - 0.06f, 0.7f, 0.015f), paint.Darkened(0.1f), M.Metal);
        for (var x = 0.12f; x < w - 0.08f; x += 0.11f) k.Box(new Vector3(x, h / 2 + 0.35f, 0), new Vector3(0.02f, h - 0.75f, 0.02f), paint, M.Metal);
    });

    /// <summary>Wooden rack of rifles standing upright (gun stall).</summary>
    public static Mesh GunRack => Get("gunrack", k =>
    {
        var wood = new Color(0.35f, 0.24f, 0.15f);
        k.Box(new Vector3(0, 0.1f, 0), new Vector3(1.6f, 0.2f, 0.35f), wood, M.Wood);
        k.Box(new Vector3(0, 1.1f, -0.12f), new Vector3(1.6f, 0.08f, 0.1f), wood, M.Wood);
        for (var i = 0; i < 6; i++)
        {
            var x = -0.65f + i * 0.26f;
            var metal = new Color(0.08f, 0.08f, 0.09f);
            k.Box(new Vector3(x, 0.75f, 0), new Vector3(0.05f, 1.2f, 0.06f), metal, M.Metal);                                    // barrel / receiver
            k.Box(new Vector3(x, 0.35f, 0.02f), new Vector3(0.06f, 0.4f, 0.12f), i % 2 == 0 ? wood : metal, i % 2 == 0 ? M.Wood : M.Metal); // stock
            k.Box(new Vector3(x, 0.8f, 0.06f), new Vector3(0.04f, 0.18f, 0.08f), metal, M.Metal);                                // magazine
        }
    });

    /// <summary>Stacked grain sacks and a crate of tins (supplies stall).</summary>
    public static Mesh Supplies(int seed) => Get($"supplies{seed}", k =>
    {
        var sack = new Color(0.72f, 0.64f, 0.48f);
        for (var i = 0; i < 5; i++)
        {
            var x = (i % 3 - 1) * 0.5f + (i >= 3 ? 0.25f : 0);
            var y = i >= 3 ? 0.42f : 0.15f;
            k.Round(new Vector3(x, y, 0), new Vector3(0.46f, 0.28f, 0.7f), 0.12f, sack.Darkened((i + seed) % 3 * 0.06f), M.Fabric);
        }
        k.Box(new Vector3(1.0f, 0.2f, 0), new Vector3(0.6f, 0.4f, 0.45f), new Color(0.45f, 0.33f, 0.2f), M.Wood);
        for (var i = 0; i < 6; i++)
            k.Cyl(new Vector3(0.82f + i % 3 * 0.17f, 0.46f, -0.08f + i / 3 * 0.16f), 0.06f, 0.11f, Product(i + seed), M.Metal);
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
        // 17 risers of 18.3 cm: up to the first-floor slab (3.11 m above the lobby floor).
        const int steps = 17;
        for (var i = 0; i < steps; i++)
        {
            var y = 0.183f * (i + 0.5f) + 0.09f;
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

    // ------------------------------------------------------------------ home furniture (houses)

    static readonly Color[] Bedding =
    [
        new(0.55f, 0.62f, 0.72f), new(0.72f, 0.6f, 0.5f), new(0.6f, 0.68f, 0.55f), new(0.78f, 0.74f, 0.66f), new(0.62f, 0.45f, 0.5f),
    ];

    /// <summary>Double bed (1.45 × 2.0 m): wooden frame and headboard, mattress, fitted sheet, a blanket folded back
    /// over it, two pillows. Origin at the floor, headboard at -Z.</summary>
    public static Mesh HomeBed(int seed) => Get($"homebed{Math.Abs(seed) % 5}", k =>
    {
        var v = Math.Abs(seed) % 5;
        var wood = v % 2 == 0 ? Oak : DarkWood;
        var blanket = Bedding[v];
        k.Box(new Vector3(0, 0.2f, 0), new Vector3(1.45f, 0.16f, 2.0f), wood, M.Wood);                       // side rails
        foreach (var sx in new[] { -0.69f, 0.69f }) foreach (var sz in new[] { -0.96f, 0.96f })
            k.Box(new Vector3(sx, 0.14f, sz), new Vector3(0.07f, 0.28f, 0.07f), wood.Darkened(0.1f), M.Wood);       // legs
        k.Box(new Vector3(0, 0.62f, -1.0f), new Vector3(1.5f, 1.0f, 0.06f), wood, M.Wood);                      // headboard
        k.Box(new Vector3(0, 1.1f, -1.0f), new Vector3(1.56f, 0.06f, 0.09f), wood.Darkened(0.12f), M.Wood);
        k.Box(new Vector3(0, 0.38f, 0.98f), new Vector3(1.5f, 0.34f, 0.05f), wood, M.Wood);                     // footboard
        // A year unslept in after someone left in a hurry: a yellowed sheet with stains, the blanket dragged half off
        // the side, one pillow on the floor.
        k.Round(new Vector3(0, 0.39f, 0.01f), new Vector3(1.38f, 0.22f, 1.93f), 0.06f, new Color(0.7f, 0.67f, 0.58f), M.Fabric);   // mattress + sheet
        k.Round(new Vector3(0.25f, 0.503f, -0.1f), new Vector3(0.5f, 0.006f, 0.42f), 0.003f, new Color(0.45f, 0.36f, 0.22f), M.Fabric);   // old stain
        k.Round(new Vector3(-0.3f, 0.503f, 0.45f), new Vector3(0.3f, 0.006f, 0.26f), 0.003f, new Color(0.36f, 0.12f, 0.08f), M.Fabric);   // dried blood
        var drag = new Basis(Vector3.Up, 0.35f) * new Basis(Vector3.Forward, -0.32f);
        k.Round(new Vector3(0.38f, 0.44f, 0.4f), new Vector3(1.3f, 0.05f, 1.1f), 0.025f, blanket, M.Fabric, drag);                  // blanket, sliding off
        k.Round(new Vector3(0.98f, 0.12f, 0.55f), new Vector3(0.24f, 0.16f, 0.9f), 0.05f, blanket.Darkened(0.08f), M.Fabric);       // its heap on the floor
        k.Round(new Vector3(-0.36f, 0.57f, -0.72f), new Vector3(0.6f, 0.14f, 0.36f), 0.06f, new Color(0.74f, 0.71f, 0.62f), M.Fabric, new Basis(Vector3.Right, -0.25f));
        k.Round(new Vector3(-1.05f, 0.08f, -0.2f), new Vector3(0.6f, 0.14f, 0.36f), 0.06f, new Color(0.7f, 0.67f, 0.58f), M.Fabric, new Basis(Vector3.Up, 0.7f));   // pillow on the floor
    });

    /// <summary>Plain wooden dining chair (seat at 46 cm, slatted back); faces +Z.</summary>
    public static Mesh DiningChair(int seed) => Get($"dchair{Math.Abs(seed) % 3}", k =>
    {
        var wood = new[] { Oak, DarkWood, new Color(0.62f, 0.48f, 0.32f) }[Math.Abs(seed) % 3];
        k.Box(new Vector3(0, 0.45f, 0), new Vector3(0.44f, 0.035f, 0.42f), wood, M.Wood);
        foreach (var sx in new[] { -0.19f, 0.19f })
        {
            k.Box(new Vector3(sx, 0.22f, 0.18f), new Vector3(0.035f, 0.44f, 0.035f), wood.Darkened(0.08f), M.Wood);
            k.Box(new Vector3(sx, 0.47f, -0.19f), new Vector3(0.035f, 0.94f, 0.035f), wood.Darkened(0.08f), M.Wood);
        }
        k.Box(new Vector3(0, 0.12f, 0), new Vector3(0.36f, 0.02f, 0.02f), wood.Darkened(0.12f), M.Wood);
        foreach (var y in new[] { 0.66f, 0.78f, 0.88f }) k.Box(new Vector3(0, y, -0.19f), new Vector3(0.38f, 0.05f, 0.02f), wood, M.Wood);
    });

    /// <summary>Two-door wardrobe 1.2 × 0.58 × 2.0 m with a drawer row and handles.</summary>
    public static Mesh Wardrobe(int seed) => Get($"wardrobe{Math.Abs(seed) % 3}", k =>
    {
        var wood = new[] { Oak, DarkWood, new Color(0.85f, 0.82f, 0.76f) }[Math.Abs(seed) % 3];
        k.Box(new Vector3(0, 1.0f, 0), new Vector3(1.2f, 2.0f, 0.58f), wood, M.Wood);
        k.Box(new Vector3(0, 2.02f, 0), new Vector3(1.24f, 0.04f, 0.62f), wood.Darkened(0.12f), M.Wood);
        foreach (var sx in new[] { -0.3f, 0.3f })
        {
            if (sx > 0)
            {
                // Rifled through: the right-hand door swung wide open on its hinge, the inside dark and half empty,
                // clothes pulled out onto the floor.
                var hinge = new Vector3(0.59f, 1.2f, 0.29f);
                var open = new Basis(Vector3.Up, -1.9f);
                k.Box(hinge + open * new Vector3(-0.29f, 0, 0.005f), new Vector3(0.58f, 1.5f, 0.02f), wood.Lightened(0.04f), M.Wood, open);
                k.Box(new Vector3(0.3f, 1.2f, 0.27f), new Vector3(0.56f, 1.46f, 0.01f), new Color(0.07f, 0.06f, 0.05f));   // the dark inside
                k.Cyl(new Vector3(0.3f, 1.8f, 0.05f), 0.012f, 0.54f, Chrome, M.Metal, new Basis(Vector3.Forward, Mathf.Pi / 2), 8);   // rail
                k.Round(new Vector3(0.18f, 1.45f, 0.08f), new Vector3(0.06f, 0.65f, 0.4f), 0.03f, new Color(0.32f, 0.36f, 0.45f), M.Fabric);   // one coat left
                foreach (var (cx, cz, c) in new[] { (0.45f, 0.55f, new Color(0.55f, 0.18f, 0.15f)), (0.15f, 0.7f, new Color(0.62f, 0.6f, 0.55f)), (0.6f, 0.85f, new Color(0.2f, 0.22f, 0.2f)) })
                    k.Round(new Vector3(cx, 0.03f, cz), new Vector3(0.42f, 0.05f, 0.32f), 0.02f, Decay.Fade(c), M.Fabric, new Basis(Vector3.Up, cx * 4));
                continue;
            }
            k.Box(new Vector3(sx, 1.2f, 0.292f), new Vector3(0.58f, 1.5f, 0.01f), wood.Lightened(0.04f), M.Wood);
            k.Box(new Vector3(sx * 0.12f, 1.25f, 0.305f), new Vector3(0.02f, 0.18f, 0.025f), Chrome, M.Metal);
            k.Box(new Vector3(sx, 0.25f, 0.292f), new Vector3(0.58f, 0.36f, 0.01f), wood.Lightened(0.02f), M.Wood);
            k.Box(new Vector3(sx, 0.3f, 0.305f), new Vector3(0.14f, 0.02f, 0.025f), Chrome, M.Metal);
        }
        k.Box(new Vector3(0, 0.03f, 0), new Vector3(1.16f, 0.06f, 0.54f), Black);
    });

    /// <summary>Low TV rack (1.4 × 0.42 m) with a flat TV, a receiver box, some books and a remote.</summary>
    public static Mesh TvRack(int seed) => Get($"tvrack{Math.Abs(seed) % 3}", k =>
    {
        var wood = new[] { DarkWood, Oak, new Color(0.2f, 0.2f, 0.21f) }[Math.Abs(seed) % 3];
        k.Box(new Vector3(0, 0.25f, 0), new Vector3(1.4f, 0.5f, 0.42f), wood, M.Wood);
        k.Box(new Vector3(0, 0.27f, 0.205f), new Vector3(1.3f, 0.02f, 0.02f), wood.Darkened(0.25f), M.Wood);
        foreach (var sx in new[] { -0.35f, 0.35f }) k.Box(new Vector3(sx, 0.38f, 0.212f), new Vector3(0.1f, 0.015f, 0.012f), Chrome, M.Metal);
        // The TV on its stand.
        k.Box(new Vector3(0, 0.515f, -0.02f), new Vector3(0.3f, 0.03f, 0.2f), Black, M.Gloss);
        k.Box(new Vector3(0, 0.6f, -0.04f), new Vector3(0.05f, 0.14f, 0.04f), Black, M.Gloss);
        k.Box(new Vector3(0, 0.95f, -0.05f), new Vector3(1.02f, 0.6f, 0.05f), Black, M.Gloss);
        k.Box(new Vector3(0, 0.95f, -0.024f), new Vector3(0.98f, 0.56f, 0.002f), new Color(0.03f, 0.035f, 0.04f), M.Glass);
        // Smashed screen: cracks radiating from where something hit it.
        var hit = new Vector3(-0.18f + seed % 3 * 0.15f, 1.0f, -0.021f);
        for (var j = 0; j < 9; j++)
        {
            var a = j * 0.7f + seed;
            var len = 0.12f + (j * 37 % 5) * 0.05f;
            var dir = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0);
            var mid = hit + dir * len / 2;
            mid = new Vector3(Mathf.Clamp(mid.X, -0.47f, 0.47f), Mathf.Clamp(mid.Y, 0.69f, 1.21f), mid.Z);
            k.Box(mid, new Vector3(len, 0.004f, 0.002f), new Color(0.55f, 0.57f, 0.6f), M.Gloss, new Basis(Vector3.Back, a));
        }
        k.Box(new Vector3(0.5f, 0.54f, 0.08f), new Vector3(0.3f, 0.06f, 0.2f), new Color(0.1f, 0.1f, 0.11f), M.Gloss);   // receiver
        // Books: two still standing, the rest knocked flat or onto the floor.
        for (var i = 0; i < 2; i++) k.Box(new Vector3(-0.6f + i * 0.04f, 0.6f, 0.05f), new Vector3(0.035f, 0.2f + (i % 3) * 0.02f, 0.15f), Decay.Fade(Product(i + seed)), M.Matte);
        k.Box(new Vector3(-0.48f, 0.6f, 0.05f), new Vector3(0.035f, 0.21f, 0.15f), Decay.Fade(Product(2 + seed)), M.Matte, new Basis(Vector3.Back, -0.5f));
        for (var i = 0; i < 2; i++) k.Box(new Vector3(-0.3f, 0.517f + i * 0.036f, 0.06f), new Vector3(0.2f, 0.034f, 0.15f), Decay.Fade(Product(3 + i + seed)), M.Matte, new Basis(Vector3.Up, i * 0.4f));
        k.Box(new Vector3(-0.35f, 0.02f, 0.45f), new Vector3(0.15f, 0.03f, 0.21f), Decay.Fade(Product(6 + seed)), M.Matte, new Basis(Vector3.Up, 0.9f));   // on the floor
        k.Box(new Vector3(-0.15f, 0.012f, 0.55f), new Vector3(0.28f, 0.012f, 0.2f), new Color(0.78f, 0.75f, 0.66f), M.Matte, new Basis(Vector3.Up, -0.4f));   // lying open
        k.Box(new Vector3(-0.2f, 0.51f, 0.14f), new Vector3(0.05f, 0.02f, 0.17f), Black);
    });

    /// <summary>Gas stove (4 burners, oven) 0.55 × 0.6 m.</summary>
    public static Mesh Stove => Get("stove", k =>
    {
        k.Box(new Vector3(0, 0.43f, 0), new Vector3(0.55f, 0.86f, 0.6f), White, M.Gloss);
        k.Box(new Vector3(0, 0.865f, 0), new Vector3(0.55f, 0.012f, 0.6f), Black, M.Gloss);
        foreach (var sx in new[] { -0.13f, 0.13f }) foreach (var sz in new[] { -0.13f, 0.13f })
        {
            k.Cyl(new Vector3(sx, 0.875f, sz), 0.05f, 0.012f, new Color(0.15f, 0.15f, 0.15f), M.Metal, seg: 10);
            k.Box(new Vector3(sx, 0.885f, sz), new Vector3(0.18f, 0.012f, 0.015f), Black, M.Metal);
            k.Box(new Vector3(sx, 0.885f, sz), new Vector3(0.015f, 0.012f, 0.18f), Black, M.Metal);
        }
        k.Box(new Vector3(0, 0.98f, -0.29f), new Vector3(0.55f, 0.22f, 0.02f), White, M.Gloss);               // back splash
        k.Box(new Vector3(0, 0.45f, 0.302f), new Vector3(0.45f, 0.4f, 0.01f), new Color(0.08f, 0.08f, 0.08f), M.Glass);   // oven window
        k.Box(new Vector3(0, 0.71f, 0.32f), new Vector3(0.4f, 0.02f, 0.03f), Chrome, M.Metal);                // handle
        for (var i = 0; i < 5; i++) k.Cyl(new Vector3(-0.2f + i * 0.1f, 0.8f, 0.31f), 0.018f, 0.03f, Black, M.Gloss, new Basis(Vector3.Right, Mathf.Pi / 2), 8);
    });

    static Material? _tiles;

    /// <summary>Glazed white wall / floor tiles (15 cm, grey grout), triplanar.</summary>
    public static Material BathTiles
    {
        get
        {
            if (_tiles is not null) return _tiles;
            var img = Image.CreateEmpty(64, 64, false, Image.Format.Rgb8);
            img.Fill(new Color(0.93f, 0.94f, 0.95f));
            for (var i = 0; i < 64; i++)
            {
                img.SetPixel(i, 0, new Color(0.62f, 0.63f, 0.62f)); img.SetPixel(i, 1, new Color(0.7f, 0.71f, 0.7f));
                img.SetPixel(0, i, new Color(0.62f, 0.63f, 0.62f)); img.SetPixel(1, i, new Color(0.7f, 0.71f, 0.7f));
            }
            img.GenerateMipmaps();
            _tiles = new StandardMaterial3D
            {
                AlbedoTexture = ImageTexture.CreateFromImage(img), Roughness = 0.18f, Uv1Triplanar = true, Uv1Scale = new Vector3(6.6f, 6.6f, 6.6f),
                TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
                AlbedoColor = new Color(0.84f, 0.82f, 0.74f),   // yellowed, with grime in the grout
            };
            Ashkarrow.Core.Decay.Apply((StandardMaterial3D)_tiles);
            return _tiles;
        }
    }

    /// <summary>Blue 1000 L water tank (caixa d'água): tapered ribbed drum, domed lid, an outlet pipe. Origin at its base.</summary>
    public static Mesh RoofTank => Get("rooftank", k =>
    {
        var blue = new Color(0.16f, 0.36f, 0.62f);
        k.Cyl(new Vector3(0, 0.4f, 0), 0.5f, 0.8f, blue, M.Gloss, seg: 20, top: 0.62f);
        foreach (var y in new[] { 0.2f, 0.45f, 0.7f }) k.Cyl(new Vector3(0, y, 0), 0.5f + (y - 0.4f) * 0.15f + 0.012f, 0.04f, blue.Darkened(0.08f), M.Gloss, seg: 20);
        k.Cyl(new Vector3(0, 0.83f, 0), 0.66f, 0.06f, blue.Lightened(0.05f), M.Gloss, seg: 20, top: 0.6f);
        k.Ball(new Vector3(0, 0.86f, 0), new Vector3(1.15f, 0.16f, 1.15f), blue.Lightened(0.05f), M.Gloss);
        k.Cyl(new Vector3(0.5f, 0.12f, 0), 0.03f, 0.3f, new Color(0.85f, 0.85f, 0.82f), M.Matte, new Basis(Vector3.Forward, Mathf.Pi / 2), 8);
    });

    /// <summary>Toilet (bowl, seat, cistern against the wall at -Z). 0.4 × 0.7 m.</summary>
    public static Mesh Toilet => Get("toilet", k =>
    {
        var china = new Color(0.94f, 0.94f, 0.92f);
        k.Cyl(new Vector3(0, 0.2f, 0.05f), 0.15f, 0.4f, china, M.Gloss, seg: 14, top: 0.19f);
        k.Round(new Vector3(0, 0.42f, 0.08f), new Vector3(0.38f, 0.04f, 0.46f), 0.02f, china, M.Gloss);
        k.Round(new Vector3(0, 0.6f, -0.25f), new Vector3(0.42f, 0.38f, 0.17f), 0.03f, china, M.Gloss);
        k.Box(new Vector3(0, 0.8f, -0.25f), new Vector3(0.44f, 0.03f, 0.19f), china, M.Gloss);
        k.Cyl(new Vector3(0, 0.82f, -0.25f), 0.025f, 0.015f, Chrome, M.Metal, seg: 10);
    });

    /// <summary>Pedestal wash basin with a tap and a mirror cabinet above (mirror on the wall at -Z).</summary>
    public static Mesh BathSink => Get("bathsink", k =>
    {
        var china = new Color(0.94f, 0.94f, 0.92f);
        k.Cyl(new Vector3(0, 0.38f, -0.12f), 0.08f, 0.76f, china, M.Gloss, seg: 12, top: 0.06f);
        k.Round(new Vector3(0, 0.82f, -0.04f), new Vector3(0.52f, 0.14f, 0.4f), 0.05f, china, M.Gloss);
        k.Box(new Vector3(0, 0.885f, -0.02f), new Vector3(0.4f, 0.01f, 0.28f), new Color(0.82f, 0.84f, 0.85f), M.Gloss);
        k.Cyl(new Vector3(0, 0.95f, -0.2f), 0.015f, 0.12f, Chrome, M.Metal, seg: 8);
        k.Box(new Vector3(0, 1.0f, -0.15f), new Vector3(0.02f, 0.02f, 0.11f), Chrome, M.Metal);
        k.Box(new Vector3(0, 1.45f, -0.22f), new Vector3(0.5f, 0.62f, 0.12f), White, M.Gloss);
        k.Box(new Vector3(0, 1.45f, -0.158f), new Vector3(0.46f, 0.58f, 0.004f), new Color(0.75f, 0.82f, 0.86f), M.Metal);   // mirror
    });

    /// <summary>Shower corner 0.8 × 0.8 m: tiled tray, drain, a shower head on the wall at -Z and a curtain on a rail.</summary>
    public static Mesh Shower(int seed) => Get($"shower{Math.Abs(seed) % 3}", k =>
    {
        var curtain = new[] { new Color(0.55f, 0.72f, 0.78f), new Color(0.85f, 0.85f, 0.8f), new Color(0.75f, 0.62f, 0.7f) }[Math.Abs(seed) % 3];
        k.Box(new Vector3(0, 0.04f, 0), new Vector3(0.8f, 0.08f, 0.8f), new Color(0.86f, 0.87f, 0.86f), M.Gloss);
        k.Cyl(new Vector3(0, 0.085f, 0), 0.04f, 0.005f, Chrome, M.Metal, seg: 10);
        k.Cyl(new Vector3(0, 1.4f, -0.39f), 0.012f, 0.9f, Chrome, M.Metal, seg: 6);
        k.Box(new Vector3(0, 1.88f, -0.32f), new Vector3(0.02f, 0.02f, 0.16f), Chrome, M.Metal);
        k.Cyl(new Vector3(0, 1.86f, -0.24f), 0.07f, 0.03f, Chrome, M.Metal, seg: 12);
        k.Cyl(new Vector3(0.12f, 1.15f, -0.38f), 0.03f, 0.02f, Chrome, M.Metal, new Basis(Vector3.Right, Mathf.Pi / 2), 10);   // valve
        // Rail along the open sides and a curtain half drawn, in folds.
        k.Box(new Vector3(0, 2.0f, 0.39f), new Vector3(0.8f, 0.02f, 0.02f), Chrome, M.Metal);
        k.Box(new Vector3(-0.39f, 2.0f, 0), new Vector3(0.02f, 0.02f, 0.8f), Chrome, M.Metal);
        for (var i = 0; i < 6; i++)
            k.Box(new Vector3(-0.38f + (i % 2) * 0.03f, 1.1f, -0.3f + i * 0.09f), new Vector3(0.015f, 1.8f, 0.1f), curtain, M.Fabric, new Basis(Vector3.Up, (i % 2 == 0 ? 0.5f : -0.5f)));
    });

    /// <summary>Ceiling fan with a light: hub, downrod, three blades. Hangs from y = 0 down.</summary>
    public static Mesh CeilingFan(int seed) => Get($"fan{Math.Abs(seed) % 2}", k =>
    {
        var blade = Math.Abs(seed) % 2 == 0 ? Oak : White;
        k.Cyl(new Vector3(0, -0.03f, 0), 0.06f, 0.05f, White, M.Gloss, seg: 10);
        k.Cyl(new Vector3(0, -0.15f, 0), 0.012f, 0.22f, White, M.Metal, seg: 6);
        k.Cyl(new Vector3(0, -0.3f, 0), 0.1f, 0.12f, White, M.Gloss, seg: 14);
        k.Ball(new Vector3(0, -0.38f, 0), new Vector3(0.16f, 0.1f, 0.16f), new Color(0.98f, 0.95f, 0.85f), M.Glass);
        for (var i = 0; i < 3; i++)
        {
            var b = new Basis(Vector3.Up, i * Mathf.Tau / 3);
            k.Box(b * new Vector3(0, -0.29f, 0.42f), new Vector3(0.13f, 0.012f, 0.62f), blade, M.Wood, b * new Basis(Vector3.Forward, 0.12f));
        }
    });

    /// <summary>What a house left in a hurry has on the floor: loose papers, a crushed can or two, a bottle on its side,
    /// a dropped rag or shirt, a plastic bag (about 0.9 x 0.9 m, flat on the floor).</summary>
    public static Mesh FloorClutter(int seed) => Get($"clutter{Math.Abs(seed) % 6}", k =>
    {
        var r = new Random(Math.Abs(seed) % 6 * 7919 + 13);
        float F(float a, float b) => a + (float)r.NextDouble() * (b - a);
        Basis Yaw() => new(Vector3.Up, F(0, Mathf.Tau));
        var paper = new[] { new Color(0.66f, 0.63f, 0.55f), new Color(0.6f, 0.56f, 0.46f), new Color(0.7f, 0.68f, 0.63f), new Color(0.52f, 0.5f, 0.44f) };
        for (var i = 0; i < 4 + r.Next(4); i++)
            k.Box(new Vector3(F(-0.45f, 0.45f), 0.002f + i * 0.0015f, F(-0.45f, 0.45f)), new Vector3(F(0.12f, 0.21f), 0.002f, F(0.15f, 0.29f)), paper[r.Next(paper.Length)], M.Matte, Yaw() * new Basis(Vector3.Right, F(-0.06f, 0.06f)));
        // Cans, some flattened, lying on their side.
        var cans = new[] { new Color(0.7f, 0.1f, 0.08f), new Color(0.75f, 0.75f, 0.72f), new Color(0.15f, 0.35f, 0.6f), new Color(0.2f, 0.45f, 0.18f) };
        for (var i = 0; i < 1 + r.Next(3); i++)
            k.Cyl(new Vector3(F(-0.4f, 0.4f), 0.033f, F(-0.4f, 0.4f)), 0.033f, r.Next(3) == 0 ? 0.05f : 0.12f, cans[r.Next(cans.Length)], M.Metal,
                Yaw() * new Basis(Vector3.Right, Mathf.Pi / 2), 10);
        if (r.Next(2) == 0)
        {
            // A glass bottle on its side.
            var glass = r.Next(2) == 0 ? new Color(0.16f, 0.32f, 0.12f) : new Color(0.38f, 0.22f, 0.08f);
            var b = Yaw() * new Basis(Vector3.Right, Mathf.Pi / 2);
            var at = new Vector3(F(-0.35f, 0.35f), 0.038f, F(-0.35f, 0.35f));
            k.Cyl(at, 0.038f, 0.2f, glass, M.Glass, b, 10);
            k.Cyl(at + b * new Vector3(0, 0.14f, 0), 0.014f, 0.08f, glass, M.Glass, b, 8);
        }
        if (r.Next(3) > 0)
        {
            // A rag or a dropped shirt: a few flat, crumpled pieces of cloth.
            var cloth = new[] { new Color(0.32f, 0.36f, 0.45f), new Color(0.55f, 0.18f, 0.15f), new Color(0.62f, 0.6f, 0.55f), new Color(0.2f, 0.22f, 0.2f) }[r.Next(4)];
            var c = new Vector3(F(-0.3f, 0.3f), 0, F(-0.3f, 0.3f));
            for (var i = 0; i < 4; i++)
                k.Round(c + new Vector3(F(-0.15f, 0.15f), 0.012f + i * 0.008f, F(-0.15f, 0.15f)), new Vector3(F(0.18f, 0.32f), 0.025f, F(0.14f, 0.26f)), 0.012f, cloth.Darkened(i * 0.05f), M.Fabric, Yaw());
        }
        if (r.Next(3) == 0)
            k.Round(new Vector3(F(-0.35f, 0.35f), 0.07f, F(-0.35f, 0.35f)), new Vector3(0.26f, 0.14f, 0.22f), 0.06f, new Color(0.88f, 0.88f, 0.86f), M.Gloss, Yaw());   // plastic bag
        if (r.Next(2) == 0)
        {
            // A book face down, splayed open, and another shut beside it.
            var at = new Vector3(F(-0.3f, 0.3f), 0, F(-0.3f, 0.3f));
            var yaw = Yaw();
            var cover = Decay.Fade(Product(r.Next(100)));
            foreach (var side in new[] { -1f, 1f })
                k.Box(at + yaw * new Vector3(side * 0.075f, 0.022f, 0), new Vector3(0.15f, 0.012f, 0.22f), cover, M.Matte, yaw * new Basis(Vector3.Back, side * 0.35f));
            k.Box(at + yaw * new Vector3(0.25f, 0.016f, 0.1f), new Vector3(0.15f, 0.03f, 0.22f), Decay.Fade(Product(r.Next(100))), M.Matte, yaw * new Basis(Vector3.Up, 0.6f));
        }
        if (r.Next(3) == 0)
        {
            // A dropped plate in pieces.
            var at = new Vector3(F(-0.35f, 0.35f), 0.005f, F(-0.35f, 0.35f));
            for (var j = 0; j < 5; j++)
                k.Box(at + new Vector3(F(-0.12f, 0.12f), 0, F(-0.12f, 0.12f)), new Vector3(F(0.04f, 0.09f), 0.008f, F(0.03f, 0.07f)), new Color(0.86f, 0.84f, 0.8f), M.Gloss, Yaw());
        }
    });

    /// <summary>Things on a kitchen worktop: a pot with its lid, a stack of plates, bottles and a jar (about 1 m long).</summary>
    public static Mesh WorktopClutter(int seed) => Get($"worktop{Math.Abs(seed) % 4}", k =>
    {
        var r = new Random(Math.Abs(seed) % 4 * 104729 + 7);
        float F(float a, float b) => a + (float)r.NextDouble() * (b - a);
        var steel = new Color(0.62f, 0.62f, 0.6f);
        var px = F(-0.4f, -0.15f);
        k.Cyl(new Vector3(px, 0.08f, 0), 0.12f, 0.16f, r.Next(2) == 0 ? steel : new Color(0.25f, 0.25f, 0.27f), M.Metal, null, 16);
        k.Cyl(new Vector3(px, 0.165f, 0), 0.125f, 0.012f, steel, M.Metal, null, 16);
        k.Box(new Vector3(px + 0.17f, 0.12f, 0), new Vector3(0.12f, 0.02f, 0.025f), new Color(0.1f, 0.1f, 0.1f), M.Matte);
        for (var i = 0; i < 3 + r.Next(4); i++)
            k.Cyl(new Vector3(0.12f, 0.006f + i * 0.013f, F(-0.02f, 0.02f)), 0.11f, 0.011f, new Color(0.92f, 0.9f, 0.86f), M.Gloss, null, 16);
        var bottles = new[] { new Color(0.16f, 0.32f, 0.12f), new Color(0.75f, 0.7f, 0.45f), new Color(0.5f, 0.12f, 0.1f), new Color(0.85f, 0.85f, 0.85f) };
        for (var i = 0; i < 1 + r.Next(3); i++)
        {
            var at = new Vector3(0.32f + i * 0.09f, 0, F(-0.12f, 0.08f));
            var c = bottles[r.Next(bottles.Length)];
            k.Cyl(at + new Vector3(0, 0.1f, 0), 0.035f, 0.2f, c, i % 2 == 0 ? M.Glass : M.Gloss, null, 10);
            k.Cyl(at + new Vector3(0, 0.23f, 0), 0.014f, 0.06f, c, i % 2 == 0 ? M.Glass : M.Gloss, null, 8);
        }
        k.Cyl(new Vector3(-0.05f, 0.06f, 0.12f), 0.05f, 0.12f, new Color(0.85f, 0.6f, 0.2f), M.Glass, null, 10);   // a jar
        k.Cyl(new Vector3(-0.05f, 0.125f, 0.12f), 0.052f, 0.012f, new Color(0.7f, 0.1f, 0.1f), M.Metal, null, 10);
    });

    /// <summary>Curtains over a window w wide: a rod and two fabric panels drawn to the sides, in folds.</summary>
    public static Mesh Curtains(float w, int seed) => Get($"curtain{w:0.0}{Math.Abs(seed) % 4}", k =>
    {
        var cloth = new[] { new Color(0.82f, 0.78f, 0.66f), new Color(0.6f, 0.68f, 0.75f), new Color(0.72f, 0.55f, 0.45f), new Color(0.88f, 0.88f, 0.84f) }[Math.Abs(seed) % 4];
        k.Cyl(new Vector3(0, 0, 0), 0.012f, w + 0.5f, DarkWood, M.Wood, new Basis(Vector3.Forward, Mathf.Pi / 2), 6);
        foreach (var side in new[] { -1f, 1f })
            for (var i = 0; i < 4; i++)
                k.Box(new Vector3(side * (w / 2 + 0.06f - i * 0.08f), -0.8f, 0.03f + (i % 2) * 0.025f), new Vector3(0.09f, 1.6f, 0.012f), cloth, M.Fabric, new Basis(Vector3.Up, (i % 2 == 0 ? 0.6f : -0.6f)));
    });
}
