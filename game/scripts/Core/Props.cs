using System;
using System.Collections.Generic;
using Godot;

namespace Ashkarrow.Core;

/// <summary>
/// Procedural props for items that have no scanned model: rounded shapes (no hard boxy edges), fabric / metal /
/// plastic materials with fine surface detail, assembled into recognisable objects — a hiking backpack with lid,
/// pockets, straps and bedroll, a fishing rod with reel, tins, bottles, syringes, tools, building materials...
/// Meshes and materials are cached, so hundreds of copies share the same resources.
/// </summary>
public static class Props
{
    static readonly Dictionary<string, Mesh> Meshes = new();
    static readonly Dictionary<string, Material> Mats = new();

    // ------------------------------------------------------------------ materials

    static Texture2D? _weave, _grain, _brushed;

    /// <summary>Fine woven-fabric bumps (as a normal map) for nylon / canvas.</summary>
    static Texture2D Weave => _weave ??= new NoiseTexture2D
    {
        Width = 256, Height = 256, Seamless = true, AsNormalMap = true, BumpStrength = 2.2f,
        Noise = new FastNoiseLite { NoiseType = FastNoiseLite.NoiseTypeEnum.Cellular, Frequency = 0.18f, CellularReturnType = FastNoiseLite.CellularReturnTypeEnum.Distance2Sub },
    };

    static Texture2D Grain => _grain ??= new NoiseTexture2D
    {
        Width = 256, Height = 256, Seamless = true, AsNormalMap = true, BumpStrength = 1.2f,
        Noise = new FastNoiseLite { NoiseType = FastNoiseLite.NoiseTypeEnum.Perlin, Frequency = 0.02f, FractalOctaves = 4 },
    };

    static Texture2D Brushed => _brushed ??= new NoiseTexture2D
    {
        Width = 256, Height = 64, Seamless = true, AsNormalMap = true, BumpStrength = 0.8f,
        Noise = new FastNoiseLite { NoiseType = FastNoiseLite.NoiseTypeEnum.Value, Frequency = 0.25f },
    };

    public static Material Fabric(Color c) => Mat($"fabric{c.ToHtml()}", () => new StandardMaterial3D
    {
        AlbedoColor = c, Roughness = 0.93f, NormalEnabled = true, NormalTexture = Weave, NormalScale = 0.6f,
        Uv1Triplanar = true, Uv1Scale = new Vector3(9, 9, 9), Uv1WorldTriplanar = false,
    });

    public static Material Plastic(Color c, float rough = 0.55f) => Mat($"plastic{c.ToHtml()}{rough}", () => new StandardMaterial3D
    {
        AlbedoColor = c, Roughness = rough, Transparency = c.A < 0.99f ? BaseMaterial3D.TransparencyEnum.Alpha : BaseMaterial3D.TransparencyEnum.Disabled,
        NormalEnabled = true, NormalTexture = Grain, NormalScale = 0.15f, Uv1Triplanar = true, Uv1Scale = new Vector3(4, 4, 4),
    });

    public static Material Metal(Color c, float rough = 0.38f) => Mat($"metal{c.ToHtml()}{rough}", () => new StandardMaterial3D
    {
        AlbedoColor = c, Metallic = 0.9f, Roughness = rough, NormalEnabled = true, NormalTexture = Brushed, NormalScale = 0.25f,
        Uv1Triplanar = true, Uv1Scale = new Vector3(6, 6, 6),
    });

    public static Material Wood(Color c) => Mat($"wood{c.ToHtml()}", () => new StandardMaterial3D
    {
        AlbedoColor = c, Roughness = 0.8f, NormalEnabled = true, NormalTexture = Brushed, NormalScale = 0.7f,
        Uv1Triplanar = true, Uv1Scale = new Vector3(3, 12, 3),
    });

    public static Material Organic(Color c, float rough = 0.6f) => Mat($"org{c.ToHtml()}{rough}", () => new StandardMaterial3D
    {
        AlbedoColor = c, Roughness = rough, NormalEnabled = true, NormalTexture = Grain, NormalScale = 1.4f,
        Uv1Triplanar = true, Uv1Scale = new Vector3(5, 5, 5),
    });

    static Material Mat(string key, Func<Material> make)
    {
        if (!Mats.TryGetValue(key, out var m))
        {
            Mats[key] = m = make();
            if (m is StandardMaterial3D sm)
            {
                sm.AlbedoColor = Decay.Fade(sm.AlbedoColor, 0.25f);   // a year in a ransacked house: dusty, faded
                Decay.Apply(sm);
            }
        }
        return m;
    }

    // ------------------------------------------------------------------ meshes

    /// <summary>
    /// Box with rounded edges and corners (a cube-sphere grid pushed onto the rounded surface), with exact normals.
    /// <paramref name="bulge"/> puffs the faces out a little, like a stuffed bag.
    /// </summary>
    public static Mesh RoundedBox(Vector3 size, float radius, float bulge = 0f, int n = 6)
    {
        var key = $"rb{size}{radius}{bulge}{n}";
        if (Meshes.TryGetValue(key, out var cached)) return cached;
        var half = size / 2;
        radius = Mathf.Min(radius, Mathf.Min(half.X, Mathf.Min(half.Y, half.Z)) - 0.0005f);
        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        Vector3[] normals = [Vector3.Right, Vector3.Left, Vector3.Up, Vector3.Down, Vector3.Back, Vector3.Forward];
        foreach (var f in normals)
        {
            var u = Mathf.Abs(f.Y) > 0.5f ? Vector3.Right : Vector3.Up.Cross(f).Normalized();
            var v = f.Cross(u);
            Vector3 Point(int i, int j, out Vector3 normal)
            {
                var a = i / (float)n * 2 - 1;
                var b = j / (float)n * 2 - 1;
                // Bunch the grid towards the edges so the rounding gets most of the vertices.
                a = Mathf.Sign(a) * Mathf.Pow(Mathf.Abs(a), 0.6f);
                b = Mathf.Sign(b) * Mathf.Pow(Mathf.Abs(b), 0.6f);
                var p = (f + u * a + v * b) * half;
                var inner = new Vector3(Mathf.Clamp(p.X, -half.X + radius, half.X - radius), Mathf.Clamp(p.Y, -half.Y + radius, half.Y - radius), Mathf.Clamp(p.Z, -half.Z + radius, half.Z - radius));
                var dir = p - inner;
                normal = dir.LengthSquared() < 1e-10f ? f : dir.Normalized();
                var pos = inner + normal * radius;
                if (bulge > 0) pos += f * bulge * (1 - a * a) * (1 - b * b) * Mathf.Max(0, normal.Dot(f));
                return pos;
            }
            for (var i = 0; i < n; i++)
                for (var j = 0; j < n; j++)
                {
                    var p00 = Point(i, j, out var n00); var p10 = Point(i + 1, j, out var n10);
                    var p01 = Point(i, j + 1, out var n01); var p11 = Point(i + 1, j + 1, out var n11);
                    void V(Vector3 p, Vector3 nn) { st.SetNormal(nn); st.SetUV(new Vector2(p.Dot(u), p.Dot(v))); st.AddVertex(p); }
                    // Clockwise seen from outside: Godot culls counter-clockwise faces.
                    V(p00, n00); V(p11, n11); V(p10, n10);
                    V(p00, n00); V(p01, n01); V(p11, n11);
                }
        }
        st.GenerateTangents();
        // Keep the CPU-side arrays too: reading a mesh back from the rendering server (SurfaceGetArrays) stalls on
        // the GPU, and done hundreds of times while a world is built it overflowed the main thread's stack.
        var arrays = st.CommitToArrays();
        RbArrays[key] = arrays;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        Meshes[key] = mesh;
        return mesh;
    }

