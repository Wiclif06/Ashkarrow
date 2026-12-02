using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Godot;

namespace Ashkarrow.World;

public record LootPoint(Guid Id, Vector3 Position, int Tier, string Categories, string Region);
public record Region(string Name, Vector3 Center, float Radius, int DangerTier);

/// <summary>
/// Deterministic world: the same seed produces the same terrain, buildings, trees and loot points on the server and
/// on every client, so the map never travels over the network.
/// </summary>
public class WorldGen
{
    public const int Size = 512;           // metres per side
    public const int Res = Size + 1;       // height samples per side (1 m grid)
    public const float WaterLevel = 1.5f;
    public const uint LayerWorld = 1;

    public int Seed { get; }
    public List<LootPoint> LootPoints { get; } = [];
    public List<Region> Regions { get; } = [];
    public List<Vector3> PlayerSpawns { get; } = [];

    readonly FastNoiseLite _hills;
    readonly FastNoiseLite _detail;
    readonly List<(Vector2 C, float R, float H)> _flats = [];
    readonly List<(Vector2 C, float R, float Depth)> _lakes = [];
    float[] _heights = [];
    Node3D _root = null!;
    StaticBody3D _staticBody = null!;
    bool _visuals;
    int _lootIndex;

    readonly Dictionary<string, StandardMaterial3D> _mats = new();

    public WorldGen(int seed)
    {
        Seed = seed;
        _hills = new FastNoiseLite { Seed = seed, NoiseType = FastNoiseLite.NoiseTypeEnum.Perlin, Frequency = 0.0045f, FractalType = FastNoiseLite.FractalTypeEnum.Fbm, FractalOctaves = 5 };
        _detail = new FastNoiseLite { Seed = seed + 7, NoiseType = FastNoiseLite.NoiseTypeEnum.Simplex, Frequency = 0.03f, FractalOctaves = 3 };

        // Sites: name, centre, radius, danger tier.
        AddRegion("Vila Cinza", new Vector3(-110, 0, 70), 75, 2);
        AddRegion("Base Militar Corvo", new Vector3(150, 0, -130), 62, 5);
        AddRegion("Fazenda Boa Terra", new Vector3(135, 0, 135), 45, 1);
        AddRegion("Posto Rota 9", new Vector3(10, 0, -45), 28, 2);
        AddRegion("Zona Contaminada", new Vector3(-165, 0, -150), 55, 4);
        _lakes.Add((new Vector2(45, 175), 60, 6.5f));
        foreach (var r in Regions)
            if (r.Name != "Zona Contaminada") _flats.Add((new Vector2(r.Center.X, r.Center.Z), r.Radius, RawHeight(r.Center.X, r.Center.Z)));
    }

    void AddRegion(string name, Vector3 c, float r, int tier) => Regions.Add(new Region(name, c, r, tier));

    float RawHeight(float x, float z)
    {
        var h = 6f + _hills.GetNoise2D(x, z) * 16f + _detail.GetNoise2D(x, z) * 1.2f;
        // Raise the map edges into hills so the world feels enclosed.
        var edge = Mathf.Max(Mathf.Abs(x), Mathf.Abs(z)) / (Size / 2f);
        h += Mathf.SmoothStep(0.82f, 1f, edge) * 30f;
        return h;
    }

    public float Height(float x, float z)
    {
        var h = RawHeight(x, z);
        foreach (var (c, r, flat) in _flats)
        {
            var d = new Vector2(x, z).DistanceTo(c);
            h = Mathf.Lerp(flat, h, Mathf.SmoothStep(r * 0.9f, r * 1.45f, d));
        }
        foreach (var (c, r, depth) in _lakes)
        {
            var d = new Vector2(x, z).DistanceTo(c);
            var t = 1f - Mathf.SmoothStep(r * 0.3f, r, d);
            h = Mathf.Lerp(h, WaterLevel - depth, t);
        }
        return h;
    }

