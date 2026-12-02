using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.World;

public record LootPoint(Guid Id, Vector3 Position, int Tier, string Categories, string Region);
public record Region(string Name, Vector3 Center, float Radius, int DangerTier);

/// <summary>
/// Deterministic world: the same seed produces the same terrain, buildings, vegetation and loot points on the server
/// and on every client, so the map never travels over the network. Visuals use Poly Haven CC0 photo-scanned assets.
/// </summary>
public class WorldGen
{
    public const int Size = 512;           // metres per side
    public const int Res = Size + 1;       // height samples per side (1 m grid)
    public const float WaterLevel = 1.5f;
    public const uint LayerWorld = 1;
    const int Chunk = 64;

    public int Seed { get; }
    public List<LootPoint> LootPoints { get; } = [];
    public List<Region> Regions { get; } = [];
    public List<Vector3> PlayerSpawns { get; } = [];
    public List<Vector3> LampPositions { get; } = [];

    readonly FastNoiseLite _hills;
    readonly FastNoiseLite _detail;
    readonly FastNoiseLite _forest;
    readonly List<(Vector2 C, float R, float H)> _flats = [];
    readonly List<(Vector2 C, float R, float Depth)> _lakes = [];
    readonly List<(Vector2 C, Vector2 Half, float Yaw)> _blockers = [];
    float[] _heights = [];
    Node3D _root = null!;
    StaticBody3D _staticBody = null!;
    bool _collision = true;
    readonly Dictionary<(int, int), StaticBody3D> _chunkBodies = new();

    /// <summary>Adds a static collision shape to the body of its 64 m chunk, so physics queries only test nearby shapes.</summary>
    void Collider(Shape3D shape, Transform3D t)
    {
        if (!_collision) return;
        var key = ((int)Mathf.Floor((t.Origin.X + Size / 2f) / Chunk), (int)Mathf.Floor((t.Origin.Z + Size / 2f) / Chunk));
        if (!_chunkBodies.TryGetValue(key, out var body))
        {
            body = new StaticBody3D { Name = $"Static_{key.Item1}_{key.Item2}", CollisionLayer = LayerWorld, CollisionMask = 0 };
            _root.AddChild(body);
            _chunkBodies[key] = body;
        }
        body.AddChild(new CollisionShape3D { Shape = shape, Transform = t });
    }
    bool _visuals;
    int _lootIndex;

    // Instances grouped per (chunk, mesh) so visibility ranges and LOD work per chunk.
    readonly Dictionary<(int, int, Mesh), (List<Transform3D> T, float Begin, float End, bool Shadows, int ChunkSize)> _instances = new();