    static readonly Dictionary<string, Godot.Collections.Array> RbArrays = new();

    /// <summary>The vertex arrays of <see cref="RoundedBox"/> (for merging into other meshes without a GPU read-back).</summary>
    public static Godot.Collections.Array RoundedBoxArrays(Vector3 size, float radius, float bulge = 0f, int n = 6)
    {
        RoundedBox(size, radius, bulge, n);
        return RbArrays[$"rb{size}{radius}{bulge}{n}"];
    }

    static Mesh Cyl(float top, float bottom, float h, int seg = 14) => Cached($"cy{top}{bottom}{h}{seg}", () => new CylinderMesh { TopRadius = top, BottomRadius = bottom, Height = h, RadialSegments = seg, Rings = 1 });
    static Mesh Sphere(float r, float h, int seg = 14) => Cached($"sp{r}{h}{seg}", () => new SphereMesh { Radius = r, Height = h, RadialSegments = seg, Rings = seg / 2 });
    static Mesh Torus(float inner, float outer) => Cached($"to{inner}{outer}", () => new TorusMesh { InnerRadius = inner, OuterRadius = outer, Rings = 16, RingSegments = 8 });

    static Mesh Cached(string key, Func<Mesh> make)
    {
        if (!Meshes.TryGetValue(key, out var m)) Meshes[key] = m = make();
        return m;
    }

    static MeshInstance3D Part(Node3D parent, Mesh mesh, Material mat, Vector3 pos, Vector3? rotDeg = null, Vector3? scale = null)
    {
        var mi = new MeshInstance3D { Mesh = mesh, MaterialOverride = mat, Position = pos, RotationDegrees = rotDeg ?? Vector3.Zero, Scale = scale ?? Vector3.One };
        parent.AddChild(mi);
        return mi;
    }

    // ------------------------------------------------------------------ backpack

    /// <summary>
    /// Hiking / military rucksack, centred on its back panel (+Z points away from the wearer's back, +Y up):
    /// stuffed main bag, a drawstring collar under a buckled lid, front pocket, side bottle pockets, compression
    /// straps with buckles, padded shoulder straps, grab handle and a rolled sleeping mat strapped underneath.
    /// </summary>
    /// <summary>Look of each bag: colour, size and whether a sleeping mat is strapped under it.</summary>
    public static (Color Body, float Size, bool Mat) BagLook(string def) => def switch
    {
        "bag_school" => (new Color(0.13f, 0.22f, 0.45f), 0.72f, false),
        "bag_hiking" => (new Color(0.62f, 0.27f, 0.1f), 0.9f, true),
        "bag_expedition" => (new Color(0.45f, 0.38f, 0.26f), 1.18f, true),
        _ => (new Color(0.27f, 0.3f, 0.2f), 1f, true),
    };

    /// <summary>Bag by item id: the waist pouch or one of the rucksacks (scaled and tinted by rarity).</summary>
    public static Node3D Bag(string def, bool worn)
    {
        if (def == "bag_waist") return WaistPack(worn);
        var (body, size, mat) = BagLook(def);
        return Backpack(body, worn, size, mat);
    }

    /// <summary>Pochete: zipped pouch on a webbing belt.</summary>
    public static Node3D WaistPack(bool worn)
    {
        var n = new Node3D { Name = "WaistPack" };
        var body = Fabric(new Color(0.08f, 0.08f, 0.09f));
        var accent = Fabric(new Color(0.7f, 0.2f, 0.12f));
        var webbing = Fabric(new Color(0.09f, 0.09f, 0.08f));
        Part(n, RoundedBox(new Vector3(0.24f, 0.12f, 0.08f), 0.035f, 0.012f), body, new Vector3(0, 0, -0.04f));
        Part(n, RoundedBox(new Vector3(0.2f, 0.012f, 0.084f), 0.004f), accent, new Vector3(0, 0.035f, -0.04f));   // zip line
        Part(n, RoundedBox(new Vector3(0.03f, 0.015f, 0.01f), 0.003f), Plastic(new Color(0.75f, 0.75f, 0.7f), 0.3f), new Vector3(0.06f, 0.035f, -0.085f));
        if (worn)
            foreach (var s in new[] { -1f, 1f })
                Part(n, RoundedBox(new Vector3(0.012f, 0.03f, 0.26f), 0.004f), webbing, new Vector3(s * 0.16f, 0, 0.08f), new Vector3(0, s * 30, 0));
        if (!worn) n.Rotation = new Vector3(-Mathf.Pi / 2, 0, 0);
        return n;
    }