    public Region? RegionAt(Vector3 p)
    {
        foreach (var r in Regions)
            if (new Vector2(p.X - r.Center.X, p.Z - r.Center.Z).Length() <= r.Radius) return r;
        return null;
    }

    public Vector3 Ground(float x, float z) => new(x, Height(x, z), z);

    // -----------------------------------------------------------------------
    // Build
    // -----------------------------------------------------------------------

    public void Build(Node3D root, bool visuals)
    {
        _root = root;
        _visuals = visuals;
        _staticBody = new StaticBody3D { Name = "WorldStatic", CollisionLayer = LayerWorld, CollisionMask = 0 };
        root.AddChild(_staticBody);
        BuildTerrain();
        BuildSites();
        BuildForest();
        if (visuals) BuildWater();
        for (var i = 0; i < 8; i++)
        {
            var a = i / 8f * Mathf.Tau;
            PlayerSpawns.Add(Ground(Mathf.Cos(a) * 60f - 40, Mathf.Sin(a) * 50f + 10) + Vector3.Up * 1.2f);
        }
    }

    void BuildTerrain()
    {
        _heights = new float[Res * Res];
        for (var z = 0; z < Res; z++)
        for (var x = 0; x < Res; x++)
            _heights[z * Res + x] = Height(x - Size / 2f, z - Size / 2f);

        _staticBody.AddChild(new CollisionShape3D
        {
            Name = "TerrainShape",
            Shape = new HeightMapShape3D { MapWidth = Res, MapDepth = Res, MapData = _heights },
        });

        if (!_visuals) return;
        // Split the visual mesh into chunks so the camera frustum culls most of it.
        const int chunk = 64;
        var shader = GD.Load<Shader>("res://shaders/terrain.gdshader");
        var mat = new ShaderMaterial { Shader = shader };
        for (var cz = 0; cz < Size; cz += chunk)
        for (var cx = 0; cx < Size; cx += chunk)
            _root.AddChild(new MeshInstance3D { Mesh = TerrainChunk(cx, cz, chunk), MaterialOverride = mat, Name = $"Terrain_{cx}_{cz}" });
    }

    ArrayMesh TerrainChunk(int x0, int z0, int n)
    {
        var w = n + 1;
        var verts = new Vector3[w * w];
        var normals = new Vector3[w * w];
        var idx = new int[n * n * 6];
        for (var z = 0; z < w; z++)
        for (var x = 0; x < w; x++)
        {
            int gx = x0 + x, gz = z0 + z;
            verts[z * w + x] = new Vector3(gx - Size / 2f, H(gx, gz), gz - Size / 2f);
            var dx = H(gx + 1, gz) - H(gx - 1, gz);
            var dz = H(gx, gz + 1) - H(gx, gz - 1);
            normals[z * w + x] = new Vector3(-dx, 2f, -dz).Normalized();
        }
        var k = 0;
        for (var z = 0; z < n; z++)
        for (var x = 0; x < n; x++)
        {
            var i = z * w + x;
            idx[k++] = i; idx[k++] = i + 1; idx[k++] = i + w;
            idx[k++] = i + 1; idx[k++] = i + w + 1; idx[k++] = i + w;
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.Index] = idx;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    float H(int gx, int gz) => _heights[Math.Clamp(gz, 0, Res - 1) * Res + Math.Clamp(gx, 0, Res - 1)];

    void BuildWater()
    {
        var water = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.06f, 0.10f, 0.09f, 0.86f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            Roughness = 0.04f, Metallic = 0.1f, MetallicSpecular = 0.8f,
        };
        _root.AddChild(new MeshInstance3D
        {
            Name = "Water", Mesh = new PlaneMesh { Size = new Vector2(Size, Size) }, MaterialOverride = water,
            Position = new Vector3(0, WaterLevel, 0),
        });
    }

    // -----------------------------------------------------------------------
    // Sites
    // -----------------------------------------------------------------------

    StandardMaterial3D Mat(string key, Color c, float rough = 0.9f, float metal = 0f)
    {
        if (_mats.TryGetValue(key, out var m)) return m;
        m = new StandardMaterial3D { AlbedoColor = c, Roughness = rough, Metallic = metal };
        _mats[key] = m;
        return m;
    }