    public WorldGen(int seed)
    {
        Seed = seed;
        _hills = new FastNoiseLite { Seed = seed, NoiseType = FastNoiseLite.NoiseTypeEnum.Perlin, Frequency = 0.0045f, FractalType = FastNoiseLite.FractalTypeEnum.Fbm, FractalOctaves = 5 };
        _detail = new FastNoiseLite { Seed = seed + 7, NoiseType = FastNoiseLite.NoiseTypeEnum.Simplex, Frequency = 0.03f, FractalOctaves = 3 };
        _forest = new FastNoiseLite { Seed = seed + 99, Frequency = 0.012f };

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

    /// <summary>0..1 forest density at a point (used for trees, undergrowth and grass).</summary>
    public float ForestDensity(float x, float z) => Mathf.Clamp((_forest.GetNoise2D(x, z) - 0.0f) * 3f, 0f, 1f);

    /// <summary>True where ground vegetation may grow (not inside buildings, roads, water or steep rock).</summary>
    public bool GroundFree(float x, float z)
    {
        if (Height(x, z) < WaterLevel + 0.3f) return false;
        var p = new Vector2(x, z);
        foreach (var (c, half, yaw) in _blockers)
        {
            var local = (p - c).Rotated(-yaw);
            if (Mathf.Abs(local.X) < half.X && Mathf.Abs(local.Y) < half.Y) return false;
        }
        var slope = Mathf.Abs(Height(x + 1, z) - Height(x - 1, z)) + Mathf.Abs(Height(x, z + 1) - Height(x, z - 1));
        return slope < 1.6f;
    }

    // -----------------------------------------------------------------------
    // Build
    // -----------------------------------------------------------------------

    /// <param name="collision">False when another WorldGen in the same physics space already provides collision
    /// (a host's client view reuses the server's collision).</param>
    public void Build(Node3D root, bool visuals, bool collision = true)
    {
        _root = root;
        _visuals = visuals;
        _collision = collision;
        _staticBody = new StaticBody3D { Name = "WorldStatic", CollisionLayer = LayerWorld, CollisionMask = 0 };
        root.AddChild(_staticBody);
        BuildTerrain();
        BuildSites();
        BuildForest();
        if (visuals)
        {
            BuildWater();
            FlushInstances();
        }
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

        if (_collision) _staticBody.AddChild(new CollisionShape3D
        {
            Name = "TerrainShape",
            Shape = new HeightMapShape3D { MapWidth = Res, MapDepth = Res, MapData = _heights },
        });

        if (!_visuals) return;
        var mat = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/terrain.gdshader") };
        void Set(string param, string path) { if (AssetLib.Texture(path) is { } t) mat.SetShaderParameter(param, t); }
        const string T = "res://assets/ph/textures/";
        Set("grass_albedo", T + "aerial_grass_rock/aerial_grass_rock_diff.jpg");
        Set("grass_normal", T + "aerial_grass_rock/aerial_grass_rock_nor.jpg");
        Set("grass_rough", T + "aerial_grass_rock/aerial_grass_rock_rough.jpg");
        Set("forest_albedo", T + "forrest_ground_01/forrest_ground_01_diff.jpg");
        Set("forest_normal", T + "forrest_ground_01/forrest_ground_01_nor.jpg");
        Set("forest_rough", T + "forrest_ground_01/forrest_ground_01_rough.jpg");
        Set("mud_albedo", T + "brown_mud_leaves_01/brown_mud_leaves_01_diff.jpg");
        Set("mud_normal", T + "brown_mud_leaves_01/brown_mud_leaves_01_nor.jpg");
        Set("rock_albedo", T + "rocky_terrain_02/rocky_terrain_02_diff.jpg");
        Set("rock_normal", T + "rocky_terrain_02/rocky_terrain_02_nor.jpg");
        Set("rock_rough", T + "rocky_terrain_02/rocky_terrain_02_rough.jpg");
        for (var cz = 0; cz < Size; cz += Chunk)
        for (var cx = 0; cx < Size; cx += Chunk)
            _root.AddChild(new MeshInstance3D { Mesh = TerrainChunk(cx, cz, Chunk), MaterialOverride = mat, Name = $"Terrain_{cx}_{cz}" });
    }

    ArrayMesh TerrainChunk(int x0, int z0, int n)
    {
        var w = n + 1;
        var verts = new Vector3[w * w];
        var normals = new Vector3[w * w];
        var tangents = new float[w * w * 4];
        var idx = new int[n * n * 6];
        for (var z = 0; z < w; z++)
        for (var x = 0; x < w; x++)
        {
            int gx = x0 + x, gz = z0 + z, i = z * w + x;
            verts[i] = new Vector3(gx - Size / 2f, H(gx, gz), gz - Size / 2f);
            var dx = H(gx + 1, gz) - H(gx - 1, gz);
            var dz = H(gx, gz + 1) - H(gx, gz - 1);
            normals[i] = new Vector3(-dx, 2f, -dz).Normalized();
            var t = new Vector3(2f, dx, 0).Normalized();
            tangents[i * 4] = t.X; tangents[i * 4 + 1] = t.Y; tangents[i * 4 + 2] = t.Z; tangents[i * 4 + 3] = 1;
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
        arrays[(int)Mesh.ArrayType.Tangent] = tangents;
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
            AlbedoColor = new Color(0.05f, 0.08f, 0.07f, 0.88f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            Roughness = 0.03f, Metallic = 0.15f, MetallicSpecular = 0.9f,
            NormalEnabled = true, NormalTexture = AssetLib.Texture("res://assets/ph/textures/brushed_concrete/brushed_concrete_nor.jpg"),
            NormalScale = 0.15f, Uv1Scale = new Vector3(40, 40, 1),
        };
        _root.AddChild(new MeshInstance3D
        {
            Name = "Water", Mesh = new PlaneMesh { Size = new Vector2(Size, Size) }, MaterialOverride = water,
            Position = new Vector3(0, WaterLevel, 0),
        });
    }

    // -----------------------------------------------------------------------
    // Instancing helpers
    // -----------------------------------------------------------------------

    void Instance(Mesh mesh, Transform3D t, float rangeEnd, bool shadows = true, float rangeBegin = 0, int chunkSize = Chunk)
    {
        if (!_visuals) return;
        var cx = (int)Mathf.Floor((t.Origin.X + Size / 2f) / chunkSize);
        var cz = (int)Mathf.Floor((t.Origin.Z + Size / 2f) / chunkSize);
        var key = (cx, cz, mesh);
        if (!_instances.TryGetValue(key, out var e)) e = ([], rangeBegin, rangeEnd, shadows, chunkSize);
        e.T.Add(t);
        _instances[key] = e;
    }

    void FlushInstances()
    {
        foreach (var ((cx, cz, mesh), e) in _instances)
        {
            var cs = e.ChunkSize;
            var center = new Vector3(cx * cs - Size / 2f + cs / 2f, 0, cz * cs - Size / 2f + cs / 2f);
            var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh, InstanceCount = e.T.Count };
            for (var i = 0; i < e.T.Count; i++) mm.SetInstanceTransform(i, e.T[i] with { Origin = e.T[i].Origin - center });
            _root.AddChild(new MultiMeshInstance3D
            {
                Multimesh = mm, Position = center,
                CastShadow = e.Shadows ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off,
                VisibilityRangeBegin = e.Begin, VisibilityRangeBeginMargin = e.Begin > 0 ? 10 : 0,
                VisibilityRangeEnd = e.End, VisibilityRangeEndMargin = 10,
                VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self,
            });
        }
        _instances.Clear();
    }

    static Mesh? Pick(List<Mesh> list, Godot.RandomNumberGenerator rng) => list.Count == 0 ? null : list[rng.RandiRange(0, list.Count - 1)];

    // -----------------------------------------------------------------------
    // Sites
    // -----------------------------------------------------------------------

    void Box(Vector3 center, Vector3 size, float yaw, Material? mat, bool collide = true)
    {
        var basis = new Basis(Vector3.Up, yaw);
        if (collide) Collider(new BoxShape3D { Size = size }, new Transform3D(basis, center));
        if (_visuals && mat is not null)
            _root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size }, MaterialOverride = mat, Transform = new Transform3D(basis, center) });
    }

    void Block(Vector3 center, float w, float d, float yaw) => _blockers.Add((new Vector2(center.X, center.Z), new Vector2(w / 2 + 0.6f, d / 2 + 0.6f), yaw));

    Material Glass => _glass ??= new StandardMaterial3D { AlbedoColor = new Color(0.03f, 0.04f, 0.045f), Roughness = 0.08f, Metallic = 0.4f };
    Material? _glass;

    /// <summary>A closed building with a door gap on its front (+Z local) wall, windows, a roof and loot inside.</summary>
    void Building(Vector3 pos, float w, float d, float h, float yaw, Material wall, Material roof,
        int tier, string categories, string region, int loot)
    {
        var floorY = pos.Y;
        var basis = new Basis(Vector3.Up, yaw);
        Vector3 W(float lx, float ly, float lz) => new Vector3(pos.X, floorY, pos.Z) + basis * new Vector3(lx, ly, lz);
        const float t = 0.3f, door = 1.5f, doorH = 2.4f;
        var floor = AssetLib.Surface("wood_planks_dirt", 2.5f);
        Block(pos, w, d, yaw);
        Box(W(0, -0.4f, 0), new Vector3(w, 1.0f, d), yaw, floor);
        Box(W(0, h / 2, -d / 2 + t / 2), new Vector3(w, h, t), yaw, wall);
        Box(W(-w / 2 + t / 2, h / 2, 0), new Vector3(t, h, d), yaw, wall);
        Box(W(w / 2 - t / 2, h / 2, 0), new Vector3(t, h, d), yaw, wall);
        var side = (w - door) / 2;
        Box(W(-w / 2 + side / 2, h / 2, d / 2 - t / 2), new Vector3(side, h, t), yaw, wall);
        Box(W(w / 2 - side / 2, h / 2, d / 2 - t / 2), new Vector3(side, h, t), yaw, wall);
        Box(W(0, doorH + (h - doorH) / 2, d / 2 - t / 2), new Vector3(door, h - doorH, t), yaw, wall);
        Box(W(0, h + 0.15f, 0), new Vector3(w + 0.6f, 0.3f, d + 0.6f), yaw, roof);
        // Windows (dark glass panes set into the walls) and a door frame.
        for (var lx = -w / 2 + 1.6f; lx < w / 2 - 1.2f; lx += 3.2f)
        {
            if (Mathf.Abs(lx) < door) continue;
            Box(W(lx, 1.6f, d / 2 - t / 2), new Vector3(1.1f, 1.0f, t + 0.04f), yaw, Glass, collide: false);
            Box(W(lx, 1.6f, -d / 2 + t / 2), new Vector3(1.1f, 1.0f, t + 0.04f), yaw, Glass, collide: false);
        }
        for (var lz = -d / 2 + 1.6f; lz < d / 2 - 1.2f; lz += 3.2f)
        {
            Box(W(-w / 2 + t / 2, 1.6f, lz), new Vector3(t + 0.04f, 1.0f, 1.1f), yaw, Glass, collide: false);
            Box(W(w / 2 - t / 2, 1.6f, lz), new Vector3(t + 0.04f, 1.0f, 1.1f), yaw, Glass, collide: false);
        }
        var trim = AssetLib.Surface("rusty_metal_02", 1.5f, new Color(0.55f, 0.55f, 0.55f), 0.3f);
        Box(W(0, doorH + 0.06f, d / 2 - t / 2), new Vector3(door + 0.3f, 0.12f, t + 0.06f), yaw, trim, collide: false);
        for (var i = 0; i < loot; i++)
        {
            var lx = (i % 2 == 0 ? -1 : 1) * (w / 2 - 1.0f);
            var lz = -d / 2 + 1.0f + (i / 2) * 2.2f;
            if (lz > d / 2 - 1.5f) lz = 0;
            AddLoot(W(lx, 0.1f, lz), tier, categories, region);
        }
    }

    void AddLoot(Vector3 p, int tier, string categories, string region) =>
        LootPoints.Add(new LootPoint(DeterministicGuid($"loot:{Seed}:{_lootIndex++}"), p, tier, categories, region));

    static Guid DeterministicGuid(string key) => new(MD5.HashData(Encoding.UTF8.GetBytes(key)));

    void Lamp(Vector3 p, float yaw)
    {
        Collider(new CylinderShape3D { Radius = 0.12f, Height = 3.8f }, new Transform3D(Basis.Identity, p + Vector3.Up * 1.9f));
        LampPositions.Add(p + Vector3.Up * 3.7f);
        if (Pick(AssetLib.Meshes("res://assets/ph/models/street_lamp_01/street_lamp_01.gltf"), new Godot.RandomNumberGenerator()) is { } m)
            Instance(m, new Transform3D(new Basis(Vector3.Up, yaw), p), 260);
    }

    void BuildSites()
    {
        var concrete = AssetLib.Surface("brushed_concrete", 3f, new Color(0.85f, 0.84f, 0.82f));
        var plaster = AssetLib.Surface("plastered_wall", 3f, new Color(0.88f, 0.85f, 0.8f));
        var brick = AssetLib.Surface("brick_4", 2.2f);
        var wood = AssetLib.Surface("wood_planks_dirt", 2f);
        var roofDark = AssetLib.Surface("rusty_metal_02", 3f, new Color(0.45f, 0.43f, 0.42f), 0.4f);
        var rust = AssetLib.Surface("rusty_metal_02", 2.5f, null, 0.5f);
        var military = AssetLib.Surface("brushed_concrete", 3f, new Color(0.55f, 0.6f, 0.48f));
        var asphalt = AssetLib.Surface("asphalt_02", 4f);
        var fence = AssetLib.Surface("rusty_metal_02", 1.5f, new Color(0.6f, 0.62f, 0.6f), 0.7f);

        // Vila Cinza.
        var town = Regions[0];
        var rng = new Godot.RandomNumberGenerator { Seed = (ulong)Seed };
        var g = Ground(town.Center.X, town.Center.Z).Y;
        Box(new Vector3(town.Center.X, g - 0.46f, town.Center.Z), new Vector3(140, 1, 9), 0, asphalt);
        Box(new Vector3(town.Center.X, g - 0.46f, town.Center.Z), new Vector3(9, 1, 140), 0, asphalt);
        Block(new Vector3(town.Center.X, g, town.Center.Z), 140, 9, 0);
        Block(new Vector3(town.Center.X, g, town.Center.Z), 9, 140, 0);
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
        for (var i = -60; i <= 60; i += 20)
        {
            if (Mathf.Abs(i) < 8) continue;
            Lamp(new Vector3(town.Center.X + i, g, town.Center.Z + 5.4f), Mathf.Pi);
            Lamp(new Vector3(town.Center.X - 5.4f, g, town.Center.Z + i), Mathf.Pi / 2);
        }
        var bags = AssetLib.Meshes("res://assets/ph/models/trashbag/trashbag.gltf");
        var deco = new Godot.RandomNumberGenerator { Seed = (ulong)Seed + 3 };
        for (var i = 0; i < 26 && bags.Count > 0; i++)
        {
            var p = new Vector3(town.Center.X + deco.RandfRange(-60, 60), g, town.Center.Z + (deco.Randf() < 0.5f ? 5.8f : -5.8f));
            if (deco.Randf() < 0.5f) p = new Vector3(town.Center.X + (deco.Randf() < 0.5f ? 5.8f : -5.8f), g, town.Center.Z + deco.RandfRange(-60, 60));
            Instance(bags[0], new Transform3D(new Basis(Vector3.Up, deco.Randf() * Mathf.Tau).Scaled(Vector3.One * deco.RandfRange(0.9f, 1.3f)), p), 120);
        }

        // Military base.
        var mil = Regions[1];
        var mg = Ground(mil.Center.X, mil.Center.Z).Y;
        const float half = 42;
        for (var i = -half; i <= half; i += 6)
        {
            if (Mathf.Abs(i) > 5) Box(new Vector3(mil.Center.X + i, mg + 1.5f, mil.Center.Z + half), new Vector3(6, 3, 0.15f), 0, fence);
            Box(new Vector3(mil.Center.X + i, mg + 1.5f, mil.Center.Z - half), new Vector3(6, 3, 0.15f), 0, fence);
            Box(new Vector3(mil.Center.X + half, mg + 1.5f, mil.Center.Z + i), new Vector3(0.15f, 3, 6), 0, fence);
            Box(new Vector3(mil.Center.X - half, mg + 1.5f, mil.Center.Z + i), new Vector3(0.15f, 3, 6), 0, fence);
        }
        Box(new Vector3(mil.Center.X, mg - 0.46f, mil.Center.Z), new Vector3(2 * half, 1, 2 * half), 0, AssetLib.Surface("brushed_concrete", 4f, new Color(0.62f, 0.62f, 0.6f)));
        Block(new Vector3(mil.Center.X, mg, mil.Center.Z), 2 * half, 2 * half, 0);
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
        Lamp(new Vector3(mil.Center.X - 6, mg, mil.Center.Z + half + 1), 0);
        Lamp(new Vector3(mil.Center.X + 6, mg, mil.Center.Z + half + 1), 0);

        // Farm.
        var farm = Regions[2];
        var fg = Ground(farm.Center.X, farm.Center.Z).Y;
        Building(new Vector3(farm.Center.X - 10, fg, farm.Center.Z), 16, 12, 6f, Mathf.Pi / 2, wood, rust, 1, "Food,Tool,BuildingMaterial", farm.Name, 4);
        Building(new Vector3(farm.Center.X + 14, fg, farm.Center.Z + 8), 9, 8, 3.2f, Mathf.Pi, plaster, roofDark, 1, "Food,Clothing,Medical", farm.Name, 2);

        // Gas station.
        var gas = Regions[3];
        var gg = Ground(gas.Center.X, gas.Center.Z).Y;
        Box(new Vector3(gas.Center.X, gg - 0.46f, gas.Center.Z), new Vector3(34, 1, 24), 0, asphalt);
        Block(new Vector3(gas.Center.X, gg, gas.Center.Z), 34, 24, 0);
        Building(new Vector3(gas.Center.X - 8, gg, gas.Center.Z - 6), 10, 7, 3.4f, 0, plaster, roofDark, 2, "VehiclePart,Food,Tool", gas.Name, 3);
        foreach (var px in new[] { 4f, 14f })
            Box(new Vector3(gas.Center.X + px, gg + 2.4f, gas.Center.Z + 6), new Vector3(0.4f, 4.8f, 0.4f), 0, concrete);
        Box(new Vector3(gas.Center.X + 9, gg + 5f, gas.Center.Z + 6), new Vector3(16, 0.4f, 9), 0, roofDark);
        Lamp(new Vector3(gas.Center.X - 14, gg, gas.Center.Z + 10), 0);

        // Contaminated zone.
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

        // Scattered low-tier loot.
        for (var i = 0; i < 24; i++)
        {
            var x = rng.RandfRange(-220, 220);
            var z = rng.RandfRange(-220, 220);
            if (Height(x, z) < WaterLevel + 0.5f || RegionAt(new Vector3(x, 0, z)) is not null) continue;
            AddLoot(Ground(x, z) + Vector3.Up * 0.1f, 1, "Food,Tool,Ammo,Clothing", "Floresta");
        }
    }

    // -----------------------------------------------------------------------
    // Vegetation and natural props
    // -----------------------------------------------------------------------

    void BuildForest()
    {
        var rng = new Godot.RandomNumberGenerator { Seed = (ulong)(Seed * 31 + 5) };
        const string G = "res://assets/generated/trees/";
        var firLod0 = new List<Mesh>();
        var firLod1 = new List<Mesh>();
        var firLod2 = new List<Mesh>();
        foreach (var v in new[] { "a", "b", "c" })
        {
            firLod0.AddRange(AssetLib.Meshes($"{G}fir_tree_01_{v}_lod0.gltf"));
            firLod1.AddRange(AssetLib.Meshes($"{G}fir_tree_01_{v}_lod1.gltf"));
            firLod2.AddRange(AssetLib.Meshes($"{G}fir_tree_01_{v}_lod2.gltf"));
        }
        var sapLod0 = new List<Mesh>();
        var sapLod1 = new List<Mesh>();
        foreach (var v in new[] { "a", "b", "c" })
        {
            sapLod0.AddRange(AssetLib.Meshes($"{G}fir_sapling_{v}_lod0.gltf"));
            sapLod1.AddRange(AssetLib.Meshes($"{G}fir_sapling_{v}_lod1.gltf"));
        }

        bool NearSite(float x, float z, float margin)
        {
            foreach (var r in Regions)
                if (new Vector2(x - r.Center.X, z - r.Center.Z).Length() < r.Radius + margin) return true;
            return false;
        }

        // Trees.
        var placed = 0;
        for (var tries = 0; tries < 12000 && placed < 1500; tries++)
        {
            var x = rng.RandfRange(-Size / 2f + 4, Size / 2f - 4);
            var z = rng.RandfRange(-Size / 2f + 4, Size / 2f - 4);
            var density = ForestDensity(x, z);
            if (rng.Randf() > density * 0.9f + 0.03f) continue;
            var y = Height(x, z);
            if (y < WaterLevel + 0.6f || NearSite(x, z, 6) || !GroundFree(x, z)) continue;
            var variant = rng.RandiRange(0, 2);
            var s = rng.RandfRange(0.75f, 1.15f);
            var t = new Transform3D(new Basis(Vector3.Up, rng.RandfRange(0, Mathf.Tau)).Scaled(Vector3.One * s), new Vector3(x, y - 0.15f, z));
            Collider(new CylinderShape3D { Radius = 0.4f * s, Height = 8 }, new Transform3D(Basis.Identity, new Vector3(x, y + 4, z)));
            // Full detail up close, medium to 130 m, light silhouettes (no shadows) beyond.
            if (variant < firLod0.Count) Instance(firLod0[variant], t, 45);
            if (variant < firLod1.Count) Instance(firLod1[variant], t, 130, rangeBegin: 38);
            if (variant < firLod2.Count) Instance(firLod2[variant], t, 900, shadows: false, rangeBegin: 122, chunkSize: Chunk * 2);
            placed++;
        }

        // Undergrowth and debris, denser inside forests.
        const string M = "res://assets/ph/models/";
        var ferns = AssetLib.Meshes(M + "fern_02/fern_02.gltf");
        var shrubs = AssetLib.Meshes(M + "shrub_02/shrub_02.gltf");
        var nettles = AssetLib.Meshes(M + "nettle_plant/nettle_plant.gltf");
        var mossRocks = new List<Mesh>(AssetLib.Meshes(M + "rock_moss_set_01/rock_moss_set_01.gltf"));
        mossRocks.AddRange(AssetLib.Meshes(M + "rock_moss_set_02/rock_moss_set_02.gltf"));
        var boulders = AssetLib.Meshes(M + "boulder_01/boulder_01.gltf");
        var trunks = AssetLib.Meshes(M + "dead_tree_trunk/dead_tree_trunk.gltf");
        var stumps = AssetLib.Meshes(M + "tree_stump_01/tree_stump_01.gltf");

        void Scatter(List<Mesh> meshes, int count, float minDensity, float range, bool shadows, float scaleMin, float scaleMax,
            Func<float, Shape3D?>? collider = null, List<Mesh>? farMeshes = null, float nearRange = 0)
        {
            if (meshes.Count == 0 && !(collider is not null && !_visuals)) return;
            for (var i = 0; i < count * 4 && count > 0; i++)
            {
                var x = rng.RandfRange(-Size / 2f + 4, Size / 2f - 4);
                var z = rng.RandfRange(-Size / 2f + 4, Size / 2f - 4);
                if (ForestDensity(x, z) < minDensity || NearSite(x, z, 2) || !GroundFree(x, z)) continue;
                var s = rng.RandfRange(scaleMin, scaleMax);
                var y = Height(x, z);
                var basis = new Basis(Vector3.Up, rng.RandfRange(0, Mathf.Tau)).Scaled(Vector3.One * s);
                var t = new Transform3D(basis, new Vector3(x, y - 0.05f, z));
                var pick = meshes.Count > 0 ? rng.RandiRange(0, meshes.Count - 1) : 0;
                if (meshes.Count > 0)
                {
                    if (farMeshes is not null && nearRange > 0)
                    {
                        Instance(meshes[pick], t, nearRange, shadows);
                        Instance(farMeshes[Math.Min(pick, farMeshes.Count - 1)], t, range, shadows, nearRange - 8);
                    }
                    else Instance(meshes[pick], t, range, shadows);
                }
                if (collider?.Invoke(s) is { } shape) Collider(shape, new Transform3D(Basis.Identity, new Vector3(x, y + 0.4f * s, z)));
                count--;
            }
        }

        Scatter(sapLod0, 450, 0.15f, 220, true, 0.9f, 2.2f, farMeshes: sapLod1, nearRange: 45);
        Scatter(ferns, 900, 0.25f, 70, false, 0.8f, 1.4f);
        Scatter(shrubs, 260, 0.05f, 140, true, 0.7f, 1.2f);
        Scatter(nettles, 400, 0.1f, 55, false, 0.9f, 1.5f);
        Scatter(mossRocks, 120, 0.0f, 300, true, 0.5f, 1.1f, s => new SphereShape3D { Radius = 0.9f * s });
        Scatter(boulders, 60, 0.0f, 300, true, 0.8f, 1.6f, s => new SphereShape3D { Radius = 0.7f * s });
        Scatter(trunks, 45, 0.3f, 160, true, 0.9f, 1.2f, s => new BoxShape3D { Size = new Vector3(3f * s, 0.3f * s, 0.3f * s) });
        Scatter(stumps, 60, 0.3f, 160, true, 0.8f, 1.2f, s => new CylinderShape3D { Radius = 0.45f * s, Height = 0.8f * s });
    }
}