    public static Node3D Backpack(Color body, bool worn, float size = 1f, bool sleepingMat = true)
    {
        var pack = new Node3D { Name = "Pack" };
        var main = Fabric(body);
        var dark = Fabric(body.Darkened(0.45f));
        var webbing = Fabric(new Color(0.07f, 0.07f, 0.065f));
        var buckle = Plastic(new Color(0.05f, 0.05f, 0.05f), 0.4f);
        var mesh = Fabric(new Color(0.12f, 0.12f, 0.12f));
        var mat = Fabric(new Color(0.22f, 0.26f, 0.32f));
        var zip = Metal(new Color(0.55f, 0.55f, 0.5f), 0.3f);

        // Body sits between the shoulder blades and the small of the back, its lid just under the neck.
        Part(pack, RoundedBox(new Vector3(0.27f, 0.44f, 0.035f), 0.015f, 0.008f), mesh, new Vector3(0, -0.07f, 0.02f));           // padded back panel
        Part(pack, RoundedBox(new Vector3(0.29f, 0.45f, 0.19f), 0.075f, 0.03f), main, new Vector3(0, -0.07f, 0.125f));            // main bag, stuffed
        Part(pack, RoundedBox(new Vector3(0.26f, 0.06f, 0.16f), 0.03f, 0.01f), dark, new Vector3(0, 0.16f, 0.12f));              // drawstring collar
        Part(pack, RoundedBox(new Vector3(0.31f, 0.075f, 0.22f), 0.035f, 0.018f), main, new Vector3(0, 0.185f, 0.135f), new Vector3(-8, 0, 0)); // lid
        Part(pack, RoundedBox(new Vector3(0.2f, 0.008f, 0.004f), 0.002f), zip, new Vector3(0, 0.19f, 0.247f), new Vector3(-8, 0, 0));          // lid zip
        Part(pack, RoundedBox(new Vector3(0.22f, 0.2f, 0.06f), 0.03f, 0.012f), main, new Vector3(0, -0.15f, 0.235f));            // front pocket
        Part(pack, RoundedBox(new Vector3(0.2f, 0.006f, 0.004f), 0.002f), zip, new Vector3(0, -0.06f, 0.266f));
        Part(pack, RoundedBox(new Vector3(0.018f, 0.03f, 0.006f), 0.002f), zip, new Vector3(0.07f, -0.075f, 0.268f));             // zip puller
        foreach (var s in new[] { -1f, 1f })
        {
            Part(pack, RoundedBox(new Vector3(0.06f, 0.18f, 0.12f), 0.028f, 0.01f), dark, new Vector3(s * 0.165f, -0.19f, 0.12f));  // side bottle pockets
            Part(pack, RoundedBox(new Vector3(0.022f, 0.01f, 0.2f), 0.004f), webbing, new Vector3(s * 0.075f, 0.205f, 0.14f), new Vector3(-8, 0, 0)); // lid straps
            Part(pack, RoundedBox(new Vector3(0.03f, 0.02f, 0.012f), 0.004f), buckle, new Vector3(s * 0.075f, 0.08f, 0.23f));       // lid buckles
            Part(pack, RoundedBox(new Vector3(0.022f, 0.08f, 0.008f), 0.003f), webbing, new Vector3(s * 0.075f, 0.13f, 0.226f));
            foreach (var y in new[] { 0.02f, -0.14f })                                                                              // side compression straps
            {
                Part(pack, RoundedBox(new Vector3(0.008f, 0.02f, 0.16f), 0.003f), webbing, new Vector3(s * 0.147f, y, 0.13f));
                Part(pack, RoundedBox(new Vector3(0.01f, 0.025f, 0.03f), 0.004f), buckle, new Vector3(s * 0.15f, y, 0.2f));
            }
            Part(pack, Cyl(0.012f, 0.012f, 0.008f, 10), buckle, new Vector3(s * 0.1f, -0.3f, 0.2f), new Vector3(90, 0, 0));          // gear loops
        }
        Part(pack, Torus(0.01f, 0.024f), webbing, new Vector3(0, 0.17f, 0.02f), new Vector3(90, 0, 0), new Vector3(1.5f, 1, 1));   // grab handle
        if (sleepingMat)
        {
            // Rolled sleeping mat under the bag, held by two straps.
            Part(pack, Cyl(0.055f, 0.055f, 0.36f, 18), mat, new Vector3(0, -0.345f, 0.14f), new Vector3(0, 0, 90));
            foreach (var s in new[] { -1f, 1f })
                Part(pack, Torus(0.053f, 0.063f), webbing, new Vector3(s * 0.11f, -0.345f, 0.14f), new Vector3(0, 0, 90));
        }
        // Scaled inside a holder: the wearer's attachment overwrites the holder's transform every pose.
        pack.Scale = Vector3.One * size;
        pack.Position = new Vector3(0, (1 - size) * 0.06f, (size - 1) * 0.1f);
        var holder = new Node3D { Name = "Backpack" };
        holder.AddChild(pack);
        var harness = new Node3D { Name = "Harness" };
        holder.AddChild(harness);
        if (worn)
        {
            // Harness at the wearer's real size (not scaled with the bag): padded straps over the shoulders and down
            // the chest, adjuster webbing back to the bag's bottom corners, a sternum strap and, on big packs, a hip belt.
            foreach (var s in new[] { -1f, 1f })
            {
                Strap(harness, new Vector3(s * 0.085f, 0.13f, 0.03f), new Vector3(s * 0.095f, 0.2f, -0.08f), 0.06f, 0.024f, mesh);
                Strap(harness, new Vector3(s * 0.095f, 0.2f, -0.08f), new Vector3(s * 0.105f, 0.15f, -0.2f), 0.058f, 0.024f, mesh);
                // Down the chest: over the pectorals, then back in under the ribs.
                Strap(harness, new Vector3(s * 0.105f, 0.15f, -0.2f), new Vector3(s * 0.11f, 0.04f, -0.255f), 0.056f, 0.022f, mesh);
                Strap(harness, new Vector3(s * 0.11f, 0.04f, -0.255f), new Vector3(s * 0.125f, -0.08f, -0.235f), 0.054f, 0.022f, mesh);
                Strap(harness, new Vector3(s * 0.125f, -0.08f, -0.235f), new Vector3(s * 0.15f, -0.22f, -0.1f), 0.022f, 0.008f, webbing);
                Strap(harness, new Vector3(s * 0.15f, -0.22f, -0.1f), new Vector3(s * 0.14f, -0.27f, 0.05f), 0.022f, 0.008f, webbing);
                Part(harness, RoundedBox(new Vector3(0.03f, 0.025f, 0.012f), 0.004f), buckle, new Vector3(s * 0.127f, -0.095f, -0.235f), new Vector3(0, 0, s * 10));
            }
            Part(harness, RoundedBox(new Vector3(0.21f, 0.016f, 0.008f), 0.003f), webbing, new Vector3(0, 0.06f, -0.262f));               // sternum strap
            Part(harness, RoundedBox(new Vector3(0.04f, 0.026f, 0.014f), 0.005f), buckle, new Vector3(0, 0.06f, -0.268f));
            if (size >= 0.85f)
            {
                foreach (var s in new[] { -1f, 1f })
                    Strap(harness, new Vector3(s * 0.1f, -0.36f, 0.03f), new Vector3(s * 0.15f, -0.37f, -0.04f), 0.07f, 0.028f, mesh);   // hip-belt wings on the hips
            }
        }
        else
            foreach (var s in new[] { -1f, 1f })
                Part(harness, RoundedBox(new Vector3(0.06f, 0.4f, 0.025f), 0.012f), mesh, new Vector3(s * 0.085f, -0.06f, -0.01f), new Vector3(6, 0, s * -4));
        if (!worn) holder.Rotation = new Vector3(-Mathf.Pi / 2, 0, 0);   // lying on its back panel
        return holder;
    }

    /// <summary>A flat strap (padded or webbing) running from <paramref name="a"/> to <paramref name="b"/>.</summary>
    static void Strap(Node3D parent, Vector3 a, Vector3 b, float width, float thick, Material mat)
    {
        var d = b - a;
        var len = d.Length() + thick;
        var mi = new MeshInstance3D { Mesh = RoundedBox(new Vector3(width, thick, len), Mathf.Min(width, thick) * 0.45f), MaterialOverride = mat };
        parent.AddChild(mi);
        var fwd = d.Normalized();
        var side = new Vector3(Mathf.Sign(a.X + b.X + 1e-4f), 0, 0);
        var up = fwd.Cross(side).Normalized();
        if (up.LengthSquared() < 0.5f) up = Vector3.Up;
        // Local Z along the strap, local Y = the strap's face normal (pointing away from the body), X across it.
        mi.Transform = new Transform3D(new Basis(up.Cross(fwd).Normalized(), up, fwd), (a + b) / 2);
    }