    /// <summary>Adds a solid box (visual + collision) in world space.</summary>
    void Box(Vector3 center, Vector3 size, float yaw, StandardMaterial3D? mat)
    {
        var basis = new Basis(Vector3.Up, yaw);
        _staticBody.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size }, Transform = new Transform3D(basis, center) });
        if (_visuals && mat is not null)
            _root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size }, MaterialOverride = mat, Transform = new Transform3D(basis, center) });
    }

    /// <summary>A closed building with a door gap on its front (+Z local) wall, a roof and loot inside.</summary>
    void Building(Vector3 pos, float w, float d, float h, float yaw, StandardMaterial3D wall, StandardMaterial3D roof,
        int tier, string categories, string region, int loot)
    {
        var floorY = pos.Y;
        var basis = new Basis(Vector3.Up, yaw);
        Vector3 W(float lx, float ly, float lz) => new Vector3(pos.X, floorY, pos.Z) + basis * new Vector3(lx, ly, lz);
        const float t = 0.3f, door = 1.5f, doorH = 2.4f;
        var floorMat = Mat("floor", new Color(0.23f, 0.21f, 0.19f));
        Box(W(0, -0.4f, 0), new Vector3(w, 1.0f, d), yaw, floorMat);                       // foundation/floor
        Box(W(0, h / 2, -d / 2 + t / 2), new Vector3(w, h, t), yaw, wall);                  // back
        Box(W(-w / 2 + t / 2, h / 2, 0), new Vector3(t, h, d), yaw, wall);                  // left
        Box(W(w / 2 - t / 2, h / 2, 0), new Vector3(t, h, d), yaw, wall);                   // right
        var side = (w - door) / 2;
        Box(W(-w / 2 + side / 2, h / 2, d / 2 - t / 2), new Vector3(side, h, t), yaw, wall); // front-left
        Box(W(w / 2 - side / 2, h / 2, d / 2 - t / 2), new Vector3(side, h, t), yaw, wall);  // front-right
        Box(W(0, doorH + (h - doorH) / 2, d / 2 - t / 2), new Vector3(door, h - doorH, t), yaw, wall); // lintel
        Box(W(0, h + 0.15f, 0), new Vector3(w + 0.6f, 0.3f, d + 0.6f), yaw, roof);          // roof
        for (var i = 0; i < loot; i++)
        {
            var lx = (i % 2 == 0 ? -1 : 1) * (w / 2 - 1.0f);
            var lz = -d / 2 + 1.0f + (i / 2) * 2.2f;
            if (lz > d / 2 - 1.5f) lz = 0;
            AddLoot(W(lx, 0.1f, lz), tier, categories, region);
        }
    }

    void AddLoot(Vector3 p, int tier, string categories, string region)
    {
        LootPoints.Add(new LootPoint(DeterministicGuid($"loot:{Seed}:{_lootIndex++}"), p, tier, categories, region));
    }

    static Guid DeterministicGuid(string key)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(key));
        return new Guid(hash);
    }

    void BuildSites()
    {
        var concrete = Mat("concrete", new Color(0.42f, 0.41f, 0.39f));
        var plaster = Mat("plaster", new Color(0.52f, 0.49f, 0.44f));
        var brick = Mat("brick", new Color(0.33f, 0.20f, 0.16f));
        var wood = Mat("wood", new Color(0.30f, 0.22f, 0.15f));
        var roofDark = Mat("roof", new Color(0.16f, 0.16f, 0.17f), 0.7f, 0.3f);
        var rust = Mat("rust", new Color(0.32f, 0.20f, 0.12f), 0.8f, 0.4f);
        var military = Mat("military", new Color(0.24f, 0.27f, 0.20f));
        var asphalt = Mat("asphalt", new Color(0.11f, 0.11f, 0.11f), 0.85f);
        var fence = Mat("fence", new Color(0.30f, 0.31f, 0.30f), 0.5f, 0.6f);

        // Vila Cinza: houses around a square + hospital + police station.
        var town = Regions[0];
        var rng = new Godot.RandomNumberGenerator { Seed = (ulong)Seed };
        var g = Ground(town.Center.X, town.Center.Z).Y;
        Box(new Vector3(town.Center.X, g - 0.42f, town.Center.Z), new Vector3(140, 1, 9), 0, asphalt);   // main street E-W
        Box(new Vector3(town.Center.X, g - 0.42f, town.Center.Z), new Vector3(9, 1, 140), 0, asphalt);   // main street N-S
        var lots = new (float X, float Z, float Yaw)[]
        {
            (-45, -16, 0), (-25, -16, 0), (25, -16, 0), (45, -16, 0),
            (-45, 16, Mathf.Pi), (-25, 16, Mathf.Pi), (25, 16, Mathf.Pi), (45, 16, Mathf.Pi),
            (-16, -45, Mathf.Pi / 2), (16, 45, -Mathf.Pi / 2),
        };
        foreach (var (lx, lz, yaw) in lots)
        {
            var p = new Vector3(town.Center.X + lx, g, town.Center.Z + lz);
            var mat = rng.Randf() < 0.5f ? plaster : brick;
            Building(p, 8 + rng.Randf() * 3, 7 + rng.Randf() * 2, 3.2f, yaw, mat, roofDark, 2, "Food,Medical,Tool,Clothing,Ammo", town.Name, 2);
        }
        Building(new Vector3(town.Center.X + 30, g, town.Center.Z - 48), 22, 14, 5.5f, 0, concrete, roofDark, 3, "Medical", "Hospital Vila Cinza", 6);
        Building(new Vector3(town.Center.X - 32, g, town.Center.Z + 46), 16, 11, 4f, Mathf.Pi, concrete, roofDark, 3, "Weapon,Ammo,MilitaryGear", "Delegacia Vila Cinza", 4);

        // Military base: fenced perimeter, barracks, watchtowers.
        var mil = Regions[1];
        var mg = Ground(mil.Center.X, mil.Center.Z).Y;
        const float half = 42;
        for (var i = -half; i <= half; i += 6)
        {
            if (Mathf.Abs(i) > 5) Box(new Vector3(mil.Center.X + i, mg + 1.5f, mil.Center.Z + half), new Vector3(6, 3, 0.15f), 0, fence); // gate gap
            Box(new Vector3(mil.Center.X + i, mg + 1.5f, mil.Center.Z - half), new Vector3(6, 3, 0.15f), 0, fence);
            Box(new Vector3(mil.Center.X + half, mg + 1.5f, mil.Center.Z + i), new Vector3(0.15f, 3, 6), 0, fence);
            Box(new Vector3(mil.Center.X - half, mg + 1.5f, mil.Center.Z + i), new Vector3(0.15f, 3, 6), 0, fence);
        }
        Building(new Vector3(mil.Center.X - 18, mg, mil.Center.Z - 12), 24, 9, 3.6f, 0, military, rust, 5, "Weapon,Ammo,MilitaryGear,Explosive", mil.Name, 6);
        Building(new Vector3(mil.Center.X + 18, mg, mil.Center.Z - 12), 24, 9, 3.6f, 0, military, rust, 5, "Weapon,Ammo,MilitaryGear,Medical", mil.Name, 6);
        Building(new Vector3(mil.Center.X, mg, mil.Center.Z + 18), 14, 10, 4.5f, Mathf.Pi, concrete, rust, 5, "Weapon,Explosive,Rare", mil.Name, 4);
        foreach (var (tx, tz) in new[] { (-half + 3, -half + 3), (half - 3, -half + 3), (-half + 3, half - 3), (half - 3, half - 3) })
        {
            var b = new Vector3(mil.Center.X + tx, mg, mil.Center.Z + tz);
            foreach (var (ox, oz) in new[] { (-1.3f, -1.3f), (1.3f, -1.3f), (-1.3f, 1.3f), (1.3f, 1.3f) })
                Box(b + new Vector3(ox, 3.5f, oz), new Vector3(0.25f, 7, 0.25f), 0, wood);
            Box(b + new Vector3(0, 7.1f, 0), new Vector3(3.4f, 0.2f, 3.4f), 0, wood);
            Box(b + new Vector3(0, 8.6f, 0), new Vector3(3.6f, 0.15f, 3.6f), 0, rust);
            AddLoot(b + new Vector3(0, 7.3f, 0), 5, "Ammo,Weapon", mil.Name);
        }

        // Farm: barn + farmhouse + fields fences.
        var farm = Regions[2];
        var fg = Ground(farm.Center.X, farm.Center.Z).Y;
        Building(new Vector3(farm.Center.X - 10, fg, farm.Center.Z), 16, 12, 6f, Mathf.Pi / 2, wood, rust, 1, "Food,Tool,BuildingMaterial", farm.Name, 4);
        Building(new Vector3(farm.Center.X + 14, fg, farm.Center.Z + 8), 9, 8, 3.2f, Mathf.Pi, plaster, roofDark, 1, "Food,Clothing,Medical", farm.Name, 2);

        // Gas station: canopy + shop.
        var gas = Regions[3];
        var gg = Ground(gas.Center.X, gas.Center.Z).Y;
        Box(new Vector3(gas.Center.X, gg - 0.42f, gas.Center.Z), new Vector3(34, 1, 24), 0, asphalt);
        Building(new Vector3(gas.Center.X - 8, gg, gas.Center.Z - 6), 10, 7, 3.4f, 0, plaster, roofDark, 2, "VehiclePart,Food,Tool", gas.Name, 3);
        foreach (var px in new[] { 4f, 14f })
            Box(new Vector3(gas.Center.X + px, gg + 2.4f, gas.Center.Z + 6), new Vector3(0.4f, 4.8f, 0.4f), 0, concrete);
        Box(new Vector3(gas.Center.X + 9, gg + 5f, gas.Center.Z + 6), new Vector3(16, 0.4f, 9), 0, roofDark);

        // Contaminated zone: wrecked lab and scattered rare loot.
        var zone = Regions[4];
        var zg = Ground(zone.Center.X, zone.Center.Z).Y;
        Building(new Vector3(zone.Center.X, zg, zone.Center.Z), 18, 12, 4.5f, 0.4f, concrete, rust, 4, "Rare,Medical,MilitaryGear", zone.Name, 5);
        for (var i = 0; i < 6; i++)
        {
            var a = i / 6f * Mathf.Tau;
            var p = Ground(zone.Center.X + Mathf.Cos(a) * 30, zone.Center.Z + Mathf.Sin(a) * 30);
            AddLoot(p + Vector3.Up * 0.1f, 4, "Rare,Medical,Ammo", zone.Name);
        }
        if (_visuals)
        {
            var fog = new FogMaterial { Density = 0.025f, Albedo = new Color(0.55f, 0.65f, 0.25f), Emission = new Color(0.04f, 0.06f, 0.0f) };
            _root.AddChild(new FogVolume { Size = new Vector3(zone.Radius * 2, 18, zone.Radius * 2), Material = fog, Position = new Vector3(zone.Center.X, zg + 6, zone.Center.Z), Shape = RenderingServer.FogVolumeShape.Ellipsoid });
        }

        // Scattered roadside / forest loot (low tier).
        for (var i = 0; i < 24; i++)
        {
            var x = rng.RandfRange(-220, 220);
            var z = rng.RandfRange(-220, 220);
            if (Height(x, z) < WaterLevel + 0.5f || RegionAt(new Vector3(x, 0, z)) is not null) continue;
            AddLoot(Ground(x, z) + Vector3.Up * 0.1f, 1, "Food,Tool,Ammo,Clothing", "Floresta");
        }
    }

    void BuildForest()
    {
        var rng = new Godot.RandomNumberGenerator { Seed = (ulong)(Seed * 31 + 5) };
        var transforms = new List<Transform3D>();
        var patch = new FastNoiseLite { Seed = Seed + 99, Frequency = 0.012f };
        for (var tries = 0; tries < 9000 && transforms.Count < 2600; tries++)
        {
            var x = rng.RandfRange(-Size / 2f + 4, Size / 2f - 4);
            var z = rng.RandfRange(-Size / 2f + 4, Size / 2f - 4);
            if (patch.GetNoise2D(x, z) < 0.05f) continue;                           // forest patches
            var y = Height(x, z);
            if (y < WaterLevel + 0.6f) continue;
            var p = new Vector3(x, 0, z);
            var nearSite = false;
            foreach (var r in Regions)
                if (new Vector2(x - r.Center.X, z - r.Center.Z).Length() < r.Radius + 6) { nearSite = true; break; }
            if (nearSite) continue;
            var s = rng.RandfRange(0.75f, 1.35f);
            transforms.Add(new Transform3D(new Basis(Vector3.Up, rng.RandfRange(0, Mathf.Tau)).Scaled(new Vector3(s, s * rng.RandfRange(0.9f, 1.2f), s)), new Vector3(x, y - 0.2f, z)));
            _staticBody.AddChild(new CollisionShape3D { Shape = new CylinderShape3D { Radius = 0.3f * s, Height = 6 }, Position = new Vector3(x, y + 3, z) });
        }
        if (!_visuals) return;

        // Pine: trunk + three stacked cones, drawn with MultiMesh (one draw call per part).
        var bark = Mat("bark", new Color(0.20f, 0.15f, 0.11f));
        var needles = new StandardMaterial3D { AlbedoColor = new Color(0.10f, 0.16f, 0.09f), Roughness = 0.95f };
        AddMulti(new CylinderMesh { TopRadius = 0.12f, BottomRadius = 0.32f, Height = 10, RadialSegments = 8 }, bark, transforms, new Vector3(0, 5, 0), Vector3.One);
        AddMulti(new CylinderMesh { TopRadius = 0, BottomRadius = 2.6f, Height = 5.0f, RadialSegments = 10 }, needles, transforms, new Vector3(0, 4.6f, 0), Vector3.One);
        AddMulti(new CylinderMesh { TopRadius = 0, BottomRadius = 2.0f, Height = 4.2f, RadialSegments = 10 }, needles, transforms, new Vector3(0, 7.0f, 0), Vector3.One);
        AddMulti(new CylinderMesh { TopRadius = 0, BottomRadius = 1.3f, Height = 3.4f, RadialSegments = 8 }, needles, transforms, new Vector3(0, 9.2f, 0), Vector3.One);

        // Rocks.
        var rockT = new List<Transform3D>();
        for (var i = 0; i < 260; i++)
        {
            var x = rng.RandfRange(-240, 240);
            var z = rng.RandfRange(-240, 240);
            if (RegionAt(new Vector3(x, 0, z)) is not null) continue;
            var s = rng.RandfRange(0.4f, 2.2f);
            rockT.Add(new Transform3D(new Basis(new Vector3(rng.Randf(), rng.Randf(), rng.Randf()).Normalized(), rng.Randf() * 3).Scaled(new Vector3(s * 1.4f, s * 0.7f, s)), Ground(x, z)));
        }
        AddMulti(new SphereMesh { Radius = 1, Height = 2, RadialSegments = 7, Rings = 4 }, Mat("rockmesh", new Color(0.33f, 0.32f, 0.30f)), rockT, Vector3.Zero, Vector3.One);
    }

    void AddMulti(Mesh mesh, Material mat, List<Transform3D> transforms, Vector3 offset, Vector3 scale)
    {
        var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh, InstanceCount = transforms.Count };
        for (var i = 0; i < transforms.Count; i++)
        {
            var t = transforms[i];
            mm.SetInstanceTransform(i, new Transform3D(t.Basis * Basis.FromScale(scale), t.Origin + t.Basis * offset));
        }
        _root.AddChild(new MultiMeshInstance3D { Multimesh = mm, MaterialOverride = mat });
    }
}