    // ------------------------------------------------------------------ items on the ground

    /// <summary>A recognisable model for an item lying on the floor, or null to fall back to a generic box.</summary>
    public static Node3D? Item(string def)
    {
        var n = new Node3D();
        if (def.StartsWith("att_") && WeaponModels.AccessoryMesh(def) is { } acc)
        {
            // Grips hang below their clamp: lift them so they lie on the floor.
            var low = acc.GetAabb().Position.Y;
            n.AddChild(new MeshInstance3D { Mesh = acc, Position = new Vector3(0, -low, 0), RotationDegrees = new Vector3(0, 30, 0), Scale = Vector3.One * 1.15f });
            return n;
        }
        switch (def)
        {
            case "mil_backpack" or "bag_school" or "bag_hiking" or "bag_expedition" or "bag_waist":
                var bp = Bag(def, worn: false);
                bp.Position = def == "bag_waist" ? new Vector3(0, 0.04f, 0.06f) : new Vector3(0, 0.03f, 0.25f * BagLook(def).Size);
                n.AddChild(bp);
                break;
            case "tool_fishingrod":
                // Rod lying on the ground: tapered blank, cork grip, reel with spool and handle, line guides.
                Part(n, Cyl(0.004f, 0.009f, 1.5f, 8), Plastic(new Color(0.08f, 0.09f, 0.12f), 0.3f), new Vector3(0, 0.012f, -0.6f), new Vector3(90, 0, 0));
                Part(n, Cyl(0.014f, 0.016f, 0.32f, 10), Organic(new Color(0.66f, 0.5f, 0.33f), 0.9f), new Vector3(0, 0.016f, 0.3f), new Vector3(90, 0, 0));
                Part(n, Cyl(0.03f, 0.03f, 0.035f, 16), Metal(new Color(0.55f, 0.56f, 0.6f)), new Vector3(0, 0.035f, 0.18f), new Vector3(0, 0, 90));
                Part(n, Cyl(0.022f, 0.026f, 0.04f, 16), Plastic(new Color(0.12f, 0.12f, 0.13f)), new Vector3(0.025f, 0.035f, 0.18f), new Vector3(0, 0, 90));
                Part(n, RoundedBox(new Vector3(0.004f, 0.05f, 0.006f), 0.002f), Metal(new Color(0.5f, 0.5f, 0.52f)), new Vector3(0.045f, 0.045f, 0.18f));
                for (var i = 0; i < 4; i++)
                    Part(n, Torus(0.003f, 0.006f + i * -0.0008f), Metal(new Color(0.6f, 0.6f, 0.62f)), new Vector3(0, 0.022f, 0.05f - i * 0.33f), new Vector3(90, 0, 0));
                break;
            case "tool_hammer":
                Part(n, Cyl(0.013f, 0.015f, 0.32f, 10), Wood(new Color(0.55f, 0.37f, 0.2f)), new Vector3(0, 0.016f, 0.02f), new Vector3(90, 0, 0));
                Part(n, RoundedBox(new Vector3(0.12f, 0.032f, 0.032f), 0.008f), Metal(new Color(0.3f, 0.31f, 0.33f), 0.45f), new Vector3(0.02f, 0.02f, -0.15f));
                Part(n, RoundedBox(new Vector3(0.05f, 0.01f, 0.028f), 0.004f), Metal(new Color(0.3f, 0.31f, 0.33f), 0.45f), new Vector3(-0.07f, 0.02f, -0.15f), new Vector3(0, 0, 10));
                break;
            case "tool_wrench":
                Part(n, RoundedBox(new Vector3(0.026f, 0.008f, 0.24f), 0.004f), Metal(new Color(0.7f, 0.71f, 0.73f), 0.25f), new Vector3(0, 0.004f, 0));
                Part(n, Torus(0.012f, 0.024f), Metal(new Color(0.7f, 0.71f, 0.73f), 0.25f), new Vector3(0, 0.005f, 0.13f));
                Part(n, RoundedBox(new Vector3(0.05f, 0.01f, 0.035f), 0.004f), Metal(new Color(0.7f, 0.71f, 0.73f), 0.25f), new Vector3(0, 0.005f, -0.13f));
                break;
            case "tool_lockpick":
                Part(n, RoundedBox(new Vector3(0.12f, 0.022f, 0.07f), 0.01f, 0.004f), Organic(new Color(0.25f, 0.15f, 0.09f), 0.7f), new Vector3(0, 0.011f, 0));
                Part(n, RoundedBox(new Vector3(0.004f, 0.002f, 0.09f), 0.001f), Metal(new Color(0.75f, 0.75f, 0.78f)), new Vector3(0.02f, 0.024f, 0.02f), new Vector3(0, 12, 0));
                break;
            case "veh_battery":
                Part(n, RoundedBox(new Vector3(0.26f, 0.18f, 0.17f), 0.012f), Plastic(new Color(0.07f, 0.07f, 0.08f), 0.5f), new Vector3(0, 0.09f, 0));
                Part(n, RoundedBox(new Vector3(0.24f, 0.012f, 0.15f), 0.005f), Plastic(new Color(0.16f, 0.16f, 0.18f), 0.5f), new Vector3(0, 0.185f, 0));
                Part(n, Cyl(0.012f, 0.014f, 0.025f), Plastic(new Color(0.75f, 0.1f, 0.08f)), new Vector3(0.09f, 0.2f, 0.05f));
                Part(n, Cyl(0.012f, 0.014f, 0.025f), Plastic(new Color(0.12f, 0.12f, 0.12f)), new Vector3(-0.09f, 0.2f, 0.05f));
                break;
            case "veh_repairkit":
                // Red steel tool case with a handle and latches, a wrench strapped on the lid.
                Part(n, RoundedBox(new Vector3(0.42f, 0.16f, 0.22f), 0.012f), Metal(new Color(0.62f, 0.07f, 0.05f), 0.4f), new Vector3(0, 0.08f, 0));
                Part(n, RoundedBox(new Vector3(0.43f, 0.012f, 0.225f), 0.004f), Metal(new Color(0.12f, 0.12f, 0.13f), 0.4f), new Vector3(0, 0.12f, 0));
                Part(n, RoundedBox(new Vector3(0.16f, 0.025f, 0.025f), 0.01f), Plastic(new Color(0.05f, 0.05f, 0.05f), 0.5f), new Vector3(0, 0.185f, 0));
                Part(n, RoundedBox(new Vector3(0.03f, 0.04f, 0.012f), 0.003f), Metal(new Color(0.75f, 0.75f, 0.77f), 0.25f), new Vector3(-0.13f, 0.12f, 0.112f));
                Part(n, RoundedBox(new Vector3(0.03f, 0.04f, 0.012f), 0.003f), Metal(new Color(0.75f, 0.75f, 0.77f), 0.25f), new Vector3(0.13f, 0.12f, 0.112f));
                Part(n, RoundedBox(new Vector3(0.24f, 0.006f, 0.026f), 0.003f), Metal(new Color(0.78f, 0.79f, 0.8f), 0.2f), new Vector3(0.02f, 0.164f, 0.06f), new Vector3(0, 8, 0));
                break;
            case "veh_sparkplug":
                Part(n, Cyl(0.008f, 0.01f, 0.05f), Plastic(new Color(0.92f, 0.92f, 0.9f), 0.3f), new Vector3(0, 0.012f, -0.03f), new Vector3(90, 0, 0));
                Part(n, Cyl(0.013f, 0.013f, 0.018f, 6), Metal(new Color(0.65f, 0.66f, 0.68f)), new Vector3(0, 0.013f, 0.0f), new Vector3(90, 0, 0));
                Part(n, Cyl(0.007f, 0.007f, 0.025f), Metal(new Color(0.55f, 0.55f, 0.56f)), new Vector3(0, 0.012f, 0.02f), new Vector3(90, 0, 0));
                break;
            case "key_vehicle":
                Part(n, RoundedBox(new Vector3(0.035f, 0.012f, 0.04f), 0.008f), Plastic(new Color(0.06f, 0.06f, 0.06f), 0.4f), new Vector3(0, 0.006f, 0.02f));
                Part(n, RoundedBox(new Vector3(0.012f, 0.003f, 0.05f), 0.001f), Metal(new Color(0.8f, 0.78f, 0.72f), 0.25f), new Vector3(0, 0.004f, -0.025f));
                Part(n, Torus(0.008f, 0.012f), Metal(new Color(0.7f, 0.7f, 0.72f)), new Vector3(0, 0.003f, 0.05f));
                break;
            case "food_beans":
                Part(n, Cyl(0.038f, 0.038f, 0.105f, 18), Metal(new Color(0.75f, 0.75f, 0.77f), 0.3f), new Vector3(0, 0.0525f, 0));
                Part(n, Cyl(0.0385f, 0.0385f, 0.07f, 18), Plastic(new Color(0.75f, 0.22f, 0.12f), 0.6f), new Vector3(0, 0.05f, 0));
                break;
            case "drink_water":
                Part(n, Cyl(0.032f, 0.034f, 0.2f, 16), Plastic(new Color(0.65f, 0.82f, 0.95f, 0.55f), 0.1f), new Vector3(0, 0.034f, 0), new Vector3(90, 0, 0));
                Part(n, Cyl(0.0342f, 0.0342f, 0.06f, 16), Plastic(new Color(0.15f, 0.45f, 0.8f), 0.5f), new Vector3(0, 0.034f, 0.01f), new Vector3(90, 0, 0));
                Part(n, Cyl(0.014f, 0.032f, 0.03f, 16), Plastic(new Color(0.65f, 0.82f, 0.95f, 0.55f), 0.1f), new Vector3(0, 0.034f, -0.115f), new Vector3(-90, 0, 0));
                Part(n, Cyl(0.014f, 0.014f, 0.02f, 12), Plastic(new Color(0.1f, 0.35f, 0.75f), 0.4f), new Vector3(0, 0.034f, -0.14f), new Vector3(90, 0, 0));
                break;
            case "food_mre":
                Part(n, RoundedBox(new Vector3(0.16f, 0.035f, 0.26f), 0.015f, 0.01f), Plastic(new Color(0.46f, 0.38f, 0.26f), 0.85f), new Vector3(0, 0.02f, 0));
                Part(n, RoundedBox(new Vector3(0.1f, 0.003f, 0.06f), 0.001f), Plastic(new Color(0.12f, 0.1f, 0.08f), 0.9f), new Vector3(0, 0.041f, 0.04f));
                break;
            case "food_raw_meat" or "food_cooked_meat":
                var raw = def == "food_raw_meat";
                Part(n, RoundedBox(new Vector3(0.16f, 0.04f, 0.12f), 0.02f, 0.012f), Organic(raw ? new Color(0.62f, 0.14f, 0.13f) : new Color(0.36f, 0.2f, 0.1f), raw ? 0.35f : 0.7f), new Vector3(0, 0.022f, 0), new Vector3(0, 0, 4), new Vector3(1, 1, 1));
                Part(n, RoundedBox(new Vector3(0.05f, 0.042f, 0.11f), 0.018f), Organic(raw ? new Color(0.92f, 0.85f, 0.78f) : new Color(0.55f, 0.36f, 0.18f), 0.5f), new Vector3(0.07f, 0.022f, 0));
                break;
            case "food_fish":
                Part(n, Sphere(0.045f, 0.09f, 14), Organic(new Color(0.62f, 0.66f, 0.68f), 0.3f), new Vector3(0, 0.035f, 0), null, new Vector3(0.7f, 0.75f, 3.2f));
                Part(n, RoundedBox(new Vector3(0.008f, 0.07f, 0.06f), 0.003f), Organic(new Color(0.5f, 0.54f, 0.56f), 0.4f), new Vector3(0, 0.035f, 0.17f), new Vector3(-35, 0, 0));
                break;
            case "med_bandage":
                Part(n, Cyl(0.03f, 0.03f, 0.07f, 16), Fabric(new Color(0.93f, 0.92f, 0.88f)), new Vector3(0, 0.03f, 0), new Vector3(0, 0, 90));
                Part(n, RoundedBox(new Vector3(0.002f, 0.06f, 0.08f), 0.001f), Fabric(new Color(0.93f, 0.92f, 0.88f)), new Vector3(0.0f, 0.001f, 0.06f), new Vector3(0, 0, 90));
                break;
            case "med_antibiotics":
                Part(n, Cyl(0.022f, 0.022f, 0.07f, 14), Plastic(new Color(0.85f, 0.45f, 0.1f, 0.8f), 0.2f), new Vector3(0, 0.035f, 0));
                Part(n, Cyl(0.024f, 0.024f, 0.018f, 14), Plastic(new Color(0.95f, 0.95f, 0.95f), 0.4f), new Vector3(0, 0.079f, 0));
                Part(n, Cyl(0.0225f, 0.0225f, 0.035f, 14), Plastic(new Color(0.96f, 0.96f, 0.94f), 0.7f), new Vector3(0, 0.035f, 0));
                break;
            case "med_dipirona":
                // Pharmacy box of tablets with a blister strip beside it.
                Part(n, RoundedBox(new Vector3(0.09f, 0.025f, 0.05f), 0.002f), Plastic(new Color(0.95f, 0.95f, 0.97f), 0.6f), new Vector3(0, 0.0125f, 0));
                Part(n, RoundedBox(new Vector3(0.092f, 0.026f, 0.012f), 0.001f), Plastic(new Color(0.1f, 0.35f, 0.75f), 0.5f), new Vector3(0, 0.0125f, 0.012f));
                Part(n, RoundedBox(new Vector3(0.03f, 0.0262f, 0.0122f), 0.001f), Plastic(new Color(0.85f, 0.12f, 0.12f), 0.5f), new Vector3(0.028f, 0.0125f, -0.012f));
                Part(n, RoundedBox(new Vector3(0.08f, 0.004f, 0.035f), 0.001f), Metal(new Color(0.82f, 0.83f, 0.85f)), new Vector3(0.0f, 0.002f, 0.05f));
                for (var i = 0; i < 4; i++)
                    for (var j = 0; j < 2; j++)
                        Part(n, Sphere(0.0055f, 0.006f, 8), Plastic(new Color(0.97f, 0.97f, 0.97f, 0.8f), 0.2f), new Vector3(-0.027f + i * 0.018f, 0.005f, 0.042f + j * 0.016f));
                break;
            case "med_morphine":
                Part(n, Cyl(0.008f, 0.008f, 0.09f, 10), Plastic(new Color(0.9f, 0.92f, 0.95f, 0.6f), 0.1f), new Vector3(0, 0.009f, 0), new Vector3(90, 0, 0));
                Part(n, Cyl(0.0015f, 0.0015f, 0.03f, 6), Metal(new Color(0.8f, 0.8f, 0.82f)), new Vector3(0, 0.009f, -0.06f), new Vector3(90, 0, 0));
                Part(n, Cyl(0.012f, 0.012f, 0.004f, 10), Plastic(new Color(0.9f, 0.9f, 0.9f)), new Vector3(0, 0.009f, 0.047f), new Vector3(90, 0, 0));
                Part(n, Cyl(0.0035f, 0.0035f, 0.04f, 8), Plastic(new Color(0.9f, 0.9f, 0.9f)), new Vector3(0, 0.009f, 0.065f), new Vector3(90, 0, 0));
                break;
            case "med_bloodbag":
                Part(n, RoundedBox(new Vector3(0.13f, 0.025f, 0.19f), 0.012f, 0.012f), Plastic(new Color(0.48f, 0.03f, 0.05f, 0.92f), 0.12f), new Vector3(0, 0.014f, 0));
                Part(n, Cyl(0.003f, 0.003f, 0.15f, 6), Plastic(new Color(0.55f, 0.05f, 0.06f, 0.9f), 0.2f), new Vector3(0.03f, 0.004f, -0.16f), new Vector3(90, 20, 0));
                break;
            case "med_splint":
                foreach (var s in new[] { -1f, 1f })
                    Part(n, RoundedBox(new Vector3(0.04f, 0.012f, 0.36f), 0.004f), Wood(new Color(0.72f, 0.58f, 0.38f)), new Vector3(s * 0.028f, 0.006f, 0));
                Part(n, Cyl(0.024f, 0.024f, 0.1f, 12), Fabric(new Color(0.9f, 0.88f, 0.84f)), new Vector3(0, 0.024f, 0.05f), new Vector3(0, 0, 90));
                break;
            case "exp_grenade":
                Part(n, Sphere(0.034f, 0.08f, 14), Metal(new Color(0.25f, 0.29f, 0.19f), 0.7f), new Vector3(0, 0.035f, 0), new Vector3(0, 0, 90));
                Part(n, Cyl(0.012f, 0.014f, 0.025f), Metal(new Color(0.45f, 0.45f, 0.44f)), new Vector3(0.05f, 0.035f, 0), new Vector3(0, 0, 90));
                Part(n, RoundedBox(new Vector3(0.06f, 0.004f, 0.014f), 0.002f), Metal(new Color(0.45f, 0.45f, 0.44f)), new Vector3(0.03f, 0.068f, 0));
                Part(n, Torus(0.009f, 0.013f), Metal(new Color(0.7f, 0.7f, 0.7f)), new Vector3(0.07f, 0.05f, 0.015f), new Vector3(90, 0, 0));
                break;
            case "exp_c4":
                Part(n, RoundedBox(new Vector3(0.2f, 0.05f, 0.11f), 0.008f), Organic(new Color(0.78f, 0.74f, 0.62f), 0.8f), new Vector3(0, 0.025f, 0));
                Part(n, RoundedBox(new Vector3(0.06f, 0.025f, 0.04f), 0.004f), Plastic(new Color(0.1f, 0.1f, 0.1f)), new Vector3(0.03f, 0.06f, 0));
                Part(n, Cyl(0.0025f, 0.0025f, 0.14f, 6), Plastic(new Color(0.8f, 0.1f, 0.1f)), new Vector3(-0.02f, 0.055f, 0.0f), new Vector3(0, 0, 80));
                Part(n, Cyl(0.0025f, 0.0025f, 0.14f, 6), Plastic(new Color(0.1f, 0.25f, 0.8f)), new Vector3(-0.02f, 0.055f, 0.01f), new Vector3(0, 0, 76));
                break;
            case "mat_wood":
                for (var i = 0; i < 3; i++)
                    Part(n, RoundedBox(new Vector3(0.12f, 0.025f, 0.9f), 0.004f), Wood(new Color(0.68f, 0.52f, 0.32f).Darkened(i * 0.06f)), new Vector3((i - 1) * 0.125f, 0.0125f + (i == 1 ? 0.026f : 0), (i - 1) * 0.04f));
                break;
            case "mat_metal":
                for (var i = 0; i < 3; i++)
                    Part(n, RoundedBox(new Vector3(0.4f, 0.004f, 0.3f), 0.0015f), Metal(new Color(0.55f, 0.56f, 0.58f), 0.55f), new Vector3(i * 0.01f, 0.002f + i * 0.005f, i * 0.015f), new Vector3(0, i * 7, 0));
                break;
            case "mat_steel":
                for (var i = 0; i < 5; i++)
                    Part(n, Cyl(0.007f, 0.007f, 0.9f, 8), Metal(new Color(0.35f, 0.26f, 0.2f), 0.75f), new Vector3((i - 2) * 0.016f, 0.007f + (i % 2) * 0.012f, 0), new Vector3(90, 0, 0));
                Part(n, Torus(0.03f, 0.036f), Metal(new Color(0.3f, 0.3f, 0.3f), 0.6f), new Vector3(0, 0.012f, 0.25f), new Vector3(90, 0, 0), new Vector3(1.6f, 1, 1));
                break;
            case "mat_nails":
                Part(n, RoundedBox(new Vector3(0.1f, 0.06f, 0.07f), 0.004f), Plastic(new Color(0.62f, 0.48f, 0.3f), 0.95f), new Vector3(0, 0.03f, 0));
                Part(n, RoundedBox(new Vector3(0.06f, 0.002f, 0.04f), 0.001f), Plastic(new Color(0.85f, 0.2f, 0.12f), 0.9f), new Vector3(0, 0.061f, 0));
                break;
            case "mat_concrete":
                Part(n, RoundedBox(new Vector3(0.38f, 0.1f, 0.55f), 0.04f, 0.03f), Fabric(new Color(0.78f, 0.76f, 0.7f)), new Vector3(0, 0.05f, 0));
                Part(n, RoundedBox(new Vector3(0.26f, 0.003f, 0.2f), 0.001f), Plastic(new Color(0.2f, 0.35f, 0.65f), 0.9f), new Vector3(0, 0.11f, 0.05f));
                break;
            case "rare_bunker_card":
                Part(n, RoundedBox(new Vector3(0.054f, 0.002f, 0.086f), 0.001f), Plastic(new Color(0.85f, 0.85f, 0.82f), 0.4f), new Vector3(0, 0.001f, 0));
                Part(n, RoundedBox(new Vector3(0.054f, 0.0005f, 0.02f), 0.0002f), Plastic(new Color(0.75f, 0.15f, 0.1f), 0.4f), new Vector3(0, 0.0022f, -0.03f));
                Part(n, RoundedBox(new Vector3(0.012f, 0.0005f, 0.01f), 0.0002f), Metal(new Color(0.85f, 0.7f, 0.3f), 0.3f), new Vector3(-0.012f, 0.0022f, 0.01f));
                break;
            case "rare_nvg":
                foreach (var s in new[] { -1f, 1f })
                {
                    Part(n, Cyl(0.022f, 0.025f, 0.1f, 14), Plastic(new Color(0.12f, 0.13f, 0.11f), 0.6f), new Vector3(s * 0.032f, 0.026f, 0), new Vector3(90, 0, 0));
                    Part(n, Cyl(0.017f, 0.017f, 0.002f, 14), Plastic(new Color(0.1f, 0.35f, 0.2f, 0.8f), 0.05f), new Vector3(s * 0.032f, 0.026f, -0.051f), new Vector3(90, 0, 0));
                }
                Part(n, RoundedBox(new Vector3(0.05f, 0.03f, 0.05f), 0.01f), Plastic(new Color(0.12f, 0.13f, 0.11f), 0.6f), new Vector3(0, 0.045f, 0.01f));
                break;
            case "mil_helmet":
                Part(n, Cached("helmet", () => new SphereMesh { Radius = 0.15f, Height = 0.15f, IsHemisphere = true, RadialSegments = 18, Rings = 8 }), Fabric(new Color(0.3f, 0.33f, 0.22f)), Vector3.Zero, null, new Vector3(1, 1.1f, 1.12f));
                Part(n, Torus(0.145f, 0.16f), Fabric(new Color(0.25f, 0.28f, 0.18f)), new Vector3(0, 0.004f, 0), null, new Vector3(1, 0.4f, 1.12f));
                break;
            case "mil_vest_l3":
                Part(n, RoundedBox(new Vector3(0.36f, 0.05f, 0.42f), 0.02f, 0.008f), Fabric(new Color(0.3f, 0.32f, 0.22f)), new Vector3(0, 0.025f, 0));
                for (var i = 0; i < 3; i++)
                    Part(n, RoundedBox(new Vector3(0.08f, 0.04f, 0.13f), 0.012f, 0.004f), Fabric(new Color(0.26f, 0.28f, 0.19f)), new Vector3((i - 1) * 0.1f, 0.06f, 0.1f));
                break;
            default:
                if (def.StartsWith("cloth_")) { Folded(n, def); break; }
                if (def.StartsWith("ammo_")) { Ammo(n, def); break; }
                n.Free();
                return null;
        }
        return n;
    }

    /// <summary>Folded clothing: a soft stack with a fold line, or a pair of shoes / a beanie / gloves.</summary>
    static void Folded(Node3D n, string def)
    {
        var c = World.GroundItems.ClothColor(def);
        var cloth = Fabric(c);
        switch (def)
        {
            case "cloth_boots" or "cloth_sneakers":
                var sole = Plastic(def == "cloth_boots" ? new Color(0.08f, 0.07f, 0.06f) : new Color(0.92f, 0.92f, 0.9f), 0.8f);
                foreach (var s in new[] { -1f, 1f })
                {
                    Part(n, RoundedBox(new Vector3(0.1f, 0.025f, 0.28f), 0.012f), sole, new Vector3(s * 0.065f, 0.0125f, 0));
                    Part(n, RoundedBox(new Vector3(0.095f, 0.08f, 0.24f), 0.04f, 0.01f), cloth, new Vector3(s * 0.065f, 0.06f, 0.01f));
                    if (def == "cloth_boots") Part(n, RoundedBox(new Vector3(0.09f, 0.12f, 0.1f), 0.035f), cloth, new Vector3(s * 0.065f, 0.13f, 0.08f));
                }
                break;
            case "cloth_beanie":
                Part(n, Sphere(0.1f, 0.13f, 16), cloth, new Vector3(0, 0.03f, 0), null, new Vector3(1, 0.55f, 1));
                Part(n, Torus(0.085f, 0.105f), cloth, new Vector3(0, 0.012f, 0));
                break;
            case "cloth_cap":
                Part(n, Sphere(0.09f, 0.1f, 16), cloth, new Vector3(0, 0.02f, 0), null, new Vector3(1, 0.7f, 1.05f));
                Part(n, RoundedBox(new Vector3(0.15f, 0.008f, 0.09f), 0.004f), cloth, new Vector3(0, 0.006f, -0.11f));
                break;
            case "cloth_gloves":
                foreach (var s in new[] { -1f, 1f })
                    Part(n, RoundedBox(new Vector3(0.09f, 0.025f, 0.2f), 0.012f, 0.006f), cloth, new Vector3(s * 0.05f, 0.012f + (s > 0 ? 0.02f : 0), 0), new Vector3(0, s * 12, 0));
                break;
            case "cloth_jeans" or "cloth_cargo":
                // Trousers dropped flat: waistband, two legs a little apart, creased; cargo pockets on the thighs.
                var seam = Fabric(c.Darkened(0.25f));
                Part(n, RoundedBox(new Vector3(0.4f, 0.03f, 0.07f), 0.012f, 0.004f), cloth, new Vector3(0, 0.015f, -0.36f));
                Part(n, RoundedBox(new Vector3(0.36f, 0.025f, 0.2f), 0.012f, 0.006f), cloth, new Vector3(0, 0.0125f, -0.23f));
                foreach (var s in new[] { -1f, 1f })
                {
                    Part(n, RoundedBox(new Vector3(0.17f, 0.022f, 0.66f), 0.01f, 0.006f), cloth, new Vector3(s * 0.1f, 0.011f, 0.17f), new Vector3(0, -s * 4, 0));
                    Part(n, RoundedBox(new Vector3(0.004f, 0.003f, 0.62f), 0.001f), seam, new Vector3(s * 0.1f + s * 0.07f, 0.0235f, 0.17f), new Vector3(0, -s * 4, 0));
                    if (def == "cloth_cargo") Part(n, RoundedBox(new Vector3(0.11f, 0.014f, 0.15f), 0.006f, 0.004f), Fabric(c.Darkened(0.08f)), new Vector3(s * 0.12f, 0.028f, 0.02f), new Vector3(0, -s * 4, 0));
                }
                Part(n, RoundedBox(new Vector3(0.012f, 0.004f, 0.012f), 0.002f), Metal(new Color(0.7f, 0.6f, 0.35f)), new Vector3(0, 0.033f, -0.36f));
                break;
            default:
                // Tops dropped flat: body, sleeves out to the sides (long ones for jackets), collar; a hood, zip or
                // checks where the garment has them.
                var longSleeve = def is "cloth_hoodie" or "cloth_parka" or "cloth_raincoat" or "cloth_jacket_leather" or "cloth_flannel";
                var bulk = def is "cloth_parka" ? 0.05f : def is "cloth_hoodie" or "cloth_jacket_leather" or "cloth_raincoat" ? 0.035f : 0.018f;
                var mat = def == "cloth_jacket_leather" ? Organic(c, 0.55f) : def == "cloth_raincoat" ? Plastic(c, 0.4f) : cloth;
                var body = new Vector3(def == "cloth_parka" ? 0.5f : 0.44f, bulk, def is "cloth_parka" or "cloth_raincoat" ? 0.7f : 0.56f);
                Part(n, RoundedBox(body, Mathf.Min(0.03f, bulk * 0.6f), bulk * 0.4f), mat, new Vector3(0, bulk / 2, 0.02f));
                foreach (var s in new[] { -1f, 1f })
                {
                    if (longSleeve)
                        Part(n, RoundedBox(new Vector3(0.12f, bulk * 0.9f, 0.52f), Mathf.Min(0.025f, bulk * 0.45f), bulk * 0.3f), mat,
                            new Vector3(s * (body.X / 2 + 0.07f), bulk * 0.45f, -body.Z / 2 + 0.3f), new Vector3(0, s * 14, 0));
                    else
                        Part(n, RoundedBox(new Vector3(0.15f, bulk, 0.14f), 0.01f, 0.004f), mat,
                            new Vector3(s * (body.X / 2 + 0.05f), bulk / 2, -body.Z / 2 + 0.1f), new Vector3(0, -s * 35, 0));
                }
                Part(n, Torus(0.055f, 0.075f), Fabric(c.Darkened(0.2f)), new Vector3(0, bulk + 0.002f, -body.Z / 2 + 0.04f), null, new Vector3(1, 0.4f, 0.8f));
                if (def is "cloth_hoodie" or "cloth_parka" or "cloth_raincoat")
                    Part(n, Sphere(0.13f, 0.1f, 14), mat, new Vector3(0, bulk * 0.6f, -body.Z / 2 - 0.06f), null, new Vector3(1.1f, 0.35f, 0.9f));
                if (def is "cloth_jacket_leather" or "cloth_parka" or "cloth_raincoat")
                    Part(n, RoundedBox(new Vector3(0.012f, 0.004f, body.Z - 0.06f), 0.002f), Metal(new Color(0.45f, 0.45f, 0.47f), 0.3f), new Vector3(0, bulk + 0.002f, 0.04f));
                if (def == "cloth_flannel")
                    for (var i = -2; i <= 2; i++)
                    {
                        Part(n, RoundedBox(new Vector3(body.X - 0.02f, 0.003f, 0.018f), 0.001f), Fabric(c.Darkened(0.45f)), new Vector3(0, bulk + 0.001f, 0.02f + i * 0.1f));
                        Part(n, RoundedBox(new Vector3(0.018f, 0.003f, body.Z - 0.02f), 0.001f), Fabric(c.Darkened(0.45f)), new Vector3(i * 0.085f, bulk + 0.0015f, 0.02f));
                    }
                if (def == "cloth_tshirt") Part(n, RoundedBox(new Vector3(0.14f, 0.003f, 0.1f), 0.004f), Fabric(new Color(0.25f, 0.35f, 0.5f)), new Vector3(0, bulk + 0.001f, -0.04f));
                break;
        }
    }

    /// <summary>Ammunition: a small printed carton of rounds for pistol and rifle calibres (a few loose rounds
    /// beside it), a red box of shells for 12 gauge, a green steel can for .50.</summary>
    static void Ammo(Node3D n, string def)
    {
        var brass = Metal(new Color(0.78f, 0.6f, 0.3f), 0.3f);
        var lead = Metal(new Color(0.45f, 0.42f, 0.4f), 0.4f);
        if (def == "ammo_50")
        {
            var can = Metal(new Color(0.24f, 0.28f, 0.17f), 0.55f);
            Part(n, RoundedBox(new Vector3(0.3f, 0.19f, 0.15f), 0.01f), can, new Vector3(0, 0.095f, 0));
            Part(n, RoundedBox(new Vector3(0.31f, 0.025f, 0.16f), 0.006f), can, new Vector3(0, 0.2f, 0));
            Part(n, RoundedBox(new Vector3(0.12f, 0.012f, 0.025f), 0.005f), Metal(new Color(0.2f, 0.22f, 0.15f), 0.5f), new Vector3(0, 0.22f, 0));
            Part(n, RoundedBox(new Vector3(0.1f, 0.05f, 0.002f), 0.001f), Plastic(new Color(0.85f, 0.8f, 0.4f), 0.8f), new Vector3(0, 0.1f, 0.076f));
            return;
        }
        var (size, print, roundLen, roundR, tip) = def switch
        {
            "ammo_12g" => (new Vector3(0.13f, 0.07f, 0.11f), new Color(0.7f, 0.12f, 0.08f), 0.07f, 0.0105f, Plastic(new Color(0.75f, 0.1f, 0.08f), 0.5f)),
            "ammo_9mm" or "ammo_45" or "ammo_357" => (new Vector3(0.11f, 0.04f, 0.075f), new Color(0.15f, 0.3f, 0.55f), def == "ammo_357" ? 0.04f : 0.03f, def == "ammo_45" ? 0.0062f : 0.0052f, lead),
            "ammo_308" => (new Vector3(0.16f, 0.07f, 0.06f), new Color(0.35f, 0.3f, 0.12f), 0.071f, 0.006f, Metal(new Color(0.72f, 0.45f, 0.3f), 0.3f)),
            _ => (new Vector3(0.14f, 0.065f, 0.06f), new Color(0.22f, 0.32f, 0.18f), 0.058f, 0.005f, Metal(new Color(0.72f, 0.45f, 0.3f), 0.3f)),
        };
        Part(n, RoundedBox(size, 0.003f), Plastic(new Color(0.82f, 0.78f, 0.68f), 0.85f), new Vector3(0, size.Y / 2, 0));
        Part(n, RoundedBox(new Vector3(size.X * 0.98f, size.Y * 0.45f, size.Z + 0.002f), 0.002f), Plastic(print, 0.7f), new Vector3(0, size.Y * 0.55f, 0));
        for (var i = 0; i < 3; i++)
        {
            var pos = new Vector3(size.X / 2 + 0.03f + i * roundR * 2.4f, roundR, -0.02f + i * 0.012f);
            var shell = def == "ammo_12g" ? tip : brass;
            Part(n, Cyl(roundR, roundR, roundLen * 0.75f, 10), shell, pos, new Vector3(90, 0, 8 * i));
            if (def == "ammo_12g") Part(n, Cyl(roundR * 1.05f, roundR * 1.05f, roundLen * 0.25f, 10), brass, pos + new Vector3(0, 0, roundLen * 0.5f), new Vector3(90, 0, 0));
            else Part(n, Cyl(roundR * 0.35f, roundR, roundLen * 0.25f, 10), tip, pos + new Vector3(0, 0, -roundLen * 0.5f), new Vector3(90, 0, 0));
        }
    }
}
