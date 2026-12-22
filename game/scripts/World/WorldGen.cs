using System.Linq;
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
/// Deterministic 4 × 4 km world: the same seed produces the same terrain, roads, six cities, sites, vegetation and loot
/// points on the server and on every client, so the map never travels over the network. Visuals use Poly Haven CC0 assets.
/// </summary>
/// <summary>A trader's spot: "legal" merchants sell only the listed categories (at a markup); "black" buys and sells everything.</summary>
public record WindowDef(int Id, Transform3D Xf, Vector3 Size);
public record TraderSpot(Vector3 Pos, float Yaw, string Market, string Title, string[] Categories);

public class WorldGen
{
    public const int Size = 7168;          // metres per side (≈ 2× the area of the 5 km map)
    public const int Res = Size + 1;       // height samples per side (1 m grid)
    public const float WaterLevel = 1.5f;
    public const uint LayerWorld = 1;
    /// <summary>Stops people and infected but not bullets (window bars: you can shoot through them).</summary>
    public const uint LayerBodyOnly = 64;
    const int Chunk = 64;                  // collision blocks and terrain chunks
    const int PropChunk = 128;             // instanced vegetation/props blocks
    const float Half = Size / 2f;
    /// <summary>Area relative to the original 4 km map: scatter counts grow with it so densities stay the same.</summary>
    const float AreaScale = Size / 4096f * (Size / 4096f);
    /// <summary>Mean distance (rounded-square norm) from the centre to the shoreline: the last ~500 m are sea.</summary>
    public const float CoastR = Half - 520;
    /// <summary>Rounded-square distance from the map centre (|x|⁴+|z|⁴)^¼: the coast follows its contours.</summary>
    public static float EdgeNorm(float x, float z) { var ax = x * x; var az = z * z; return Mathf.Pow(ax * ax + az * az, 0.25f); }
    /// <summary>Where the shoreline lies along this direction (wanders ±45 m).</summary>
    float CoastAt(float x, float z) => CoastR + _hills.GetNoise2D(x * 0.35f + 9000, z * 0.35f - 7000) * 45f;
    /// <summary>0 inland, 1 on the beach and at sea.</summary>
    public float CoastFactor(float x, float z) { var c = CoastAt(x, z); return Mathf.SmoothStep(c - 300, c - 140, EdgeNorm(x, z)); }

    public int Seed { get; }
    public List<LootPoint> LootPoints { get; } = [];
    /// <summary>Points along the favela's alleys (zombies roam there).</summary>
    public List<Vector3> FavelaAlleys { get; } = [];
    /// <summary>Notable places for the photo tests: kind, ground position, the way the front faces.</summary>
    public List<(string Kind, Vector3 Pos, Vector3 Facing)> Sights { get; } = [];
    public List<Region> Regions { get; } = [];
    public List<Vector3> PlayerSpawns { get; } = [];
    public List<Vector3> LampPositions { get; } = [];
    /// <summary>Signed buildings (police, hospital, market...): sign text, sign position and the direction it faces.</summary>
    public List<(string Text, Vector3 Pos, Vector3 Facing)> Landmarks { get; } = [];

    /// <summary>Things that blow up when shot: LPG bottles behind houses ("gas"), the propane rack at gas stations
    /// ("propane") and the fuel pumps ("pump"). Same list, same ids on the server and every client.</summary>
    public record ExplosiveSpot(int Id, string Kind, Transform3D T, Color Paint, Mesh? Mesh);
    public List<ExplosiveSpot> Explosives { get; } = [];
    void AddExplosive(string kind, Transform3D t, Color paint, Mesh? mesh = null) => Explosives.Add(new(Explosives.Count, kind, t, paint, mesh));
    /// <summary>Every hinged door in the world (index = id), and the door nodes built for this world.</summary>
    public List<DoorDef> Doors { get; } = [];
    public Dictionary<int, Door> DoorNodes { get; } = new();
    /// <summary>Every glazed window pane (they break after a few shots; see <see cref="BreakWindow"/>).</summary>
    public List<WindowDef> Windows { get; } = [];
    public HashSet<int> BrokenWindows { get; } = [];
    readonly Dictionary<int, CollisionShape3D> _windowShapes = new();
    readonly Dictionary<int, (MultiMesh Mm, int Index)> _windowPanes = new();
    readonly Dictionary<(int, int, Material), List<(int Id, Transform3D Xf)>> _glassGroups = new();

    readonly FastNoiseLite _hills;
    readonly FastNoiseLite _ridges;
    readonly FastNoiseLite _detail;
    readonly FastNoiseLite _forest;
    readonly List<(Vector2 C, float R, float H)> _flats = [];
    readonly List<(Vector2 C, float R, float Depth)> _lakes = [];
    readonly List<(Vector2 A, Vector2 B, float Width)> _roads = [];
    public IReadOnlyList<(Vector2 A, Vector2 B, float Width)> Roads => _roads;
    readonly List<(Vector2 C, Vector2 Half, float Yaw)> _blockers = [];
    readonly List<(Vector3 C, float HalfW, float HalfD, float Yaw)> _footprints = [];   // buildings, for the map
    readonly List<(Vector2 A, Vector2 B, float Width)> _streets = [];   // town streets, for the map
    readonly List<(Vector2 C, float Half)> _parks = [];                   // town squares (praças), green on the map
    readonly Dictionary<(int, int), List<int>> _blockerGrid = new();   // 64 m cells → blockers touching them
    const float BlockerCell = 64;
    float[]? _heights;
    Node3D _root = null!;
    StaticBody3D _staticBody = null!;
    bool _collision = true;
    bool _visuals;
    int _lootIndex;
    StaticBatch _batch = null!;
    public RangeStreamer? Streamer { get; private set; }
    readonly Dictionary<(int, int), StaticBody3D> _chunkBodies = new();
    readonly Dictionary<(int, int, Mesh, int), (List<Transform3D> T, float Begin, float End, int Shadow, int ChunkSize)> _instances = new();
    // Instanced vegetation/props with their nominal draw ranges, rescaled by the graphics preset (and live when it changes).
    readonly List<(GeometryInstance3D Node, float Begin, float End, bool ShadowProxy)> _ranged = new();

    // Heights are expensive (4.2 M samples); the server and the host's client share them.
    static readonly Dictionary<int, float[]> HeightCache = new();

    public WorldGen(int seed)
    {
        Seed = seed;
        _hills = new FastNoiseLite { Seed = seed, NoiseType = FastNoiseLite.NoiseTypeEnum.Perlin, Frequency = 0.0022f, FractalType = FastNoiseLite.FractalTypeEnum.Fbm, FractalOctaves = 5 };
        _ridges = new FastNoiseLite { Seed = seed + 3, NoiseType = FastNoiseLite.NoiseTypeEnum.Perlin, Frequency = 0.0011f, FractalType = FastNoiseLite.FractalTypeEnum.Ridged, FractalOctaves = 3 };
        _detail = new FastNoiseLite { Seed = seed + 7, NoiseType = FastNoiseLite.NoiseTypeEnum.Simplex, Frequency = 0.03f, FractalOctaves = 3 };
        _forest = new FastNoiseLite { Seed = seed + 99, Frequency = 0.006f, FractalOctaves = 3 };

        // Six cities (each with police station, hospital and shops), then the airport, industry, farms, gas stations,
        // the military base and the contaminated zone.
        foreach (var t in Towns) AddRegion(t.Name, t.X, t.Z, t.R, t.Tier);
        AddRegion("Aeroporto Santa Cruz", -1150, -1150, 260, 4);
        AddRegion("Base Militar Corvo", 1250, -1200, 95, 5);
        AddRegion("Distrito Industrial", 350, -450, 120, 3);
        AddRegion("Zona Contaminada", 450, 350, 105, 4);
        AddRegion("Fazenda Boa Terra", -1400, 1250, 70, 1);
        AddRegion("Sítio Serra Alta", 600, 1500, 60, 1);
        AddRegion("Fazenda Três Pinheiros", -650, 30, 65, 1);
        AddRegion("Posto Rota 9", -100, 150, 38, 2);
        AddRegion("Posto Norte", -600, -750, 38, 2);
        AddRegion("Fazenda Vale Verde", 1900, 400, 70, 1);
        AddRegion("Posto Serra", -1700, 1700, 38, 2);
        AddRegion(FavelaSpec.Name, FavelaSpec.X, FavelaSpec.Z, FavelaSpec.R, 3);
        AddRegion(SafeZoneSpec.Name, SafeZoneSpec.X, SafeZoneSpec.Z, SafeZoneSpec.R, 0);
        _lakes.Add((new Vector2(200, 850), 110, 7f));
        _lakes.Add((new Vector2(1550, 450), 100, 6f));
        _lakes.Add((new Vector2(-1500, -700), 100, 6f));
        _lakes.Add((new Vector2(1350, 1900), 130, 7f));
        _lakes.Add((new Vector2(-400, -1900), 90, 6f));
        _lakes.Add((new Vector2(1200, 2600), 110, 6f));
        _lakes.Add((new Vector2(-2600, 1100), 120, 7f));

        // Road network: Posto Rota 9 is the crossroads in the middle of the map.
        Road(-100, 150, -950, 650);      // → Vila Cinza
        Road(-100, 150, -650, 30); Road(-650, 30, -1150, -250);   // → Fazenda Três Pinheiros → Nova Esperança
        Road(-100, 150, -150, 1250);     // → Santa Luzia
        Road(-100, 150, 950, 950);       // → Porto Velho
        Road(-100, 150, 350, -450);      // → Distrito Industrial
        Road(350, -450, 1250, -150);     // Industrial → Monte Azul
        Road(350, -450, -100, -1150);    // Industrial → São Bento
        Road(-100, -1150, -600, -750); Road(-600, -750, -1150, -1150);   // São Bento → Posto Norte → Aeroporto
        Road(-1150, -250, -600, -750);   // Nova Esperança → Posto Norte
        Road(1250, -150, 1250, -1200);   // Monte Azul → Base Militar
        Road(1250, -150, 950, 950);      // Monte Azul → Porto Velho
        Road(950, 950, 600, 1500); Road(600, 1500, -150, 1250);         // Porto Velho → Sítio Serra Alta → Santa Luzia
        Road(-150, 1250, -950, 650);     // Santa Luzia → Vila Cinza
        Road(-950, 650, -1400, 1250);    // Vila Cinza → Fazenda Boa Terra
        Road(-950, 650, -1150, -250);    // Vila Cinza → Nova Esperança
        Road(1250, -150, 450, 350);      // Monte Azul → Zona Contaminada (dead end)
        Road(-100, -1150, 1250, -1200);  // São Bento → Base Militar
        // The outer ring added with the 5 km map.
        Road(950, 950, 1800, 1750);      // Porto Velho → Rio Claro
        Road(1800, 1750, 600, 1500);     // Rio Claro → Sítio Serra Alta
        Road(1250, -150, 1900, 400);     // Monte Azul → Fazenda Vale Verde
        Road(1900, 400, 1800, 1750);     // Fazenda Vale Verde → Rio Claro
        Road(-1150, -250, -1900, -1700); // Nova Esperança → Pedra Branca
        Road(-1150, -1150, -1900, -1700);// Aeroporto → Pedra Branca
        Road(-1900, -1700, -100, -1150); // Pedra Branca → São Bento
        Road(-1400, 1250, -1700, 1700);  // Fazenda Boa Terra → Posto Serra
        Road(-1700, 1700, -1100, 1900);  // Posto Serra → Campo Alegre
        Road(-1100, 1900, -150, 1250);   // Campo Alegre → Santa Luzia
        // Twelve cities: Morro Alto (with its favela), Serra Verde and Boa Vista, and the safe zone in the middle.
        Road(1850, -700, 1250, -150);    // Morro Alto → Monte Azul
        Road(1850, -700, 1250, -1200);   // Morro Alto → Base Militar
        Road(FavelaSpec.X, FavelaSpec.Z, 1850, -700);   // Favela do Morro → Morro Alto
        Road(-1950, 350, -950, 650);     // Serra Verde → Vila Cinza
        Road(-1950, 350, -1150, -250);   // Serra Verde → Nova Esperança
        Road(600, -1900, -100, -1150);   // Boa Vista → São Bento
        Road(600, -1900, 1250, -1200);   // Boa Vista → Base Militar
        Road(SafeZoneSpec.X, SafeZoneSpec.Z, -600, -750);   // Zona Segura → Posto Norte
        Road(SafeZoneSpec.X, SafeZoneSpec.Z, -100, 150);    // Zona Segura → Posto Rota 9
        // Coastal towns of the 7 km map, each tied into the nearest two places of the old ring.
        Road(2300, -2300, 1850, -700);   // São Jorge → Morro Alto
        Road(2300, -2300, 600, -1900);   // São Jorge → Boa Vista
        Road(2600, 250, 1900, 400);      // Porto das Pedras → Fazenda Vale Verde
        Road(2600, 250, 1850, -700);     // Porto das Pedras → Morro Alto
        Road(2300, 2350, 1800, 1750);    // Barra Nova → Rio Claro
        Road(250, 2620, -150, 1250);     // Praia Mansa → Santa Luzia
        Road(250, 2620, 1800, 1750);     // Praia Mansa → Rio Claro
        Road(-2350, 2300, -1700, 1700);  // Lagoa Seca → Posto Serra
        Road(-2350, 2300, -1100, 1900);  // Lagoa Seca → Campo Alegre
        Road(-2620, -600, -1950, 350);   // Monte Sião → Serra Verde
        Road(-2620, -600, -1900, -1700); // Monte Sião → Pedra Branca
        Road(-2300, -2400, -1900, -1700);// Vale do Ouro → Pedra Branca
        Road(-2300, -2400, -500, -2620); // Vale do Ouro → Cachoeira
        Road(-500, -2620, 600, -1900);   // Cachoeira → Boa Vista

        foreach (var r in Regions)
            if (r.Name != "Zona Contaminada" && r.Name != FavelaSpec.Name)
            {
                // Towns: the streets run past the town circle (to R + half a block + the street), so keep the ground
                // perfectly flat out to there; otherwise the street slabs stand above the grass at the edges.
                var town = Array.Find(Towns, t => t.Name == r.Name);
                var radius = town is null ? r.Radius : (r.Radius + TownGrid / 2 + Street + 4) / 0.9f;
                _flats.Add((new Vector2(r.Center.X, r.Center.Z), radius, RawHeight(r.Center.X, r.Center.Z)));
            }
    }

    public record TownSpec(string Name, float X, float Z, float R, int Tier, bool City);

    /// <summary>The cities and towns: the big ones (City) have a downtown of apartment blocks.</summary>
    public static readonly TownSpec[] Towns =
    [
        new("Vila Cinza", -950, 650, 200, 2, false),
        new("Porto Velho", 950, 950, 265, 3, true),
        new("Nova Esperança", -1150, -250, 215, 3, true),
        new("Santa Luzia", -150, 1250, 200, 2, false),
        new("Monte Azul", 1250, -150, 215, 3, true),
        new("São Bento", -100, -1150, 200, 2, false),
        new("Rio Claro", 1800, 1750, 240, 4, true),
        new("Pedra Branca", -1900, -1700, 215, 3, true),
        new("Campo Alegre", -1100, 1900, 180, 2, false),
        new("Morro Alto", 1850, -700, 230, 3, true),
        new("Serra Verde", -1950, 350, 190, 2, false),
        new("Boa Vista", 600, -1900, 200, 2, false),
        // The coastal ring added with the 7 km map.
        new("São Jorge", 2300, -2300, 210, 3, true),
        new("Porto das Pedras", 2600, 250, 210, 3, true),
        new("Barra Nova", 2300, 2350, 195, 2, false),
        new("Praia Mansa", 250, 2620, 190, 2, false),
        new("Lagoa Seca", -2350, 2300, 190, 2, false),
        new("Monte Sião", -2620, -600, 215, 3, true),
        new("Vale do Ouro", -2300, -2400, 205, 3, true),
        new("Cachoeira", -500, -2620, 195, 2, false),
    ];

    /// <summary>The favela on the hillside next to Morro Alto: dozens of self-built houses packed along alleys.</summary>
    public static readonly (string Name, float X, float Z, float R) FavelaSpec = ("Favela do Morro", 1720, -1080, 90);

    /// <summary>Walled survivor camp: no weapons, no infected, no damage. Holds the black market.</summary>
    public static readonly (string Name, float X, float Z, float R) SafeZoneSpec = ("Zona Segura Refúgio", -350, -560, 55);
    public Vector3 SafeZoneCenter => new(SafeZoneSpec.X, Height(SafeZoneSpec.X, SafeZoneSpec.Z), SafeZoneSpec.Z);
    public bool InSafeZone(Vector3 p) => new Vector2(p.X - SafeZoneSpec.X, p.Z - SafeZoneSpec.Z).Length() < SafeZoneSpec.R;
    /// <summary>Black-market traders: where they stand and the way they face.</summary>
    /// <summary>Where traders stand: the licensed merchants in the safe zone (legal, sell-only, dearer, each with
    /// its own goods) and the black market (buys and sells everything).</summary>
    public List<TraderSpot> Traders { get; } = [];
    /// <summary>Farmhouses / roadside homes between the towns (position, facing).</summary>
    public List<(Vector3 Pos, float Yaw)> RuralHomes { get; } = [];
    /// <summary>Town house gardens (lot centre on the dividing wall, which way the house faces, front wall z, house front z).</summary>
    public List<(Vector3 Lot, float Side, float FenceZ, float HouseFront)> Gardens { get; } = [];

    void AddRegion(string name, float x, float z, float r, int tier) => Regions.Add(new Region(name, new Vector3(x, 0, z), r, tier));
    void Road(float ax, float az, float bx, float bz, float width = 8)
    {
        var a = new Vector2(ax, az);
        var b = new Vector2(bx, bz);
        foreach (var t in Towns)
        {
            var c = new Vector2(t.X, t.Z);
            if (a == c) a = TownGate(t, b);
            else if (b == c) b = TownGate(t, a);
        }
        _roads.Add((a, b, width));
    }

    float RawHeight(float x, float z)
    {
        var h = 8f + _hills.GetNoise2D(x, z) * 26f + (_ridges.GetNoise2D(x, z) + 0.3f) * 14f + _detail.GetNoise2D(x, z) * 1.2f;
        // The morro: the favela climbs the flank of a steep hill whose top lies just north-east of it.
        // ~55 m above its foot, the favela houses packed up its south-west face to just short of the top.
        var mx = x - (FavelaSpec.X + 30);
        var mz = z - (FavelaSpec.Z - 30);
        h += 55f * Mathf.Exp(-(mx * mx + mz * mz) / (2 * 82f * 82f));
        // The sea closes the map: the land runs down to a ~90 m sand beach (3 % slope), the seabed shelves gently to
        // ~5 m within 160 m of the waterline, then drops away to ~28 m at the map's edge.
        var e = EdgeNorm(x, z);
        var coast = CoastAt(x, z);
        if (e > coast - 330)
        {
            var beach = e < coast + 160 ? WaterLevel + (coast - e) * 0.03f : WaterLevel - 4.8f - (e - coast - 160) * 0.07f;
            beach = Mathf.Max(beach, -28f) + _detail.GetNoise2D(x * 0.5f, z * 0.5f) * 0.25f;
            h = Mathf.Lerp(h, beach, Mathf.SmoothStep(coast - 330, coast - 90, e));
        }
        return h;
    }

    static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b, out Vector2 closest)
    {
        var ab = b - a;
        var t = Mathf.Clamp((p - a).Dot(ab) / ab.LengthSquared(), 0, 1);
        closest = a + ab * t;
        return p.DistanceTo(closest);
    }

    /// <summary>Distance to the nearest road centre line.</summary>
    public float RoadDistance(float x, float z)
    {
        var best = float.MaxValue;
        var p = new Vector2(x, z);
        foreach (var (a, b, _) in _roads) best = Mathf.Min(best, SegmentDistance(p, a, b, out _));
        return best;
    }

    float AnalyticHeight(float x, float z)
    {
        var p = new Vector2(x, z);
        var h = RawHeight(x, z);
        foreach (var (c, r, flat) in _flats)
        {
            var d = p.DistanceTo(c);
            if (d < r * 1.5f) h = Mathf.Lerp(flat, h, Mathf.SmoothStep(r * 0.9f, r * 1.45f, d));
        }
        // Roads: flat across, following the terrain along their length (sampled at the centre line).
        foreach (var (a, b, width) in _roads)
        {
            var d = SegmentDistance(p, a, b, out var c);
            if (d > width * 2.2f) continue;
            var roadH = RawHeight(c.X, c.Y);
            foreach (var (fc, fr, flat) in _flats)
            {
                var fd = c.DistanceTo(fc);
                if (fd < fr * 1.5f) roadH = Mathf.Lerp(flat, roadH, Mathf.SmoothStep(fr * 0.9f, fr * 1.45f, fd));
            }
            h = Mathf.Lerp(roadH, h, Mathf.SmoothStep(width * 0.7f, width * 2.2f, d));
        }
        foreach (var (c, r, depth) in _lakes)
        {
            var d = p.DistanceTo(c);
            if (d < r) h = Mathf.Lerp(h, WaterLevel - depth, 1f - Mathf.SmoothStep(r * 0.3f, r, d));
        }
        return h;
    }

    /// <summary>Ground height (bilinear on the shared height grid once generated).</summary>
    public float Height(float x, float z)
    {
        if (_heights is null) return AnalyticHeight(x, z);
        var gx = Mathf.Clamp(x + Half, 0, Size - 0.001f);
        var gz = Mathf.Clamp(z + Half, 0, Size - 0.001f);
        int ix = (int)gx, iz = (int)gz;
        float fx = gx - ix, fz = gz - iz;
        var h00 = _heights[iz * Res + ix];
        var h10 = _heights[iz * Res + ix + 1];
        var h01 = _heights[(iz + 1) * Res + ix];
        var h11 = _heights[(iz + 1) * Res + ix + 1];
        return Mathf.Lerp(Mathf.Lerp(h00, h10, fx), Mathf.Lerp(h01, h11, fx), fz);
    }

    /// <summary>
    /// Top-down map picture of the whole world (north = -Z at the top): shaded relief, fields and forest, lakes,
    /// town ground, roads and building footprints. Pure CPU work (safe on a worker thread once <see cref="Build"/> ran).
    /// </summary>
    /// <param name="clean">Minimap style: flat colours (no tree crowns, grain or shadows), bright roads with an outline
    /// and plain building footprints — readable at a glance while moving.</param>
    public Image MapImage(int n = 1024, bool clean = false)
    {
        var s = (float)Size / n;
        var px = new byte[n * n * 3];
        var light = new Vector3(-1, 1.7f, -1).Normalized();
        // Forest density is the expensive part: sample it on a half-resolution grid.
        var fn = n / 2 + 1;
        var forest = new float[fn * fn];
        for (var j = 0; j < fn; j++)
            for (var i = 0; i < fn; i++) forest[j * fn + i] = ForestDensity(-Half + i * 2 * s, -Half + j * 2 * s);
        // Satellite-style palette: what the ground really is from above (meadow, dry grass, tree canopy, sand,
        // rock, water by depth, built-up lots), with relief shading from the low sun.
        var meadow = new Color(0.47f, 0.54f, 0.30f);
        var dry = new Color(0.66f, 0.62f, 0.42f);
        var canopy = new Color(0.20f, 0.30f, 0.15f);
        var canopyLit = new Color(0.33f, 0.43f, 0.22f);
        var sand = new Color(0.84f, 0.78f, 0.62f);
        var rock = new Color(0.58f, 0.55f, 0.50f);
        var shallow = new Color(0.30f, 0.55f, 0.58f);
        var deep = new Color(0.07f, 0.20f, 0.33f);
        var foam = new Color(0.80f, 0.85f, 0.82f);
        var lot = new Color(0.62f, 0.60f, 0.54f);
        bool Wet(float hx) => hx < WaterLevel - 0.25f;
        float Forest(int xi, int yi) => forest[Math.Clamp(yi / 2, 0, fn - 1) * fn + Math.Clamp(xi / 2, 0, fn - 1)];
        float ForestSmooth(int xi, int yi)
        {
            var fx = xi * 0.5f; var fy = yi * 0.5f;
            int x0 = Math.Clamp((int)fx, 0, fn - 2), y0 = Math.Clamp((int)fy, 0, fn - 2);
            float tx = Mathf.Clamp(fx - x0, 0, 1), ty = Mathf.Clamp(fy - y0, 0, 1);
            var top = Mathf.Lerp(forest[y0 * fn + x0], forest[y0 * fn + x0 + 1], tx);
            var bot = Mathf.Lerp(forest[(y0 + 1) * fn + x0], forest[(y0 + 1) * fn + x0 + 1], tx);
            return Mathf.Lerp(top, bot, ty);
        }
        static float Hash(int x, int y) { var h = (uint)(x * 374761393 + y * 668265263); h = (h ^ (h >> 13)) * 1274126177; return (h & 0xffff) / 65535f; }
        for (var y = 0; y < n; y++)
        {
            var z = -Half + (y + 0.5f) * s;
            for (var x = 0; x < n; x++)
            {
                var wx = -Half + (x + 0.5f) * s;
                var h = Height(wx, z);
                Color c;
                if (Wet(h))
                {
                    var depth = Mathf.Clamp((WaterLevel - h) / 9f, 0, 1);
                    c = clean ? new Color(0.45f, 0.64f, 0.78f).Lerp(new Color(0.33f, 0.52f, 0.7f), depth) : shallow.Lerp(deep, Mathf.Sqrt(depth));
                    // Breaking surf right along the shore.
                    if (!Wet(Height(wx + s, z)) || !Wet(Height(wx - s, z)) || !Wet(Height(wx, z + s)) || !Wet(Height(wx, z - s))) c = clean ? c.Darkened(0.15f) : c.Lerp(foam, 0.55f);
                }
                else
                {
                    // Sites (towns, farms, airport…) have no trees: cleared ground instead of forest.
                    var site = 0f;
                    foreach (var r in Regions)
                    {
                        var d = new Vector2(wx - r.Center.X, z - r.Center.Z).Length();
                        if (d < r.Radius * 1.15f) { site = 1 - Mathf.SmoothStep(r.Radius * 0.85f, r.Radius * 1.15f, d); break; }
                    }
                    // Grass that is greener in the hollows and drier on the tops, mottled.
                    var mottle = _hills.GetNoise2D(wx * 2.7f, z * 2.7f) * 0.5f + 0.5f;
                    c = meadow.Lerp(dry, Mathf.Clamp(mottle * 0.7f + (h - 20f) / 120f, 0, 1));
                    c = c.Lerp(sand, CoastFactor(wx, z));
                    c = c.Lerp(rock, Mathf.Clamp((h - 55f) / 50f, 0, 0.6f));
                    c = c.Lerp(lot, 0.55f * site);
                    if (clean)
                    {
                        // Flat, soft-edged woods on a muted field colour; gentle relief only.
                        var cf = ForestSmooth(x, y) * (1 - site);
                        c = new Color(0.67f, 0.7f, 0.55f).Lerp(new Color(0.76f, 0.74f, 0.6f), Mathf.Clamp(mottle * 0.5f + (h - 20f) / 160f, 0, 1));
                        c = c.Lerp(new Color(0.86f, 0.82f, 0.68f), CoastFactor(wx, z));
                        c = c.Lerp(new Color(0.72f, 0.7f, 0.66f), 0.6f * site);
                        c = c.Lerp(new Color(0.42f, 0.53f, 0.36f), Mathf.SmoothStep(0.12f, 0.4f, cf) * 0.9f);
                        // Relief: hill shading from the north-west (plus a soft overhead term so valleys are not
                        // black), higher ground a touch lighter and warmer, and contour lines every 10 m (stronger
                        // every 50 m) so hills and valleys read at a glance.
                        float hl = Height(wx - s, z), hr = Height(wx + s, z), hu = Height(wx, z - s), hd = Height(wx, z + s);
                        var cn = new Vector3(hl - hr, 2 * s, hu - hd).Normalized();
                        var cs = Mathf.Clamp(0.8f + 0.55f * (cn.Dot(light) - 0.55f) * 2f + 0.12f * (cn.Y - 0.9f), 0.62f, 1.14f);
                        c = c.Lerp(new Color(0.83f, 0.78f, 0.64f), Mathf.Clamp((h - 35f) / 140f, 0, 0.45f));
                        c = new Color(c.R * cs, c.G * cs, c.B * cs);
                        if (h > WaterLevel + 1)
                        {
                            var band = Mathf.FloorToInt(h / 10f);
                            var bandR = Mathf.FloorToInt(hr / 10f);
                            var bandD = Mathf.FloorToInt(hd / 10f);
                            if (band != bandR || band != bandD)
                            {
                                var major = Mathf.Max(band, Mathf.Max(bandR, bandD)) % 5 == 0;
                                c = c.Lerp(new Color(0.42f, 0.33f, 0.22f), major ? 0.42f : 0.2f);
                            }
                        }
                        var oc = (y * n + x) * 3;
                        px[oc] = (byte)Mathf.Clamp(c.R * 255, 0, 255); px[oc + 1] = (byte)Mathf.Clamp(c.G * 255, 0, 255); px[oc + 2] = (byte)Mathf.Clamp(c.B * 255, 0, 255);
                        continue;
                    }
                    // Woods: individual crowns (light tops, dark gaps) thinning out at the edge of the stand.
                    var f = Forest(x, y) * (1 - site);
                    if (f > 0.12f)
                    {
                        var crown = Hash(x / 2, y / 2) * 0.6f + Hash(x, y) * 0.4f;
                        var cover = Mathf.SmoothStep(0.12f, 0.5f, f);
                        if (crown < 0.25f + 0.75f * cover)
                            c = c.Lerp(canopy.Lerp(canopyLit, crown), Mathf.Clamp(cover * 1.1f, 0, 0.95f));
                    }
                    // Relief shading from the north-west.
                    var nrm = new Vector3(Height(wx - s, z) - Height(wx + s, z), 2 * s, Height(wx, z - s) - Height(wx, z + s)).Normalized();
                    var shade = Mathf.Clamp(0.78f + 0.4f * (nrm.Dot(light) - 0.55f) * 2f, 0.62f, 1.12f);
                    c = new Color(c.R * shade, c.G * shade, c.B * shade);
                    c = c.Lerp(Colors.White, (Hash(x + 7, y + 3) - 0.5f) * 0.04f);   // a little grain
                }
                var o = (y * n + x) * 3;
                px[o] = (byte)Mathf.Clamp(c.R * 255, 0, 255);
                px[o + 1] = (byte)Mathf.Clamp(c.G * 255, 0, 255);
                px[o + 2] = (byte)Mathf.Clamp(c.B * 255, 0, 255);
            }
        }

        void Plot(float wx, float wz, float radiusPx, Color c)
        {
            var cx = (wx + Half) / s - 0.5f;
            var cy = (wz + Half) / s - 0.5f;
            var r = Mathf.CeilToInt(radiusPx);
            for (var yy = (int)cy - r; yy <= (int)cy + r + 1; yy++)
                for (var xx = (int)cx - r; xx <= (int)cx + r + 1; xx++)
                {
                    if (xx < 0 || yy < 0 || xx >= n || yy >= n) continue;
                    var d = new Vector2(xx - cx, yy - cy).Length();
                    if (d > radiusPx + 0.5f) continue;
                    var a = Mathf.Clamp(radiusPx + 0.5f - d, 0, 1);
                    var o = (yy * n + xx) * 3;
                    px[o] = (byte)Mathf.Lerp(px[o], c.R * 255, a);
                    px[o + 1] = (byte)Mathf.Lerp(px[o + 1], c.G * 255, a);
                    px[o + 2] = (byte)Mathf.Lerp(px[o + 2], c.B * 255, a);
                }
        }

        // Town squares: green lawns.
        var park = new Color(0.40f, 0.55f, 0.27f);
        foreach (var (pc, ph) in _parks)
        {
            int x0 = (int)((pc.X - ph + Half) / s), x1 = (int)((pc.X + ph + Half) / s);
            int y0 = (int)((pc.Y - ph + Half) / s), y1 = (int)((pc.Y + ph + Half) / s);
            for (var yy = Math.Max(y0, 0); yy <= Math.Min(y1, n - 1); yy++)
                for (var xx = Math.Max(x0, 0); xx <= Math.Min(x1, n - 1); xx++)
                {
                    var o = (yy * n + xx) * 3;
                    px[o] = (byte)(park.R * 255); px[o + 1] = (byte)(park.G * 255); px[o + 2] = (byte)(park.B * 255);
                }
        }

        // Roads as seen from the air: a pale kerb/verge, dark asphalt, a dashed centre line on the highways.
        var roadCount = _roads.Count;
        foreach (var pass in new[] { 0, 1, 2 })
            for (var ri = 0; ri < roadCount + _streets.Count; ri++)
            {
                var (a, b, width) = ri < roadCount ? _roads[ri] : _streets[ri - roadCount];
                if (pass == 2 && (ri >= roadCount || clean)) continue;
                var len = a.DistanceTo(b);
                var steps = Mathf.CeilToInt(len / (s * 0.5f));
                var rad = pass == 2 ? 0.35f : Mathf.Max(width / s * 0.5f, 0.9f) + (pass == 0 ? 0.9f : 0);
                var col = clean ? (pass == 0 ? new Color(0.45f, 0.42f, 0.36f) : ri < roadCount ? new Color(0.98f, 0.88f, 0.55f) : new Color(0.97f, 0.97f, 0.95f))
                    : pass == 0 ? new Color(0.74f, 0.71f, 0.64f) : pass == 2 ? new Color(0.93f, 0.88f, 0.62f) : ri < roadCount ? new Color(0.30f, 0.30f, 0.31f) : new Color(0.36f, 0.36f, 0.36f);
                for (var i = 0; i <= steps; i++)
                {
                    if (pass == 2 && (i / 6) % 2 == 1) continue;
                    var p = a.Lerp(b, i / (float)steps);
                    Plot(p.X, p.Y, rad, col);
                }
            }

        // Roofs: terracotta tiles, grey fibre-cement, rusty tin or flat concrete (by building), each casting a
        // shadow to the south-east and with its ridge line along the long side.
        Color[] roofs = [new(0.62f, 0.32f, 0.22f), new(0.55f, 0.27f, 0.19f), new(0.50f, 0.50f, 0.48f), new(0.66f, 0.65f, 0.60f), new(0.45f, 0.34f, 0.26f), new(0.72f, 0.70f, 0.66f)];
        foreach (var pass in clean ? new[] { 1 } : new[] { 0, 1 })
        foreach (var (c0, hw, hd, yaw) in _footprints)
        {
            var c = pass == 0 ? c0 + new Vector3(2.2f, 0, 2.2f) : c0;
            var roof = roofs[(int)(Hash((int)c0.X, (int)c0.Z) * roofs.Length) % roofs.Length];
            var ext = new Vector2(hw, hd).Length();
            int x0 = (int)((c.X - ext + Half) / s), x1 = (int)((c.X + ext + Half) / s);
            int y0 = (int)((c.Z - ext + Half) / s), y1 = (int)((c.Z + ext + Half) / s);
            var toLocal = new Basis(Vector3.Up, yaw).Transposed();
            var ridgeAlongX = hw > hd;
            for (var yy = Math.Max(y0, 0); yy <= Math.Min(y1, n - 1); yy++)
                for (var xx = Math.Max(x0, 0); xx <= Math.Min(x1, n - 1); xx++)
                {
                    var l = toLocal * new Vector3(-Half + (xx + 0.5f) * s - c.X, 0, -Half + (yy + 0.5f) * s - c.Z);
                    if (Mathf.Abs(l.X) > hw + s * 0.3f || Mathf.Abs(l.Z) > hd + s * 0.3f) continue;
                    var o = (yy * n + xx) * 3;
                    Color cc;
                    if (clean) cc = Mathf.Abs(l.X) > hw - s * 0.7f || Mathf.Abs(l.Z) > hd - s * 0.7f ? new Color(0.5f, 0.47f, 0.43f) : new Color(0.8f, 0.76f, 0.7f);
                    else if (pass == 0) cc = new Color(px[o] / 255f, px[o + 1] / 255f, px[o + 2] / 255f).Darkened(0.42f);
                    else
                    {
                        // The two slopes of the roof catch the light differently; a fine dark eave line.
                        var across = ridgeAlongX ? l.Z / hd : l.X / hw;
                        cc = across < 0 ? roof.Lightened(0.12f) : roof.Darkened(0.1f);
                        if (Mathf.Abs(across) < 0.08f) cc = roof.Lightened(0.2f);
                        if (Mathf.Abs(l.X) > hw - s * 0.6f || Mathf.Abs(l.Z) > hd - s * 0.6f) cc = roof.Darkened(0.35f);
                    }
                    px[o] = (byte)(cc.R * 255); px[o + 1] = (byte)(cc.G * 255); px[o + 2] = (byte)(cc.B * 255);
                }
        }
        return Image.CreateFromData(n, n, false, Image.Format.Rgb8, px);
    }

    public Region? RegionAt(Vector3 p)
    {
        foreach (var r in Regions)
            if (new Vector2(p.X - r.Center.X, p.Z - r.Center.Z).Length() <= r.Radius) return r;
        return null;
    }

    public Vector3 Ground(float x, float z) => new(x, Height(x, z), z);

    public float ForestDensity(float x, float z) => Mathf.Clamp(_forest.GetNoise2D(x, z) * 3f, 0f, 1f) * (1 - CoastFactor(x, z));

    /// <param name="weeds">Grass: it pushes up through the cracked asphalt here and there (more at the edges).</param>
    public bool GroundFree(float x, float z, bool weeds = false)
    {
        if (Height(x, z) < WaterLevel + 0.3f) return false;
        if (EdgeNorm(x, z) > CoastR - 260 && CoastFactor(x, z) > 0.5f) return false;   // bare sand on the beach
        var road = RoadDistance(x, z);
        if (road < 6)
        {
            if (!weeds) return false;
            // Tufts along the cracks: patchy (a slow noise), denser near the verge, sparse down the middle.
            var patchy = Mathf.PosMod(Mathf.Sin(x * 0.37f) * 43.7f + Mathf.Sin(z * 0.41f + x * 0.05f) * 31.3f, 1f);
            if (patchy > 0.08f + road / 6f * 0.3f) return false;
        }
        var p = new Vector2(x, z);
        if (_blockerGrid.TryGetValue(((int)Mathf.Floor(x / BlockerCell), (int)Mathf.Floor(z / BlockerCell)), out var near))
        foreach (var bi in near)
        {
            var (c, half, yaw) = _blockers[bi];
            if (Mathf.Abs(p.X - c.X) > half.X + half.Y || Mathf.Abs(p.Y - c.Y) > half.X + half.Y) continue;
            var local = (p - c).Rotated(-yaw);
            if (Mathf.Abs(local.X) < half.X && Mathf.Abs(local.Y) < half.Y) return false;
        }
        var slope = Mathf.Abs(Height(x + 1, z) - Height(x - 1, z)) + Mathf.Abs(Height(x, z + 1) - Height(x, z - 1));
        return slope < 1.6f;
    }

    bool NearSite(float x, float z, float margin)
    {
        // The favela took the whole hillside: no woods within ~40 m of its last houses (a lone tree now and then).
        var fd = new Vector2(x - FavelaSpec.X, z - FavelaSpec.Z).Length();
        if (fd < FavelaSpec.R + 40 + margin && Mathf.PosMod(x * 12.9898f + z * 78.233f, 1f) > 0.04f) return true;
        foreach (var r in Regions)
            if (new Vector2(x - r.Center.X, z - r.Center.Z).Length() < r.Radius + margin) return true;
        return false;
    }

    // -----------------------------------------------------------------------
    // Build
    // -----------------------------------------------------------------------

    /// <param name="collision">False when another WorldGen in the same physics space already provides collision.</param>
    public void Build(Node3D root, bool visuals, bool collision = true)
    {
        _root = root;
        _visuals = visuals;
        _collision = collision;
        _batch = new StaticBatch(PropChunk, Half);
        _staticBody = new StaticBody3D { Name = "WorldStatic", CollisionLayer = LayerWorld, CollisionMask = 0 };
        root.AddChild(_staticBody);
        BuildTerrain();
        BuildSeaWall();
        BuildSites();
        BuildDressing();
        BuildForest();
        if (visuals)
        {
            BuildWater();
            FlushInstances();
            FlushGlass();
            _batch.Flush(_root, 1400);
            Streamer = RangeStreamer.Attach(_root);
        }
        if (visuals || collision)
        {
            var doors = new Node3D { Name = "Doors" };
            root.AddChild(doors);
            foreach (var def in Doors)
            {
                var node = Door.Create(def, visuals, collision);
                doors.AddChild(node);
                DoorNodes[def.Id] = node;
            }
        }
        // Spawns along the roads leaving Posto Rota 9 towards Vila Cinza, Santa Luzia, Porto Velho and the industrial district.
        var spawnRng = new Godot.RandomNumberGenerator { Seed = (ulong)Seed + 11 };
        int[] spawnRoads = [0, 3, 4, 5];
        for (var i = 0; i < 16; i++)
        {
            var (a, b, _) = _roads[spawnRoads[i % spawnRoads.Length]];
            var p = a.Lerp(b, spawnRng.RandfRange(0.35f, 0.75f)) + new Vector2(spawnRng.RandfRange(-12, 12), spawnRng.RandfRange(-12, 12));
            PlayerSpawns.Add(Ground(p.X, p.Y) + Vector3.Up * 1.2f);
        }
    }

    readonly Dictionary<(int Kind, int A, int B, int C), Shape3D> _shapeCache = new();
    /// <summary>Shared collision shapes for the thousands of trees and rocks, sizes rounded to 5 cm: every new shape
    /// takes a physics-server slot, and one per tree ran out of them (the world then failed to load).</summary>
    Shape3D SharedShape(int kind, Vector3 size)
    {
        var key = (kind, Mathf.RoundToInt(size.X * 20), Mathf.RoundToInt(size.Y * 20), Mathf.RoundToInt(size.Z * 20));
        if (_shapeCache.TryGetValue(key, out var s)) return s;
        var x = key.Item2 / 20f; var y = key.Item3 / 20f; var z = key.Item4 / 20f;
        s = kind switch
        {
            0 => new CylinderShape3D { Radius = x, Height = y },
            1 => new SphereShape3D { Radius = x },
            _ => new BoxShape3D { Size = new Vector3(x, y, z) },
        };
        return _shapeCache[key] = s;
    }
    Shape3D SharedCylinder(float radius, float height) => SharedShape(0, new Vector3(radius, height, 0));
    Shape3D SharedSphere(float radius) => SharedShape(1, new Vector3(radius, 0, 0));
    Shape3D SharedBox(Vector3 size) => SharedShape(2, size);

    /// <summary>Box collider shape shared by every box of the same size to the centimetre (the physics server has a
    /// hard limit on the number of shapes, and the town has hundreds of thousands of wall pieces).</summary>
    BoxShape3D ExactBox(Vector3 size)
    {
        var key = (Mathf.Max(1, Mathf.RoundToInt(size.X * 100)), Mathf.Max(1, Mathf.RoundToInt(size.Y * 100)), Mathf.Max(1, Mathf.RoundToInt(size.Z * 100)));
        if (_boxCache.TryGetValue(key, out var s)) return s;
        return _boxCache[key] = new BoxShape3D { Size = new Vector3(key.Item1, key.Item2, key.Item3) / 100f };
    }
    readonly Dictionary<(int, int, int), BoxShape3D> _boxCache = new();

    CollisionShape3D? Collider(Shape3D shape, Transform3D t)
    {
        if (!_collision) return null;
        var key = ((int)Mathf.Floor((t.Origin.X + Half) / Chunk), (int)Mathf.Floor((t.Origin.Z + Half) / Chunk));
        if (!_chunkBodies.TryGetValue(key, out var body))
        {
            body = new StaticBody3D { Name = $"Static_{key.Item1}_{key.Item2}", CollisionLayer = LayerWorld, CollisionMask = 0 };
            _root.AddChild(body);
            _chunkBodies[key] = body;
        }
        var cs = new CollisionShape3D { Shape = shape, Transform = t };
        body.AddChild(cs);
        return cs;
    }

    readonly Dictionary<(int, int), StaticBody3D> _bodyOnly = new();

    void BodyBlocker(Shape3D shape, Transform3D t)
    {
        var key = ((int)Mathf.Floor((t.Origin.X + Half) / Chunk), (int)Mathf.Floor((t.Origin.Z + Half) / Chunk));
        if (!_bodyOnly.TryGetValue(key, out var body))
        {
            body = new StaticBody3D { Name = $"Bars_{key.Item1}_{key.Item2}", CollisionLayer = LayerBodyOnly, CollisionMask = 0 };
            _root.AddChild(body);
            _bodyOnly[key] = body;
        }
        body.AddChild(new CollisionShape3D { Shape = shape, Transform = t });
    }

    /// <summary>A window pane: its own collider (so a shot knows it hit glass) and an instanced visual that can be
    /// hidden on its own when the glass breaks.</summary>
    void Pane(Transform3D xf, Vector3 size, Material glass)
    {
        // A year of storms, looters and stray shots: about one pane in seven is already gone (the same on every
        // machine, so the server and the clients agree on which windows exist).
        var o = xf.Origin;
        var fate = Mathf.PosMod(o.X * 0.7319f + o.Z * 1.4137f + o.Y * 2.917f + Mathf.Sin(o.X * 0.113f + o.Z * 0.071f) * 37.1f, 1f);
        // Boarded up by someone who tried to hold out (planks nailed across, visual only), glass or no glass.
        if (_visuals && fate is >= 0.2f and < 0.36f && size.Y > Mathf.Min(size.X, size.Z)) BoardUp(xf, size, fate);
        if (fate < 0.3f) return;   // about a third of the panes are gone
        var id = Windows.Count;
        Windows.Add(new WindowDef(id, xf, size));
        if (_collision)
        {
            // A little thicker than the glass so fast rays and players never slip through it.
            var thick = size.X <= size.Y && size.X <= size.Z ? size with { X = 0.07f } : size.Z <= size.Y ? size with { Z = 0.07f } : size with { Y = 0.07f };
            if (Collider(ExactBox(thick), xf) is { } cs)
            {
                cs.SetMeta("window", id);
                _windowShapes[id] = cs;
            }
        }
        if (_visuals)
        {
            var key = ((int)Mathf.Floor((xf.Origin.X + Half) / PropChunk), (int)Mathf.Floor((xf.Origin.Z + Half) / PropChunk), glass);
            if (!_glassGroups.TryGetValue(key, out var list)) _glassGroups[key] = list = [];
            list.Add((id, xf * Transform3D.Identity.Scaled(size)));
        }
    }

    static Material? _boards;

    /// <summary>Three or four rough planks nailed across a window, on its outer or inner face.</summary>
    void BoardUp(Transform3D xf, Vector3 size, float fate)
    {
        _boards ??= Tex("brown_planks_05", 1.1f, new Color(0.5f, 0.43f, 0.34f));
        var alongX = size.X > size.Z;
        var width = alongX ? size.X : size.Z;
        var side = fate < 0.28f ? 1f : -1f;
        var n = (alongX ? new Vector3(0, 0, 1) : new Vector3(1, 0, 0)) * side * 0.06f;
        var count = fate < 0.26f ? 3 : 4;
        for (var i = 0; i < count; i++)
        {
            var y = (i + 0.5f) / count * size.Y - size.Y / 2;
            var tilt = Mathf.Sin(fate * 97f + i * 2.3f) * 0.12f;
            var len = width * 1.18f;
            var plank = alongX ? new Vector3(len, 0.13f, 0.025f) : new Vector3(0.025f, 0.13f, len);
            var rot = alongX ? new Basis(Vector3.Back, tilt) : new Basis(Vector3.Right, tilt);
            _batch.Box(_boards, xf * new Transform3D(rot, n + new Vector3(0, y, 0)), plank);
        }
    }

    void FlushGlass()
    {
        foreach (var ((cx, cz, mat), list) in _glassGroups)
        {
            var center = new Vector3(cx * PropChunk - Half + PropChunk / 2f, 0, cz * PropChunk - Half + PropChunk / 2f);
            var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = new BoxMesh { Size = Vector3.One, Material = mat }, InstanceCount = list.Count };
            for (var i = 0; i < list.Count; i++)
            {
                mm.SetInstanceTransform(i, list[i].Xf with { Origin = list[i].Xf.Origin - center });
                _windowPanes[list[i].Id] = (mm, i);
            }
            var node = new MultiMeshInstance3D { Name = "Glass", Multimesh = mm, Position = center, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            _root.AddChild(node);
            _ranged.Add((node, 0, 700, false));
        }
        _glassGroups.Clear();
    }

    /// <summary>The pane is gone: no glass drawn, nothing to stop a bullet or a body.</summary>
    public void BreakWindow(int id)
    {
        if (!BrokenWindows.Add(id)) return;
        if (_windowShapes.TryGetValue(id, out var cs) && GodotObject.IsInstanceValid(cs)) cs.SetDeferred(CollisionShape3D.PropertyName.Disabled, true);
        if (_windowPanes.TryGetValue(id, out var pane))
            pane.Mm.SetInstanceTransform(pane.Index, new Transform3D(new Basis(Vector3.Zero, Vector3.Zero, Vector3.Zero), Vector3.Zero));
    }

    /// <summary>Window whose collider a ray hit (from IntersectRay's "collider" and "shape"), or -1.</summary>
    public static int WindowFromHit(Godot.Collections.Dictionary hit)
    {
        if (hit.Count == 0 || hit["collider"].AsGodotObject() is not CollisionObject3D co) return -1;
        var owner = co.ShapeFindOwner(hit["shape"].AsInt32());
        return co.ShapeOwnerGetOwner(owner) is Node n && n.HasMeta("window") ? n.GetMeta("window").AsInt32() : -1;
    }

    // -----------------------------------------------------------------------
    // Terrain (two levels of detail) and water
    // -----------------------------------------------------------------------

    void BuildTerrain()
    {
        lock (HeightCache)
        {
            if (!HeightCache.TryGetValue(Seed, out _heights))
            {
                // The shaped terrain is evaluated on a 2 m grid (4.2 M samples) and bilinearly refined to the 1 m grid
                // used by collision and the near terrain (16.8 M samples).
                const int cr = Size / 2 + 1;
                var coarse = new float[cr * cr];
                System.Threading.Tasks.Parallel.For(0, cr, z =>
                {
                    for (var x = 0; x < cr; x++) coarse[z * cr + x] = AnalyticHeight(x * 2 - Half, z * 2 - Half);
                });
                var h = new float[Res * Res];
                System.Threading.Tasks.Parallel.For(0, Res, z =>
                {
                    var cz = Math.Min(z / 2, cr - 2);
                    var fz = (z - cz * 2) * 0.5f;
                    for (var x = 0; x < Res; x++)
                    {
                        var cx = Math.Min(x / 2, cr - 2);
                        var fx = (x - cx * 2) * 0.5f;
                        var a = coarse[cz * cr + cx];
                        var b = coarse[cz * cr + cx + 1];
                        var c = coarse[(cz + 1) * cr + cx];
                        var d = coarse[(cz + 1) * cr + cx + 1];
                        h[z * Res + x] = Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fz);
                    }
                });
                HeightCache[Seed] = _heights = h;
            }
        }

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
        if (AssetLib.Texture(T + "coast_sand_01/coast_sand_01_diff.jpg") is not null && AssetLib.Texture(T + "leafy_grass/leafy_grass_diff.jpg") is not null)
        {
            Set("lush_albedo", T + "leafy_grass/leafy_grass_diff.jpg");
            Set("lush_normal", T + "leafy_grass/leafy_grass_nor.jpg");
            Set("leaves_albedo", T + "forest_leaves_02/forest_leaves_02_diff.jpg");
            Set("leaves_normal", T + "forest_leaves_02/forest_leaves_02_nor.jpg");
            Set("sand_albedo", T + "coast_sand_01/coast_sand_01_diff.jpg");
            Set("sand_normal", T + "coast_sand_01/coast_sand_01_nor.jpg");
            Set("sand_rough", T + "coast_sand_01/coast_sand_01_rough.jpg");
            mat.SetShaderParameter("has_extra", true);
        }
        Set("road_albedo", T + "asphalt_02/asphalt_02_diff.jpg");
        Set("road_normal", T + "asphalt_02/asphalt_02_nor.jpg");
        mat.SetShaderParameter("road_mask", RoadMask());
        mat.SetShaderParameter("world_size", (float)Size);
        mat.SetShaderParameter("coast_r", CoastR);

        // Far: 128 m tiles on a 4 m grid for the whole map. Near: 1 m tiles streamed around the camera (16.8 M vertices
        // for the full map would not fit in memory); a far tile hides once its four near tiles are in. Skirts hide seams.
        var streamer = new TerrainStreamer(this, mat) { Name = "TerrainNear" };
        _root.AddChild(streamer);
        for (var cz = 0; cz < Size; cz += FarTile)
        for (var cx = 0; cx < Size; cx += FarTile)
        {
            var far = new MeshInstance3D
            {
                Mesh = TerrainChunk(cx, cz, FarTile, 4), MaterialOverride = mat, Position = TileCenter(cx, cz, FarTile), Name = $"TerrainFar_{cx}_{cz}",
                // The ground never casts shadows (near or far): its self-shadowing showed up as blocky dark squares
                // (shadow-map texels at a low sun) and as hill shadows ending in straight lines at the streamed tiles.
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            };
            _root.AddChild(far);
            streamer.Far[(cx / FarTile, cz / FarTile)] = far;
        }
    }

    internal const int FarTile = 128;
    internal static Vector3 TileCenter(int cx, int cz, int n) => new(cx - Half + n / 2f, 0, cz - Half + n / 2f);
    internal Godot.Collections.Array NearTile(int cx, int cz) => TerrainArrays(cx, cz, Chunk, 1);
    internal const int NearTileSize = Chunk;

    /// <summary>Road coverage (1 px per 2 m): 1 on the asphalt, fading over the shoulders.</summary>
    ImageTexture RoadMask()
    {
        const int px = Size / 2;
        var data = new byte[px * px];
        System.Threading.Tasks.Parallel.For(0, px, y =>
        {
            for (var x = 0; x < px; x++)
            {
                var d = RoadDistance(x * 2 - Half, y * 2 - Half);
                data[y * px + x] = (byte)(255 * (1f - Mathf.SmoothStep(3.5f, 6.5f, d)));
            }
        });
        var img = Image.CreateFromData(px, px, false, Image.Format.L8, data);
        img.GenerateMipmaps();
        return ImageTexture.CreateFromImage(img);
    }

    ArrayMesh TerrainChunk(int x0, int z0, int n, int step)
    {
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, TerrainArrays(x0, z0, n, step));
        return mesh;
    }

    /// <summary>Vertex data for one terrain tile (pure math on the height grid, safe to run on a worker thread).</summary>
    internal Godot.Collections.Array TerrainArrays(int x0, int z0, int n, int step)
    {
        var cells = n / step;
        var w = cells + 1;
        var skirtCount = 4 * w;
        var verts = new Vector3[w * w + skirtCount];
        var normals = new Vector3[verts.Length];
        var tangents = new float[verts.Length * 4];
        var idx = new List<int>(cells * cells * 6 + skirtCount * 6);
        var offset = new Vector3(x0 - Half + n / 2f, 0, z0 - Half + n / 2f);
        void Vertex(int i, int gx, int gz, float drop)
        {
            verts[i] = new Vector3(gx - Half, H(gx, gz) - drop, gz - Half) - offset;
            var dx = H(gx + step, gz) - H(gx - step, gz);
            var dz = H(gx, gz + step) - H(gx, gz - step);
            normals[i] = new Vector3(-dx, 2f * step, -dz).Normalized();
            var t = new Vector3(2f * step, dx, 0).Normalized();
            tangents[i * 4] = t.X; tangents[i * 4 + 1] = t.Y; tangents[i * 4 + 2] = t.Z; tangents[i * 4 + 3] = 1;
        }
        for (var z = 0; z < w; z++)
        for (var x = 0; x < w; x++)
            Vertex(z * w + x, x0 + x * step, z0 + z * step, 0);
        for (var z = 0; z < cells; z++)
        for (var x = 0; x < cells; x++)
        {
            var i = z * w + x;
            idx.Add(i); idx.Add(i + 1); idx.Add(i + w);
            idx.Add(i + 1); idx.Add(i + w + 1); idx.Add(i + w);
        }
        // Skirts: a 3 m curtain hanging from each edge, double-sided by emitting both windings.
        var s = w * w;
        var edges = new (Func<int, int> Top, Func<int, (int, int)> G)[]
        {
            (k => k, k => (x0 + k * step, z0)), (k => (w - 1) * w + k, k => (x0 + k * step, z0 + n)),
            (k => k * w, k => (x0, z0 + k * step)), (k => k * w + w - 1, k => (x0 + n, z0 + k * step)),
        };
        foreach (var (top, g) in edges)
        {
            for (var k = 0; k < w; k++) { var (gx, gz) = g(k); Vertex(s + k, gx, gz, 3f); }
            for (var k = 0; k < w - 1; k++)
            {
                int a = top(k), b = top(k + 1), c = s + k, d = s + k + 1;
                idx.Add(a); idx.Add(b); idx.Add(c); idx.Add(b); idx.Add(d); idx.Add(c);
                idx.Add(a); idx.Add(c); idx.Add(b); idx.Add(b); idx.Add(c); idx.Add(d);
            }
            s += w;
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.Tangent] = tangents;
        arrays[(int)Mesh.ArrayType.Index] = idx.ToArray();
        return arrays;
    }

    float H(int gx, int gz) => _heights![Math.Clamp(gz, 0, Res - 1) * Res + Math.Clamp(gx, 0, Res - 1)];

    const int ShoreSamples = 1400;
    readonly float[] _shoreR = new float[ShoreSamples];

    /// <summary>How far out to sea a point is, in metres past the waist-deep line (negative: inland or in the shallows).</summary>
    public float Offshore(Vector3 p)
    {
        var ax = p.X * p.X; var az = p.Z * p.Z;
        var e = Mathf.Pow(ax * ax + az * az, 0.25f);
        var i = (int)Mathf.PosMod(Mathf.Round(Mathf.Atan2(p.Z, p.X) / Mathf.Tau * ShoreSamples), ShoreSamples);
        return e - _shoreR[i];
    }

    /// <summary>
    /// The shoreline (where the sea gets about waist deep), all the way round. The open sea is swimmable: what waits
    /// out there is the shark (see ServerGame.TickSharks); a far barrier just keeps anyone off the edge of the map.
    /// </summary>
    void BuildSeaWall()
    {
        const int n = ShoreSamples;
        var pts = new Vector2[n];
        for (var i = 0; i < n; i++)
        {
            var a = i * Mathf.Tau / n;
            var c = Mathf.Cos(a); var s = Mathf.Sin(a);
            var dir = new Vector2(c, s) / Mathf.Pow(c * c * c * c + s * s * s * s, 0.25f);   // unit rounded-square norm
            var r = CoastR - 200;
            while (r < CoastR + 260 && Height(dir.X * r, dir.Y * r) > WaterLevel - 1.0f) r += 2;
            _shoreR[i] = r;
            pts[i] = dir * Mathf.Min(r + 300, Half + 300);
        }
        if (!_collision) return;
        for (var i = 0; i < n; i++)
        {
            var a = pts[i];
            var b = pts[(i + 1) % n];
            var mid = (a + b) / 2;
            var len = a.DistanceTo(b) + 1.5f;
            var yaw = Mathf.Atan2(b.X - a.X, b.Y - a.Y);
            Collider(SharedBox(new Vector3(1, 80, len)), new Transform3D(new Basis(Vector3.Up, yaw), new Vector3(mid.X, 10, mid.Y)));
        }
    }

    void BuildWater()
    {
        // One ocean plane for the sea around the island and every lake (they share the water level): rolling swell
        // and breaking foam at sea, calm water inland, colour by depth.
        var ocean = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/ocean.gdshader") };
        ocean.SetShaderParameter("coast_r", CoastR);
        // Dense patch round the camera whose vertices ride the swell (the far plane stays flat, cut away under it).
        var near = (ShaderMaterial)ocean.Duplicate();
        near.SetShaderParameter("displaced", true);
        _root.AddChild(new OceanPatch(ocean, near, WaterLevel)
        {
            Name = "OceanNear", Mesh = new PlaneMesh { Size = new Vector2(OceanPatch.Radius * 2, OceanPatch.Radius * 2), SubdivideWidth = 280, SubdivideDepth = 280 },
            MaterialOverride = near, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, ExtraCullMargin = 4,
        });
        _root.AddChild(new MeshInstance3D
        {
            Name = "Ocean", Mesh = new PlaneMesh { Size = new Vector2(Size + 9000, Size + 9000) }, MaterialOverride = ocean,
            Position = new Vector3(0, WaterLevel, 0), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            ExtraCullMargin = 2000,
        });
    }

    // -----------------------------------------------------------------------
    // Instancing helpers
    // -----------------------------------------------------------------------

    /// <param name="shadowProxy">Invisible, shadow-only copy (a cheap LOD standing in for a detailed mesh in the shadow maps).</param>
    void Instance(Mesh mesh, Transform3D t, float rangeEnd, bool shadows = true, float rangeBegin = 0, int chunkSize = PropChunk, bool shadowProxy = false)
    {
        if (!_visuals) return;
        var cx = (int)Mathf.Floor((t.Origin.X + Half) / chunkSize);
        var cz = (int)Mathf.Floor((t.Origin.Z + Half) / chunkSize);
        var mode = shadowProxy ? 2 : shadows ? 1 : 0;
        var key = (cx, cz, mesh, mode * 100000 + chunkSize);
        if (!_instances.TryGetValue(key, out var e)) e = ([], rangeBegin, rangeEnd, mode, chunkSize);
        e.T.Add(t);
        _instances[key] = e;
    }

    void FlushInstances()
    {
        var made = 0;
        if (OS.GetCmdlineUserArgs().Contains("--autotest"))
        {
            var singles = _instances.Values.Count(v => v.T.Count == 1);
            var few = _instances.Values.Count(v => v.T.Count is > 1 and <= 4);
            var meshes = _instances.Keys.Select(k => k.Item3).Distinct().Count();
            var byChunk = _instances.Values.GroupBy(v => v.ChunkSize).Select(g => $"{g.Key}:{g.Count()}");
            GD.Print($"[autotest] instancing groups={_instances.Count} singles={singles} few={few} meshes={meshes} chunks={string.Join(",", byChunk)}");
        }
        foreach (var ((cx, cz, mesh, _), e) in _instances)
        {
            if (++made % 300 == 0) AssetLib.GpuSync();
            var cs = e.ChunkSize;
            var center = new Vector3(cx * cs - Half + cs / 2f, 0, cz * cs - Half + cs / 2f);
            var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh, InstanceCount = e.T.Count };
            for (var i = 0; i < e.T.Count; i++) mm.SetInstanceTransform(i, e.T[i] with { Origin = e.T[i].Origin - center });
            var node = new MultiMeshInstance3D
            {
                Multimesh = mm, Position = center,
                CastShadow = e.Shadow switch { 2 => GeometryInstance3D.ShadowCastingSetting.ShadowsOnly, 1 => GeometryInstance3D.ShadowCastingSetting.On, _ => GeometryInstance3D.ShadowCastingSetting.Off },
                VisibilityRangeFadeMode = e.Shadow == 2 ? GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled : GeometryInstance3D.VisibilityRangeFadeModeEnum.Self,
            };
            _root.AddChild(node);
            _ranged.Add((node, e.Begin, e.End, e.Shadow == 2));
        }
        _instances.Clear();
        ApplyDrawDistance();
        if (!_lodHooked) { _lodHooked = true; Graphics.Changed += ApplyDrawDistance; }
    }

    bool _lodHooked;

    /// <summary>Draw distances scale with the graphics preset; shadow proxies follow the shadow distance.</summary>
    void ApplyDrawDistance()
    {
        var k = Graphics.DrawDistanceScale;
        _ranged.RemoveAll(r => !GodotObject.IsInstanceValid(r.Node));
        foreach (var (node, begin, end, proxy) in _ranged)
        {
            var b = begin * k;
            var e = proxy ? Mathf.Min(end, Graphics.ShadowDistance + 10) : end * k;
            node.VisibilityRangeBegin = b;
            node.VisibilityRangeBeginMargin = b > 0 ? 8 : 0;
            node.VisibilityRangeEnd = e;
            node.VisibilityRangeEndMargin = proxy ? 0 : 8;
        }
    }

    // -----------------------------------------------------------------------
    // Building blocks
    // -----------------------------------------------------------------------

    /// <summary>Solid box: collision (optional) + batched visual.</summary>
    void Box(Vector3 center, Vector3 size, float yaw, Material? mat, bool collide = true)
    {
        var basis = new Basis(Vector3.Up, yaw);
        if (collide && _collision) Collider(ExactBox(size), new Transform3D(basis, center));
        if (_visuals && mat is not null) _batch.Box(mat, new Transform3D(basis, center), size);
    }

    static Material? _streakMat, _grimeMat;

    /// <summary>Weathering decals: dark rain streaks running down from a sill / slab edge (dark at the top, in
    /// uneven drips), or the grime splashed up the base of a wall (dark at the bottom).</summary>
    static Material Weathering(bool grime)
    {
        ref var cached = ref grime ? ref _grimeMat : ref _streakMat;
        if (cached is not null) return cached;
        const int wpx = 48, hpx = 64;
        var img = Image.CreateEmpty(wpx, hpx, true, Image.Format.Rgba8);
        var r = new Godot.RandomNumberGenerator { Seed = grime ? 7u : 3u };
        var drip = new float[wpx];
        for (var x = 0; x < wpx; x++) drip[x] = grime ? r.RandfRange(0.75f, 1f) : Mathf.Pow(r.Randf(), 2.2f);
        for (var x = 1; x < wpx - 1; x++) drip[x] = (drip[x - 1] + 2 * drip[x] + drip[x + 1]) / 4;
        for (var y = 0; y < hpx; y++)
            for (var x = 0; x < wpx; x++)
            {
                var v = y / (hpx - 1f);
                var edge = Mathf.SmoothStep(0, 0.12f, x / (wpx - 1f)) * Mathf.SmoothStep(0, 0.12f, 1 - x / (wpx - 1f));
                var a = grime ? 0.85f * Mathf.Pow(v, 2.0f) * drip[x]
                              : 0.78f * Mathf.Pow(1 - Mathf.Clamp(v / (0.25f + 0.75f * drip[x]), 0, 1), 1.4f) * (0.35f + 0.65f * drip[x]);
                img.SetPixel(x, y, grime ? new Color(0.08f, 0.09f, 0.05f, a * edge) : new Color(0.07f, 0.065f, 0.05f, a * edge));
            }
        img.GenerateMipmaps();
        return cached = new StandardMaterial3D
        {
            AlbedoTexture = ImageTexture.CreateFromImage(img), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, Roughness = 0.95f,
            TextureRepeat = false, ShadingMode = BaseMaterial3D.ShadingModeEnum.PerPixel,
        };
    }

    /// <summary>A weathering decal on a wall face: centre (lx, top − h/2, lz) in the building frame, facing
    /// <paramref name="faceYaw"/> (0 = +Z, the front), width × height in metres. Visual only.</summary>
    void Stain(Basis basis, Vector3 pos, float lx, float top, float lz, float faceYaw, float width, float height, bool grime = false)
    {
        if (!_visuals) return;
        var b = basis * new Basis(Vector3.Up, faceYaw);
        _batch.Panel(Weathering(grime), new Transform3D(b, pos + basis * new Vector3(lx, top - height / 2, lz)), new Vector2(width, height));
    }

    /// <summary>Weathering on the four walls of a box building: grime along the base, streaks under the eaves and
    /// under every window sill.</summary>
    void Weather(Basis basis, Vector3 pos, float w, float d, float y0, float wallTop, IEnumerable<Hole> front, IEnumerable<Hole> back, Godot.RandomNumberGenerator vr)
    {
        if (!_visuals) return;
        const float o = 0.006f;
        foreach (var (lz, yaw, len) in new[] { (d / 2 + o, 0f, w), (-d / 2 - o, Mathf.Pi, w) })
            Stain(basis, pos, 0, y0 + 0.9f, lz, yaw, len, 0.9f, grime: true);
        foreach (var (lx, yaw, len) in new[] { (w / 2 + o, Mathf.Pi / 2, d), (-w / 2 - o, -Mathf.Pi / 2, d) })
            Stain(basis, pos, lx, y0 + 0.9f, 0, yaw, len, 0.9f, grime: true);
        foreach (var hole in front) if (!hole.Pass) Stain(basis, pos, hole.C + vr.RandfRange(-0.1f, 0.1f), hole.B - 0.06f, d / 2 + o, 0, hole.W * vr.RandfRange(0.7f, 1.1f), vr.RandfRange(0.6f, 1.2f));
        foreach (var hole in back) if (!hole.Pass) Stain(basis, pos, hole.C, hole.B - 0.06f, -d / 2 - o, Mathf.Pi, hole.W * vr.RandfRange(0.7f, 1.1f), vr.RandfRange(0.6f, 1.2f));
        for (var i = 0; i < 3 + (int)(w / 4); i++)
        {
            Stain(basis, pos, vr.RandfRange(-w / 2 + 0.6f, w / 2 - 0.6f), wallTop, d / 2 + o, 0, vr.RandfRange(0.5f, 1.4f), vr.RandfRange(0.7f, 1.6f));
            Stain(basis, pos, vr.RandfRange(-w / 2 + 0.6f, w / 2 - 0.6f), wallTop, -d / 2 - o, Mathf.Pi, vr.RandfRange(0.5f, 1.4f), vr.RandfRange(0.7f, 1.6f));
        }
        // Nobody has touched it for a year: green damp and moss creeping up from the ground, ivy climbing a wall or
        // two, and paint and render flaking off in patches.
        const float out2 = 0.045f;   // proud of the render coat and the painted barrado band
        var faces = new[] { (0f, d / 2 + out2, 0f, w), (0f, -d / 2 - out2, Mathf.Pi, w), (w / 2 + out2, 0f, Mathf.Pi / 2, d), (-w / 2 - out2, 0f, -Mathf.Pi / 2, d) };
        foreach (var (fx, fz, yaw, len) in faces)
        {
            Patch(MossBand, basis, pos, fx, fz, yaw, 0, y0 + 0.55f, len, 1.1f);
            // Cracks in the render from settling and a year of sun and rain.
            for (var i = 0; i < (len > 5 ? 2 : 1); i++)
                if (vr.Randf() < 0.65f)
                {
                    var cs = vr.RandfRange(0.9f, 2.0f);
                    Patch(Crack, basis, pos, fx * 1.002f, fz * 1.002f, yaw, vr.RandfRange(-len / 2 + 0.6f, len / 2 - 0.6f), vr.RandfRange(y0 + 0.6f, Mathf.Max(y0 + 0.7f, wallTop - 0.8f)), cs, cs * vr.RandfRange(0.8f, 1.3f));
                }
            for (var i = 0; i < 1 + (int)(len / 3); i++)
            {
                var at = vr.RandfRange(-len / 2 + 0.5f, len / 2 - 0.5f);
                if (vr.Randf() < 0.55f) Patch(Peel, basis, pos, fx, fz, yaw, at, vr.RandfRange(y0 + 0.8f, wallTop - 0.6f), vr.RandfRange(0.5f, 1.4f), vr.RandfRange(0.4f, 1.1f));
            }
            if (vr.Randf() < 0.6f)
            {
                var hgt = Mathf.Min(wallTop - y0 + 0.3f, vr.RandfRange(2.4f, 5.5f));
                var at = vr.RandfRange(-len / 2 + 0.8f, len / 2 - 0.8f);
                if (fz > 0 && Mathf.Abs(at) < 1.6f) at = (at < 0 ? -1 : 1) * Mathf.Min(len / 2 - 0.8f, Mathf.Abs(at) + 1.6f);   // keep the front door clear
                Patch(Ivy, basis, pos, fx, fz, yaw, at, y0 + hgt / 2, vr.RandfRange(1.6f, 3.2f), hgt);
                Patch(Ivy, basis, pos, fx, fz, yaw, at + vr.RandfRange(-0.4f, 0.4f), y0 + hgt * 0.3f, vr.RandfRange(1.4f, 2.8f), hgt * 0.6f);
            }
        }
        // Messages sprayed by survivors and looters on about one building in five.
        if (vr.Randf() < 0.38f)
        {
            var (fx, fz, yaw, len) = faces[vr.Randf() < 0.6f ? 0 : vr.RandiRange(1, 3)];   // mostly where people pass
            var msg = Sprayed[vr.RandiRange(0, Sprayed.Length - 1)];
            var pick = vr.Randf();
            var paint = pick < 0.5f ? new Color(0.78f, 0.1f, 0.07f) : pick < 0.8f ? new Color(0.92f, 0.92f, 0.88f) : new Color(0.05f, 0.05f, 0.05f);
            var along = vr.RandfRange(-len / 2 + 1.8f, len / 2 - 1.8f);
            if (len < 4f || fz > 0 && Mathf.Abs(along) < 1.4f) along = len < 4f ? 0 : (along < 0 ? -1 : 1) * Mathf.Min(len / 2 - 1.8f, Mathf.Abs(along) + 1.4f);
            var b = basis * new Basis(Vector3.Up, yaw) * new Basis(Vector3.Back, vr.RandfRange(-0.08f, 0.08f));
            var local = new Vector3(fx, y0 + vr.RandfRange(1.3f, 2.0f), fz) + new Basis(Vector3.Up, yaw) * new Vector3(along, 0, 0.012f);
            _root.AddChild(new Label3D
            {
                Text = msg, FontSize = 96, PixelSize = Mathf.Min(0.0085f, (len - 0.6f) / (msg.Length * 60f)), Modulate = paint, OutlineSize = 0,
                Shaded = true, DoubleSided = false, VisibilityRangeEnd = 90, AlphaCut = Label3D.AlphaCutMode.Discard,
                Transform = new Transform3D(b, pos + basis * local),
            });
        }
    }

    static readonly string[] Sprayed =
    [
        "SOCORRO", "AJUDA", "NÃO ENTRE", "INFECTADOS DENTRO", "SAQUEADO", "FUJAM", "3 VIVOS AQUI", "LIMPO", "NÃO TEM COMIDA",
        "FOMOS PRO NORTE", "DEUS NOS PERDOE", "MORTOS LÁ DENTRO", "MÃE TE AMO", "PERIGO", "EVITE A CIDADE", "ÁGUA NA IGREJA",
    ];

    static StandardMaterial3D? _moss, _ivy, _peel;
    static StandardMaterial3D MossBand => _moss ??= Blotch(new Color(0.17f, 0.24f, 0.08f), 0.9f, false);

    /// <summary>A sheet of ivy: hundreds of small leaves in mixed greens, thick at the foot and thinning into ragged
    /// tendrils towards the top, with bare gaps where the wall shows through.</summary>
    static StandardMaterial3D MakeIvy()
    {
        const int w = 128, h = 256;
        var img = Image.CreateEmpty(w, h, true, Image.Format.Rgba8);
        img.Fill(new Color(0.12f, 0.17f, 0.07f, 0f));
        var r = new Godot.RandomNumberGenerator { Seed = 913 };
        var reach = new FastNoiseLite { Seed = 5, Frequency = 0.035f, FractalOctaves = 3 };
        for (var k = 0; k < 4200; k++)
        {
            var x = r.RandfRange(0, w);
            var v = Mathf.Pow(r.Randf(), 0.7f);   // more leaves low down
            var y = (1 - v) * h;
            // Ragged top: each column reaches a different height; the edges thin out too.
            var top = 0.35f + 0.6f * (0.5f + 0.5f * reach.GetNoise1D(x * 2));
            var edge = Mathf.SmoothStep(0, 0.18f, x / w) * Mathf.SmoothStep(0, 0.18f, 1 - x / w);
            if (v > top || r.Randf() > edge) continue;
            var shade = r.RandfRange(0, 1);
            var c = new Color(0.1f, 0.16f, 0.05f).Lerp(new Color(0.3f, 0.42f, 0.14f), shade);
            if (r.Randf() < 0.08f) c = c.Lerp(new Color(0.42f, 0.33f, 0.12f), 0.6f);   // a few dry, yellowed leaves
            var rad = r.RandfRange(1.6f, 3.4f);
            for (var dy = -4; dy <= 4; dy++)
                for (var dx = -4; dx <= 4; dx++)
                {
                    var px = (int)x + dx; var py = (int)y + dy;
                    if (px < 0 || py < 0 || px >= w || py >= h) continue;
                    var d = Mathf.Sqrt(dx * dx * 1.3f + dy * dy) / rad;
                    if (d > 1) continue;
                    img.SetPixel(px, py, (c * (0.8f + 0.2f * (1 - d))) with { A = 1 });
                }
        }
        img.GenerateMipmaps();
        return new StandardMaterial3D
        {
            AlbedoTexture = ImageTexture.CreateFromImage(img), Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor, AlphaScissorThreshold = 0.5f,
            Roughness = 0.8f, TextureRepeat = false, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };
    }
    static StandardMaterial3D Ivy => _ivy ??= MakeIvy();
    static StandardMaterial3D? _roofDust;
    /// <summary>Pale dried silt and bird mess that a year of rain leaves on a flat roof (shows on dark roofing).</summary>
    static StandardMaterial3D RoofDust => _roofDust ??= Blotch(new Color(0.6f, 0.56f, 0.47f), 0.75f, true);
    static StandardMaterial3D? _crack;
    static StandardMaterial3D Crack => _crack ??= MakeCrack();

    /// <summary>A branching crack in plaster: thin dark jagged lines from a centre, forking as they go.</summary>
    static StandardMaterial3D MakeCrack()
    {
        const int n = 192;
        var img = Image.CreateEmpty(n, n, true, Image.Format.Rgba8);
        img.Fill(new Color(0.1f, 0.09f, 0.08f, 0f));
        var r = new Godot.RandomNumberGenerator { Seed = 77 };
        void Branch(Vector2 p, float ang, float life, float width)
        {
            while (life > 0)
            {
                ang += r.RandfRange(-0.5f, 0.5f);
                var step = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * 1.5f;
                p += step;
                if (p.X < 2 || p.Y < 2 || p.X > n - 3 || p.Y > n - 3) return;
                var wpx = Mathf.Max(0.6f, width * life / 60f);
                for (var dy = -2; dy <= 2; dy++)
                    for (var dx = -2; dx <= 2; dx++)
                    {
                        var d = Mathf.Sqrt(dx * dx + dy * dy);
                        if (d > wpx + 0.5f) continue;
                        var a = Mathf.Clamp(wpx + 0.5f - d, 0, 1) * 0.9f;
                        var x = (int)p.X + dx; var y = (int)p.Y + dy;
                        if (img.GetPixel(x, y).A < a) img.SetPixel(x, y, new Color(0.08f, 0.07f, 0.06f, a));
                    }
                life -= 1;
                if (r.Randf() < 0.035f) Branch(p, ang + r.RandfRange(0.5f, 1.1f) * (r.Randf() < 0.5f ? -1 : 1), life * 0.6f, width * 0.7f);
            }
        }
        var c = new Vector2(n / 2f, n / 2f);
        for (var i = 0; i < 4; i++) Branch(c, i * Mathf.Tau / 4 + r.RandfRange(-0.4f, 0.4f), r.RandfRange(40, 65), 1.8f);
        img.GenerateMipmaps();
        return new StandardMaterial3D
        {
            AlbedoTexture = ImageTexture.CreateFromImage(img), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, Roughness = 1, TextureRepeat = false,
        };
    }
    static StandardMaterial3D Peel => _peel ??= Blotch(new Color(0.6f, 0.57f, 0.5f), 0.7f, true);

    /// <summary>A decal on one wall face of a box building: face centre (fx, fz) facing yaw, centred at
    /// <paramref name="along"/> metres along the wall and height <paramref name="cy"/>.</summary>
    void Patch(Material m, Basis basis, Vector3 pos, float fx, float fz, float yaw, float along, float cy, float pw, float ph)
    {
        var b = new Basis(Vector3.Up, yaw);
        var local = new Vector3(fx, cy, fz) + b * new Vector3(along, 0, 0);
        _batch.Panel(m, new Transform3D(basis * b, pos + basis * local), new Vector2(pw, ph));
    }

    void BoxT(Transform3D xf, Vector3 size, Material? mat, bool collide = true)
    {
        if (collide && _collision) Collider(ExactBox(size), xf);
        if (_visuals && mat is not null) _batch.Box(mat, xf, size);
    }

    /// <summary>Rectangular opening in a wall: centre along the wall, width, bottom and top heights (building frame).
    /// <paramref name="Pass"/> openings (doors) are also open in the collision; windows stay solid (glass).</summary>
    record struct Hole(float C, float W, float B, float T, bool Pass = false);

    /// <summary>
    /// Wall panel in a building's frame with real openings: the visual is split into pieces around every window and
    /// door (so you see through the glass into the rooms, not brick behind a frame), the collision only around doors.
    /// </summary>
    void OpenWall(Basis basis, Vector3 pos, bool alongX, float fixedCoord, float from, float to, float y0, float h, float t, List<Hole> holes, Material mat, bool collide = true)
    {
        Transform3D At(float a, float y) => new(basis, pos + basis * (alongX ? new Vector3(a, y, fixedCoord) : new Vector3(fixedCoord, y, a)));
        Vector3 Size(float len, float hh) => alongX ? new Vector3(len, hh, t) : new Vector3(t, hh, len);
        void Piece(float a0, float a1, float b0, float b1, Material? m, bool c)
        {
            if (a1 - a0 > 0.01f && b1 - b0 > 0.01f) BoxT(At((a0 + a1) / 2, (b0 + b1) / 2), Size(a1 - a0, b1 - b0), m, c);
        }
        void Panels(List<Hole> hs, Material? m, bool c)
        {
            hs.Sort((a, b) => a.C.CompareTo(b.C));
            var cursor = from;
            var i = 0;
            while (i < hs.Count)
            {
                // Openings stacked above each other (two storeys) share one column.
                var l = hs[i].C - hs[i].W / 2;
                var r = hs[i].C + hs[i].W / 2;
                var column = new List<Hole> { hs[i++] };
                while (i < hs.Count && hs[i].C - hs[i].W / 2 < r - 0.01f)
                {
                    column.Add(hs[i]);
                    l = Mathf.Min(l, hs[i].C - hs[i].W / 2);
                    r = Mathf.Max(r, hs[i].C + hs[i].W / 2);
                    i++;
                }
                l = Mathf.Max(l, from);
                r = Mathf.Min(r, to);
                Piece(cursor, l, y0, y0 + h, m, c);
                column.Sort((a, b) => a.B.CompareTo(b.B));
                var y = y0;
                foreach (var hole in column)
                {
                    Piece(l, r, y, Mathf.Max(y, hole.B), m, c);
                    y = Mathf.Max(y, hole.T);
                }
                Piece(l, r, y, y0 + h, m, c);
                cursor = Mathf.Max(cursor, r);
            }
            Piece(cursor, to, y0, y0 + h, m, c);
        }
        if (_visuals) Panels(new List<Hole>(holes), mat, false);
        // Window openings are open in the wall's collision too: their glass pane has its own collider (it can break).
        if (collide && _collision) Panels(new List<Hole>(holes), null, true);
    }

    /// <summary>Glazed window filling an opening: thin glass in the middle of the wall, a frame lining the reveal with a
    /// cross bar, and a sill outside. <paramref name="outward"/> is the sign of the outside along the wall normal.</summary>
    void WindowFill(Basis basis, Vector3 pos, bool alongX, float fixedCoord, float c, float width, float bottom, float top, float t, float outward, Material glass)
    {
        Transform3D At(float a, float y, float n) => new(basis, pos + basis * (alongX ? new Vector3(a, y, fixedCoord + n) : new Vector3(fixedCoord + n, y, a)));
        Vector3 Size(float len, float hh, float depth) => alongX ? new Vector3(len, hh, depth) : new Vector3(depth, hh, len);
        var mid = (bottom + top) / 2;
        var hh = top - bottom;
        Pane(At(c, mid, 0), Size(width, hh, 0.02f), glass);
        const float bar = 0.06f;
        BoxT(At(c, top - bar / 2, 0), Size(width, bar, t + 0.03f), Trim, collide: false);
        BoxT(At(c, bottom + bar / 2, 0), Size(width, bar, t + 0.03f), Trim, collide: false);
        BoxT(At(c - width / 2 + bar / 2, mid, 0), Size(bar, hh, t + 0.03f), Trim, collide: false);
        BoxT(At(c + width / 2 - bar / 2, mid, 0), Size(bar, hh, t + 0.03f), Trim, collide: false);
        // Mullion and transom (four panes), set in the glass plane.
        BoxT(At(c, mid, 0), Size(0.04f, hh, 0.06f), Trim, collide: false);
        BoxT(At(c, bottom + hh * 0.62f, 0), Size(width, 0.04f, 0.06f), Trim, collide: false);
        // Sill under the opening, standing out of the facade.
        BoxT(At(c, bottom - 0.03f, outward * (t / 2 + 0.05f)), Size(width + 0.16f, 0.06f, 0.14f), Trim, collide: false);
    }

    void Block(Vector3 center, float w, float d, float yaw)
    {
        var half = new Vector2(w / 2 + 0.6f, d / 2 + 0.6f);
        _blockers.Add((new Vector2(center.X, center.Z), half, yaw));
        var r = half.Length();
        for (var gx = (int)Mathf.Floor((center.X - r) / BlockerCell); gx <= (int)Mathf.Floor((center.X + r) / BlockerCell); gx++)
        for (var gz = (int)Mathf.Floor((center.Z - r) / BlockerCell); gz <= (int)Mathf.Floor((center.Z + r) / BlockerCell); gz++)
        {
            if (!_blockerGrid.TryGetValue((gx, gz), out var list)) _blockerGrid[(gx, gz)] = list = [];
            list.Add(_blockers.Count - 1);
        }
    }

    /// <summary>
    /// Masonry foundation from under the plinth down into the ground, so a building set on sloping ground never
    /// floats over the low side; and concrete steps up to the door when the doorstep ends up high above the ground.
    /// </summary>
    void Foundation(Vector3 pos, Basis basis, float w, float d, float plinthBottom, float doorZ, float doorW, float floorTop)
    {
        var lo = pos.Y;
        for (var i = -2; i <= 2; i++)
        for (var j = -2; j <= 2; j++)
        {
            var p = pos + basis * new Vector3(i * w / 4, 0, j * d / 4);
            lo = Mathf.Min(lo, Height(p.X, p.Z));
        }
        var top = pos.Y + plinthBottom + 0.02f;
        if (top - lo > 0.05f)
        {
            var bottom = lo - 0.4f;
            BoxT(new Transform3D(basis, pos + basis * new Vector3(0, (top + bottom) / 2 - pos.Y, 0)), new Vector3(w, top - bottom, d), Plinth, collide: false);
        }
        // Steps from the ground in front of the door up to the floor.
        var front = pos + basis * new Vector3(0, 0, doorZ + 0.6f);
        var ground = Height(front.X, front.Z);
        var rise = pos.Y + floorTop - ground;
        if (rise < 0.32f) return;
        var steps = Mathf.CeilToInt(rise / 0.2f);
        var stepH = rise / steps;
        for (var s = 0; s < steps; s++)
        {
            // Step s is (s + 1) risers high and reaches out (steps - s) treads from the wall.
            var depth = (steps - s) * 0.3f;
            var y1 = ground + (s + 1) * stepH;
            var y0 = ground - 0.3f;
            var xf = new Transform3D(basis, pos + basis * new Vector3(0, (y0 + y1) / 2 - pos.Y, doorZ + depth / 2));
            var size = new Vector3(doorW + 0.8f, y1 - y0, depth);
            BoxT(xf, size, Plinth, collide: false);
            Collider(SharedBox(size), xf);   // shared shapes: thousands of buildings
        }
    }

    void AddLoot(Vector3 p, int tier, string categories, string region) =>
        LootPoints.Add(new LootPoint(DeterministicGuid($"loot4k:{Seed}:{_lootIndex++}"), p, tier, categories, region));

    static Guid DeterministicGuid(string key) => new(MD5.HashData(Encoding.UTF8.GetBytes(key)));

    // Shared materials ------------------------------------------------------------------
    static Material Tex(string id, float m, Color? tint = null, float metal = 0) => AssetLib.Surface(id, m, tint, metal);
    /// <summary>House windows: clear glass you can see the rooms through.</summary>
    Material Glass => _glass ??= new StandardMaterial3D
    {
        AlbedoColor = new Color(0.62f, 0.7f, 0.72f, 0.22f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        Roughness = 0.03f, Metallic = 0.25f, MetallicSpecular = 0.9f,
    };
    Material? _glass;
    /// <summary>Large buildings: reflective glass (their upper floors are not furnished).</summary>
    Material GlassMirror => _glassMirror ??= new StandardMaterial3D { AlbedoColor = new Color(0.32f, 0.36f, 0.4f), Roughness = 0.1f, Metallic = 0.7f, MetallicSpecular = 0.8f };

    static readonly Color[] GrillePaint = [new(0.1f, 0.1f, 0.1f), new(0.92f, 0.92f, 0.9f), new(0.18f, 0.3f, 0.2f), new(0.35f, 0.12f, 0.1f), new(0.2f, 0.22f, 0.3f)];
    static readonly Color[] BarradoTints = [new(0.45f, 0.42f, 0.38f), new(0.55f, 0.3f, 0.22f), new(0.3f, 0.38f, 0.32f), new(0.62f, 0.55f, 0.42f), new(0.35f, 0.38f, 0.46f)];
    static readonly Color[] CurtainTints = [new(0.92f, 0.9f, 0.84f), new(0.85f, 0.78f, 0.62f), new(0.55f, 0.18f, 0.16f), new(0.3f, 0.42f, 0.6f), new(0.88f, 0.86f, 0.8f), new(0.4f, 0.5f, 0.32f)];
    readonly Dictionary<Color, Material> _fabric = new();
    Material Cloth(Color c) => _fabric.TryGetValue(c, out var m) ? m : _fabric[c] = new StandardMaterial3D { AlbedoColor = Decay.Fade(c, 0.55f) * new Color(0.72f, 0.7f, 0.64f), Roughness = 0.95f };

    /// <summary>
    /// Glazing on an unfurnished upper floor, flush with the facade (local +Z = outside): a proud frame and mullion and,
    /// chosen from the position, open curtains, a half-drawn blind, closed curtains or nothing, so a facade of flats
    /// looks lived in instead of a grid of dark panes.
    /// </summary>
    void FlatWindow(Transform3D at, float w, float h)
    {
        if (!_visuals) return;
        Transform3D L(float x, float y, float z) => new(at.Basis, at * new Vector3(x, y, z));
        BoxT(at, new Vector3(w, h, 0.03f), GlassMirror, collide: false);
        BoxT(L(0, h / 2 + 0.04f, 0.03f), new Vector3(w + 0.14f, 0.08f, 0.08f), Trim, collide: false);
        BoxT(L(-w / 2 - 0.03f, 0, 0.03f), new Vector3(0.07f, h, 0.08f), Trim, collide: false);
        BoxT(L(w / 2 + 0.03f, 0, 0.03f), new Vector3(0.07f, h, 0.08f), Trim, collide: false);
        BoxT(L(0, 0, 0.025f), new Vector3(0.05f, h, 0.04f), Trim, collide: false);
        var o = at.Origin;
        var hash = Mathf.PosMod(Mathf.FloorToInt(o.X * 3.7f + o.Y * 5.3f + o.Z * 2.9f), 20);
        var cloth = Cloth(CurtainTints[hash % CurtainTints.Length]);
        if (hash < 7)
        {
            BoxT(L(-w / 2 + w * 0.15f, -0.02f, 0.018f), new Vector3(w * 0.28f, h - 0.06f, 0.01f), cloth, collide: false);
            BoxT(L(w / 2 - w * 0.15f, -0.02f, 0.018f), new Vector3(w * 0.28f, h - 0.06f, 0.01f), cloth, collide: false);
        }
        else if (hash < 10) BoxT(L(0, h * 0.2f, 0.018f), new Vector3(w - 0.04f, h * 0.58f, 0.01f), Cloth(new Color(0.8f, 0.79f, 0.75f)), collide: false);
        else if (hash < 12) BoxT(L(0, -0.02f, 0.018f), new Vector3(w - 0.04f, h - 0.06f, 0.01f), cloth, collide: false);
        else if (hash is 12 or 13 or 14 or 15)
        {
            // Smashed long ago: a black hole with a jagged row of glass still in the frame.
            BoxT(L(0, 0, 0.017f), new Vector3(w - 0.02f, h - 0.02f, 0.006f), Void, collide: false);
            for (var i = 0; i < 4; i++)
            {
                var sx = -w / 2 + w * (i + 0.5f) / 4;
                var tall = h * (0.08f + 0.06f * ((hash * 7 + i * 5) % 4));
                BoxT(new Transform3D(at.Basis * new Basis(Vector3.Back, 0.5f - 0.33f * ((hash + i) % 4)), at * new Vector3(sx, -h / 2 + tall * 0.4f, 0.022f)), new Vector3(w * 0.13f, tall, 0.004f), GlassMirror, collide: false);
            }
        }
        else if (hash == 19) BoxT(L(0, 0, 0.04f), new Vector3(w * 0.9f, 0.08f, 0.01f), Planks, collide: false);   // a boarded-up one
    }
    Material? _glassMirror, _void;
    Material Void => _void ??= new StandardMaterial3D { AlbedoColor = new Color(0.012f, 0.012f, 0.013f), Roughness = 1f, MetallicSpecular = 0.1f };
    Material Trim => Tex("plastered_wall", 1.5f, new Color(0.78f, 0.76f, 0.72f));

    /// <summary>Generator for purely visual details, seeded by a position (never touches the shared sequence).</summary>
    static Godot.RandomNumberGenerator VisualRng(Vector3 p) => new()
    {
        Seed = (ulong)(uint)(Mathf.RoundToInt(p.X * 10) * 73856093 ^ Mathf.RoundToInt(p.Z * 10) * 19349663 ^ 0x5bd1e995),
    };

    static readonly Dictionary<(Color, float, float), Material> FlatMats = new();
    /// <summary>Plain painted surface, bleached and stained like everything else left outside.</summary>
    static Material Flat(Color c, float rough = 0.8f, float metal = 0f)
    {
        if (FlatMats.TryGetValue((c, rough, metal), out var known)) return known;
        var m = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/aged.gdshader") };
        m.SetShaderParameter("tint", Decay.Fade(c, 0.35f));
        m.SetShaderParameter("noise_tex", Decay.Noise);
        m.SetShaderParameter("roughness", Mathf.Max(rough, 0.5f));
        m.SetShaderParameter("metallic", metal * 0.6f);
        m.SetShaderParameter("streaks", 1.4f);
        return FlatMats[(c, rough, metal)] = m;
    }
    Material? _metal, _bulb, _shade, _cabinet, _worktop, _fridge, _number, _ac, _dish;
    Material Metal => _metal ??= Flat(new Color(0.55f, 0.56f, 0.57f), 0.45f, 0.6f);
    Material Bulb => _bulb ??= new StandardMaterial3D { AlbedoColor = new Color(1f, 0.93f, 0.78f), EmissionEnabled = true, Emission = new Color(1f, 0.85f, 0.6f), EmissionEnergyMultiplier = 0.6f };
    Material LampShade => _shade ??= Flat(new Color(0.86f, 0.82f, 0.72f), 0.9f);
    Material CabinetMat => _cabinet ??= Tex("brown_planks_05", 1.0f, new Color(0.92f, 0.88f, 0.80f));
    Material Worktop => _worktop ??= Tex("brushed_concrete", 1.0f, new Color(0.45f, 0.44f, 0.42f));
    Material FridgeMat => _fridge ??= Flat(new Color(0.88f, 0.88f, 0.86f), 0.35f, 0.1f);
    Material HouseNumber => _number ??= Flat(new Color(0.12f, 0.22f, 0.45f), 0.5f);
    Material AcMat => _ac ??= Flat(new Color(0.86f, 0.86f, 0.84f), 0.6f, 0.2f);
    Material DishMat => _dish ??= Flat(new Color(0.82f, 0.82f, 0.80f), 0.5f, 0.3f);
    static readonly Material[] HouseShutters =
    [
        Flat(new Color(0.20f, 0.36f, 0.26f)), Flat(new Color(0.22f, 0.32f, 0.48f)), Flat(new Color(0.38f, 0.24f, 0.16f)),
        Flat(new Color(0.86f, 0.85f, 0.80f)), Flat(new Color(0.52f, 0.16f, 0.14f)),
    ];
    static readonly Material[] Fabric =
    [
        Flat(new Color(0.86f, 0.82f, 0.72f), 0.95f), Flat(new Color(0.55f, 0.20f, 0.18f), 0.95f), Flat(new Color(0.30f, 0.40f, 0.52f), 0.95f),
        Flat(new Color(0.58f, 0.62f, 0.45f), 0.95f), Flat(new Color(0.72f, 0.60f, 0.42f), 0.95f),
    ];
    static readonly Material[] Rugs =
    [
        Flat(new Color(0.48f, 0.18f, 0.15f), 1f), Flat(new Color(0.25f, 0.30f, 0.40f), 1f), Flat(new Color(0.62f, 0.55f, 0.44f), 1f), Flat(new Color(0.30f, 0.36f, 0.28f), 1f),
    ];
    static readonly Color[] InnerPaint =
    [
        new(0.90f, 0.88f, 0.83f), new(0.92f, 0.86f, 0.70f), new(0.76f, 0.84f, 0.86f), new(0.80f, 0.85f, 0.74f), new(0.90f, 0.80f, 0.76f), new(0.86f, 0.84f, 0.80f),
    ];
    Mesh? _dishMesh, _trashBag, _potPlant;

    /// <summary>
    /// Lived-in details for a favela house (visual only): air conditioners on the side walls, a satellite dish on
    /// the roof, a spray-painted tag on the ground floor facing the alley, rubbish bags by the door, plants on the slab.
    /// </summary>
    void FavelaDecor(Vector3 pos, Basis basis, float w, float d, int floors, float storey, float top, bool onAlley, float doorX)
    {
        var vr = VisualRng(pos);
        Transform3D X(float lx, float ly, float lz) => new(basis, pos + basis * new Vector3(lx, ly, lz));
        for (var k = 0; k < floors; k++)
            if (vr.Randf() < 0.35f)
            {
                var side = vr.Randf() < 0.5f ? -1f : 1f;
                var lz = vr.RandfRange(-d / 4, d / 4);
                BoxT(X(side * (w / 2 + 0.18f), k * storey + 2.05f, lz), new Vector3(0.32f, 0.46f, 0.74f), AcMat, collide: false);
                BoxT(X(side * (w / 2 + 0.345f), k * storey + 2.05f, lz), new Vector3(0.01f, 0.32f, 0.5f), Flat(new Color(0.25f, 0.25f, 0.25f)), collide: false);
                BoxT(X(side * (w / 2 + 0.2f), k * storey + 1.79f, lz), new Vector3(0.36f, 0.03f, 0.03f), Metal, collide: false);
            }
        if (vr.Randf() < 0.4f)
        {
            _dishMesh ??= new CylinderMesh { TopRadius = 0.36f, BottomRadius = 0.05f, Height = 0.14f, RadialSegments = 16, Rings = 1, Material = DishMat };
            var dx = vr.RandfRange(-w / 3, w / 3);
            var dz = vr.RandfRange(-d / 3, d / 3);
            BoxT(X(dx, top + 0.35f, dz), new Vector3(0.05f, 0.7f, 0.05f), Metal, collide: false);
            var aim = basis * new Basis(Vector3.Up, vr.RandfRange(0, Mathf.Tau)) * new Basis(Vector3.Right, 1.1f);
            Instance(_dishMesh, new Transform3D(aim, pos + basis * new Vector3(dx, top + 0.78f, dz)), 160, chunkSize: Chunk);
        }
        if (onAlley && vr.Randf() < 0.35f)
        {
            _trashBag ??= AssetLib.Model(P("trashbag"));
            if (_trashBag is not null)
                for (var i = 0; i < vr.RandiRange(1, 3); i++)
                {
                    var lp = new Vector3(w / 2 - 0.5f - i * 0.45f, 0, d / 2 + 0.45f);
                    var g = Ground((pos + basis * lp).X, (pos + basis * lp).Z);
                    Instance(_trashBag, new Transform3D(new Basis(Vector3.Up, vr.RandfRange(0, Mathf.Tau)), g), 70, chunkSize: Chunk);
                }
        }
        if (vr.Randf() < 0.3f)
        {
            // Low-poly planter (the scanned plant model is ~100k triangles: far too heavy for hundreds of roofs).
            _potPlant ??= new SphereMesh { Radius = 0.32f, Height = 0.5f, RadialSegments = 8, Rings = 4, Material = Flat(new Color(0.22f, 0.36f, 0.16f), 0.9f) };
            var px = vr.RandfRange(-w / 3, w / 3);
            BoxT(X(px, top + 0.15f, d / 2 - 0.5f), new Vector3(0.36f, 0.3f, 0.36f), Flat(new Color(0.55f, 0.3f, 0.2f)), collide: false);
            Instance(_potPlant, new Transform3D(basis * new Basis(Vector3.Up, vr.RandfRange(0, Mathf.Tau)), pos + basis * new Vector3(px, top + 0.45f, d / 2 - 0.5f)), 90, chunkSize: Chunk);
        }
    }
    Material Planks => Tex("brown_planks_05", 1.6f);
    Material Plinth => Tex("brushed_concrete", 2f, new Color(0.62f, 0.61f, 0.58f));

    static readonly string[] WallTextures = ["beige_wall_001", "blue_plaster_weathered", "brick_wall_001", "plastered_wall", "brick_4"];
    static readonly string[] RoofTextures = ["clay_roof_tiles", "grey_roof_tiles", "red_slate_roof_tiles_01"];

    /// <summary>
    /// Detached house: concrete plinth, walls with a front door, framed windows (some boarded up), wooden door left ajar,
    /// gabled tiled roof with eaves and gable ends, brick chimney. Ruined houses lose part of the roof and use cracked walls.
    /// </summary>
    /// <summary>Every house built: centre, size, facing, partition plane and floor height (test hooks, room photos).</summary>
    public readonly List<(Vector3 Pos, float W, float D, float Yaw, float Zp, float Floor, bool Ruined)> HouseRooms = [];

    void House(Vector3 pos, float w, float d, float yaw, Godot.RandomNumberGenerator rng, int tier, string categories, string region, int loot, bool twoStorey = false)
    {
        var basis = new Basis(Vector3.Up, yaw);
        Vector3 W(float lx, float ly, float lz) => pos + basis * new Vector3(lx, ly, lz);
        Transform3D X(float lx, float ly, float lz, Basis? local = null) => new(basis * (local ?? Basis.Identity), W(lx, ly, lz));
        var ruined = rng.Randf() < 0.25f;
        // Visual-only choices come from a generator seeded by the position, so they never shift the shared sequence
        // the server and the clients walk through (collision and loot must match everywhere).
        var vr = VisualRng(pos);
        var shutterMat = HouseShutters[vr.RandiRange(0, HouseShutters.Length - 1)];
        var hasShutters = !ruined && vr.Randf() < 0.5f;
        var curtainMat = Fabric[vr.RandiRange(0, Fabric.Length - 1)];
        var hasCurtains = !ruined && vr.Randf() < 0.75f;
        var innerTint = InnerPaint[vr.RandiRange(0, InnerPaint.Length - 1)];
        // Brazilian street details: iron grilles on the windows, a painted band along the base of the walls, the
        // split-AC box, the gas bottle out the back, the meter box by the door, a satellite dish.
        var hasGrilles = !ruined && vr.Randf() < 0.55f;
        var grillePaint = GrillePaint[vr.RandiRange(0, GrillePaint.Length - 1)];
        var grilleStyle = vr.RandiRange(0, 1);
        var hasBarrado = vr.Randf() < 0.5f;
        var barradoMat = Tex("plastered_wall", 1.6f, BarradoTints[vr.RandiRange(0, BarradoTints.Length - 1)]);
        var hasAc = !ruined && vr.Randf() < 0.4f;
        var hasGas = vr.Randf() < 0.5f;
        var gasPaint = vr.Randf() < 0.7f ? new Color(0.62f, 0.12f, 0.1f) : new Color(0.55f, 0.57f, 0.6f);
        var hasMeter = vr.Randf() < 0.6f;
        var hasDish = !ruined && vr.Randf() < 0.3f;
        static Basis Face(bool alongX, float outward) => alongX
            ? (outward > 0 ? Basis.Identity : new Basis(Vector3.Up, Mathf.Pi))
            : new Basis(Vector3.Up, outward > 0 ? Mathf.Pi / 2 : -Mathf.Pi / 2);
        var wallMat = Tex(ruined ? "broken_wall" : WallTextures[rng.RandiRange(0, WallTextures.Length - 1)], 2.6f);
        var roofMat = Tex(RoofTextures[rng.RandiRange(0, RoofTextures.Length - 1)], 2.2f);
        var h = twoStorey ? 5.6f : 2.9f;
        const float t = 0.25f, door = 1.1f, doorH = 2.15f;
        Block(pos, w + 1.5f, d + 1.5f, yaw);
        _footprints.Add((pos, w / 2, d / 2, yaw));

        // Plinth + floor.
        BoxT(X(0, 0.15f, 0), new Vector3(w + 0.3f, 0.5f, d + 0.3f), Plinth);
        // Front veranda (alpendre) on most houses: a tiled slab at floor level across the front, a low plastered
        // wall with a gap at the door, posts and a lean-to tiled roof. Decided from the position, so the server and
        // every client agree on the solid parts.
        var pr = VisualRng(pos + new Vector3(3.3f, 0, 7.7f));
        var hasPorch = !ruined && pr.Randf() < 0.6f;
        const float pd = 2.3f;
        Foundation(pos, basis, w + 0.3f, d + 0.3f, -0.1f, hasPorch ? d / 2 + pd : d / 2 + 0.15f, door, 0.4f);
        if (hasPorch)
        {
            var pw = w - 0.4f;
            var tile = Tex("brushed_concrete", 1.2f, new Color(0.62f, 0.38f, 0.3f));   // red cement floor (vermelhão)
            BoxT(X(0, -0.305f, d / 2 + 0.15f + (pd - 0.15f) / 2), new Vector3(pw, 1.4f, pd - 0.15f), tile);   // starts where the plinth ends, a hair lower (no coplanar faces)
            foreach (var px in new[] { -pw / 2 + 0.15f, -pw / 4, pw / 4, pw / 2 - 0.15f })
            {
                var size = new Vector3(0.18f, 2.55f, 0.18f);
                var at = X(px, 0.4f + size.Y / 2, d / 2 + pd - 0.15f);
                if (_visuals) BoxT(at, size, Trim, collide: false);
                Collider(SharedBox(size), at);
            }
            // Low wall (mureta) either side of the steps.
            var muretaPaint = new[] { new Color(0.93f, 0.9f, 0.82f), new Color(0.95f, 0.86f, 0.7f), new Color(0.86f, 0.9f, 0.84f), new Color(0.96f, 0.93f, 0.9f) };
            var muretaMat = Tex("plastered_wall", 2f, muretaPaint[pr.RandiRange(0, muretaPaint.Length - 1)]);
            foreach (var sx in new[] { -1f, 1f })
            {
                var len = pw / 2 - 0.8f;
                var size = new Vector3(len, 0.85f, 0.14f);
                var at = X(sx * (0.8f + len / 2), 0.4f + 0.425f, d / 2 + pd - 0.1f);
                if (_visuals) BoxT(at, size, muretaMat, collide: false);
                Collider(SharedBox(size), at);
                if (_visuals) BoxT(X(sx * (0.8f + len / 2), 0.4f + 0.88f, d / 2 + pd - 0.1f), new Vector3(len + 0.06f, 0.06f, 0.22f), Trim, collide: false);
            }
            // Lean-to roof from under the main eave down to the posts.
            var hi = 0.4f + 2.95f;
            var lo = 0.4f + 2.6f;
            var run = pd + 0.4f;
            var tilt = Mathf.Atan2(hi - lo, run);
            if (_visuals)
            {
                BoxT(new Transform3D(basis * new Basis(Vector3.Right, tilt), W(0, (hi + lo) / 2 + 0.08f, d / 2 + run / 2)), new Vector3(pw + 0.3f, 0.1f, run / Mathf.Cos(tilt)), roofMat, collide: false);
                BoxT(X(0, lo - 0.05f, d / 2 + pd - 0.15f), new Vector3(pw, 0.18f, 0.14f), Trim, collide: false);   // beam on the posts
            }
        }
        BoxT(X(0, 0.42f, 0), new Vector3(w - 2 * t, 0.06f, d - 2 * t), Planks, collide: false);
        var floor = 0.4f;
        // Walls with real openings: the door in the front wall and framed, glazed windows on every side (some boarded up).
        var zp = -d / 2 + t + Mathf.Clamp(d * 0.42f, 3.0f, 3.8f);            // interior partition plane
        var front = new List<Hole> { new(0, door, floor, floor + doorH, true) };
        var backHoles = new List<Hole>();
        var leftHoles = new List<Hole>();
        var rightHoles = new List<Hole>();
        var rows = twoStorey ? new[] { floor + 1.45f, floor + 4.2f } : new[] { floor + 1.45f };
        const float winW = 1.0f, winH = 1.15f;
        void Window(List<Hole> list, float along, float ly, bool alongX, float fixedCoord, float outward)
        {
            list.Add(new Hole(along, winW, ly - winH / 2, ly + winH / 2));
            WindowFill(basis, pos, alongX, fixedCoord, along, winW, ly - winH / 2, ly + winH / 2, t, outward, Glass);
            if (_visuals)
            {
                Vector3 L(float a, float y, float n) => alongX ? new Vector3(a, y, n) : new Vector3(n, y, a);
                Vector3 S(float a, float y, float n) => alongX ? new Vector3(a, y, n) : new Vector3(n, y, a);
                if (hasShutters)
                    foreach (var side in new[] { -1f, 1f })
                    {
                        // Louvred wooden shutters folded open against the wall.
                        var lp = L(along + side * (winW / 2 + winW / 4 + 0.05f), ly, fixedCoord + outward * (t / 2 + 0.025f));
                        BoxT(X(lp.X, lp.Y, lp.Z), S(winW / 2, winH + 0.08f, 0.04f), shutterMat, collide: false);
                        for (var k = -2; k <= 2; k++)
                        {
                            var sp = L(along + side * (winW / 2 + winW / 4 + 0.05f), ly + k * 0.2f, fixedCoord + outward * (t / 2 + 0.05f));
                            BoxT(X(sp.X, sp.Y, sp.Z), S(winW / 2 - 0.06f, 0.025f, 0.012f), shutterMat, collide: false);
                        }
                    }
                if (hasCurtains)
                    foreach (var side in new[] { -1f, 1f })
                    {
                        // Curtains drawn to the sides inside, from a rail above the window.
                        var cp = L(along + side * (winW / 2 - 0.05f), ly + 0.05f, fixedCoord - outward * (t / 2 + 0.05f));
                        BoxT(X(cp.X, cp.Y, cp.Z), S(0.34f, winH + 0.45f, 0.04f), curtainMat, collide: false);
                    }
                if (hasCurtains)
                {
                    var rp = L(along, ly + winH / 2 + 0.28f, fixedCoord - outward * (t / 2 + 0.03f));
                    BoxT(X(rp.X, rp.Y, rp.Z), S(winW + 0.5f, 0.03f, 0.03f), Metal, collide: false);
                }
                if (hasGrilles)
                {
                    var gp = L(along, ly, fixedCoord + outward * (t / 2 + 0.07f));
                    Instance(Fixtures.WindowGrille(winW + 0.08f, winH + 0.06f, grillePaint, grilleStyle), new Transform3D(basis * Face(alongX, outward), W(gp.X, gp.Y, gp.Z)), 90);
                }
            }
            if (ruined || rng.Randf() < 0.25f)
            {
                // Boarded up from outside: three rough planks across the opening.
                for (var k = -1; k <= 1; k++)
                {
                    var tilt = new Basis(alongX ? Vector3.Back : Vector3.Right, rng.RandfRange(-0.25f, 0.25f));
                    var plank = alongX ? new Vector3(winW + 0.25f, 0.18f, 0.04f) : new Vector3(0.04f, 0.18f, winW + 0.25f);
                    var n = fixedCoord + outward * (t / 2 + 0.03f);
                    var lp = alongX ? new Vector3(along, ly + k * 0.36f, n) : new Vector3(n, ly + k * 0.36f, along);
                    BoxT(new Transform3D(basis * tilt, W(lp.X, lp.Y, lp.Z)), plank, Planks, collide: false);
                }
            }
        }
        foreach (var ly in rows)
        {
            for (var lx = -w / 2 + 1.5f; lx < w / 2 - 1.0f; lx += 2.7f)
            {
                if (Mathf.Abs(lx) > door / 2 + winW / 2 + 0.35f) Window(front, lx, ly, true, d / 2 - t / 2, 1);
                Window(backHoles, lx, ly, true, -d / 2 + t / 2, -1);
            }
            for (var lz = -d / 2 + 1.6f; lz < d / 2 - 1.2f; lz += 2.8f)
            {
                if (Mathf.Abs(lz - zp) < winW / 2 + 0.25f) continue;   // never behind the partition
                Window(leftHoles, lz, ly, false, -w / 2 + t / 2, -1);
                Window(rightHoles, lz, ly, false, w / 2 - t / 2, 1);
            }
        }
        OpenWall(basis, pos, true, d / 2 - t / 2, -w / 2, w / 2, floor, h, t, front, wallMat);
        OpenWall(basis, pos, true, -d / 2 + t / 2, -w / 2, w / 2, floor, h, t, backHoles, wallMat);
        OpenWall(basis, pos, false, -w / 2 + t / 2, -d / 2 + t, d / 2 - t, floor, h, t, leftHoles, wallMat);
        OpenWall(basis, pos, false, w / 2 - t / 2, -d / 2 + t, d / 2 - t, floor, h, t, rightHoles, wallMat);
        Weather(basis, pos, w, d, floor, h, front, backHoles, VisualRng(pos + new Vector3(1.3f, 0, 0.7f)));
        // Door frame + door left ajar.
        BoxT(X(-door / 2 - 0.05f, floor + doorH / 2, d / 2 + 0.02f), new Vector3(0.1f, doorH, t + 0.06f), Trim, collide: false);
        BoxT(X(door / 2 + 0.05f, floor + doorH / 2, d / 2 + 0.02f), new Vector3(0.1f, doorH, t + 0.06f), Trim, collide: false);
        BoxT(X(0, floor + doorH + 0.05f, d / 2 + 0.02f), new Vector3(door + 0.3f, 0.1f, t + 0.06f), Trim, collide: false);
        AddDoor(X(-door / 2, floor, d / 2 - t / 2), door, doorH);
        // Doorstep.
        BoxT(X(0, 0.2f, d / 2 + 0.45f), new Vector3(door + 0.6f, 0.4f, 0.7f), Plinth);
        if (_visuals)
        {
            // Corner boards, a small canopy over the door with a wall lamp, the house number.
            foreach (var (cx, cz) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) })
                BoxT(X(cx * (w / 2 + 0.01f), floor + h / 2, cz * (d / 2 + 0.01f)), new Vector3(0.2f, h, 0.2f), Trim, collide: false);
            if (!ruined)
            {
                BoxT(new Transform3D(basis * new Basis(Vector3.Right, 0.22f), W(0, floor + doorH + 0.42f, d / 2 + 0.42f)), new Vector3(door + 1.0f, 0.07f, 0.95f), roofMat, collide: false);
                foreach (var sx in new[] { -1f, 1f })
                    BoxT(X(sx * (door / 2 + 0.4f), floor + doorH + 0.3f, d / 2 + 0.5f), new Vector3(0.05f, 0.05f, 0.7f), Trim, collide: false);
                BoxT(X(door / 2 + 0.45f, floor + 1.75f, d / 2 + 0.06f), new Vector3(0.16f, 0.22f, 0.12f), Metal, collide: false);
                BoxT(X(door / 2 + 0.45f, floor + 1.72f, d / 2 + 0.13f), new Vector3(0.1f, 0.12f, 0.03f), Bulb, collide: false);
                BoxT(X(-door / 2 - 0.45f, floor + 1.7f, d / 2 + 0.03f), new Vector3(0.22f, 0.16f, 0.02f), HouseNumber, collide: false);
            }
        }

        // Gabled roof: ridge along local X, eaves over the front/back, gable triangles on the sides.
        var top = floor + h;
        var rise = d * 0.32f;
        var pitch = Mathf.Atan2(rise, d / 2);
        const float eave = 0.55f, overSide = 0.35f, thick = 0.14f;
        var slope = Mathf.Sqrt(d / 2 * (d / 2) + rise * rise) + eave;
        foreach (var dir in new[] { 1f, -1f })
        {
            var b = new Basis(Vector3.Right, dir * pitch);
            var down = new Vector3(0, -Mathf.Sin(pitch), dir * Mathf.Cos(pitch));
            var center = new Vector3(0, top + rise, 0) + down * (slope / 2) + Vector3.Up * thick / 2;
            BoxT(new Transform3D(basis * b, W(center.X, center.Y, center.Z)), new Vector3(w + 2 * overSide, thick, slope), roofMat);
            // Fascia board under the eave edge, a gutter along it and downspouts at the corners.
            var edge = new Vector3(0, top + rise, 0) + down * slope;
            BoxT(X(edge.X, edge.Y - 0.08f, edge.Z), new Vector3(w + 2 * overSide, 0.2f, 0.06f), Trim, collide: false);
            if (_visuals)
            {
                BoxT(X(edge.X, edge.Y - 0.12f, edge.Z + dir * 0.08f), new Vector3(w + 2 * overSide, 0.1f, 0.12f), Metal, collide: false);
                foreach (var sx in new[] { -1f, 1f })
                {
                    var dz = d / 2 + 0.07f;
                    BoxT(X(sx * (w / 2 - 0.15f), (edge.Y - 0.12f + 0.2f) / 2, dir * dz), new Vector3(0.08f, edge.Y - 0.12f - 0.2f, 0.08f), Metal, collide: false);
                    BoxT(X(sx * (w / 2 - 0.15f), edge.Y - 0.2f, (edge.Z + dir * dz) / 2), new Vector3(0.08f, 0.08f, Mathf.Abs(edge.Z - dir * dz) + 0.1f), Metal, collide: false);
                }
            }
        }
        BoxT(X(0, top + rise + 0.08f, 0), new Vector3(w + 2 * overSide, 0.16f, 0.32f), roofMat, collide: false); // ridge cap
        if (hasGas) AddExplosive("gas", new Transform3D(basis * new Basis(Vector3.Up, Mathf.PosMod(pos.X * 3.1f + pos.Z, 6f)), W(w * 0.28f, 0.02f, -d / 2 - 0.42f)), gasPaint);
        if (_visuals)
        {
            const float band = 0.62f, skin = 0.012f;
            if (hasBarrado)
            {
                // Painted band ("barrado") from the plinth to about knee height, all round (split by the front door).
                var by = floor + band / 2;
                var side = (w / 2 - door / 2 - 0.1f);
                BoxT(X(-w / 2 + side / 2, by, d / 2 + skin / 2), new Vector3(side, band, skin), barradoMat, collide: false);
                BoxT(X(w / 2 - side / 2, by, d / 2 + skin / 2), new Vector3(side, band, skin), barradoMat, collide: false);
                BoxT(X(0, by, -d / 2 - skin / 2), new Vector3(w, band, skin), barradoMat, collide: false);
                BoxT(X(-w / 2 - skin / 2, by, 0), new Vector3(skin, band, d), barradoMat, collide: false);
                BoxT(X(w / 2 + skin / 2, by, 0), new Vector3(skin, band, d), barradoMat, collide: false);
            }
            if (hasAc) Instance(Fixtures.AcUnit(), new Transform3D(basis * Face(false, 1), W(w / 2, floor + 1.95f, -d / 2 + 3.0f)), 110);
            if (hasMeter) Instance(Fixtures.MeterBox(), new Transform3D(basis, W(-door / 2 - 0.95f, floor + 1.15f, d / 2)), 80);
            if (hasDish) Instance(Fixtures.SatelliteDish(), new Transform3D(basis * Face(false, -1), W(-w / 2, top - 0.45f, d / 2 - 0.9f)), 140);
        }
        if (_visuals)
            foreach (var sx in new[] { -w / 2, w / 2 })
                _batch.Triangle(wallMat, W(sx, top, -d / 2), W(sx, top, d / 2), W(sx, top + rise, 0));
        // Chimney.
        if (!ruined) BoxT(X(w * 0.25f, top + rise * 0.7f, -d * 0.18f), new Vector3(0.6f, rise * 1.2f + 0.8f, 0.6f), Tex("brick_wall_001", 1.5f));

        // ---- Interior: a partition with a doorway splits the living room (front) from the bedroom (back); ceiling.
        var inner = Tex("plastered_wall", 2.4f, innerTint);
        if (_visuals)
        {
            // Painted plaster lining over the inside of the outer walls (so stone or brick stays outside), with the
            // same openings, and a skirting board along the floor.
            const float lin = 0.02f;
            OpenWall(basis, pos, true, d / 2 - t - lin / 2, -w / 2 + t, w / 2 - t, floor + 0.05f, h - 0.05f, lin, front, inner, collide: false);
            OpenWall(basis, pos, true, -d / 2 + t + lin / 2, -w / 2 + t, w / 2 - t, floor + 0.05f, h - 0.05f, lin, backHoles, inner, collide: false);
            OpenWall(basis, pos, false, -w / 2 + t + lin / 2, -d / 2 + t, d / 2 - t, floor + 0.05f, h - 0.05f, lin, leftHoles, inner, collide: false);
            OpenWall(basis, pos, false, w / 2 - t - lin / 2, -d / 2 + t, d / 2 - t, floor + 0.05f, h - 0.05f, lin, rightHoles, inner, collide: false);
            var skirt = Tex("brown_planks_05", 1.2f, new Color(0.55f, 0.42f, 0.32f));
            BoxT(X(-door / 2 - (w / 2 - t - door / 2) / 2, floor + 0.1f, d / 2 - t - 0.035f), new Vector3(w / 2 - t - door / 2, 0.12f, 0.03f), skirt, collide: false);
            BoxT(X(door / 2 + (w / 2 - t - door / 2) / 2, floor + 0.1f, d / 2 - t - 0.035f), new Vector3(w / 2 - t - door / 2, 0.12f, 0.03f), skirt, collide: false);
            BoxT(X(0, floor + 0.1f, -d / 2 + t + 0.035f), new Vector3(w - 2 * t, 0.12f, 0.03f), skirt, collide: false);
            BoxT(X(-w / 2 + t + 0.035f, floor + 0.1f, 0), new Vector3(0.03f, 0.12f, d - 2 * t), skirt, collide: false);
            BoxT(X(w / 2 - t - 0.035f, floor + 0.1f, 0), new Vector3(0.03f, 0.12f, d - 2 * t), skirt, collide: false);
        }
        var rh = twoStorey ? 2.8f : h;                                        // ground-floor room height
        const float gap = 1.0f, gapH = 2.1f;
        var gx = w / 4;                                                        // doorway centre
        var leftLen = gx - gap / 2 - (-w / 2 + t);
        var rightLen = w / 2 - t - (gx + gap / 2);
        BoxT(X(-w / 2 + t + leftLen / 2, floor + rh / 2, zp), new Vector3(leftLen, rh, 0.12f), inner);
        BoxT(X(w / 2 - t - rightLen / 2, floor + rh / 2, zp), new Vector3(rightLen, rh, 0.12f), inner);
        BoxT(X(gx, floor + gapH + (rh - gapH) / 2, zp), new Vector3(gap, rh - gapH, 0.12f), inner);
        BoxT(X(0, floor + rh - 0.05f, 0), new Vector3(w - 2 * t, 0.1f, d - 2 * t), inner);
        if (twoStorey) BoxT(X(0, floor + h - 0.05f, 0), new Vector3(w - 2 * t, 0.1f, d - 2 * t), inner);   // upper ceiling
        if (ruined && _visuals)
        {
            Sights.Add(("ruina", W(0, floor, d / 2 - t - 0.6f), -basis.Z));
            // Abandoned: what was left behind lies about the floor — rubbish bags, a few flattened boxes, a chair on
            // its side — among patches of fallen plaster dust.
            var junk = new[] { AssetLib.Model(P("trashbag")), AssetLib.Model(P("cardboard_box_01")), AssetLib.Model(P("trashbag")), AssetLib.Model(P("cardboard_box_01")) };
            for (var i = 0; i < 4; i++)
                Furn(junk[i], vr.RandfRange(-w / 2 + t + 0.7f, w / 2 - t - 0.7f), vr.RandfRange(-d / 2 + t + 0.7f, d / 2 - t - 0.7f), vr.RandfRange(0, Mathf.Tau), collide: false);
            if (_chairs.Length > 0 && _chairs[vr.RandiRange(0, _chairs.Length - 1)] is { } fallen)
            {
                var cb = fallen.GetAabb();
                var lay = basis * new Basis(Vector3.Up, vr.RandfRange(0, Mathf.Tau)) * new Basis(Vector3.Forward, Mathf.Pi / 2);
                var at = W(vr.RandfRange(-w / 4, w / 4), floor + 0.05f, vr.RandfRange(-d / 4, d / 4));
                Instance(fallen, new Transform3D(lay, at + lay * new Vector3(-cb.End.X, -cb.GetCenter().Y, -cb.GetCenter().Z)), 60, chunkSize: Chunk);
            }
            var dust = Tex("brushed_concrete", 1.2f, new Color(0.6f, 0.57f, 0.52f));
            for (var i = 0; i < 3; i++)
                BoxT(X(vr.RandfRange(-w / 2 + t + 0.8f, w / 2 - t - 0.8f), floor + 0.055f, vr.RandfRange(-d / 2 + t + 0.8f, d / 2 - t - 0.8f), new Basis(Vector3.Up, vr.RandfRange(0, 3))),
                    new Vector3(vr.RandfRange(0.6f, 1.3f), 0.012f, vr.RandfRange(0.4f, 0.9f)), dust, collide: false);
        }
        if (_visuals && !ruined)
        {
            // Ceiling lamps: a short cord and a shade in each room.
            // A ceiling fan with its light in the living room (it is Brazil), a plain lamp in the bedroom.
            Instance(Fixtures.CeilingFan(vr.RandiRange(0, 1)), X(0, floor + rh - 0.1f, (zp + d / 2 - t) / 2), 130, shadows: false, chunkSize: PropChunk);
            foreach (var lz in new[] { (zp - d / 2 + t) / 2 })
            {
                BoxT(X(0, floor + rh - 0.25f, lz), new Vector3(0.015f, 0.3f, 0.015f), Metal, collide: false);
                BoxT(X(0, floor + rh - 0.45f, lz), new Vector3(0.34f, 0.12f, 0.34f), LampShade, collide: false);
                BoxT(X(0, floor + rh - 0.52f, lz), new Vector3(0.1f, 0.04f, 0.1f), Bulb, collide: false);
            }
        }
        // Kitchenette along the partition, right of the doorway: base cabinets with a worktop and a sink, and a
        // fridge in the corner when there is room. Solid on every peer (no random choice involved).
        {
            var k0 = w / 4 + 0.5f + 0.1f;
            var k1 = w / 2 - t - 0.05f;
            var fridge = k1 - k0 > 2.0f;
            var c1 = fridge ? k1 - 0.75f : k1;
            var kz = zp + 0.06f + 0.31f;
            if (c1 - k0 > 1.7f)
            {
                // A four-burner gas stove at the end of the counter.
                if (Fixtures.Stove is { } stove)
                {
                    var sb = stove.GetAabb();
                    var so = W(k0 + 0.3f, floor + 0.05f - sb.Position.Y, kz);
                    Instance(stove, new Transform3D(basis, so), 130, chunkSize: PropChunk);
                    if (_collision) Collider(ExactBox(new Vector3(0.55f, 0.86f, 0.6f)), new Transform3D(basis, so + basis * new Vector3(0, 0.43f, 0)));
                }
                k0 += 0.62f;
            }
            if (c1 - k0 > 0.9f)
            {
                BoxT(X((k0 + c1) / 2, floor + 0.05f + 0.43f, kz), new Vector3(c1 - k0, 0.86f, 0.6f), CabinetMat);
                if (_visuals)
                {
                    BoxT(X((k0 + c1) / 2, floor + 0.05f + 0.885f, kz + 0.01f), new Vector3(c1 - k0 + 0.03f, 0.04f, 0.64f), Worktop, collide: false);
                    BoxT(X(k0 + 0.45f, floor + 0.05f + 0.9f, kz + 0.02f), new Vector3(0.5f, 0.02f, 0.4f), Metal, collide: false);
                    BoxT(X(k0 + 0.45f, floor + 0.05f + 1.05f, kz - 0.22f), new Vector3(0.03f, 0.3f, 0.03f), Metal, collide: false);
                    for (var dx = k0 + 0.3f; dx < c1 - 0.2f; dx += 0.6f)
                        BoxT(X(dx, floor + 0.05f + 0.72f, kz + 0.305f), new Vector3(0.12f, 0.02f, 0.02f), Metal, collide: false);
                    // Wall cupboards above.
                    BoxT(X((k0 + c1) / 2, floor + 0.05f + 1.75f, zp + 0.06f + 0.18f), new Vector3(c1 - k0, 0.6f, 0.34f), CabinetMat, collide: false);
                    if (c1 - k0 > 1.1f && !ruined)
                        Instance(Fixtures.WorktopClutter(vr.RandiRange(0, 3)), new Transform3D(basis, W((k0 + c1) / 2 + 0.15f, floor + 0.05f + 0.905f, kz + 0.05f)), 40, shadows: false, chunkSize: Chunk);
                }
                if (fridge)
                {
                    BoxT(X(k1 - 0.36f, floor + 0.05f + 0.9f, zp + 0.06f + 0.35f), new Vector3(0.7f, 1.8f, 0.68f), FridgeMat);
                    if (_visuals) BoxT(X(k1 - 0.66f, floor + 0.05f + 1.1f, zp + 0.06f + 0.7f), new Vector3(0.03f, 0.5f, 0.03f), Metal, collide: false);
                }
            }
        }

        // ---- Furniture (the same random choices on the server and every client; only clients draw it).
        bool Keep() => !ruined || rng.Randf() < 0.45f;
        Mesh? Pick(Mesh?[] set) => set.Length == 0 ? null : set[rng.RandiRange(0, set.Length - 1)];
        Vector2 Ext(Mesh? m, float yawLocal)
        {
            if (m is null) return Vector2.Zero;
            var s = m.GetAabb().Size;
            return Mathf.Abs(Mathf.Sin(yawLocal)) > 0.7f ? new Vector2(s.Z, s.X) : new Vector2(s.X, s.Z);
        }
        void Furn(Mesh? m, float lx, float lz, float yawLocal, bool collide = true, float ly = 0, bool big = false)
        {
            if (m is null) return;
            var b = basis * new Basis(Vector3.Up, yawLocal);
            var box = m.GetAabb();
            var boxMid = box.GetCenter();
            var origin = W(lx, floor + 0.05f + ly - box.Position.Y, lz) - b * new Vector3(boxMid.X, 0, boxMid.Z);
            // The procedural home pieces go in the coarse prop blocks: far fewer instance groups for the renderer.
            Instance(m, new Transform3D(b, origin), big ? 130 : 60, chunkSize: big ? PropChunk : Chunk);
            if (collide && _collision) Collider(ExactBox(box.Size * 0.92f), new Transform3D(b, origin + b * boxMid));
        }

        var xl = -w / 2 + t;          // inside faces of the walls
        var xr = w / 2 - t;
        var zf = d / 2 - t;
        var zb = -d / 2 + t;
        var mid = (zp + zf) / 2;      // middle of the living room
        // Living room: sofa against the left wall facing in, coffee table, picture above the sofa, shelf by the partition.
        var sofa = Pick(_sofas);
        var sofaExt = Ext(sofa, Mathf.Pi / 2);
        if (Keep()) Furn(sofa, xl + sofaExt.X / 2 + 0.05f, mid, Mathf.Pi / 2);
        var coffee = Pick(_coffeeTables);
        if (Keep()) Furn(coffee, xl + sofaExt.X + 0.45f + Ext(coffee, 0).X / 2, mid, 0);
        if (_visuals && !ruined)
            BoxT(X(xl + sofaExt.X + 0.45f + Ext(coffee, 0).X / 2, floor + 0.055f, mid), new Vector3(1.7f, 0.012f, 2.3f), Rugs[vr.RandiRange(0, Rugs.Length - 1)], collide: false);
        if (Keep()) Furn(_picture, xl + 0.03f, mid, Mathf.Pi / 2, collide: false, ly: 1.35f);
        var shelf = Pick(_shelves);
        if (Keep()) Furn(shelf, xl + Ext(shelf, 0).X / 2 + 0.1f, zp + 0.08f + Ext(shelf, 0).Y / 2, 0);
        // Right side: a dining set in wider houses, an armchair otherwise; a plant by the door.
        if (w >= 9.6f)
        {
            var table = Pick(_diningTables);
            var tx = w / 4 + 0.2f;
            var tableExt = Ext(table, 0);
            if (Keep()) Furn(table, tx, mid, 0);
            var chair = Pick(_chairs);
            if (Keep()) Furn(chair, tx - tableExt.X / 2 - 0.3f, mid, Mathf.Pi / 2);
            if (Keep()) Furn(chair, tx + tableExt.X / 2 + 0.3f, mid, -Mathf.Pi / 2);
        }
        else
        {
            var arm = Pick(_armchairs);
            if (Keep()) Furn(arm, xr - 0.6f, zf - 0.75f, -Mathf.Pi * 0.75f);   // in the front corner, angled to the TV
        }
        // The TV on a low rack against the right wall, facing the sofa.
        if (Keep()) Furn(Fixtures.TvRack(rng.RandiRange(0, 2)), xr - 0.23f, mid, -Mathf.Pi / 2, big: true);
        if (Keep()) Furn(_plant, xl + 0.35f, zf - 0.35f, rng.Randf() * Mathf.Tau, collide: false);
        // Bedroom: bed against the back wall, nightstand beside it, a cabinet in the far corner.
        HouseRooms.Add((pos, w, d, yaw, zp, floor, ruined));
        Mesh? bed = Fixtures.HomeBed(rng.RandiRange(0, 2));   // a made double bed (mattress, sheets, pillows)
        var bedExt = Ext(bed, 0);
        var bedX = -w / 4;
        if (Keep()) Furn(bed, bedX, zb + bedExt.Y / 2 + 0.05f, 0, big: true);
        var stand = Pick(_nightstands);
        if (Keep()) Furn(stand, bedX - bedExt.X / 2 - Ext(stand, 0).X / 2 - 0.08f, zb + Ext(stand, 0).Y / 2 + 0.05f, 0);
        // Bathroom in the back-right corner of the bedroom: toilet, basin with a mirror cabinet, shower with a curtain,
        // tiles on the floor and up the walls; a doorway in its front wall.
        var bath = w >= 7.5f;
        var bx0 = xr - 1.75f;
        var bz1 = zb + 1.65f;
        if (bath)
        {
            const float bt = 0.1f, bGap0 = 0.75f, bGap1 = 1.45f;
            BoxT(X(bx0 + bt / 2, floor + rh / 2, (zb + bz1) / 2), new Vector3(bt, rh, bz1 - zb), inner);
            BoxT(X(bx0 + bGap0 / 2, floor + rh / 2, bz1 - bt / 2), new Vector3(bGap0, rh, bt), inner);
            BoxT(X((bx0 + bGap1 + xr) / 2, floor + rh / 2, bz1 - bt / 2), new Vector3(xr - bx0 - bGap1, rh, bt), inner);
            BoxT(X(bx0 + (bGap0 + bGap1) / 2, floor + 2.05f + (rh - 2.05f) / 2, bz1 - bt / 2), new Vector3(bGap1 - bGap0, rh - 2.05f, bt), inner);
            if (_visuals)
            {
                var tile = Fixtures.BathTiles;
                BoxT(X((bx0 + xr) / 2 + bt / 2, floor + 0.056f, (zb + bz1) / 2 - bt / 2), new Vector3(xr - bx0 - bt, 0.012f, bz1 - zb - bt), tile, collide: false);
                BoxT(X((bx0 + xr) / 2 + bt / 2, floor + 0.85f, zb + 0.035f), new Vector3(xr - bx0 - bt, 1.6f, 0.012f), tile, collide: false);
                BoxT(X(xr - 0.035f, floor + 0.85f, (zb + bz1) / 2), new Vector3(0.012f, 1.6f, bz1 - zb - bt), tile, collide: false);
                BoxT(X(bx0 + bt + 0.007f, floor + 0.85f, (zb + bz1) / 2), new Vector3(0.012f, 1.6f, bz1 - zb - bt), tile, collide: false);
                BoxT(X((bx0 + xr) / 2 + bt / 2, floor + rh - 0.4f, (zb + bz1) / 2), new Vector3(0.22f, 0.04f, 0.22f), LampShade, collide: false);
            }
            Furn(Fixtures.Toilet, bx0 + bt + 0.36f, zb + 0.36f, 0, big: true);
            Furn(Fixtures.BathSink, bx0 + bt + 0.24f, zb + 1.2f, Mathf.Pi / 2, collide: false, big: true);
            Furn(Fixtures.Shower(rng.RandiRange(0, 2)), xr - 0.42f, zb + 0.42f, 0, collide: false, big: true);
        }
        // Wardrobe or a chest of drawers, left of the bathroom (or in the corner).
        Mesh? cabinet = rng.Randf() < 0.55f ? Fixtures.Wardrobe(rng.RandiRange(0, 2)) : Pick(_cabinets);
        if (Keep()) Furn(cabinet, (bath ? bx0 - 0.04f : xr) - Ext(cabinet, 0).X / 2 - 0.05f, zb + Ext(cabinet, 0).Y / 2 + 0.05f, 0, big: true);

        // Years of nobody living here (visual only, the same on every client): dust and grime on the floor, damp stains
        // running down the walls under the windows, and whatever was dropped on the way out.
        if (_visuals)
        {
            var faceUp = new Basis(Vector3.Right, -Mathf.Pi / 2);
            var faceRight = new Basis(Vector3.Up, Mathf.Pi / 2);
            var faceLeft = new Basis(Vector3.Up, -Mathf.Pi / 2);
            for (var i = 0; i < 10; i++)
                _batch.Panel(FloorDirt, X(vr.RandfRange(xl + 0.4f, xr - 0.4f), floor + 0.058f + i * 0.0006f, vr.RandfRange(zb + 0.4f, zf - 0.4f), new Basis(Vector3.Up, vr.RandfRange(0, 3)) * faceUp),
                    new Vector2(vr.RandfRange(1.2f, 3.0f), vr.RandfRange(0.9f, 2.2f)));
            // Something bad happened in about half the houses: dried blood on the floor, a smear along a wall.
            if (vr.Randf() < 0.5f)
            {
                for (var i = 0; i < vr.RandiRange(1, 3); i++)
                    _batch.Panel(BloodStain, X(vr.RandfRange(xl + 0.6f, xr - 0.6f), floor + 0.066f + i * 0.0006f, vr.RandfRange(zb + 0.6f, zf - 0.6f), new Basis(Vector3.Up, vr.RandfRange(0, 3)) * faceUp),
                        new Vector2(vr.RandfRange(0.5f, 1.3f), vr.RandfRange(0.4f, 1.0f)));
                if (vr.Randf() < 0.5f)
                    _batch.Panel(BloodStain, X(vr.RandfRange(xl + 1f, xr - 1f), floor + vr.RandfRange(0.6f, 1.1f), zb + 0.028f), new Vector2(vr.RandfRange(0.4f, 0.9f), vr.RandfRange(0.5f, 1.0f)));
            }
            // Ransacked: a chair knocked over on its side.
            if (!ruined && vr.Randf() < 0.55f && _chairs.Length > 0 && _chairs[vr.RandiRange(0, _chairs.Length - 1)] is { } knocked)
            {
                var cb = knocked.GetAabb();
                var lay = basis * new Basis(Vector3.Up, vr.RandfRange(0, Mathf.Tau)) * new Basis(Vector3.Forward, Mathf.Pi / 2);
                var at = W(vr.RandfRange(xl + 0.9f, xr - 0.9f), floor + 0.05f, vr.RandfRange(zp + 0.9f, zf - 0.9f));
                Instance(knocked, new Transform3D(lay, at + lay * new Vector3(-cb.End.X, -cb.GetCenter().Y, -cb.GetCenter().Z)), 60, chunkSize: Chunk);
            }
            void Stain(float a, float c, int wall)
            {
                // wall 0: back (faces +Z), 1: left (faces +X), 2: right (faces -X); a = along the wall, c = window centre
                var hgt = vr.RandfRange(0.7f, 1.5f);
                var size = new Vector2(vr.RandfRange(0.5f, 1.0f), hgt);
                var y = floor + 1.0f - hgt * 0.3f;
                _batch.Panel(WallStain, wall switch
                {
                    0 => X(a, y, zb + 0.026f),
                    1 => X(xl + 0.026f, y, a, faceRight),
                    _ => X(xr - 0.026f, y, a, faceLeft),
                }, size);
            }
            foreach (var hole in backHoles) if (vr.Randf() < 0.6f) Stain(hole.C + vr.RandfRange(-0.3f, 0.3f), 0, 0);
            foreach (var hole in leftHoles) if (vr.Randf() < 0.5f) Stain(hole.C + vr.RandfRange(-0.3f, 0.3f), 0, 1);
            foreach (var hole in rightHoles) if (vr.Randf() < 0.5f) Stain(hole.C + vr.RandfRange(-0.3f, 0.3f), 0, 2);
            // A band of grime along the bottom of the walls (feet, damp and mop water), darkest at the floor.
            _batch.Panel(GrimeBand, X(0, floor + 0.35f, zb + 0.026f), new Vector2(w - 2 * t, 0.6f));
            _batch.Panel(GrimeBand, X(xl + 0.026f, floor + 0.35f, (zb + zf) / 2, faceRight), new Vector2(zf - zb, 0.6f));
            _batch.Panel(GrimeBand, X(xr - 0.026f, floor + 0.35f, (zb + zf) / 2, faceLeft), new Vector2(zf - zb, 0.6f));
            var piles = ruined ? 7 : 4 + vr.RandiRange(0, 2);
            for (var i = 0; i < piles; i++)
            {
                var cx = vr.RandfRange(xl + 0.7f, xr - 0.7f);
                var cz = i % 2 == 0 ? vr.RandfRange(zp + 0.7f, zf - 0.7f) : vr.RandfRange(zb + 0.7f, zp - 0.7f);
                Instance(Fixtures.FloorClutter(vr.RandiRange(0, 5)), new Transform3D(basis * new Basis(Vector3.Up, vr.RandfRange(0, Mathf.Tau)), W(cx, floor + 0.06f, cz)), 35, shadows: false, chunkSize: Chunk);
            }
            if (!ruined && vr.Randf() < 0.35f && AssetLib.Model(P("cardboard_box_01")) is { } box)
                Furn(box, vr.RandfRange(xl + 0.8f, xr - 0.8f), vr.RandfRange(zp + 0.8f, zf - 0.8f), vr.RandfRange(0, Mathf.Tau), collide: false);
        }

        // Loot lies on the floor: one spot in the living room by the door, one in the bedroom in front of the doorway.
        var spots = new[] { new Vector2(-0.9f, zf - 1.1f), new Vector2(bath ? Mathf.Min(gx, bx0 - 0.6f) : gx, bath ? Mathf.Max((zb + zp) / 2, bz1 + 0.5f) : (zb + zp) / 2), new Vector2(w / 4, zf - 1.4f), new Vector2(bedX + 0.9f, zb + 2.3f) };
        for (var i = 0; i < loot && i < spots.Length; i++)
            AddLoot(W(spots[i].X, floor + 0.05f, spots[i].Y), tier, categories, region);
    }

    // Furniture sets (Poly Haven CC0), loaded once per world.
    static StandardMaterial3D? _wallStain, _grimeBand, _floorDirt;

    /// <summary>A soft, irregular blotch: strongest in the middle, fading to nothing at the edge (no hard rectangle).
    /// Radial for stains and dirt; for a band, darkest along the bottom edge and fading upwards.</summary>
    static StandardMaterial3D Blotch(Color c, float alpha, bool radial)
    {
        const int n = 96;
        var img = Image.CreateEmpty(n, n, true, Image.Format.Rgba8);
        var noise = new FastNoiseLite { Seed = radial ? 41 : 17, Frequency = 0.06f, FractalOctaves = 3 };
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                float u = x / (n - 1f), v = y / (n - 1f);
                var grain = 0.65f + 0.35f * noise.GetNoise2D(x, y);
                float a;
                if (radial)
                {
                    var d = new Vector2(u - 0.5f, v - 0.5f).Length() * 2f + noise.GetNoise2D(x * 0.6f + 300, y * 0.6f) * 0.25f;
                    a = alpha * (1f - Mathf.SmoothStep(0.25f, 1f, d)) * grain;
                }
                else
                {
                    var edge = Mathf.SmoothStep(0, 0.04f, u) * Mathf.SmoothStep(0, 0.04f, 1 - u);
                    a = alpha * Mathf.Pow(v, 1.8f) * grain * edge;
                }
                img.SetPixel(x, y, c with { A = Mathf.Clamp(a, 0, 1) });
            }
        img.GenerateMipmaps();
        return new StandardMaterial3D
        {
            AlbedoTexture = ImageTexture.CreateFromImage(img), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, Roughness = 1,
            TextureRepeat = false, ShadingMode = BaseMaterial3D.ShadingModeEnum.PerPixel,
        };
    }

    /// <summary>Damp running down a wall under a window: a soft brown stain.</summary>
    static StandardMaterial3D WallStain => _wallStain ??= Blotch(new Color(0.25f, 0.19f, 0.11f), 0.7f, true);
    /// <summary>Grime along the bottom of the walls, darkest at the floor and fading upwards.</summary>
    static StandardMaterial3D GrimeBand => _grimeBand ??= Blotch(new Color(0.18f, 0.15f, 0.1f), 0.7f, false);
    /// <summary>Dust and dried mud on a floor: soft dark patches.</summary>
    static StandardMaterial3D FloorDirt => _floorDirt ??= Blotch(new Color(0.18f, 0.14f, 0.1f), 0.8f, true);
    static StandardMaterial3D? _blood;
    static StandardMaterial3D BloodStain => _blood ??= Blotch(new Color(0.2f, 0.025f, 0.02f), 0.85f, true);

    Mesh?[] _sofas = [], _coffeeTables = [], _shelves = [], _diningTables = [], _chairs = [], _armchairs = [], _beds = [], _nightstands = [], _cabinets = [];
    Mesh? _plant, _picture, _desk, _steelShelf;

    void LoadFurniture()
    {
        static Mesh?[] Set(params string[] ids)
        {
            var list = new List<Mesh?>();
            foreach (var id in ids) if (AssetLib.Model(P(id)) is { } m) list.Add(m);
            return list.ToArray();
        }
        _sofas = Set("Sofa_01", "sofa_02");
        _coffeeTables = Set("CoffeeTable_01", "side_table_01");
        _shelves = Set("Shelf_01", "wooden_bookshelf_worn");
        _diningTables = Set("WoodenTable_02", "dining_table");
        // Plain wooden chairs (built) and the white plastic one: the scanned carved gothic chair looked out of place.
        _chairs = [Fixtures.DiningChair(0), Fixtures.DiningChair(1), Fixtures.DiningChair(2), .. Set("plastic_monobloc_chair_01")];
        _armchairs = Set("ArmChair_01", "Rockingchair_01");
        _beds = Set("old_bed_frame", "vintage_day_bed");
        _nightstands = Set("ClassicNightstand_01", "side_table_01");
        _cabinets = Set("drawer_cabinet", "painted_wooden_cabinet", "vintage_cabinet_01", "modern_wooden_cabinet");
        _plant = Fixtures.PottedPlant;   // the scanned plant is ~100k triangles: far too heavy for every house
        _picture = AssetLib.Model(P("hanging_picture_frame_01"));
        _desk = AssetLib.Model(P("metal_office_desk"));
        _steelShelf = AssetLib.Model(P("steel_frame_shelves_01"));
    }

    void AddDoor(Transform3D hinge, float width, float height, float swing = 1) => Doors.Add(new DoorDef(Doors.Count, hinge, width, height, swing));

    /// <summary>Large flat-roofed building (apartments, hospital, police, factory, hangar).</summary>
    /// <summary>Wall height of the building being put up (read by its front dressing).</summary>
    float BlockHeight;

    void Block(Vector3 pos, float w, float d, float h, float yaw, Material wall, Material roof, int tier, string categories, string region, int loot,
        float windowEvery = 3.2f, bool shutters = false, Godot.RandomNumberGenerator? rng = null, string? sign = null, Color? signColor = null, bool balconies = false,
        string? fit = null, bool downtown = false)
    {
        // What the ground floor is: a themed shop (storefront, awning, fittings), a public building, an apartment
        // lobby, or (default) a storeroom with steel shelving.
        var theme = fit ?? sign ?? (downtown ? "LOBBY" : null);
        var storefront = theme is not null && IsShop(theme);
        if (storefront) shutters = false;
        var basis = new Basis(Vector3.Up, yaw);
        Vector3 W(float lx, float ly, float lz) => pos + basis * new Vector3(lx, ly, lz);
        Transform3D X(float lx, float ly, float lz) => new(basis, W(lx, ly, lz));
        const float t = 0.3f, door = 1.8f, doorH = 2.6f, storey = 3.1f;
        BlockHeight = h;
        var modern = theme is "POLÍCIA" or "HOSPITAL";
        if (modern) Sights.Add(("fachada_" + (theme == "POLÍCIA" ? "policia" : "hospital"), W(0, 0, d / 2), basis.Z));
        Block(pos, w + 1.5f, d + 1.5f, yaw);
        _footprints.Add((pos, w / 2, d / 2, yaw));
        BoxT(X(0, 0.1f, 0), new Vector3(w + 0.4f, 0.5f, d + 0.4f), Plinth);
        Foundation(pos, basis, w + 0.4f, d + 0.4f, -0.15f, d / 2 + 0.2f, door, 0.35f);
        var f = 0.35f;

        // Openings: the entrance and the ground-floor windows go through the wall (glass you can see the rooms
        // through); the upper floors (not furnished) get glazing flush on the facade. Shops keep roller shutters.
        var frontHoles = new List<Hole> { new(0, door, f, f + doorH, true) };
        var backHoles = new List<Hole>();
        var leftHoles = new List<Hole>();
        var rightHoles = new List<Hole>();
        const float winW = 1.3f, winH = 1.4f;
        var balconyColumns = new HashSet<int>();
        var col = 0;
        for (var lx = -w / 2 + 1.6f; lx < w / 2 - 1.2f; lx += windowEvery, col++)
            if (balconies && col % 2 == 1 && Mathf.Abs(lx) > door) balconyColumns.Add(col);
        var floorIndex = 0;
        // Apartment blocks: the lobby stairs go up to a real first floor (windows through the wall, a flat to search).
        var upstairs = theme == "LOBBY" && h > 4.2f;
        for (var y = f + 1.6f; y < f + h - 0.9f; y += storey, floorIndex++)
        {
            var ground = floorIndex == 0 || upstairs && floorIndex == 1;
            col = 0;
            for (var lx = -w / 2 + 1.6f; lx < w / 2 - 1.2f; lx += windowEvery, col++)
            {
                // (The sign hangs between the ground-floor windows and the first-floor sills, clear of both.)
                var frontWindow = !ground || floorIndex > 0 || Mathf.Abs(lx) > door / 2 + winW / 2 + 0.3f && !shutters && !storefront;
                if (frontWindow)
                {
                    if (ground)
                    {
                        frontHoles.Add(new Hole(lx, winW, y - winH / 2, y + winH / 2));
                        WindowFill(basis, pos, true, d / 2 - t / 2, lx, winW, y - winH / 2, y + winH / 2, t, 1, Glass);
                    }
                    else if (floorIndex >= 2 && balconyColumns.Contains(col))
                    {
                        // Balcony: slab at the floor level, a glazed balcony door and a railing of bars.
                        var fl = f + floorIndex * storey;
                        BoxT(X(lx, fl - 0.06f, d / 2 + 0.55f), new Vector3(2.0f, 0.14f, 1.1f), Plinth, collide: false);
                        BoxT(X(lx, fl + 1.12f, d / 2 + 0.005f), new Vector3(1.1f, 2.15f, 0.04f), GlassMirror, collide: false);
                        BoxT(X(lx, fl + 2.24f, d / 2 + 0.02f), new Vector3(1.3f, 0.08f, 0.06f), Trim, collide: false);
                        BoxT(X(lx, fl + 1.0f, d / 2 + 1.08f), new Vector3(2.0f, 0.05f, 0.06f), Trim, collide: false);
                        BoxT(X(lx - 0.98f, fl + 1.0f, d / 2 + 0.55f), new Vector3(0.05f, 0.05f, 1.1f), Trim, collide: false);
                        BoxT(X(lx + 0.98f, fl + 1.0f, d / 2 + 0.55f), new Vector3(0.05f, 0.05f, 1.1f), Trim, collide: false);
                        for (var bx = -0.95f; bx <= 0.951f; bx += 0.16f)
                            BoxT(X(lx + bx, fl + 0.5f, d / 2 + 1.08f), new Vector3(0.025f, 1.0f, 0.025f), Trim, collide: false);
                        foreach (var sx in new[] { -0.98f, 0.98f })
                            for (var bz = 0.2f; bz < 1.05f; bz += 0.17f)
                                BoxT(X(lx + sx, fl + 0.5f, d / 2 + bz), new Vector3(0.025f, 1.0f, 0.025f), Trim, collide: false);
                    }
                    else
                    {
                        FlatWindow(new Transform3D(basis, W(lx, y, d / 2 + 0.01f)), winW, winH);
                        BoxT(X(lx, y - winH / 2 - 0.04f, d / 2 + 0.06f), new Vector3(winW + 0.2f, 0.08f, 0.14f), Trim, collide: false);
                    }
                }
                if (ground)
                {
                    backHoles.Add(new Hole(lx, winW, y - winH / 2, y + winH / 2));
                    WindowFill(basis, pos, true, -d / 2 + t / 2, lx, winW, y - winH / 2, y + winH / 2, t, -1, Glass);
                }
                else
                {
                    FlatWindow(new Transform3D(basis * new Basis(Vector3.Up, Mathf.Pi), W(lx, y, -d / 2 - 0.01f)), winW, winH);
                    BoxT(X(lx, y - winH / 2 - 0.04f, -d / 2 - 0.06f), new Vector3(winW + 0.2f, 0.08f, 0.14f), Trim, collide: false);
                }
            }
            for (var lz = -d / 2 + 1.6f; lz < d / 2 - 1.2f; lz += windowEvery)
            {
                if (ground)
                {
                    leftHoles.Add(new Hole(lz, winW, y - winH / 2, y + winH / 2));
                    rightHoles.Add(new Hole(lz, winW, y - winH / 2, y + winH / 2));
                    WindowFill(basis, pos, false, -w / 2 + t / 2, lz, winW, y - winH / 2, y + winH / 2, t, -1, Glass);
                    WindowFill(basis, pos, false, w / 2 - t / 2, lz, winW, y - winH / 2, y + winH / 2, t, 1, Glass);
                }
                else
                {
                    FlatWindow(new Transform3D(basis * new Basis(Vector3.Up, -Mathf.Pi / 2), W(-w / 2 - 0.01f, y, lz)), winW, winH);
                    FlatWindow(new Transform3D(basis * new Basis(Vector3.Up, Mathf.Pi / 2), W(w / 2 + 0.01f, y, lz)), winW, winH);
                }
            }
        }
        var displayW = Mathf.Min(theme == "MERCADO" ? 13f : 4.2f, (w - door) / 2 - 1.1f);   // supermarkets: glass most of the way across
        if (storefront && displayW > 1.2f)
            foreach (var sx in new[] { -1f, 1f })
            {
                // Shop windows: wide, low glazing with a dark frame so you see the shop from the street.
                var cx = sx * (door / 2 + 0.55f + displayW / 2);
                frontHoles.Add(new Hole(cx, displayW, f + 0.45f, f + 2.5f));
                WindowFill(basis, pos, true, d / 2 - t / 2, cx, displayW, f + 0.45f, f + 2.5f, t, 1, Glass);
            }
        OpenWall(basis, pos, true, d / 2 - t / 2, -w / 2, w / 2, f, h, t, frontHoles, wall);
        OpenWall(basis, pos, true, -d / 2 + t / 2, -w / 2, w / 2, f, h, t, backHoles, wall);
        OpenWall(basis, pos, false, -w / 2 + t / 2, -d / 2 + t, d / 2 - t, f, h, t, leftHoles, wall);
        OpenWall(basis, pos, false, w / 2 - t / 2, -d / 2 + t, d / 2 - t, f, h, t, rightHoles, wall);
        BoxT(X(0, f + h + 0.15f, 0), new Vector3(w, 0.3f, d), roof);
        if (_visuals)
        {
            // Flat roof: puddle marks, dirt washed into the low spots, moss creeping in from the edges.
            var rr = VisualRng(pos + new Vector3(0.3f, 0, 2.7f));
            var faceUp = basis * new Basis(Vector3.Right, -Mathf.Pi / 2);
            for (var i = 0; i < 6 + (int)(w * d / 25); i++)
            {
                var pick = rr.Randf();
                Material mat = pick < 0.3f ? MossBand : pick < 0.65f ? RoofDust : FloorDirt;
                var at = new Vector3(rr.RandfRange(-w / 2 + 2.5f, w / 2 - 2.5f), (modern ? f + h + 1.03f : f + h + 1.11f) + i * 0.004f, rr.RandfRange(-d / 2 + 2.5f, d / 2 - 2.5f));
                _batch.Panel(mat, new Transform3D(faceUp * new Basis(Vector3.Back, rr.Randf() * Mathf.Tau), pos + basis * at), new Vector2(rr.RandfRange(2f, 6f), rr.RandfRange(2f, 6f)));
            }
        }
        // A year of rain and nobody cleaning: grime up the base, streaks under the sills and from the parapet.
        Weather(basis, pos, w, d, f, f + h + 0.6f, frontHoles, backHoles, VisualRng(pos + new Vector3(2.1f, 0, 0.4f)));
        if (sign is not null)
        {
            // Below the first-floor window sills and standing proud of them, board sized to the lettering.
            if (theme is "POLÍCIA") Sign(X(0, f + h + 0.35f, d / 2 + 0.67f), sign, signColor ?? new Color(0.2f, 0.2f, 0.2f), 10.4f);   // on the portal's head beam
            // The hospital's name goes above its glass entrance canopy (3.6 m), not through it.
            else if (theme is "HOSPITAL") Sign(X(0, f + 4.75f, d / 2 + 0.3f), sign, signColor ?? new Color(0.2f, 0.2f, 0.2f), Mathf.Min(w - 1, sign.Length * 0.62f + 1.6f));
            else Sign(X(0, f + doorH + (theme is "MERCADO" or "PREFEITURA" ? 1.05f : 0.62f), d / 2 + 0.34f), sign, signColor ?? new Color(0.2f, 0.2f, 0.2f), Mathf.Min(w - 1, sign.Length * 0.62f + 1.6f));
            if (sign == "HOSPITAL")
            {
                // Red cross on a white board fixed to the corner of the facade (in front of the wall, not a window).
                var red = new StandardMaterial3D { AlbedoColor = new Color(0.8f, 0.06f, 0.06f), Roughness = 0.5f };
                var cxs = w / 2 - 1.9f; var cys = f + h - 1.9f;
                BoxT(X(cxs, cys, d / 2 + 0.16f), new Vector3(2.9f, 2.9f, 0.1f), Flat(new Color(0.95f, 0.95f, 0.93f), 0.6f), collide: false);
                BoxT(X(cxs, cys, d / 2 + 0.24f), new Vector3(2.3f, 0.72f, 0.08f), red, collide: false);
                BoxT(X(cxs, cys, d / 2 + 0.24f), new Vector3(0.72f, 2.3f, 0.08f), red, collide: false);
            }
        }
        // Facade articulation, so buildings read as architecture and not boxes: corner pilasters, a band at every
        // floor, a moulded cornice on the parapet, pilasters between the window bays on the upper floors, and a
        // canopy over the entrance of supermarkets and public buildings.
        if (_visuals)
        {
            var band = Trim;
            if (!modern)
            {
                foreach (var (cx, cz) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) })
                    BoxT(X(cx * (w / 2 - 0.2f), f + (h + 0.9f) / 2, cz * (d / 2 - 0.2f)), new Vector3(0.62f, h + 0.9f, 0.62f), band, collide: false);
                BoxT(X(0, f + h + 0.95f, 0), new Vector3(w + 0.5f, 0.22f, d + 0.5f), band, collide: false);
            }
            else BoxT(X(0, f + h + 0.92f, 0), new Vector3(w + 0.1f, 0.12f, d + 0.1f), Flat(new Color(0.12f, 0.12f, 0.13f), 0.4f, 0.5f), collide: false);   // thin dark coping
            BoxT(X(0, f + h + 0.05f, d / 2 + 0.06f), new Vector3(w, 0.25f, 0.12f), band, collide: false);
            for (var y = f + storey - 0.05f; y < f + h - 1.0f; y += storey)
            {
                BoxT(X(0, y, d / 2 + 0.05f), new Vector3(w, 0.18f, 0.1f), band, collide: false);
                BoxT(X(0, y, -d / 2 - 0.05f), new Vector3(w, 0.18f, 0.1f), band, collide: false);
                BoxT(X(w / 2 + 0.05f, y, 0), new Vector3(0.1f, 0.18f, d), band, collide: false);
                BoxT(X(-w / 2 - 0.05f, y, 0), new Vector3(0.1f, 0.18f, d), band, collide: false);
            }
            if (h > storey + 1 && !modern)
            {
                var bay = 0;
                for (var lx = -w / 2 + 1.6f + windowEvery / 2; lx < w / 2 - 1.6f; lx += windowEvery, bay++)
                    if (bay % 2 == 1)
                        foreach (var zf in new[] { d / 2 + 0.05f, -d / 2 - 0.05f })
                            BoxT(X(lx, f + storey + (h - storey) / 2, zf), new Vector3(0.35f, h - storey, 0.1f), band, collide: false);
            }
            if (theme is "HOSPITAL") HospitalDress(basis, pos, f, w, d, h, door);
            else if (theme is "PREFEITURA")
            {
                var cw = 7f;
                BoxT(X(0, f + 3.0f, d / 2 + 1.6f), new Vector3(cw, 0.22f, 3.2f), Tex("plastered_wall", 2f, new Color(0.9f, 0.9f, 0.88f)), collide: false);
                foreach (var sx in new[] { -1f, 1f })
                    BoxT(X(sx * (cw / 2 - 0.4f), f + 1.45f, d / 2 + 2.9f), new Vector3(0.3f, 3.0f, 0.3f), Metal);
            }
        }
        // Parapet.
        BoxT(X(0, f + h + 0.6f, d / 2 - 0.1f), new Vector3(w, 0.6f, 0.2f), wall, collide: false);
        BoxT(X(0, f + h + 0.6f, -d / 2 + 0.1f), new Vector3(w, 0.6f, 0.2f), wall, collide: false);
        BoxT(X(w / 2 - 0.1f, f + h + 0.6f, 0), new Vector3(0.2f, 0.6f, d), wall, collide: false);
        BoxT(X(-w / 2 + 0.1f, f + h + 0.6f, 0), new Vector3(0.2f, 0.6f, d), wall, collide: false);
        if (shutters && _rollerShop is not null)
            for (var lx = -w / 2 + 2.2f; lx < w / 2 - 2f; lx += 4.5f)
                if (Mathf.Abs(lx) > door + 1) Instance(_rollerShop, new Transform3D(basis, W(lx, f, d / 2 + 0.02f)), 260);
        // Double entrance doors (both swing outwards, as in public buildings) and a ground-floor ceiling.
        AddDoor(new Transform3D(basis, W(-door / 2, f, d / 2 - t / 2)), door / 2, doorH, -1);
        AddDoor(new Transform3D(basis * new Basis(Vector3.Up, Mathf.Pi), W(door / 2, f, d / 2 - t / 2)), door / 2, doorH, 1);
        if (h > 4.2f && !upstairs) BoxT(X(0, f + 3.05f, 0), new Vector3(w - 2 * t, 0.12f, d - 2 * t), Tex("plastered_wall", 2.4f, new Color(0.88f, 0.86f, 0.82f)));
        if (upstairs) FirstFloor(basis, pos, f, w, d, t, h, storey, tier, categories, region);

        var kind = theme switch { "HOSPITAL" => 1, _ => 0 };
        _liningHoles = (backHoles, leftHoles, rightHoles);
        Fitout(theme, basis, pos, f, w, d, t, h, door, displayW, signColor ?? new Color(0.3f, 0.3f, 0.3f));
        for (var i = 0; i < loot; i++)
        {
            var lx = (i % 2 == 0 ? -1 : 1) * (kind == 1 ? 1.6f : w / 2 - 1.0f);
            var lz = -d / 2 + 1.6f + (i / 2) * 2.4f;
            if (lz > d / 2 - 1.5f) lz = 0;
            AddLoot(W(lx, f + 0.05f, lz), tier, categories, region);
        }
    }

    /// <summary>Apartment lobby stairs: the spot just before the first step, the way up, and the first floor's level.</summary>
    public readonly List<(Vector3 Foot, Vector3 Up, float FloorY)> Stairwells = new();

    /// <summary>Lobby stairwell opening in the first-floor slab (local x0, x1, z0, z1), matching the stairs in the lobby fit-out.</summary>
    static (float X0, float X1, float Z0, float Z1) StairHole(float w, float d, float t) => (-w / 2 + t + 0.3f, -w / 2 + t + 1.7f, -d / 2 + t, -d / 2 + t + 3.5f);

    /// <summary>
    /// First floor of an apartment block, reached by the lobby stairs: the slab with the stairwell opening and a
    /// guard rail round it, a wooden floor, a ceiling (the floors above stay closed), a flat's worth of furniture
    /// and a couple of loot spots.
    /// </summary>
    void FirstFloor(Basis basis, Vector3 pos, float f, float w, float d, float t, float h, float storey, int tier, string categories, string region)
    {
        Transform3D X(float lx, float ly, float lz) => new(basis, pos + basis * new Vector3(lx, ly, lz));
        var (hx0, hx1, hz0, hz1) = StairHole(w, d, t);
        float xl = -w / 2 + t, xr = w / 2 - t, zb = -d / 2 + t, zf = d / 2 - t;
        Stairwells.Add((pos + basis * new Vector3(xl + 1.0f, f + 0.1f, zb + 5.2f), -basis.Z, pos.Y + f + 3.11f));
        var plaster = Tex("plastered_wall", 2.4f, new Color(0.88f, 0.86f, 0.82f));
        var y = f + 3.05f;
        void Slab(float x0, float x1, float z0, float z1, float yy, Material m)
        {
            if (x1 - x0 < 0.02f || z1 - z0 < 0.02f) return;
            BoxT(X((x0 + x1) / 2, yy, (z0 + z1) / 2), new Vector3(x1 - x0, 0.12f, z1 - z0), m);
        }
        Slab(hx1, xr, zb, zf, y, plaster);
        Slab(xl, hx0, zb, zf, y, plaster);
        Slab(hx0, hx1, hz1, zf, y, plaster);
        var up = y + 0.06f;
        if (_visuals)
        {
            var wood = Tex("brown_planks_05", 1.6f, new Color(0.7f, 0.58f, 0.46f));
            foreach (var (x0, x1, z0, z1) in new[] { (hx1, xr, zb, zf), (xl, hx0, zb, zf), (hx0, hx1, hz1, zf) })
                BoxT(X((x0 + x1) / 2, up + 0.006f, (z0 + z1) / 2), new Vector3(x1 - x0, 0.012f, z1 - z0), wood, collide: false);
            // Guard rail round the stairwell (open on the stairs' arrival side, at the back wall).
            var rail = Flat(new Color(0.2f, 0.2f, 0.22f), 0.4f, 0.6f);
            BoxT(X(hx1 + 0.03f, up + 0.95f, (hz0 + hz1) / 2 + 0.4f), new Vector3(0.05f, 0.05f, hz1 - hz0 - 0.8f), rail, collide: false);
            BoxT(X((hx0 + hx1) / 2, up + 0.95f, hz1 + 0.03f), new Vector3(hx1 - hx0, 0.05f, 0.05f), rail, collide: false);
            for (var rz = hz0 + 0.8f; rz <= hz1; rz += 0.45f) BoxT(X(hx1 + 0.03f, up + 0.47f, rz), new Vector3(0.03f, 0.95f, 0.03f), rail, collide: false);
            for (var rx = hx0; rx <= hx1; rx += 0.45f) BoxT(X(rx, up + 0.47f, hz1 + 0.03f), new Vector3(0.03f, 0.95f, 0.03f), rail, collide: false);
        }
        // Solid rail (so nobody walks into the stairwell from the side) and the closed ceiling over the flat.
        BoxT(X(hx1 + 0.03f, up + 0.5f, (hz0 + hz1) / 2 + 0.4f), new Vector3(0.06f, 1.0f, hz1 - hz0 - 0.8f), null);
        BoxT(X((hx0 + hx1) / 2, up + 0.5f, hz1 + 0.03f), new Vector3(hx1 - hx0, 1.0f, 0.06f), null);
        var top = Mathf.Min(f + h - 0.05f, y + storey);
        if (top < f + h - 0.3f) BoxT(X(0, top, 0), new Vector3(w - 2 * t, 0.12f, d - 2 * t), plaster);
        // A flat: living room at the front, bedroom at the back right.
        var vr = VisualRng(pos + new Vector3(1.7f, 0, 0.3f));
        Mesh? Pick(Mesh?[] set) => set.Length == 0 ? null : set[vr.RandiRange(0, set.Length - 1)];
        void Fx(Mesh? m, float lx, float lz, float yaw = 0) => Furnish(m, basis, pos, up, lx, lz, yaw);
        Fx(Pick(_sofas) ?? Fixtures.Sofa(new Color(0.35f, 0.3f, 0.25f)), 0, zf - 1.0f, Mathf.Pi);
        Fx(Pick(_coffeeTables), 0, zf - 2.3f);
        Fx(Pick(_diningTables), xr - 2.2f, zf - 2.2f);
        Fx(Pick(_beds), xr - 1.4f, zb + 1.3f, 0);
        Fx(Pick(_nightstands), xr - 0.35f, zb + 2.6f, -Mathf.Pi / 2);
        Fx(Pick(_cabinets), 0.5f, zb + 0.4f);
        Fx(Pick(_shelves), xl + 0.35f, zf - 2.0f, Mathf.Pi / 2);
        if (_visuals) Instance(Fixtures.FloorClutter(vr.RandiRange(0, 5)), X(-1.2f, up + 0.01f, 0.4f), 40, shadows: false, chunkSize: Chunk);
        AddLoot(pos + basis * new Vector3(xr - 2.6f, up + 0.05f, zb + 1.4f), tier, categories, region);
        AddLoot(pos + basis * new Vector3(-1.0f, up + 0.05f, zf - 1.8f), tier, categories, region);
    }

    /// <summary>
    /// Inside finish for a ground floor: painted plaster on the side and back walls with a darker dado (wainscot)
    /// up to 1.1 m, so the room no longer shows the facade material. Thin visual panels just inside the walls.
    /// </summary>
    void InteriorLining(Basis basis, Vector3 pos, float f, float xl, float xr, float zb, float zf, float h, Material paint, Material dado)
    {
        if (!_visuals) return;
        var top = h - 0.02f;
        // The same openings as the walls, so windows stay windows from the inside.
        var (back, left, right) = _liningHoles;
        foreach (var (along, fixedC, from, to, holes) in new[] { (true, zb + 0.012f, xl, xr, back), (false, xl + 0.012f, zb, zf, left), (false, xr - 0.012f, zb, zf, right) })
        {
            OpenWall(basis, pos, along, fixedC, from, to, f, 1.1f, 0.02f, holes, dado, collide: false);
            OpenWall(basis, pos, along, fixedC, from, to, f + 1.1f, top - 1.1f, 0.02f, holes, paint, collide: false);
        }
    }
    (List<Hole> Back, List<Hole> Left, List<Hole> Right) _liningHoles = ([], [], []);

    /// <summary>
    /// Street front of a police station: a paved forecourt with parking bays (no grass inside the fence), an
    /// entrance canopy on two columns with a step up to the doors, grilles on the ground-floor windows, granite
    /// skirting, AC units and lamps on the upper floor, cameras at the corners and the sliding gate pushed open.
    /// </summary>
    /// <summary>
    /// Modern hospital: a glass ward tower rising from the podium (ribbon windows between white spandrels), a big
    /// glazed entrance canopy on steel columns, a red cross and the name high on the tower, a drop-off lane.
    /// </summary>
    void HospitalDress(Basis basis, Vector3 pos, float f, float w, float d, float h, float door)
    {
        Transform3D P(float lx, float ly, float lz) => new(basis, pos + basis * new Vector3(lx, f + ly, lz));
        var white = Tex("plastered_wall", 2.4f, new Color(0.94f, 0.94f, 0.92f));
        var dark = Flat(new Color(0.12f, 0.13f, 0.14f), 0.35f, 0.6f);
        var steel = Flat(new Color(0.72f, 0.73f, 0.75f), 0.3f, 0.9f);
        var big = w >= 40;
        // Tower over the back half of the podium (solid; nobody goes up there).
        var tw = w * 0.56f; var td = d * 0.5f; var floors = big ? 6 : 3; var th = floors * 3.3f;
        var tz = -d / 2 + td / 2 + 1.5f;
        var baseY = h + 0.3f;
        BoxT(P(0, baseY + th / 2, tz), new Vector3(tw, th, td), white);
        BoxT(P(0, baseY + th + 0.15f, tz), new Vector3(tw + 0.2f, 0.3f, td + 0.2f), dark);
        if (_visuals)
        {
            for (var k = 0; k < floors; k++)
            {
                var y = baseY + k * 3.3f + 1.75f;
                BoxT(P(0, y, tz + td / 2 + 0.03f), new Vector3(tw - 0.6f, 1.9f, 0.04f), GlassMirror, collide: false);
                BoxT(P(0, y, tz - td / 2 - 0.03f), new Vector3(tw - 0.6f, 1.9f, 0.04f), GlassMirror, collide: false);
                BoxT(P(tw / 2 + 0.03f, y, tz), new Vector3(0.04f, 1.9f, td - 0.6f), GlassMirror, collide: false);
                BoxT(P(-tw / 2 - 0.03f, y, tz), new Vector3(0.04f, 1.9f, td - 0.6f), GlassMirror, collide: false);
                for (var mx = -tw / 2 + 0.3f; mx <= tw / 2 - 0.29f; mx += 1.5f)
                    BoxT(P(mx, y, tz + td / 2 + 0.06f), new Vector3(0.05f, 1.9f, 0.05f), dark, collide: false);
            }
            // Red cross and name on the tower's front, under the roof line.
            var red = new StandardMaterial3D { AlbedoColor = new Color(0.82f, 0.05f, 0.05f), Roughness = 0.4f, EmissionEnabled = true, Emission = new Color(0.8f, 0.05f, 0.05f), EmissionEnergyMultiplier = 0.4f };
            var cx = tw / 2 - 2.2f; var cy = baseY + th - 1.6f;
            BoxT(P(cx, cy, tz + td / 2 + 0.12f), new Vector3(2.4f, 0.8f, 0.12f), red, collide: false);
            BoxT(P(cx, cy, tz + td / 2 + 0.12f), new Vector3(0.8f, 2.4f, 0.12f), red, collide: false);
            // (No dark strip across the podium front: it ran through the windows and the name board.)
        }
        // Glazed entrance canopy: a glass roof on a steel frame and four round columns, drop-off kerb in front.
        const float cw = 12f, cd = 6f;
        BoxT(P(0, 3.6f, d / 2 + cd / 2), new Vector3(cw, 0.06f, cd), _visuals ? GlassMirror : null, collide: false);
        if (_visuals)
        {
            foreach (var sz in new[] { 0.1f, cd - 0.1f }) BoxT(P(0, 3.52f, d / 2 + sz), new Vector3(cw, 0.22f, 0.14f), steel, collide: false);
            foreach (var sx in new[] { -1f, 1f }) BoxT(P(sx * (cw / 2 - 0.07f), 3.52f, d / 2 + cd / 2), new Vector3(0.14f, 0.22f, cd), steel, collide: false);
            for (var bx = -cw / 2 + 2f; bx < cw / 2 - 1f; bx += 2f) BoxT(P(bx, 3.55f, d / 2 + cd / 2), new Vector3(0.08f, 0.12f, cd), steel, collide: false);
        }
        foreach (var sx in new[] { -1f, 1f })
            foreach (var sz in new[] { cd - 0.6f })
                BoxT(P(sx * (cw / 2 - 0.8f), 1.6f, d / 2 + sz), new Vector3(0.28f, 3.9f, 0.28f), _visuals ? steel : null);
        BoxT(P(0, -0.3f, d / 2 + cd + 0.4f), new Vector3(cw + 4f, 0.2f, 0.3f), Tex("brushed_concrete", 2f, new Color(0.7f, 0.7f, 0.68f)), collide: false);
    }

    /// <summary>Police SUV: the road pickup body in black and white with a light bar on the cab roof.</summary>
    void PoliceSuv(Transform3D at, bool marked)
    {
        var l = VehicleModels.Layouts["Pickup4x4"];
        Instance(VehicleModels.WreckBody("Pickup4x4", marked ? new Color(0.92f, 0.92f, 0.9f) : new Color(0.06f, 0.06f, 0.07f)), at, 260);
        foreach (var (x, z) in new[] { (l.Track, l.FrontAxleZ), (-l.Track, l.FrontAxleZ), (l.Track, l.RearAxleZ), (-l.Track, l.RearAxleZ) })
            Instance(VehicleModels.Wheel("Pickup4x4", x < 0), at * new Transform3D(Basis.Identity, new Vector3(x, l.WheelRadius, z)), 200);
        if (marked)
        {
            var bar = at * new Transform3D(Basis.Identity, new Vector3(0, l.Height + 0.04f, 0.35f));
            BoxT(bar, new Vector3(1.1f, 0.1f, 0.26f), Flat(new Color(0.1f, 0.1f, 0.1f), 0.4f), collide: false);
            BoxT(bar * new Transform3D(Basis.Identity, new Vector3(-0.3f, 0.08f, 0)), new Vector3(0.45f, 0.08f, 0.22f), new StandardMaterial3D { AlbedoColor = new Color(0.9f, 0.08f, 0.05f), EmissionEnabled = true, Emission = new Color(0.9f, 0.05f, 0.03f), EmissionEnergyMultiplier = 0.6f }, collide: false);
            BoxT(bar * new Transform3D(Basis.Identity, new Vector3(0.3f, 0.08f, 0)), new Vector3(0.45f, 0.08f, 0.22f), new StandardMaterial3D { AlbedoColor = new Color(0.1f, 0.25f, 0.95f), EmissionEnabled = true, Emission = new Color(0.1f, 0.2f, 0.95f), EmissionEnergyMultiplier = 0.6f }, collide: false);
        }
    }

    void PoliceFront(Basis basis, Vector3 pos, float f, float w, float d, float door, float front, Color railPaint)
    {
        Transform3D P(float lx, float ly, float lz) => new(basis, pos + basis * new Vector3(lx, f + ly, lz));
        var yardD = front - d / 2;
        Block(pos + basis * new Vector3(0, 0, d / 2 + yardD / 2), w + 2f, yardD, basis.GetEuler().Y);
        var paving = Tex("brushed_concrete", 3f, new Color(0.62f, 0.62f, 0.6f));
        BoxT(P(0, -0.35f - 0.3f + 0.06f, d / 2 + yardD / 2), new Vector3(w + 2f, 0.6f, yardD), paving);   // 6 cm proud of the ground (flush, it flickered against the terrain)
        // Modern station: white rendered walls, a dark aluminium portal round a glazed entrance bay, a thin dark
        // cantilevered canopy on slim steel columns, an access ramp with handrails beside the steps.
        var dark = Flat(new Color(0.11f, 0.115f, 0.12f), 0.35f, 0.6f);
        var steelRail = Flat(new Color(0.7f, 0.71f, 0.72f), 0.3f, 0.9f);
        var h = BlockHeight;
        BoxT(P(0, 3.05f, d / 2 + 1.6f), new Vector3(10.4f, 0.24f, 3.2f), dark, collide: false);              // canopy slab
        foreach (var sx in new[] { -1f, 1f })
            BoxT(P(sx * 4.6f, 1.33f, d / 2 + 2.9f), new Vector3(0.16f, 3.2f, 0.16f), dark);                  // slim columns
        BoxT(P(0, -0.26f, d / 2 + 0.95f), new Vector3(door + 3.2f, 0.18f, 1.5f), Tex("brushed_concrete", 2f, new Color(0.62f, 0.62f, 0.6f)));
        if (!_visuals) return;
        var granite = Flat(new Color(0.18f, 0.18f, 0.19f), 0.35f);
        var lit = new StandardMaterial3D { AlbedoColor = new Color(1, 1, 0.97f), EmissionEnabled = true, Emission = new Color(1, 0.98f, 0.92f), EmissionEnergyMultiplier = 1.4f };
        for (var lx = -3.6f; lx <= 3.61f; lx += 1.8f) BoxT(P(lx, 2.92f, d / 2 + 1.6f), new Vector3(0.9f, 0.02f, 0.25f), lit, collide: false);   // downlights
        // Portal: two deep fins and a head beam, the full height, with the glazed bay inside.
        const float bay = 9.6f;
        foreach (var sx in new[] { -1f, 1f })
            BoxT(P(sx * (bay / 2 + 0.25f), (h + 0.3f) / 2, d / 2 + 0.3f), new Vector3(0.5f, h + 0.9f, 0.6f), dark, collide: false);
        BoxT(P(0, h + 0.35f, d / 2 + 0.3f), new Vector3(bay + 1f, 0.9f, 0.6f), dark, collide: false);
        // Curtain wall: glass above the door and either side of it, dark mullions and transoms.
        BoxT(P(0, (3.3f + h - 0.1f) / 2, d / 2 + 0.04f), new Vector3(bay, h - 0.1f - 3.3f, 0.03f), GlassMirror, collide: false);
        foreach (var sx in new[] { -1f, 1f })
            BoxT(P(sx * (door / 2 + 0.3f + (bay / 2 - door / 2 - 0.3f) / 2), 1.6f, d / 2 + 0.04f), new Vector3(bay / 2 - door / 2 - 0.3f, 3.2f, 0.03f), GlassMirror, collide: false);
        for (var mx = -bay / 2; mx <= bay / 2 + 0.01f; mx += bay / 8)
            BoxT(P(mx, mx > -door / 2 - 0.1f && mx < door / 2 + 0.1f ? (3.3f + h) / 2 : (h + 0.1f) / 2 - 0.05f, d / 2 + 0.07f),
                    new Vector3(0.07f, mx > -door / 2 - 0.1f && mx < door / 2 + 0.1f ? h - 3.3f : h, 0.06f), dark, collide: false);
        for (var ty = 3.25f; ty < h; ty += 3.1f) BoxT(P(0, ty, d / 2 + 0.07f), new Vector3(bay, 0.1f, 0.06f), dark, collide: false);
        BoxT(P(0, 2.7f, d / 2 + 0.07f), new Vector3(door + 0.2f, 0.12f, 0.06f), dark, collide: false);   // door head
        // Ramp beside the steps with a stainless handrail each side.
        var rampLen = 5.2f; var rise = 0.35f; var ang = Mathf.Atan2(rise, rampLen);
        var rampX = door / 2 + 2.2f + rampLen / 2;
        BoxT(new Transform3D(basis * new Basis(Vector3.Back, ang), pos + basis * new Vector3(rampX, f - 0.35f + rise / 2 - 0.05f, d / 2 + 0.95f)), new Vector3(rampLen, 0.14f, 1.3f), Tex("brushed_concrete", 2f, new Color(0.6f, 0.6f, 0.58f)), collide: false);
        foreach (var rz in new[] { 0.35f, 1.55f })
        {
            BoxT(new Transform3D(basis * new Basis(Vector3.Back, ang), pos + basis * new Vector3(rampX, f - 0.35f + rise / 2 + 0.9f, d / 2 + rz)), new Vector3(rampLen, 0.045f, 0.045f), steelRail, collide: false);
            for (var px = -rampLen / 2 + 0.1f; px <= rampLen / 2; px += rampLen / 3)
                BoxT(P(rampX + px, -0.35f + rise * (px / rampLen + 0.5f) + 0.45f, d / 2 + rz), new Vector3(0.04f, 0.9f, 0.04f), steelRail, collide: false);
        }
        // Parking bays in the yard.
        var lines = Flat(new Color(0.9f, 0.9f, 0.86f), 0.7f);
        for (var i = 0; i <= 3; i++)
            BoxT(P(-w / 2 + 2f + i * 3.0f, -0.285f, d / 2 + 5.2f), new Vector3(0.1f, 0.012f, 4.6f), lines, collide: false);
        // Dark granite skirting along the front.
        var skirt = (w - door) / 2 - 0.1f;
        foreach (var sx in new[] { -1f, 1f })
            BoxT(P(sx * (door / 2 + 0.1f + skirt / 2), -0.05f, d / 2 + 0.035f), new Vector3(skirt, 0.3f, 0.05f), granite, collide: false);
        // Windows outside the portal: deep dark frames (no bars, no AC boxes on a modern front).
        const float winW = 1.3f;
        for (var y = 1.6f; y < h - 0.9f; y += 3.1f)
            for (var lx = -w / 2 + 1.6f; lx < w / 2 - 1.2f; lx += 3.2f)
            {
                if (Mathf.Abs(lx) < bay / 2 + 0.6f) continue;
                BoxT(P(lx, y + 0.76f, d / 2 + 0.08f), new Vector3(winW + 0.24f, 0.12f, 0.16f), dark, collide: false);
                BoxT(P(lx, y - 0.76f, d / 2 + 0.08f), new Vector3(winW + 0.24f, 0.12f, 0.16f), dark, collide: false);
                foreach (var sx in new[] { -1f, 1f }) BoxT(P(lx + sx * (winW / 2 + 0.06f), y, d / 2 + 0.08f), new Vector3(0.12f, 1.64f, 0.16f), dark, collide: false);
            }
        foreach (var sx in new[] { -1f, 1f })
        {
            // Security cameras on the corners.
            BoxT(P(sx * (w / 2 - 0.4f), 3.0f, d / 2 + 0.25f), new Vector3(0.12f, 0.12f, 0.32f), Flat(new Color(0.85f, 0.85f, 0.85f), 0.4f), collide: false);
            BoxT(P(sx * (w / 2 - 0.4f), 3.1f, d / 2 + 0.1f), new Vector3(0.04f, 0.14f, 0.2f), granite, collide: false);
        }
        // The sliding gate stands open, pushed along behind the fence.
        Instance(Fixtures.IronGate(4.0f, 1.9f, railPaint), P(2.3f, -0.35f, front - 0.25f), 200);
    }

    /// <summary>
    /// Street front of a barbershop: dark wood pilasters framing the shopfront, a black and white striped awning
    /// over each window, a lit blade sign sticking out from the wall and lamps over the door.
    /// </summary>
    void BarberFront(Basis basis, Vector3 pos, float f, float w, float d, float door, float displayW)
    {
        if (!_visuals) return;
        Transform3D P(float lx, float ly, float lz) => new(basis, pos + basis * new Vector3(lx, f + ly, lz));
        var woodDark = Tex("brown_planks_05", 1.4f, new Color(0.32f, 0.2f, 0.13f));
        foreach (var sx in new[] { -1f, 1f })
            BoxT(P(sx * (w / 2 - 0.35f), 1.45f, d / 2 + 0.05f), new Vector3(0.7f, 3.2f, 0.1f), woodDark, collide: false);
        BoxT(P(0, -0.08f, d / 2 + 0.05f), new Vector3(w, 0.3f, 0.1f), Flat(new Color(0.08f, 0.08f, 0.08f), 0.4f), collide: false);
        if (displayW > 1.2f)
            foreach (var sx in new[] { -1f, 1f })
                Instance(Fixtures.Awning(displayW + 0.4f, new Color(0.08f, 0.08f, 0.09f), new Color(0.92f, 0.9f, 0.84f)),
                    P(sx * (door / 2 + 0.55f + displayW / 2), 2.95f, d / 2 + 0.05f), 160);
        // Blade sign: a board standing out from the wall, lettered both sides.
        var bx = w / 2 - 0.35f;
        BoxT(P(bx, 3.35f, d / 2 + 0.75f), new Vector3(0.08f, 0.7f, 1.2f), Flat(new Color(0.1f, 0.1f, 0.1f), 0.5f), collide: false);
        BoxT(P(bx, 3.35f, d / 2 + 0.12f), new Vector3(0.05f, 0.05f, 0.25f), Flat(new Color(0.3f, 0.3f, 0.3f), 0.4f, 0.6f), collide: false);
        foreach (var side in new[] { -1f, 1f })
            _root.AddChild(new Label3D
            {
                Text = "BARBEARIA", FontSize = 64, PixelSize = 0.0024f, Modulate = new Color(0.95f, 0.88f, 0.6f), OutlineSize = 0,
                Shaded = false, DoubleSided = false, VisibilityRangeEnd = 80,
                Transform = new Transform3D(basis * new Basis(Vector3.Up, side * Mathf.Pi / 2), pos + basis * new Vector3(bx + side * 0.045f, f + 3.35f, d / 2 + 0.75f)),
            });
        // Lamps over the door.
        foreach (var sx in new[] { -1f, 1f })
            BoxT(P(sx * (door / 2 + 0.25f), 2.75f, d / 2 + 0.12f), new Vector3(0.18f, 0.12f, 0.18f),
                new StandardMaterial3D { AlbedoColor = new Color(1, 0.9f, 0.7f), EmissionEnabled = true, Emission = new Color(1, 0.85f, 0.6f), EmissionEnergyMultiplier = 1.5f }, collide: false);
    }

    static readonly HashSet<string> ShopThemes = ["FARMÁCIA", "PADARIA", "BAR", "AÇOUGUE", "MERCEARIA", "LANCHONETE", "OFICINA", "PAPELARIA", "BARBEARIA",
        "HOTEL", "BANCO", "LOJA", "CAFÉ", "MERCADO", "ROUPAS", "CONVENIÊNCIA"];
    static bool IsShop(string theme) => ShopThemes.Contains(theme);

    Material? _checker, _tiles, _greyTiles;
    /// <summary>Black and white checkerboard floor (barber shop).</summary>
    Material Checker => _checker ??= TileFloor(new Color(0.92f, 0.92f, 0.9f), new Color(0.08f, 0.08f, 0.09f), checker: true, scale: 3.4f);
    Material WhiteTiles => _tiles ??= TileFloor(new Color(0.88f, 0.88f, 0.86f), new Color(0.7f, 0.7f, 0.68f), checker: false);
    Material GreyTiles => _greyTiles ??= TileFloor(new Color(0.55f, 0.56f, 0.57f), new Color(0.4f, 0.4f, 0.42f), checker: false);

    static Material TileFloor(Color a, Color b, bool checker, float scale = 1.6f)
    {
        const int n = 128;
        var img = Image.CreateEmpty(n, n, false, Image.Format.Rgb8);
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                var tile = (x / 64 + y / 64) % 2 == 0;
                var grout = x % 64 < 2 || y % 64 < 2;
                var c = grout ? b.Darkened(0.25f) : checker ? (tile ? a : b) : a.Lerp(b, ((x * 7 + y * 13) % 17) / 60f);
                img.SetPixel(x, y, c);
            }
        img.GenerateMipmaps();
        // Years of dust, dried mud and boot marks over a glaze that no longer shines.
        var tiles = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/aged.gdshader") };
        tiles.SetShaderParameter("albedo_tex", ImageTexture.CreateFromImage(img));
        tiles.SetShaderParameter("noise_tex", Decay.Noise);
        tiles.SetShaderParameter("metres", 1f / scale);
        tiles.SetShaderParameter("tint", new Color(0.8f, 0.77f, 0.69f));
        tiles.SetShaderParameter("roughness", 0.55f);
        tiles.SetShaderParameter("filth", 1f);
        return tiles;
    }

    /// <summary>
    /// Ground-floor fit-out by theme: floor finish, fittings that say what the place is (barber chairs and mirrors,
    /// pharmacy counter and shelves, supermarket aisles and fridges, bakery and butcher displays, bar counters,
    /// police desks and a holding cell...) and the matching street front (awning, barber pole, green cross, flags).
    /// Fittings use a position-seeded generator, so server and clients place identical colliders.
    /// </summary>
    void Fitout(string? theme, Basis basis, Vector3 pos, float f, float w, float d, float t, float h, float door, float displayW, Color accent)
    {
        var vr = VisualRng(pos + new Vector3(0.37f, 0, 0.11f));
        var xl = -w / 2 + t; var xr = w / 2 - t; var zb = -d / 2 + t; var zf = d / 2 - t;
        if (theme is not null) Sights.Add(("loja_" + theme.ToLowerInvariant(), pos + basis * new Vector3(0, f, zf - 0.7f), -basis.Z));
        void Fx(Mesh? m, float lx, float lz, float yaw = 0, bool collide = true)
        {
            Furnish(m, basis, pos, f, lx, lz, yaw, collide);
            // Looters' mess on the floor in front of shelving (both faces of a gondola).
            if (!_visuals || m is null || !Fixtures.Shelving.Contains(m)) return;
            var sr = VisualRng(pos + new Vector3(lx, 0.5f, lz));
            var gondola = m.GetAabb().Size.Z > 0.7f;
            foreach (var side in gondola ? new[] { -1f, 1f } : new[] { 1f })
            {
                if (sr.Randf() > 0.7f) continue;
                var off = new Basis(Vector3.Up, yaw) * new Vector3(sr.RandfRange(-0.3f, 0.3f), 0, side * (m.GetAabb().Size.Z / 2 + 0.35f));
                Furnish(Fixtures.ShelfSpill(sr.RandiRange(0, 7)), basis, pos, f, lx + off.X, lz + off.Z, yaw + (side < 0 ? Mathf.Pi : 0), collide: false, ly: 0.01f);
            }
        }
        void Floor(Material m) { if (_visuals) BoxT(new Transform3D(basis, pos + basis * new Vector3(0, f + 0.006f, 0)), new Vector3(w - 2 * t, 0.012f, d - 2 * t), m, collide: false); }
        void Front(Mesh m, float lx, float ly, float lz = 0.02f) { if (_visuals) Instance(m, new Transform3D(basis, pos + basis * new Vector3(lx, f + ly, d / 2 + lz)), 160); }
        void Awn(Color a, Color b)
        {
            if (displayW <= 1.2f) return;
            foreach (var sx in new[] { -1f, 1f })
                Front(Fixtures.Awning(displayW + 0.4f, a, b), sx * (door / 2 + 0.55f + displayW / 2), 2.95f, 0.05f);
        }
        void Tables(Color chair, float from, float to)
        {
            for (var lx = xl + 1.5f; lx < xr - 1.3f; lx += 2.7f)
                for (var lz = from; lz < to; lz += 2.6f)
                    if (Mathf.Abs(lx) > 1.7f) Fx(CafeSet(chair), lx, lz);
        }
        void Plants() { Fx(Fixtures.PottedPlant, xl + 0.45f, zf - 0.45f, 0, false); Fx(Fixtures.PottedPlant, xr - 0.45f, zf - 0.45f, 0, false); }
        var wood = Tex("brown_planks_05", 1.6f, new Color(0.8f, 0.7f, 0.6f));
        switch (theme)
        {
            case "BARBEARIA":
            {
                Floor(Checker);
                BarberFront(basis, pos, f, w, d, door, displayW);
                var n = Mathf.Clamp((int)((w - 2.6f) / 1.9f), 1, 4);
                for (var i = 0; i < n; i++)
                {
                    var lx = -(n - 1) * 0.95f + i * 1.9f;
                    Fx(Fixtures.BarberStation, lx, zb + 0.2f, 0);
                    Fx(Fixtures.BarberChair, lx, zb + 1.25f, Mathf.Pi);
                }
                Fx(Fixtures.Bench(new Color(0.15f, 0.15f, 0.16f)), xl + 1.1f, zf - 0.6f, Mathf.Pi);
                // One product shelf each side; the rest of the walls get the barbershop look: dark wood wainscot,
                // cream paint above, framed posters of haircuts.
                foreach (var sx in new[] { -1f, 1f })
                    Fx(Fixtures.WallShelf(new Color(0.25f, 0.16f, 0.1f), true, (int)(sx * 7)), sx * (w / 2 - t - 0.25f), zb + 1.6f, -sx * Mathf.Pi / 2);
                InteriorLining(basis, pos, f, xl, xr, zb, zf, Mathf.Min(h, 3.0f), Tex("plastered_wall", 2f, new Color(0.9f, 0.86f, 0.76f)), Tex("brown_planks_05", 1.4f, new Color(0.45f, 0.3f, 0.2f)));
                var arts = new[] { new Color(0.6f, 0.15f, 0.12f), new Color(0.15f, 0.25f, 0.45f), new Color(0.75f, 0.6f, 0.3f) };
                var ai = 0;
                foreach (var sx in new[] { -1f, 1f })
                    for (var lz = zb + 3.4f; lz < zf - 1.5f; lz += 2.2f)
                        if (_visuals) Instance(Fixtures.WallPicture(0.7f, 0.9f, arts[ai++ % arts.Length]), new Transform3D(basis * new Basis(Vector3.Up, -sx * Mathf.Pi / 2), pos + basis * new Vector3(sx * (w / 2 - t - 0.02f), f + 1.75f, lz)), 60);
                for (var lx = -w / 4; lx <= w / 4 + 0.01f; lx += w / 2)
                    Fx(RealSofa(0) ?? Fixtures.Sofa(new Color(0.12f, 0.12f, 0.13f)), lx, (zb + zf) / 2 + 1.2f, Mathf.Pi);
                Fx(Fixtures.PottedPlant, xr - 0.4f, zf - 0.4f, 0, false);
                Fx(Fixtures.PottedPlant, xl + 0.4f, zb + 2.0f, 0, false);
                Front(Fixtures.BarberPole, door / 2 + 0.45f, 1.0f, 0.18f);
                Front(Fixtures.BarberPole, -door / 2 - 0.45f, 1.0f, 0.18f);
                break;
            }
            case "FARMÁCIA":
            {
                Floor(WhiteTiles);
                for (var lx = xl + 1.1f; lx < xr - 1.0f; lx += 2.05f) Fx(Fixtures.WallShelf(new Color(0.85f, 0.86f, 0.88f), false, (int)(lx * 3)), lx, zb + 0.25f);
                Fx(Fixtures.Counter(Mathf.Min(5f, w - 4f), new Color(0.15f, 0.55f, 0.3f)), 0, zb + 1.9f, Mathf.Pi);
                foreach (var sx in new[] { -1f, 1f })
                    for (var lz = zb + 3.4f; lz < zf - 1.6f; lz += 2.05f)
                        Fx(Fixtures.WallShelf(new Color(0.85f, 0.86f, 0.88f), false, (int)(lz * 5 + sx)), sx * (w / 2 - t - 0.25f), lz, -sx * Mathf.Pi / 2);
                for (var lx = -w / 4; lx <= w / 4 + 0.01f; lx += w / 2)
                    if (d > 10) Fx(Fixtures.Gondola(17 + (int)lx), lx, (zb + zf) / 2 + 1.0f, Mathf.Pi / 2);
                Plants();
                // The green cross hangs beside the name board (or above it on a narrow front), never over the letters.
                var boardW = Mathf.Min(w - 1, "FARMÁCIA".Length * 0.62f + 1.6f);
                if (boardW / 2 + 1.1f < w / 2) Front(Fixtures.PharmacyCross, boardW / 2 + 0.6f, 2.95f, 0.0f);
                else Front(Fixtures.PharmacyCross, 0, 4.2f, 0.0f);
                break;
            }
            case "MERCADO" or "MERCEARIA" or "CONVENIÊNCIA":
            {
                Floor(WhiteTiles);
                for (var lx = xl + 1.05f; lx < xr - 1.0f; lx += 2.05f) Fx(Fixtures.Fridge((int)(lx * 7)), lx, zb + 0.42f);
                var aisleEnd = zf - 3.2f;
                var gi = 0;
                for (var lx = xl + 2.0f; lx < xr - 1.6f; lx += 2.3f, gi++)
                    for (var lz = zb + 2.4f; lz + 1.2f < aisleEnd; lz += 2.7f)
                        if (Mathf.Abs(lx) > 1.4f) Fx(Fixtures.Gondola(gi * 3 + (int)lz), lx, lz + 1.2f, Mathf.Pi / 2);
                foreach (var sx in new[] { -1f, 1f })
                    if (w > 10) Fx(Fixtures.Checkout, sx * (door / 2 + 2.2f), zf - 2.0f, sx > 0 ? 0 : Mathf.Pi);
                for (var i = 0; i < 3; i++) Fx(Fixtures.Cart, xr - 0.6f - i * 0.08f, zf - 1.2f - i * 0.5f, 0.05f * i, false);
                Awn(accent, new Color(0.92f, 0.92f, 0.88f));
                break;
            }
            case "PADARIA" or "CAFÉ" or "LANCHONETE":
            {
                Floor(theme == "PADARIA" ? WhiteTiles : wood);
                Fx(Fixtures.BreadRack, -w / 4, zb + 0.25f);
                Fx(Fixtures.BackBar(Mathf.Min(3.5f, w / 2 - 1.5f)), w / 4, zb + 0.25f);
                Fx(Fixtures.DisplayCounter(false), -w / 4, zb + 1.8f, Mathf.Pi);
                if (theme != "PADARIA") Fx(Fixtures.Bar(Mathf.Min(3.5f, w / 2 - 1.5f)), w / 4, zb + 1.7f, Mathf.Pi);
                var chair = theme == "CAFÉ" ? new Color(0.1f, 0.1f, 0.1f) : new Color(0.75f, 0.12f, 0.1f);
                Tables(chair, zb + 3.6f, zf - 0.9f);
                Plants();
                if (theme == "LANCHONETE")
                    for (var lx = w / 4 - 1.2f; lx <= w / 4 + 1.21f; lx += 0.8f) Fx(Fixtures.Stool, lx, zb + 2.4f, 0, false);
                Awn(theme == "PADARIA" ? new Color(0.55f, 0.32f, 0.15f) : accent, new Color(0.93f, 0.88f, 0.75f));
                break;
            }
            case "AÇOUGUE":
            {
                Floor(WhiteTiles);
                Fx(Fixtures.DisplayCounter(true), -1.2f, zb + 1.9f, Mathf.Pi);
                if (w > 9) Fx(Fixtures.DisplayCounter(true), 1.2f, zb + 1.9f, Mathf.Pi);
                Fx(Fixtures.MeatHooks, 0, zb + 0.5f, 0, false);
                Fx(Fixtures.Fridge(41), xr - 1.1f, zf - 1.2f, -(Mathf.Pi / 2));
                Awn(new Color(0.75f, 0.1f, 0.1f), new Color(0.95f, 0.95f, 0.92f));
                break;
            }
            case "BAR":
            {
                Floor(wood);
                var bw = Mathf.Min(6f, w - 4f);
                Fx(Fixtures.BackBar(bw), 0, zb + 0.25f);
                Fx(Fixtures.Bar(bw), 0, zb + 1.7f, Mathf.Pi);
                for (var lx = -bw / 2 + 0.4f; lx <= bw / 2 - 0.3f; lx += 0.75f) Fx(Fixtures.Stool, lx, zb + 2.45f, 0, false);
                Tables(new Color(0.3f, 0.18f, 0.1f), zb + 3.8f, zf - 0.9f);
                if (_visuals) Instance(Fixtures.NeonRim(Mathf.Min(w - 1, "BAR".Length * 0.62f + 1.9f), new Color(1f, 0.2f, 0.6f)),
                    new Transform3D(basis, pos + basis * new Vector3(0, f + 3.22f, d / 2 + 0.27f)), 160);
                break;
            }
            case "OFICINA":
            {
                Floor(GreyTiles);
                Fx(Fixtures.WorkBench, -w / 4, zb + 0.4f);
                if (w > 10) Fx(Fixtures.WorkBench, w / 4, zb + 0.4f);
                Fx(Fixtures.Tyres, xl + 0.5f, zf - 0.8f);
                Fx(Fixtures.Tyres, xl + 0.5f, zf - 1.5f);
                Fx(Fixtures.Lockers, xr - 0.3f, 0, -(Mathf.Pi / 2));
                Fx(Fixtures.WorkBench, xl + 0.4f, 0, Mathf.Pi / 2);
                Fx(Fixtures.Tyres, w / 4, (zb + zf) / 2 + 1.5f);
                Fx(Fixtures.Tyres, w / 4 + 0.8f, (zb + zf) / 2 + 1.5f);
                foreach (var sx in new[] { -1f, 1f })
                    Fx(Fixtures.WallShelf(new Color(0.3f, 0.32f, 0.35f), false, 23 + (int)sx), sx * (w / 2 - t - 0.25f), zf - 3.0f, -sx * Mathf.Pi / 2);
                break;
            }
            case "PAPELARIA":
            {
                Floor(wood);
                for (var lx = xl + 1.1f; lx < xr - 1.0f; lx += 2.05f) Fx(Fixtures.WallShelf(new Color(0.55f, 0.4f, 0.25f), false, (int)(lx * 11)), lx, zb + 0.25f);
                Fx(Fixtures.Counter(3f, new Color(0.45f, 0.3f, 0.2f)), xr - 2f, zf - 1.6f, -(Mathf.Pi / 2));
                Fx(Fixtures.Gondola(9), -1.8f, 0.2f, Mathf.Pi / 2);
                Awn(accent, new Color(0.92f, 0.92f, 0.88f));
                break;
            }
            case "LOJA" or "ROUPAS":
            {
                Floor(wood);
                var ri = 0;
                for (var lx = xl + 1.4f; lx < xr - 1.2f; lx += 2.4f, ri++)
                    for (var lz = zb + 1.4f; lz < zf - 2.4f; lz += 2.2f)
                        if (Mathf.Abs(lx) > 1.5f) Fx(Fixtures.ClothesRack(ri * 5 + (int)lz), lx, lz, 0, false);
                Fx(Fixtures.Counter(3f, new Color(0.15f, 0.15f, 0.16f)), 0, zb + 0.9f, Mathf.Pi);
                foreach (var sx in new[] { -1f, 1f })
                    Fx(Fixtures.Mannequin(vr.RandiRange(0, 8)), sx * (door / 2 + 0.55f + displayW / 2), zf - 0.6f, Mathf.Pi, false);
                Awn(accent, new Color(0.12f, 0.12f, 0.12f));
                break;
            }
            case "HOTEL":
            {
                Floor(wood);
                Fx(Fixtures.Counter(4f, new Color(0.35f, 0.2f, 0.12f)), 0, zb + 1.5f, Mathf.Pi);
                Fx(RealSofa(1) ?? Fixtures.Sofa(new Color(0.45f, 0.12f, 0.1f)), xl + 1.2f, 0, (Mathf.Pi / 2));
                Fx(RealSofa(1) ?? Fixtures.Sofa(new Color(0.45f, 0.12f, 0.1f)), xr - 1.2f, 0, -(Mathf.Pi / 2));
                Fx(Fixtures.PottedPlant, xl + 0.4f, zf - 0.4f, 0, false);
                Fx(Fixtures.PottedPlant, xr - 0.4f, zf - 0.4f, 0, false);
                break;
            }
            case "BANCO":
            {
                Floor(GreyTiles);
                Fx(Fixtures.Counter(Mathf.Min(8f, w - 3f), new Color(0.15f, 0.25f, 0.45f), glassScreen: true), 0, zb + 2.0f, Mathf.Pi);
                Fx(Fixtures.Atm, xl + 0.45f, zf - 1.4f, (Mathf.Pi / 2));
                Fx(Fixtures.Atm, xl + 0.45f, zf - 2.3f, (Mathf.Pi / 2));
                Fx(Fixtures.Bench(new Color(0.2f, 0.25f, 0.35f)), xr - 0.6f, 0.5f, -(Mathf.Pi / 2));
                for (var lx = xl + 0.5f; lx < xr; lx += 2.0f) Fx(Fixtures.FilingCabinet, lx, zb + 0.35f);
                break;
            }
            case "POLÍCIA":
            {
                Floor(GreyTiles);
                Fx(Fixtures.Counter(4.5f, new Color(0.12f, 0.2f, 0.45f), glassScreen: true), 0, zf - 3.2f, 0);
                // A few clerks' desks behind the counter (not an open-plan office), the waiting seats in front of it.
                var desks = 0;
                for (var lx = -4.5f; lx <= 4.6f && desks < 6; lx += 3.0f)
                    for (var lz = zf - 6.5f; lz > zf - 10.5f && lz > zb + 4.5f; lz -= 3.2f, desks++)
                        Fx(Fixtures.OfficeDesk, lx, lz, Mathf.Pi);
                foreach (var sx in new[] { -1f, 1f }) Fx(Fixtures.Longarina, sx * 3.2f, zf - 1.3f, Mathf.Pi);
                InteriorLining(basis, pos, f, xl, xr, zb, zf, Mathf.Min(h, 3.0f), Tex("plastered_wall", 2f, new Color(0.88f, 0.88f, 0.86f)), Tex("plastered_wall", 2f, new Color(0.35f, 0.42f, 0.55f)));
                if (_visuals)
                    for (var i = 0; i < 4; i++)
                        Instance(Fixtures.WallPicture(0.6f, 0.8f, i % 2 == 0 ? new Color(0.92f, 0.9f, 0.84f) : new Color(0.85f, 0.75f, 0.35f)),
                            new Transform3D(basis * new Basis(Vector3.Up, Mathf.Pi / 2), pos + basis * new Vector3(xl + 0.02f, f + 1.6f, zf - 1.5f - i * 0.9f)), 60);
                // Holding cell in the back-right corner: bars across, a bunk inside.
                var cellX = xr - 1.6f;
                Fx(Fixtures.CellBars, cellX, zb + 3.2f);
                Fx(Fixtures.CellBars, cellX - 1.55f, zb + 1.6f, (Mathf.Pi / 2));
                Fx(Fixtures.Bench(new Color(0.35f, 0.35f, 0.36f)), xr - 0.35f, zb + 1.6f, -(Mathf.Pi / 2));
                Fx(Fixtures.Lockers, xl + 0.3f, zf - 1.6f, (Mathf.Pi / 2));
                for (var lz = zb + 0.5f; lz < zb + 3.5f; lz += 0.55f) Fx(Fixtures.FilingCabinet, xl + 0.35f, lz, (Mathf.Pi / 2));
                if (_visuals)
                {
                    // Blue band along the facade, a blue lamp by the door and two flag poles out front.
                    var blue = Flat(new Color(0.08f, 0.18f, 0.45f), 0.4f);
                    // The low band stops at the doorway (it used to run across it like a barrier the doors swung through).
                    var seg = (w - door) / 2 - 0.15f;
                    foreach (var sx in new[] { -1f, 1f })
                        BoxT(new Transform3D(basis, pos + basis * new Vector3(sx * (door / 2 + 0.15f + seg / 2), f + 0.25f, d / 2 + 0.03f)), new Vector3(seg, 0.5f, 0.04f), blue, collide: false);
                    BoxT(new Transform3D(basis, pos + basis * new Vector3(0, f + h - 0.35f, d / 2 + 0.03f)), new Vector3(w, 0.3f, 0.04f), blue, collide: false);
                    Front(Fixtures.PoliceLamp, door / 2 + 0.6f, 2.3f, 0.0f);
                    Front(Fixtures.PoliceLamp, -door / 2 - 0.6f, 2.3f, 0.0f);
                    foreach (var sx in new[] { -1f, 1f }) Instance(Fixtures.FlagPole, new Transform3D(basis, pos + basis * new Vector3(sx * (w / 2 - 2f), f - 0.35f, d / 2 + 3.5f)), 260);
                    // POLÍCIA CIVIL plate beside the door.
                    BoxT(new Transform3D(basis, pos + basis * new Vector3(door / 2 + 1.6f, f + 1.7f, d / 2 + 0.03f)), new Vector3(1.4f, 0.5f, 0.03f), blue, collide: false);
                    _root.AddChild(new Label3D
                    {
                        Text = "POLÍCIA CIVIL", FontSize = 64, PixelSize = 0.0045f, Modulate = new Color(0.97f, 0.97f, 0.94f), OutlineSize = 0, Shaded = true,
                        Transform = new Transform3D(basis, pos + basis * new Vector3(door / 2 + 1.6f, f + 1.7f, d / 2 + 0.05f)), VisibilityRangeEnd = 60,
                    });
                }
                // Steel fence (gradil) along the front of the lot with an opening for the cars, and the patrol cars parked
                // in the yard nose-in. Cars and fence are solid.
                var railPaint = new Color(0.1f, 0.14f, 0.3f);
                var front = d / 2 + 8.5f;
                for (var lx = -w / 2 - 1f; lx < w / 2 + 1f - 0.1f; lx += 2f)
                {
                    if (Mathf.Abs(lx + 1f) < 3.2f) continue;
                    if (_visuals) Instance(Fixtures.Railing(railPaint), new Transform3D(basis, pos + basis * new Vector3(lx, f - 0.35f, front)), 200);
                    BoxT(new Transform3D(basis, pos + basis * new Vector3(lx + 1f, f + 0.6f, front)), new Vector3(2f, 1.9f, 0.1f), null);
                }
                for (var i = 0; i < 3; i++)
                {
                    var cx = -w / 2 + 3.5f + i * 3.0f;
                    var carYaw = Mathf.Pi + (i - 1) * 0.04f;
                    var xf = new Transform3D(basis * new Basis(Vector3.Up, carYaw), pos + basis * new Vector3(cx, f - 0.35f, d / 2 + 5.2f));
                    if (_visuals) PoliceSuv(xf, i != 1);
                    BoxT(xf * new Transform3D(Basis.Identity, new Vector3(0, 0.75f, 0)), new Vector3(1.75f, 1.5f, 4.3f), null);
                }
                PoliceFront(basis, pos, f, w, d, door, front, railPaint);
                break;
            }
            case "PREFEITURA" or "BOMBEIROS":
            {
                Floor(theme == "PREFEITURA" ? WhiteTiles : GreyTiles);
                Fx(Fixtures.Counter(4f, theme == "PREFEITURA" ? new Color(0.35f, 0.25f, 0.15f) : new Color(0.6f, 0.1f, 0.08f)), 0, zf - 3.2f, 0);
                for (var lx = xl + 2.5f; lx < xr - 2f; lx += 3.4f)
                    for (var lz = zb + 1.8f; lz < zf - 5.5f; lz += 2.8f)
                        if (Mathf.Abs(lx) > 1.6f) Fx(Fixtures.OfficeDesk, lx, lz, Mathf.Pi);
                if (theme == "BOMBEIROS")
                {
                    Fx(Fixtures.Lockers, xl + 0.3f, 0, (Mathf.Pi / 2));
                    Fx(Fixtures.Lockers, xr - 0.3f, 0, -(Mathf.Pi / 2));
                }
                for (var lx = xl + 0.5f; lx < xr; lx += 1.2f) Fx(Fixtures.FilingCabinet, lx, zb + 0.35f);
                if (_visuals && theme == "PREFEITURA")
                    foreach (var sx in new[] { -1f, 1f }) Instance(Fixtures.FlagPole, new Transform3D(basis, pos + basis * new Vector3(sx * (w / 2 - 2f), f - 0.35f, d / 2 + 3.5f)), 260);
                break;
            }
            case "HOSPITAL":
            {
                Floor(WhiteTiles);
                if (_beds.Length > 0)
                    for (var lz = -d / 2 + 2.6f; lz < d / 2 - 3f; lz += 2.6f)
                    {
                        var bed = _beds[0]!;
                        var half = bed.GetAabb().Size.Z / 2;
                        Furnish(bed, basis, pos, f, -w / 2 + t + half + 0.1f, lz, Mathf.Pi / 2);
                        Furnish(bed, basis, pos, f, w / 2 - t - half - 0.1f, lz, -Mathf.Pi / 2);
                        Fx(Fixtures.BedCurtain, -w / 2 + t + 1.2f, lz, Mathf.Pi / 2, false);
                        Fx(Fixtures.BedCurtain, w / 2 - t - 1.2f, lz, -Mathf.Pi / 2, false);
                    }
                Fx(Fixtures.Counter(3.5f, new Color(0.85f, 0.85f, 0.88f)), 0, zf - 3f, 0);
                break;
            }
            case "IGREJA":
            {
                Floor(wood);
                for (var lz = zb + 4f; lz < zf - 2f; lz += 1.3f)
                    foreach (var sx in new[] { -1f, 1f })
                        Fx(Fixtures.Bench(new Color(0.32f, 0.2f, 0.12f)), sx * 2.6f, lz, Mathf.Pi);
                Fx(Fixtures.Counter(2.4f, new Color(0.9f, 0.88f, 0.82f)), 0, zb + 1.6f, Mathf.Pi);
                break;
            }
            case "LOBBY":
            {
                // Apartment entrance hall: stairs up at the back, mailboxes, a plant and a bench.
                Floor(GreyTiles);
                Fx(Fixtures.Stairs, xl + 1.0f, zb + 2.45f, 0, false);   // placed by its bounds: the top step against the back wall, under the stairwell
                if (_collision)
                {
                    // Walkable: a smooth ramp under the treads (37°) and the top tread as a landing, instead of one box
                    // round the whole flight.
                    const float rise = 3.11f;
                    float zFront = zb + 4.58f, zTop = zb + 0.58f;
                    var run = zFront - zTop;
                    var ang = Mathf.Atan2(rise, run);
                    var len = Mathf.Sqrt(run * run + rise * rise);
                    var rb = basis * new Basis(Vector3.Right, ang);
                    var mid = new Vector3(xl + 1.0f, f + rise / 2, (zFront + zTop) / 2);
                    Collider(ExactBox(new Vector3(1.2f, 0.1f, len)), new Transform3D(rb, pos + basis * mid - rb * new Vector3(0, 0.05f, 0)));
                    Collider(ExactBox(new Vector3(1.2f, 0.1f, 0.3f)), new Transform3D(basis, pos + basis * new Vector3(xl + 1.0f, f + rise - 0.05f, zb + 0.45f)));
                }
                Fx(Fixtures.Mailboxes, xr - 0.2f, 0, -(Mathf.Pi / 2), false);
                Fx(Fixtures.Bench(new Color(0.3f, 0.3f, 0.32f)), xr - 0.4f, zf - 2.2f, -(Mathf.Pi / 2));
                Fx(Fixtures.PottedPlant, xl + 0.4f, zf - 0.4f, 0, false);
                break;
            }
            default:
            {
                // Storerooms, hangars, depots: steel shelving along the back wall.
                var shelfDepth = _steelShelf is null ? 0.5f : _steelShelf.GetAabb().Size.Z * 2.1f / Mathf.Max(_steelShelf.GetAabb().Size.Y, 0.01f);
                if (_steelShelf is not null)
                    for (var lx = -w / 2 + 1.6f; lx < w / 2 - 1.6f; lx += 3.4f)
                        Furnish(_steelShelf, basis, pos, f, lx, -d / 2 + t + shelfDepth / 2 + 0.05f, 0, fitHeight: 2.1f);
                break;
            }
        }
    }

    /// <summary>Places a furniture model standing on a floor, footprint centred on (lx, lz) in the building's frame.</summary>
    /// <summary>The scanned sofas (Poly Haven): 0 the modern fabric one, 1 the classic one.</summary>
    static Mesh? RealSofa(int i) => AssetLib.Model(P(i == 0 ? "sofa_02" : "Sofa_01")) ?? AssetLib.Model(P("Sofa_01"));

    /// <summary>
    /// Café table: the round bistro table with two scanned chairs facing it (the chairs' own model, so they read as
    /// real furniture, not blocks). Falls back to the built one when the scans are missing.
    /// </summary>
    static Mesh CafeSet(Color chair)
    {
        Mesh? real = null;   // the scanned chairs are carved gothic ones: use the built bistro set
        if (real is null) return Fixtures.CafeSet(chair);
        var box = real.GetAabb();
        var k = 0.9f / Mathf.Max(box.Size.Y, 0.01f);           // about 90 cm tall
        Transform3D Chair(float side) =>
            new Transform3D(new Basis(Vector3.Up, side > 0 ? -Mathf.Pi / 2 : Mathf.Pi / 2).Scaled(Vector3.One * k), Vector3.Zero)
                .Translated(new Vector3(side * 0.62f, -box.Position.Y * k, 0) - new Basis(Vector3.Up, side > 0 ? -Mathf.Pi / 2 : Mathf.Pi / 2) * (box.GetCenter() with { Y = 0 }) * k);
        return AssetLib.Compose("cafe" + chair.ToHtml(), (Fixtures.CafeTable, Transform3D.Identity), (real, Chair(-1)), (real, Chair(1)));
    }

    void Furnish(Mesh? m, Basis basis, Vector3 pos, float floorY, float lx, float lz, float yawLocal, bool collide = true, float ly = 0, float fitHeight = 0)
    {
        if (m is null) return;
        var raw = m.GetAabb();
        var k = fitHeight > 0 && raw.Size.Y > 0.01f ? fitHeight / raw.Size.Y : 1f;   // some scans come in odd units
        var b = basis * new Basis(Vector3.Up, yawLocal) * Basis.FromScale(Vector3.One * k);
        var box = new Aabb(raw.Position * k, raw.Size * k);
        var boxMid = box.GetCenter();
        var rot = basis * new Basis(Vector3.Up, yawLocal);
        var origin = pos + basis * new Vector3(lx, floorY + ly - box.Position.Y, lz) - rot * new Vector3(boxMid.X, 0, boxMid.Z);
        Instance(m, new Transform3D(b, origin), 60, chunkSize: Chunk);
        if (collide && _collision) Collider(ExactBox(box.Size * 0.92f), new Transform3D(rot, origin + rot * boxMid));
    }

    Mesh? _rollerShop;

    // -----------------------------------------------------------------------
    // Cities
    // -----------------------------------------------------------------------

    const float TownGrid = 64, Street = 10, Walk = 2.4f;

    /// <summary>Half-length of the street at grid line k (streets stay inside the town circle and end at a crossing).</summary>
    /// <summary>
    /// Extent of street line k (lo..hi along the street, metres from the town centre). The circle's span, with each end
    /// pulled in by zero, one or two blocks by a fixed per-town hash (never the main avenues, never near the centre).
    /// </summary>
    static (float Lo, float Hi) Span(TownSpec t, int k, bool vertical)
    {
        var half = StreetHalf(t, k);
        if (half <= 0 || k == 0) return (-half, half);
        float Cut(int end)
        {
            var h = (uint)((int)t.X * 73856093 ^ (int)t.Z * 19349663 ^ (k + 50) * 83492791 ^ (vertical ? 2654435761u : 0u) ^ (uint)(end + 7) * 40503u);
            h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
            var pick = h % 8;
            var blocks = pick < 3 ? 1 : pick == 3 ? 2 : 0;
            return Mathf.Min(blocks * TownGrid, Mathf.Max(0, half - 2 * TownGrid));
        }
        return (-half + Cut(-1), half - Cut(1));
    }

    static float StreetHalf(TownSpec t, int k)
    {
        var span = MathF.Sqrt(MathF.Max(0, (t.R + TownGrid / 2) * (t.R + TownGrid / 2) - k * TownGrid * (k * TownGrid)));
        return MathF.Floor(span / TownGrid) * TownGrid;
    }

    /// <summary>A road arriving at a town joins the end of the main avenue that faces it (never cuts across blocks).</summary>
    static Vector2 TownGate(TownSpec t, Vector2 from)
    {
        var c = new Vector2(t.X, t.Z);
        var d = from - c;
        var half = StreetHalf(t, 0);
        return Mathf.Abs(d.X) > Mathf.Abs(d.Y) ? c + new Vector2(Mathf.Sign(d.X) * half, 0) : c + new Vector2(0, Mathf.Sign(d.Y) * half);
    }

    /// <summary>
    /// A city on a 64 m street grid: asphalt streets with raised sidewalks, a civic centre (church or city hall),
    /// police station, hospital, market, fire station and clothes shop with signs, apartment blocks downtown in the
    /// big cities and detached houses with yards everywhere else, street lamps along the avenues.
    /// </summary>
    void Town(TownSpec t, Godot.RandomNumberGenerator rng, Material asphalt, Material concrete, Material facade, Material brick, Material beige, Material roofFlat)
    {
        var c = new Vector3(t.X, 0, t.Z);
        var g = Height(c.X, c.Z);
        var n = (int)MathF.Ceiling(t.R / TownGrid);
        var walk = Tex("brushed_concrete", 2f, new Color(0.72f, 0.71f, 0.68f));
        var white = Tex("plastered_wall", 3f, new Color(0.9f, 0.9f, 0.87f));
        var redBrick = Tex("brick_4", 2.4f);

        // Streets: line k runs along X at z = k·grid (vertical = false) or along Z at x = k·grid (vertical = true).
        // Each end stops at its own block, so the edge of town is ragged instead of a symmetric staircase.
        var poleRuns = new List<List<(Vector3 P, Vector3 ToStreet)>>();
        for (var k = -n; k <= n; k++)
            foreach (var vertical in new[] { false, true })
            {
                var (lo, hi) = Span(t, k, vertical);
                if (hi <= lo) continue;
                var mid = (lo + hi) / 2;
                var line = k * TownGrid;
                var at = vertical ? new Vector3(c.X + line, g, c.Z + mid) : new Vector3(c.X + mid, g, c.Z + line);
                var size = vertical ? new Vector3(Street, 1, hi - lo + Street) : new Vector3(hi - lo + Street, 1, Street);
                Box(at + Vector3.Down * 0.46f, size, 0, asphalt);
                Block(at, size.X, size.Z, 0);
                _streets.Add(vertical
                    ? (new Vector2(c.X + line, c.Z + lo), new Vector2(c.X + line, c.Z + hi), Street)
                    : (new Vector2(c.X + lo, c.Z + line), new Vector2(c.X + hi, c.Z + line), Street));
                // Concrete utility poles down one side of the street (as in any Brazilian town), the street light on an
                // arm over the road and the power lines strung from pole to pole.
                var side = (k & 1) == 0 ? 1f : -1f;
                var run = new List<(Vector3 P, Vector3 ToStreet)>();
                poleRuns.Add(run);
                for (var s0 = lo + 6; s0 <= hi - 6; s0 += 30)
                {
                    // Keep clear of the crossing streets: a pole that would fall in a junction moves back to its corner.
                    var s = s0;
                    var off = s - Mathf.Round(s / TownGrid) * TownGrid;
                    if (Mathf.Abs(off) < Street / 2 + 1.5f) s += (off >= 0 ? 1 : -1) * (Street / 2 + 1.5f) - off;
                    var p = vertical ? new Vector3(c.X + line + side * (Street / 2 + 0.5f), g, c.Z + s) : new Vector3(c.X + s, g, c.Z + line + side * (Street / 2 + 0.5f));
                    var toStreet = vertical ? new Vector3(-side, 0, 0) : new Vector3(0, 0, -side);
                    run.Add((p, toStreet));
                }
            }

        // Blocks between the streets, nearest to the centre first (the civic buildings take the central ones).
        bool Covered(int k, float a, float b, bool vertical)
        {
            var (lo, hi) = Span(t, k, vertical);
            return lo <= MathF.Min(a, b) + 0.01f && hi >= MathF.Max(a, b) - 0.01f;
        }
        var cells = new List<(int X, int Z, float D)>();
        for (var bx = -n; bx < n; bx++)
        for (var bz = -n; bz < n; bz++)
        {
            float x0 = bx * TownGrid, x1 = x0 + TownGrid, z0 = bz * TownGrid, z1 = z0 + TownGrid;
            if (!Covered(bz, x0, x1, false) || !Covered(bz + 1, x0, x1, false) || !Covered(bx, z0, z1, true) || !Covered(bx + 1, z0, z1, true)) continue;
            cells.Add((bx, bz, new Vector2(x0 + TownGrid / 2, z0 + TownGrid / 2).Length()));
        }
        cells.Sort((a, b) => a.D.CompareTo(b.D));

        var region = t.Name;
        var civic = Mathf.Max(3, t.Tier);
        for (var i = 0; i < cells.Count; i++)
        {
            var (bx, bz, dist) = cells[i];
            var center = new Vector3(c.X + (bx + 0.5f) * TownGrid, g, c.Z + (bz + 0.5f) * TownGrid);
            var inner = TownGrid - Street;     // 54 m between the street edges
            // Raised sidewalk around the block.
            foreach (var (ox, oz, w, d) in new[] { (0f, inner / 2 - Walk / 2, inner, Walk), (0f, -inner / 2 + Walk / 2, inner, Walk),
                                                   (inner / 2 - Walk / 2, 0f, Walk, inner - 2 * Walk), (-inner / 2 + Walk / 2, 0f, Walk, inner - 2 * Walk) })
            {
                Box(center + new Vector3(ox, -0.4f, oz), new Vector3(w, 1.08f, d), 0, walk);
                _walks.Add((center.X + ox - w / 2, center.X + ox + w / 2, center.Z + oz - d / 2, center.Z + oz + d / 2, center.Y - 0.4f + 0.54f));
                Neglect(center + new Vector3(ox, 0, oz), w, d, center.Y - 0.4f + 0.54f, center.Y);
            }

            if (i == 0)
            {
                Praca(center, inner / 2 - Walk, g);
                continue;
            }
            switch (i - 1)
            {
                case 0 when t.City:
                    Block(center, 36, 24, 9.6f, 0, white, roofFlat, civic, "Medical,Clothing,Food,Rare", $"Prefeitura de {region}", 6, sign: "PREFEITURA", signColor: new Color(0.15f, 0.2f, 0.35f));
                    continue;
                case 0:
                    Church(center, rng, white, roofFlat, region);
                    continue;
                case 1:
                    Block(center, 30, 20, 7.2f, 0, white, roofFlat, civic, "Weapon,Ammo,MilitaryGear,Clothing", $"Delegacia de {region}", 8,
                        sign: "DELEGACIA DE POLÍCIA", fit: "POLÍCIA", signColor: new Color(0.1f, 0.22f, 0.55f));
                    continue;
                case 2 when t.City:
                case 3 when !t.City:
                    Block(center, t.City ? 42 : 30, t.City ? 28 : 20, t.City ? 12.4f : 6.8f, 0, white, roofFlat, civic, "Medical", $"Hospital de {region}", t.City ? 10 : 6,
                        sign: "HOSPITAL", signColor: new Color(0.7f, 0.08f, 0.08f));
                    continue;
                case 4 when t.City:
                case 5 when !t.City:
                    Block(center, 36, 26, 5.4f, 0, beige, roofFlat, t.Tier, "Food,Medical,Tool", $"Mercado de {region}", 8, 3.2f, shutters: true,
                        sign: "MERCADO", signColor: new Color(0.1f, 0.45f, 0.2f));
                    continue;
                case 6 when t.City:
                    Block(center, 26, 20, 6.8f, 0, redBrick, roofFlat, civic, "Tool,Medical,Clothing,VehiclePart", $"Bombeiros de {region}", 6,
                        sign: "BOMBEIROS", signColor: new Color(0.75f, 0.12f, 0.08f));
                    continue;
                case 8 when t.City:
                case 7 when !t.City:
                    Block(center, 22, 16, 4.6f, 0, brick, roofFlat, t.Tier, "Clothing", $"Loja de roupas de {region}", 6, 3.2f, shutters: true,
                        sign: "ROUPAS", signColor: new Color(0.45f, 0.18f, 0.45f));
                    continue;
            }

            var lot = inner / 2 - Walk;        // 24.6 m from the block centre to the sidewalk
            if (t.City && dist < t.R * 0.5f || !t.City && i == 2)
            {
                // Downtown: a closed perimeter of buildings sharing walls along the sidewalk (shops on the ground floor,
                // flats above), different heights and facades; a paved courtyard inside.
                var walls = new[] { facade, brick, beige, concrete, redBrick, white };
                Box(center + new Vector3(0, -0.46f, 0), new Vector3(2 * lot, 1, 2 * lot), 0, concrete, collide: false);
                const float depth = 13;
                foreach (var side in new[] { 1f, -1f })
                {
                    for (var k = -1; k <= 1; k++)
                    {
                        var floors = t.City ? rng.RandiRange(2, 5) : rng.RandiRange(2, 3);
                        Block(center + new Vector3(k * 16.2f, 0, side * (lot - depth / 2)), 16, depth, floors * 3.1f, side > 0 ? 0 : Mathf.Pi,
                            walls[rng.RandiRange(0, walls.Length - 1)], roofFlat, t.Tier, "Food,Clothing,Medical,Tool,Ammo,Weapon", region, 2, 3.0f, shutters: true, rng,
                            sign: ShopSign(rng), signColor: ShopColor(rng), balconies: floors >= 3, downtown: true);
                    }
                    var f2 = t.City ? rng.RandiRange(2, 4) : 2;
                    Block(center + new Vector3(side * (lot - 6), 0, 0), 22, 12, f2 * 3.1f, side * Mathf.Pi / 2,
                        walls[rng.RandiRange(0, walls.Length - 1)], roofFlat, t.Tier, "Food,Clothing,Medical,Tool,Ammo,Weapon", region, 2, 3.0f, shutters: true, rng,
                        sign: ShopSign(rng), signColor: ShopColor(rng), balconies: f2 >= 3, downtown: true);
                }
                continue;
            }

            // Residential: three houses facing each of the two streets, walled lots (muros de alvenaria rebocada with an
            // iron gate) with a front path and back yards, the way Brazilian houses are closed off from the street.
            var vrw = VisualRng(center + new Vector3(0.21f, 0, 0.73f));
            var picket = MuroMat(vrw.RandiRange(0, MuroTints.Length - 1));
            var board = MuroMat(vrw.RandiRange(0, MuroTints.Length - 1));
            foreach (var side in new[] { 1f, -1f })
            {
                var yaw = side > 0 ? 0f : Mathf.Pi;   // the front door faces the nearer street
                var fenceZ = side * (lot - 0.15f);
                var gaps = new List<float>();
                for (var k = -1; k <= 1; k++)
                {
                    var hx = k * 16.2f;
                    gaps.Add(hx);
                    if (rng.Randf() < 0.08f) continue;   // empty lot
                    var hw = rng.RandfRange(8.5f, 11f);
                    var hd = rng.RandfRange(7.5f, 9.5f);
                    var hz = side * 12.5f;
                    House(center + new Vector3(hx, 0, hz), hw, hd, yaw, rng, t.Tier, "Food,Medical,Tool,Clothing,Ammo,Weapon", region, rng.RandiRange(1, 2) + 1, rng.Randf() < 0.3f);
                    // Concrete path from the doorstep to the gate.
                    var from = hz + side * (hd / 2 + 0.8f);
                    Box(center + new Vector3(hx, 0.02f, (from + fenceZ) / 2), new Vector3(1.3f, 0.1f, Mathf.Abs(fenceZ - from)), 0, concrete, collide: false);
                    // Side walls between neighbours (front yard and back yard).
                    if (k < 1)
                    {
                        var fx = hx + 8.1f;
                        Muro(center + new Vector3(fx, 0, side * (lot + hz * side) / 2), new Vector3(0.15f, 1.7f, lot - Mathf.Abs(hz)), picket);
                        Muro(center + new Vector3(fx, 0, side * Mathf.Abs(hz) / 2), new Vector3(0.15f, 2.1f, Mathf.Abs(hz)), board);
                    }
                    // Iron gate standing open into the yard beside the path.
                    if (_visuals)
                    {
                        var gp = GatePaint[vrw.RandiRange(0, GatePaint.Length - 1)];
                        Instance(Fixtures.IronGate(1.5f, 1.75f, gp), new Transform3D(new Basis(Vector3.Up, side > 0 ? -Mathf.Pi / 2 - 0.25f : Mathf.Pi / 2 - 0.25f), center + new Vector3(hx - 0.78f, 0, fenceZ)), 160);
                        Garden(center + new Vector3(hx, 0, 0), side, fenceZ, hz + side * hd / 2, vrw);
                    }
                }
                // Front wall along the sidewalk with a gateway in front of every house; gate posts either side.
                var x0 = -lot;
                gaps.Add(lot + 0.8f);
                foreach (var gx in gaps)
                {
                    var x1 = gx - 0.8f;
                    if (x1 - x0 > 0.2f) Muro(center + new Vector3((x0 + x1) / 2, 0, fenceZ), new Vector3(x1 - x0, 1.7f, 0.15f), picket);
                    if (gx < lot && _visuals)
                        foreach (var px in new[] { gx - 0.86f, gx + 0.86f })
                            Box(center + new Vector3(px, 1.0f, fenceZ), new Vector3(0.3f, 2.0f, 0.3f), 0, picket, collide: false);
                    x0 = gx + 0.8f;
                }
                // Outer side walls of the corner lots.
                foreach (var ex in new[] { -lot, lot })
                    Muro(center + new Vector3(ex, 0, side * lot / 2), new Vector3(0.15f, 1.7f, lot), picket);
            }
            // Tall wall between the back yards.
            Muro(center, new Vector3(2 * lot, 2.2f, 0.15f), board);
        }

        Outskirts(t, rng, cells, g);
        // The poles go up once every street and dirt lane of the town is laid, so none lands on a crossing street.
        foreach (var run in poleRuns)
        {
            Vector3? prevPole = null;
            foreach (var (p, toStreet) in run) prevPole = Pole(p, toStreet, prevPole) ? p : null;
        }

        // Road paint: dashed centre lines and zebra crossings at every junction.
        if (_visuals)
        {
            var paint = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/road_paint.gdshader") };
            paint.SetShaderParameter("noise_tex", Decay.Noise);
            var y = g + 0.048f;
            for (var k = -n; k <= n; k++)
            {
                var line = k * TownGrid;
                var (hlo, hhi) = Span(t, k, false);
                var (vlo, vhi) = Span(t, k, true);
                for (var s = hlo; s < hhi; s += 9)
                {
                    var mid = s + 1.5f;
                    if (Mathf.Abs(mid - Mathf.Round(mid / TownGrid) * TownGrid) < 9) continue;
                    _batch.Box(paint, new Transform3D(Basis.Identity, new Vector3(c.X + mid, y, c.Z + line)), new Vector3(3, 0.012f, 0.14f));
                }
                for (var s = vlo; s < vhi; s += 9)
                {
                    var mid = s + 1.5f;
                    if (Mathf.Abs(mid - Mathf.Round(mid / TownGrid) * TownGrid) < 9) continue;
                    _batch.Box(paint, new Transform3D(Basis.Identity, new Vector3(c.X + line, y, c.Z + mid)), new Vector3(0.14f, 0.012f, 3));
                }
                // Zebra crossings where horizontal street k meets vertical street j.
                for (var j = -n; j <= n; j++)
                {
                    var at = j * TownGrid;
                    var (jlo, jhi) = Span(t, j, true);
                    if (hhi <= hlo || at < hlo || at > hhi || line < jlo || line > jhi) continue;   // not a junction
                    foreach (var off in new[] { -7.2f, 7.2f })
                        for (var st = -4f; st <= 4.01f; st += 1.6f)
                        {
                            if (at + off >= hlo && at + off <= hhi)
                                _batch.Box(paint, new Transform3D(Basis.Identity, new Vector3(c.X + at + off, y, c.Z + line + st)), new Vector3(2.6f, 0.012f, 0.55f));
                            if (line + off >= jlo && line + off <= jhi)
                                _batch.Box(paint, new Transform3D(Basis.Identity, new Vector3(c.X + at + st, y, c.Z + line + off)), new Vector3(0.55f, 0.012f, 2.6f));
                        }
                }
            }
        }
    }

    static readonly string[] Shops = ["FARMÁCIA", "PADARIA", "BAR", "AÇOUGUE", "MERCEARIA", "LANCHONETE", "OFICINA", "PAPELARIA", "BARBEARIA", "HOTEL", "BANCO", "LOJA", "CAFÉ"];

    static string? ShopSign(Godot.RandomNumberGenerator rng) => rng.Randf() < 0.65f ? Shops[rng.RandiRange(0, Shops.Length - 1)] : null;

    static Color ShopColor(Godot.RandomNumberGenerator rng) => new[]
    {
        new Color(0.12f, 0.3f, 0.5f), new Color(0.55f, 0.12f, 0.1f), new Color(0.15f, 0.4f, 0.2f), new Color(0.45f, 0.32f, 0.1f),
        new Color(0.3f, 0.3f, 0.32f), new Color(0.4f, 0.15f, 0.4f),
    }[rng.RandiRange(0, 5)];

    /// <summary>
    /// Portuguese pavement (calçada portuguesa): small black and white stones laid in the wave pattern of Brazilian
    /// squares and seafronts, each stone a slightly different shade, dark joints between them.
    /// </summary>
    /// <summary>Mown lawn: fine speckled greens with soft patches, no visible tile pattern.</summary>
    static Material Lawn => _lawn ??= MakeLawn();
    static Material? _lawn;
    static Material MakeLawn()
    {
        const int n = 256;
        var img = Image.CreateEmpty(n, n, false, Image.Format.Rgb8);
        var noise = new FastNoiseLite { Seed = 5, Frequency = 0.03f };
        var rng = new Godot.RandomNumberGenerator { Seed = 31 };
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                // Seamless: sample the noise on a torus.
                var a = x / (float)n * Mathf.Tau; var b = y / (float)n * Mathf.Tau;
                var patch = noise.GetNoise3D(Mathf.Cos(a) * 40, Mathf.Sin(a) * 40, Mathf.Cos(b) * 40 + Mathf.Sin(b) * 13);
                var c = new Color(0.2f, 0.32f, 0.1f).Lerp(new Color(0.32f, 0.4f, 0.14f), 0.5f + patch * 0.6f);
                // A year without watering or mowing: patches burnt to straw and bare earth.
                var green = Mathf.Clamp(0.25f + patch * 1.8f, 0, 1);
                c = new Color(0.47f, 0.42f, 0.25f).Lerp(c, green * 0.7f).Lerp(new Color(0.3f, 0.25f, 0.17f), Mathf.Clamp(-patch * 2.5f - 0.5f, 0, 1));
                c = c.Darkened(rng.RandfRange(0, 0.25f)).Lightened(rng.Randf() < 0.08f ? 0.15f : 0);
                img.SetPixel(x, y, c);
            }
        img.GenerateMipmaps();
        return new StandardMaterial3D
        {
            AlbedoTexture = ImageTexture.CreateFromImage(img), Roughness = 0.95f, Uv1Triplanar = true, Uv1WorldTriplanar = true,
            Uv1Scale = new Vector3(0.3f, 0.3f, 0.3f), TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
        };
    }

    static Material PedraPortuguesa => _pedra ??= MakePedra();
    static Material? _pedra;
    static Material MakePedra()
    {
        const int n = 512;
        var img = Image.CreateEmpty(n, n, false, Image.Format.Rgb8);
        var rng = new Godot.RandomNumberGenerator { Seed = 77 };
        var shade = new float[(n / 8) * (n / 8)];
        for (var i = 0; i < shade.Length; i++) shade[i] = rng.RandfRange(-0.07f, 0.07f);
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                // Waves: bands that swing side to side (two waves across the tile, so it repeats seamlessly).
                var u = x / (float)n;
                var v = y / (float)n;
                var wave = Mathf.PosMod(v * 2 + 0.13f * Mathf.Sin(u * Mathf.Tau * 2), 1f);
                var black = wave < 0.42f;
                var cell = (y / 8) * (n / 8) + x / 8;
                var joint = (x + (y / 8) * 3) % 8 == 0 || y % 8 == 0;
                var baseC = black ? new Color(0.13f, 0.13f, 0.14f) : new Color(0.66f, 0.64f, 0.6f);
                var c = baseC.Lightened(Mathf.Max(0, shade[cell])).Darkened(Mathf.Max(0, -shade[cell]));
                if (joint) c = c.Darkened(0.45f);
                img.SetPixel(x, y, c);
            }
        img.GenerateMipmaps();
        return new StandardMaterial3D
        {
            AlbedoTexture = ImageTexture.CreateFromImage(img), Roughness = 0.75f, Uv1Triplanar = true, Uv1WorldTriplanar = true,
            Uv1Scale = new Vector3(0.18f, 0.18f, 0.18f), TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
        };
    }

    /// <summary>
    /// Praça in the middle of town, the way Brazilian squares look: Portuguese wave pavement, four raised garden beds
    /// of lawn with clipped shrubs along the kerb, royal palms, the fountain in the middle, wooden benches facing the
    /// paths, lamp posts, bins, a newsstand (banca de jornal) on one corner and a bandstand (coreto).
    /// </summary>
    /// <summary>
    /// A town house's garden: a bed of flowering shrubs along the inside of the front wall (one kind per house, the
    /// path left clear), now and then a banana clump or a hedge by the house, and banana plants in the back yard.
    /// </summary>
    void Garden(Vector3 lotCenter, float side, float fenceZ, float houseFront, Godot.RandomNumberGenerator vr)
    {
        Gardens.Add((lotCenter, side, fenceZ, houseFront));
        var kind = vr.RandiRange(0, Plants.ShrubKinds - 1);
        if (vr.Randf() < 0.8f)
            foreach (var dx in new[] { -6.6f, -5.1f, -3.6f, 2.4f, 3.9f, 5.4f, 6.8f })
            {
                if (vr.Randf() < 0.25f) continue;
                var p = lotCenter + new Vector3(dx + vr.RandfRange(-0.2f, 0.2f), 0, fenceZ - side * vr.RandfRange(0.6f, 0.8f));
                Instance(Plants.Shrub(kind, vr.Randf() < 0.5f ? 1.2f : 0.9f), new Transform3D(new Basis(Vector3.Up, vr.Randf() * Mathf.Tau).Scaled(Vector3.One * vr.RandfRange(0.85f, 1.15f)), p), 140);
            }
        // Wildflowers and a shrub against the house front.
        for (var f = vr.RandiRange(0, 3); f > 0; f--)
            Instance(Plants.Wildflowers(vr.RandiRange(0, Plants.WildKinds - 1)), new Transform3D(new Basis(Vector3.Up, vr.Randf() * Mathf.Tau), lotCenter + new Vector3(vr.RandfRange(2f, 6.5f) * (vr.Randf() < 0.5f ? -1 : 1), 0.01f, (houseFront + fenceZ) / 2 + vr.RandfRange(-1f, 1f))), 60, shadows: false);
        if (vr.Randf() < 0.6f)
        {
            var sx = vr.Randf() < 0.5f ? -3.2f : 3.2f;
            Instance(Plants.Shrub(Plants.ShrubKinds - 1, 1.2f), new Transform3D(Basis.Identity, lotCenter + new Vector3(sx, 0, houseFront + side * 0.7f)), 140);
        }
        // Back yard bananas, in the corner against the dividing wall.
        if (vr.Randf() < 0.75f)
        {
            var bx = (vr.Randf() < 0.5f ? -1 : 1) * vr.RandfRange(4.5f, 6.5f);
            for (var b = vr.RandiRange(1, 3); b > 0; b--)
                Instance(Plants.BananaPlant(vr.RandiRange(0, 3)), new Transform3D(new Basis(Vector3.Up, vr.Randf() * Mathf.Tau).Scaled(Vector3.One * vr.RandfRange(0.8f, 1.1f)),
                    lotCenter + new Vector3(bx + vr.RandfRange(-1.2f, 1.2f), 0, side * vr.RandfRange(1.6f, 3f))), 260);
        }
    }

    void Praca(Vector3 center, float half, float g)
    {
        _parks.Add((new Vector2(center.X, center.Z), half));
        Sights.Add(("praca", center with { Y = g }, Vector3.Back));
        Block(center, 2 * half, 2 * half, 0);   // no wild grass on the pavement
        var curb = Tex("brushed_concrete", 2f, new Color(0.74f, 0.73f, 0.7f));
        var lawn = Lawn;
        Box(center + new Vector3(0, g - center.Y - 0.44f + 0.03f, 0), new Vector3(2 * half, 1, 2 * half), 0, PedraPortuguesa);
        var bed = half - 5.5f;
        var vr = VisualRng(center + new Vector3(0.5f, 0, 0.9f));
        var shrubs = _visuals ? AssetLib.Meshes(P("shrub_04")) : [];
        var bin = _visuals ? AssetLib.Model(P("metal_trash_can"), "rust") : null;
        foreach (var (sx, sz) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) })
        {
            var bc = center + new Vector3(sx * (bed / 2 + 3f), 0, sz * (bed / 2 + 3f));
            Box(bc + new Vector3(0, 0.2f, 0), new Vector3(bed, 0.4f, bed), 0, curb);
            Box(bc + new Vector3(0, 0.41f, 0), new Vector3(bed - 0.3f, 0.02f, bed - 0.3f), 0, lawn, collide: false);
            // Two palms per bed, set on the diagonal; their trunks are solid.
            foreach (var t in new[] { -0.22f, 0.22f })
            {
                var at = bc + new Vector3(t * bed * sx, 0.4f, -t * bed * sz);
                if (t < 0) { BroadTree(at, vr.Randf() * Mathf.Tau, 2.1f + vr.Randf() * 0.4f, collide: false); Collider(SharedCylinder(0.45f, 5), new Transform3D(Basis.Identity, at + Vector3.Up * 2.5f)); continue; }
                if (_visuals) Instance(Fixtures.Palm((int)(at.X * 7 + at.Z * 3)), new Transform3D(new Basis(Vector3.Up, vr.Randf() * Mathf.Tau), at), 600);
                Collider(SharedCylinder(0.35f, 6), new Transform3D(Basis.Identity, at + Vector3.Up * 3));
            }
            if (!_visuals) continue;
            // Clipped shrubs along the kerb of the bed, with a gap facing the fountain.
            // Clipped shrubs alternate with flowering ones (one kind per bed).
            var bloom = vr.RandiRange(0, Plants.ShrubKinds - 2);
            var nth = 0;
            if (shrubs.Count > 0)
                for (var e = -bed / 2 + 0.8f; e <= bed / 2 - 0.8f; e += 1.6f)
                    foreach (var (ex, ez) in new[] { (e, bed / 2 - 0.6f), (e, -bed / 2 + 0.6f), (bed / 2 - 0.6f, e), (-bed / 2 + 0.6f, e) })
                    {
                        var p = bc + new Vector3(ex, 0.42f, ez);
                        if ((p - center).Length() < 8.5f) continue;
                        var rot = new Basis(Vector3.Up, vr.Randf() * Mathf.Tau);
                        // Unclipped for a year: shrubs grown out of shape, some dead and gone.
                        if (vr.Randf() < 0.25f) { nth++; continue; }
                        if (nth++ % 2 == 0) Instance(Plants.Shrub(bloom, 1.2f), new Transform3D(rot.Scaled(Vector3.One * vr.RandfRange(1.1f, 1.6f)), p), 140);
                        else Instance(shrubs[0], new Transform3D(rot.Scaled(new Vector3(vr.RandfRange(0.8f, 1.2f), vr.RandfRange(0.9f, 1.5f), vr.RandfRange(0.8f, 1.2f))), p), 160);
                    }
            // Tall weeds have taken the lawn.
            for (var f = 0; f < 40; f++)
                Instance(Plants.Weed(vr.RandiRange(0, 3)), new Transform3D(new Basis(Vector3.Up, vr.Randf() * Mathf.Tau).Scaled(Vector3.One * vr.RandfRange(1.3f, 2.4f)),
                    bc + new Vector3(vr.RandfRange(-bed / 2 + 0.5f, bed / 2 - 0.5f), 0.42f, vr.RandfRange(-bed / 2 + 0.5f, bed / 2 - 0.5f))), 70, shadows: false);
            // A patch of wildflowers in the lawn.
            for (var f = 0; f < 6; f++)
                Instance(Plants.Wildflowers(vr.RandiRange(0, Plants.WildKinds - 1)), new Transform3D(new Basis(Vector3.Up, vr.Randf() * Mathf.Tau), bc + new Vector3(vr.RandfRange(-bed / 3, bed / 3), 0.42f, vr.RandfRange(-bed / 3, bed / 3))), 60, shadows: false);
            // Benches with their backs to the bed, facing the paths; a bin by each.
            Instance(Fixtures.Bench(new Color(0.42f, 0.27f, 0.15f)), new Transform3D(new Basis(Vector3.Up, sx > 0 ? -Mathf.Pi / 2 : Mathf.Pi / 2), bc + new Vector3(-sx * (bed / 2 + 0.7f), 0, 0)), 90);
            Instance(Fixtures.Bench(new Color(0.42f, 0.27f, 0.15f)), new Transform3D(new Basis(Vector3.Up, sz > 0 ? Mathf.Pi : 0), bc + new Vector3(0, 0, -sz * (bed / 2 + 0.7f))), 90);
            if (bin is not null) Instance(bin, new Transform3D(Basis.Identity, bc + new Vector3(-sx * (bed / 2 + 0.7f), 0, 1.6f)), 80);
        }
        // Fountain in the middle.
        if (_visuals) Instance(Fixtures.Fountain, new Transform3D(Basis.Identity, center + Vector3.Up * 0.03f), 220);
        Collider(new CylinderShape3D { Radius = 2.6f, Height = 0.7f }, new Transform3D(Basis.Identity, center + Vector3.Up * 0.35f));
        Collider(new CylinderShape3D { Radius = 0.45f, Height = 2.4f }, new Transform3D(Basis.Identity, center + Vector3.Up * 1.2f));
        // Lamp posts along the paths, out by the corners of the beds.
        foreach (var (lx, lz) in new[] { (-6f, -6f), (6f, 6f), (6f, -6f), (-6f, 6f), (-half + 1.2f, 0f), (half - 1.2f, 0f), (0f, -half + 1.2f), (0f, half - 1.2f) })
            Lamp(center + new Vector3(lx, 0, lz), Mathf.Atan2(lx, lz));
        // Newsstand on one corner: a green steel kiosk with its shutters up and magazines on show.
        var k0 = center + new Vector3(half - 2.2f, 0, -half + 2.2f);
        var green = Flat(new Color(0.14f, 0.32f, 0.2f), 0.5f, 0.3f);
        Box(k0 + Vector3.Up * 1.25f, new Vector3(2.6f, 2.5f, 2.0f), 0, green);
        Box(k0 + new Vector3(0, 2.6f, 0.2f), new Vector3(3.0f, 0.12f, 2.6f), 0, green, collide: false);
        if (_visuals)
        {
            Box(k0 + new Vector3(0, 1.2f, 1.02f), new Vector3(2.2f, 1.3f, 0.04f), 0, Flat(new Color(0.75f, 0.55f, 0.35f)), collide: false);
            for (var i = 0; i < 6; i++)
                Box(k0 + new Vector3(-0.85f + i * 0.34f, 1.25f + (i % 2) * 0.35f, 1.05f), new Vector3(0.26f, 0.32f, 0.02f), 0, Flat(ShopPalette[i % ShopPalette.Length], 0.6f), collide: false);
            Sign(new Transform3D(Basis.Identity, k0 + new Vector3(0, 3.21f, 1.44f)), "BANCA", new Color(0.12f, 0.12f, 0.12f), 1.8f);
        }
        // Bandstand (coreto) on the opposite corner: an octagonal platform on a few steps, slim columns and a roof.
        var c0 = center + new Vector3(-half + 4.2f, 0, half - 4.2f);
        Collider(SharedCylinder(3.2f, 0.9f), new Transform3D(Basis.Identity, c0 + Vector3.Up * 0.45f));
        if (_visuals) Instance(Fixtures.Coreto, new Transform3D(Basis.Identity, c0), 260);
        _footprints.Add((center, 2.6f, 2.6f, Mathf.Pi / 4));
    }
    static readonly Color[] ShopPalette = [new(0.8f, 0.2f, 0.15f), new(0.2f, 0.4f, 0.75f), new(0.95f, 0.8f, 0.2f), new(0.25f, 0.6f, 0.3f), new(0.85f, 0.85f, 0.85f)];

    /// <summary>
    /// The edge of town does not end on a straight street: houses spread out past the grid in an uneven band, turned
    /// to face the town or the nearest road, thinning out with distance — so towns read as towns, not squares.
    /// </summary>
    void Outskirts(TownSpec t, Godot.RandomNumberGenerator rng, List<(int X, int Z, float D)> cells, float g)
    {
        var c = new Vector2(t.X, t.Z);
        var inCell = new HashSet<(int, int)>(cells.Select(cl => (cl.X, cl.Z)));
        var myStreets = _streets.Where(st => st.A.DistanceTo(c) < t.R + TownGrid * 2 && st.B.DistanceTo(c) < t.R + TownGrid * 2).ToList();
        float StreetDist(Vector2 p, out Vector2 at)
        {
            var best = 999f;
            at = p;
            foreach (var st in myStreets)
            {
                var d = SegmentDistance(p, st.A, st.B, out var q);
                if (d < best) { best = d; at = q; }
            }
            return best;
        }
        // Roads leaving town: houses string out along them (ribbon development), thinning with distance.
        var exits = new List<(Vector2 From, Vector2 Dir, float Width)>();
        foreach (var (ra, rb, width) in _roads)
        {
            if (ra.DistanceTo(c) < t.R + TownGrid) exits.Add((ra, (rb - ra).Normalized(), width));
            else if (rb.DistanceTo(c) < t.R + TownGrid) exits.Add((rb, (ra - rb).Normalized(), width));
        }
        var dirt = new StandardMaterial3D { AlbedoColor = new Color(0.45f, 0.38f, 0.3f), Roughness = 1f };
        var placed = new List<Vector2>();
        var flatR = (t.R + TownGrid / 2 + Street + 4) / 0.9f;
        var count = (int)(t.R * (t.City ? 0.75f : 0.5f));
        // Each town sprawls more on some sides than others.
        var lobe = rng.RandfRange(0, Mathf.Tau);
        for (var tries = 0; tries < count * 14 && placed.Count < count; tries++)
        {
            Vector2 p;
            float yaw;
            var ribbon = exits.Count > 0 && rng.Randf() < 0.45f;
            if (ribbon)
            {
                var (from, dir, width) = exits[rng.RandiRange(0, exits.Count - 1)];
                var along = (flatR - t.R * 0.6f) + Mathf.Pow(rng.Randf(), 1.4f) * 170f;
                var side = rng.Randf() < 0.5f ? -1f : 1f;
                var perp = new Vector2(-dir.Y, dir.X) * side;
                p = from + dir * along + perp * (width / 2 + rng.RandfRange(9f, 13f));
                var face = -perp;
                yaw = Mathf.Atan2(face.X, face.Y);
            }
            else
            {
                var a = rng.RandfRange(0, Mathf.Tau);
                var reach = (flatR - t.R * 0.7f + 10) * (0.7f + 0.6f * Mathf.Max(0, Mathf.Cos(a - lobe)));
                var r = t.R * 0.7f + Mathf.Pow(rng.Randf(), 1.5f) * reach;
                p = c + new Vector2(Mathf.Sin(a), Mathf.Cos(a)) * r;
                var l0 = p - c;
                yaw = Mathf.Atan2(-l0.X, -l0.Y);
            }
            var l = p - c;
            if (inCell.Contains(((int)Mathf.Floor(l.X / TownGrid), (int)Mathf.Floor(l.Y / TownGrid)))) continue;
            var sd = StreetDist(p, out var streetAt);
            var rd = RoadDistance(p.X, p.Y);
            if (sd < Street / 2 + 7 || rd < 9.5f) continue;
            if (placed.Any(q => q.DistanceSquaredTo(p) < 14 * 14)) continue;
            if (!ribbon && sd < 40)
            {
                var to = streetAt - p;
                yaw = Mathf.Atan2(to.X, to.Y);   // facing the street its lane runs to
            }
            yaw += rng.RandfRange(-0.2f, 0.2f);
            var w = rng.RandfRange(7.5f, 10.5f);
            var d = rng.RandfRange(7f, 9f);
            var basis = new Basis(Vector3.Up, yaw);
            float hi = float.MinValue, lo = float.MaxValue;
            foreach (var (cx, cz) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) })
            {
                var q = new Vector3(p.X, 0, p.Y) + basis * new Vector3(cx * w / 2, 0, cz * d / 2);
                var hh = Height(q.X, q.Z);
                hi = Mathf.Max(hi, hh);
                lo = Mathf.Min(lo, hh);
            }
            if (hi - lo > 1.2f || lo < WaterLevel + 0.5f || !GroundFree(p.X, p.Y)) continue;
            placed.Add(p);
            House(new Vector3(p.X, hi, p.Y), w, d, yaw, rng, Math.Max(1, t.Tier - 1), "Food,Medical,Tool,Clothing,Ammo,Weapon", t.Name, rng.RandiRange(1, 2) + 1, rng.Randf() < 0.2f);
            // A dirt lane from the front door to the nearest street (houses on the roads use the road itself).
            if (!ribbon && sd < 40)
            {
                var front = p + new Vector2(Mathf.Sin(yaw), Mathf.Cos(yaw)) * (d / 2 + 0.8f);
                var len = front.DistanceTo(streetAt) - Street / 2 + 0.5f;
                if (len > 1)
                {
                    var dirV = (streetAt - front).Normalized();
                    var mid = front + dirV * len / 2;
                    Box(new Vector3(mid.X, Height(mid.X, mid.Y) + 0.03f, mid.Y), new Vector3(2.6f, 0.06f, len), Mathf.Atan2(dirV.X, dirV.Y), dirt, collide: false);
                    _streets.Add((front, front + dirV * len, 3.5f));
                }
            }
        }
    }

    /// <summary>
    /// Colonial-style parish church (igreja matriz) as found on Brazilian town squares: a whitewashed nave with ochre
    /// pilasters and cornices, a raised front (frontão) with a curved pediment and a cross, twin bell towers with
    /// arched belfry openings and pyramid caps, a tall arched wooden door up a flight of steps, tall narrow windows
    /// down the sides and a clay-tiled pitched roof. Pews and an altar inside.
    /// </summary>
    void Church(Vector3 center, Godot.RandomNumberGenerator rng, Material wall, Material roofFlat, string region)
    {
        var white = Tex("plastered_wall", 3f, new Color(0.82f, 0.8f, 0.74f));   // a year since the last coat: greyed and dusty
        var ochre = Tex("plastered_wall", 2f, new Color(0.74f, 0.6f, 0.34f));
        var tiles = Tex("clay_roof_tiles", 2.2f);
        var dark = Flat(new Color(0.08f, 0.08f, 0.09f), 0.9f);
        var wood = Tex("brown_planks_05", 1.2f, new Color(0.55f, 0.36f, 0.22f));
        const float w = 14, d = 26, h = 9, t = 0.4f, door = 2.6f, doorH = 4.6f, f = 0.35f;
        var pos = center + new Vector3(0, 0, -2);
        var basis = Basis.Identity;
        Vector3 W(float lx, float ly, float lz) => pos + new Vector3(lx, ly, lz);
        Transform3D X(float lx, float ly, float lz) => new(Basis.Identity, W(lx, ly, lz));
        Block(pos, w + 12, d + 3, 0);
        _footprints.Add((pos, w / 2 + 4.5f, d / 2, 0));
        Sights.Add(("igreja", W(0, 0, d / 2), Vector3.Back));
        BoxT(X(0, 0.1f, 0), new Vector3(w + 9.4f, 0.5f, d + 0.4f), Plinth);
        Foundation(pos, basis, w + 9.4f, d + 0.4f, -0.15f, d / 2 + 0.2f, door + 1.5f, f);

        // Walls: the arched doorway in front, tall windows down both sides (glass you can see through), solid back.
        var front = new List<Hole> { new(0, door, f, f + doorH, true) };
        var left = new List<Hole>();
        var right = new List<Hole>();
        for (var lz = -d / 2 + 3f; lz < d / 2 - 2.5f; lz += 3.6f)
        {
            left.Add(new Hole(lz, 1.1f, f + 2.6f, f + 6.2f));
            right.Add(new Hole(lz, 1.1f, f + 2.6f, f + 6.2f));
            WindowFill(basis, pos, false, -w / 2 + t / 2, lz, 1.1f, f + 2.6f, f + 6.2f, t, -1, Glass);
            WindowFill(basis, pos, false, w / 2 - t / 2, lz, 1.1f, f + 2.6f, f + 6.2f, t, 1, Glass);
        }
        // Choir window over the door.
        front.Add(new Hole(0, 1.4f, f + 5.6f, f + 7.6f));
        WindowFill(basis, pos, true, d / 2 - t / 2, 0, 1.4f, f + 5.6f, f + 7.6f, t, 1, Glass);
        // A year unpainted: damp rising at the foot of the walls, rain streaks from the cornice and the sills.
        Weather(basis, pos, w + 0.02f, d + 0.02f, f, f + h, front, [], VisualRng(pos + new Vector3(0.7f, 0, 1.9f)));
        foreach (var hole in left) Stain(basis, pos, -w / 2 - 0.016f, hole.B - 0.06f, hole.C, -Mathf.Pi / 2, 1.2f, 1.4f);
        foreach (var hole in right) Stain(basis, pos, w / 2 + 0.016f, hole.B - 0.06f, hole.C, Mathf.Pi / 2, 1.2f, 1.4f);
        OpenWall(basis, pos, true, d / 2 - t / 2, -w / 2, w / 2, f, h, t, front, white);
        OpenWall(basis, pos, true, -d / 2 + t / 2, -w / 2, w / 2, f, h, t, [], white);
        OpenWall(basis, pos, false, -w / 2 + t / 2, -d / 2 + t, d / 2 - t, f, h, t, left, white);
        OpenWall(basis, pos, false, w / 2 - t / 2, -d / 2 + t, d / 2 - t, f, h, t, right, white);
        AddDoor(X(-door / 2, f, d / 2 - t / 2), door / 2, doorH, -1);
        AddDoor(new Transform3D(new Basis(Vector3.Up, Mathf.Pi), W(door / 2, f, d / 2 - t / 2)), door / 2, doorH, 1);
        BoxT(X(0, f + h + 0.05f, 0), new Vector3(w, 0.12f, d), white, collide: false);   // ceiling

        // Clay-tiled roof with eaves over the side walls.
        const float pitch = 0.5f;
        var halfW = w / 2 + 0.6f;
        var slope = halfW / Mathf.Cos(pitch);
        var rise = halfW * Mathf.Tan(pitch);
        var top = f + h;
        foreach (var dir in new[] { 1f, -1f })
            BoxT(new Transform3D(new Basis(Vector3.Back, -dir * pitch), W(dir * halfW / 2, top + rise / 2 + 0.12f, -0.3f)), new Vector3(slope, 0.18f, d + 0.6f), tiles);
        if (_visuals)
            _batch.Triangle(white, W(-w / 2, top, -d / 2), W(w / 2, top, -d / 2), W(0, top + (w / 2) * Mathf.Tan(pitch), -d / 2));

        // Frontão: the facade rises above the roof and ends in a pediment with a cross on top.
        var fz = d / 2 + 0.05f;
        BoxT(X(0, top + 1.6f, fz - 0.25f), new Vector3(w, 3.2f, 0.5f), white);
        if (_visuals)
        {
            _batch.Triangle(white, W(-w / 2 + 1.2f, top + 3.2f, fz), W(w / 2 - 1.2f, top + 3.2f, fz), W(0, top + 5.4f, fz));
            _batch.Triangle(white, W(w / 2 - 1.2f, top + 3.2f, fz - 0.5f), W(-w / 2 + 1.2f, top + 3.2f, fz - 0.5f), W(0, top + 5.4f, fz - 0.5f));
            // Ochre trim: corner and door pilasters, the cornice at the eaves, the frame round the door and the
            // pediment edges, the base band.
            foreach (var px in new[] { -w / 2 + 0.3f, w / 2 - 0.3f, -door / 2 - 0.9f, door / 2 + 0.9f })
                BoxT(X(px, f + (h + 3.2f) / 2, fz + 0.08f), new Vector3(0.6f, h + 3.2f, 0.16f), ochre, collide: false);
            BoxT(X(0, top + 0.1f, fz + 0.12f), new Vector3(w + 0.4f, 0.35f, 0.24f), ochre, collide: false);
            BoxT(X(0, top + 3.3f, fz + 0.1f), new Vector3(w - 2.2f, 0.25f, 0.2f), ochre, collide: false);
            BoxT(X(0, f + 0.4f, fz + 0.06f), new Vector3(w, 0.8f, 0.12f), ochre, collide: false);
            BoxT(X(0, f + doorH + 0.35f, fz + 0.1f), new Vector3(door + 0.8f, 0.7f, 0.2f), ochre, collide: false);   // arch over the door
            foreach (var sx in new[] { -1f, 1f })
                BoxT(X(sx * (door / 2 + 0.2f), f + doorH / 2, fz + 0.1f), new Vector3(0.4f, doorH, 0.2f), ochre, collide: false);
            foreach (var sz in new[] { -1f, 1f })
                foreach (var sx in new[] { -1f, 1f })
                    BoxT(X(sx * (w / 2 + 0.05f), f + h / 2, sz * (d / 2 - 0.3f)), new Vector3(0.2f, h, 0.6f), ochre, collide: false);
            // Rain has run off the cornice and the pediment for a year: long dark streaks down the facade.
            var sr = VisualRng(pos + new Vector3(3.1f, 0, 0.2f));
            for (var i = 0; i < 9; i++)
                Stain(basis, pos, sr.RandfRange(-w / 2 + 0.8f, w / 2 - 0.8f), top - 0.08f, fz + 0.012f, 0, sr.RandfRange(0.5f, 1.3f), sr.RandfRange(1.6f, 4.2f));
            for (var i = 0; i < 4; i++)
                Stain(basis, pos, sr.RandfRange(-w / 2 + 1.6f, w / 2 - 1.6f), top + 3.15f, fz + 0.012f, 0, sr.RandfRange(0.6f, 1.4f), sr.RandfRange(1.2f, 2.6f));
            Stain(basis, pos, 0, f + 1.6f, fz + 0.13f, 0, w, 1.2f, grime: true);
            // Cross on the pediment.
            BoxT(X(0, top + 6.3f, fz - 0.25f), new Vector3(0.18f, 1.8f, 0.18f), ochre, collide: false);
            BoxT(X(0, top + 6.6f, fz - 0.25f), new Vector3(1.0f, 0.18f, 0.18f), ochre, collide: false);
            // Frames round the side windows.
            for (var lz = -d / 2 + 3f; lz < d / 2 - 2.5f; lz += 3.6f)
                foreach (var sx in new[] { -1f, 1f })
                    BoxT(X(sx * (w / 2 + 0.04f), f + 6.45f, lz), new Vector3(0.12f, 0.5f, 1.6f), ochre, collide: false);
        }

        // Twin bell towers flanking the facade, flush with it.
        foreach (var sx in new[] { -1f, 1f })
        {
            var tc = W(sx * (w / 2 + 2.2f), 0, d / 2 - 2.2f);
            const float tw = 4.4f, th = 17f;
            Box(tc + Vector3.Up * (f + th / 2), new Vector3(tw, th, tw), 0, white);
            if (!_visuals) continue;
            BoxT(new Transform3D(Basis.Identity, tc + Vector3.Up * (f + 0.4f)), new Vector3(tw + 0.1f, 0.8f, tw + 0.1f), ochre, collide: false);
            foreach (var y in new[] { f + h, f + th - 0.1f })
                BoxT(new Transform3D(Basis.Identity, tc + Vector3.Up * y), new Vector3(tw + 0.4f, 0.3f, tw + 0.4f), ochre, collide: false);
            foreach (var (cx, cz) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) })
                BoxT(new Transform3D(Basis.Identity, tc + new Vector3(cx * (tw / 2 - 0.2f), f + th / 2, cz * (tw / 2 - 0.2f))), new Vector3(0.5f, th, 0.5f), ochre, collide: false);
            // Belfry openings on all four sides (dark, with the bell showing in front).
            foreach (var (ox, oz, ry) in new[] { (0f, tw / 2, 0f), (0f, -tw / 2, 0f), (tw / 2, 0f, Mathf.Pi / 2), (-tw / 2, 0f, Mathf.Pi / 2) })
            {
                BoxT(new Transform3D(new Basis(Vector3.Up, ry), tc + new Vector3(ox, f + th - 3.4f, oz)), new Vector3(1.5f, 2.6f, 0.06f), dark, collide: false);
                BoxT(new Transform3D(new Basis(Vector3.Up, ry), tc + new Vector3(ox * 1.01f, f + th - 2.0f, oz * 1.01f)), new Vector3(1.9f, 0.3f, 0.1f), ochre, collide: false);
            }
            BoxT(new Transform3D(Basis.Identity, tc + Vector3.Up * (f + th - 3.6f)), new Vector3(1.0f, 1.1f, 1.0f), Flat(new Color(0.55f, 0.42f, 0.2f), 0.35f, 0.8f), collide: false);
            // Pyramid cap and a small cross.
            Instance(Fixtures.Pyramid(tw + 0.2f, 3.2f, new Color(0.25f, 0.42f, 0.45f)), new Transform3D(Basis.Identity, tc + Vector3.Up * (f + th + 0.05f)), 600);
            BoxT(new Transform3D(Basis.Identity, tc + Vector3.Up * (f + th + 3.8f)), new Vector3(0.1f, 1.2f, 0.1f), Metal, collide: false);
            BoxT(new Transform3D(Basis.Identity, tc + Vector3.Up * (f + th + 4.0f)), new Vector3(0.6f, 0.1f, 0.1f), Metal, collide: false);
        }

        _liningHoles = ([], left, right);
        Fitout("IGREJA", basis, pos, f, w, d, t, h, door, 0, new Color(0.6f, 0.5f, 0.3f));
        for (var i = 0; i < 4; i++) AddLoot(W(i % 2 == 0 ? -4.5f : 4.5f, f + 0.05f, -d / 2 + 4 + i * 4), 2, "Food,Medical,Clothing", $"Igreja de {region}");
    }

    readonly System.Collections.Generic.Dictionary<Color, Material> _signBoards = new();
    Material SignBoard(Color c) => _signBoards.TryGetValue(c, out var m) ? m : _signBoards[c] = AgedBoard(c);
    /// <summary>Sun-bleached, stained sign panel.</summary>
    static Material AgedBoard(Color c)
    {
        var m = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/aged.gdshader") };
        m.SetShaderParameter("tint", Decay.Fade(c, 0.4f));
        m.SetShaderParameter("noise_tex", Decay.Noise);
        m.SetShaderParameter("streaks", 1.6f);
        return m;
    }

    /// <summary>Shop/institution sign over the entrance: a coloured board with white lettering.</summary>
    void Sign(Transform3D at, string text, Color color, float width)
    {
        Landmarks.Add((text, at.Origin, at.Basis.Z));
        BoxT(at, new Vector3(width, 1.1f, 0.12f), SignBoard(color), collide: false);
        if (!_visuals) return;
        // Shrink the lettering so it always fits inside the board (≈0.56 m per capital at full size).
        var fit = Mathf.Min(1f, (width - 0.5f) / Mathf.Max(1f, text.Length * 0.56f));
        _root.AddChild(new Label3D
        {
            Text = text, FontSize = 110, PixelSize = 0.0075f * fit, Modulate = new Color(0.7f, 0.68f, 0.61f), OutlineSize = 0,
            Transform = at * new Transform3D(Basis.Identity, new Vector3(0, 0, 0.07f)), VisibilityRangeEnd = 160, Shaded = true,
            DoubleSided = false,
        });
    }

    void Lamp(Vector3 p, float yaw)
    {
        Collider(new CylinderShape3D { Radius = 0.12f, Height = 3.8f }, new Transform3D(Basis.Identity, p + Vector3.Up * 1.9f));
        LampPositions.Add(p + Vector3.Up * 3.7f);
        if (_lamp is not null) Instance(_lamp, new Transform3D(new Basis(Vector3.Up, yaw), p), 300);
    }

    Mesh? _lamp;

    static readonly Color[] MuroTints =
    [
        new(0.92f, 0.88f, 0.78f), new(0.86f, 0.8f, 0.68f), new(0.78f, 0.84f, 0.8f), new(0.95f, 0.93f, 0.9f),
        new(0.85f, 0.72f, 0.62f), new(0.74f, 0.78f, 0.86f), new(0.62f, 0.6f, 0.58f),
    ];
    static readonly Color[] GatePaint = [new(0.1f, 0.1f, 0.11f), new(0.2f, 0.28f, 0.22f), new(0.45f, 0.12f, 0.1f), new(0.85f, 0.85f, 0.82f), new(0.18f, 0.25f, 0.42f)];
    Material MuroMat(int i) => Tex("plastered_wall", 2.2f, MuroTints[i]);
    Material MuroCap => _muroCap ??= Tex("brushed_concrete", 2f, new Color(0.7f, 0.69f, 0.66f));
    Material? _muroCap;

    /// <summary>Plastered garden wall (muro) standing on the ground at <paramref name="foot"/>, with a concrete coping
    /// and a darker splash band of dirt along the bottom.</summary>
    void Muro(Vector3 foot, Vector3 size, Material mat)
    {
        Box(foot + Vector3.Up * size.Y / 2, size, 0, mat);
        if (!_visuals) return;
        var along = size.X > size.Z;
        Box(foot + Vector3.Up * (size.Y + 0.04f), along ? new Vector3(size.X, 0.08f, size.Z + 0.08f) : new Vector3(size.X + 0.08f, 0.08f, size.Z), 0, MuroCap, collide: false);
        Box(foot + Vector3.Up * 0.12f, along ? new Vector3(size.X, 0.24f, size.Z + 0.02f) : new Vector3(size.X + 0.02f, 0.24f, size.Z), 0, MuroDirt, collide: false);
    }
    Material MuroDirt => _muroDirt ??= Tex("plastered_wall", 2.2f, new Color(0.45f, 0.42f, 0.38f));
    Material? _muroDirt;

    Material WireMat => _wireMat ??= new StandardMaterial3D { AlbedoColor = new Color(0.05f, 0.05f, 0.055f), Roughness = 0.6f };
    Material? _wireMat;

    /// <summary>Concrete utility pole with its street light; wires are strung to the previous pole on the same street.</summary>
    /// <summary>How far the point is from the edge of the nearest road or town street (negative = on the asphalt).</summary>
    public float PavedClearance(float x, float z)
    {
        var q = new Vector2(x, z);
        var best = float.MaxValue;
        foreach (var (a, b, w) in _roads) best = Mathf.Min(best, SegmentDistance(q, a, b, out _) - w / 2);
        foreach (var (a, b, w) in _streets) best = Mathf.Min(best, SegmentDistance(q, a, b, out _) - w / 2);
        return best;
    }

    bool Pole(Vector3 p, Vector3 toStreet, Vector3? prev)
    {
        if (PavedClearance(p.X, p.Z) < 0.3f) return false;
        PoleSpots.Add(p);   // never on the asphalt (a junction, another road)
        Collider(new CylinderShape3D { Radius = 0.14f, Height = 9.6f }, new Transform3D(Basis.Identity, p + Vector3.Up * 4.8f));
        var basis = new Basis(Vector3.Up, Mathf.Atan2(toStreet.X, toStreet.Z));
        LampPositions.Add(p + Vector3.Up * 7.75f + toStreet * 1.8f);
        var transformer = Mathf.PosMod(Mathf.FloorToInt(p.X * 0.37f + p.Z * 0.61f), 5) == 0;
        Instance(Fixtures.UtilityPole(transformer), new Transform3D(basis, p), 420);
        if (prev is not { } q || !_visuals) return true;
        var side = basis * Vector3.Right;
        foreach (var (x, y, sag) in new[] { (-0.85f, 9.2f, 0.45f), (0f, 9.2f, 0.5f), (0.85f, 9.2f, 0.45f), (0f, 7.5f, 0.7f), (0f, 7.0f, 0.8f) })
            Wire(q + side * x + Vector3.Up * y + toStreet * (y > 9 ? 0.12f : 0.17f), p + side * x + Vector3.Up * y + toStreet * (y > 9 ? 0.12f : 0.17f), sag, y > 9 ? 0.018f : 0.028f);
        return true;
    }

    /// <summary>Highway power-line pole (no street light): three wires strung to the previous pole.</summary>
    bool RoadPole(Vector3 p, Vector3 toRoad, Vector3? prev)
    {
        if (PavedClearance(p.X, p.Z) < 0.8f) return false;
        PoleSpots.Add(p);
        if (_collision) Collider(SharedCylinder(0.15f, 9.6f), new Transform3D(Basis.Identity, p + Vector3.Up * 4.8f));
        var basis = new Basis(Vector3.Up, Mathf.Atan2(toRoad.X, toRoad.Z));
        Instance(Fixtures.UtilityPole(false), new Transform3D(basis, p), 520);
        if (prev is not { } q || !_visuals) return true;
        var side = basis * Vector3.Right;
        foreach (var x in new[] { -0.85f, 0f, 0.85f })
            Wire(q + side * x + Vector3.Up * 9.2f + toRoad * 0.12f, p + side * x + Vector3.Up * 9.2f + toRoad * 0.12f, 0.7f, 0.02f, 5);
        return true;
    }

    /// <summary>Sagging cable between two points (a catenary approximated by straight pieces).</summary>
    void Wire(Vector3 a, Vector3 b, float sag, float thick = 0.022f, int pieces = 6)
    {
        Vector3 At(float s) => a.Lerp(b, s) + Vector3.Down * (sag * 4 * s * (1 - s));
        for (var i = 0; i < pieces; i++)
        {
            var p0 = At(i / (float)pieces);
            var p1 = At((i + 1) / (float)pieces);
            var z = p1 - p0;
            var len = z.Length();
            if (len < 0.01f) continue;
            z /= len;
            var x = Vector3.Up.Cross(z);
            x = x.LengthSquared() < 1e-4f ? Vector3.Right : x.Normalized();
            var y = z.Cross(x);
            _batch.Box(WireMat, new Transform3D(new Basis(x, y, z), (p0 + p1) / 2), new Vector3(thick, thick, len + 0.01f));
        }
    }

    // -----------------------------------------------------------------------
    // Sites
    // -----------------------------------------------------------------------

    Region R(string name) => Regions.Find(r => r.Name == name)!;

    void BuildSites()
    {
        LoadFurniture();
        _lamp = AssetLib.Meshes("res://assets/ph/models/street_lamp_01/street_lamp_01.gltf") is { Count: > 0 } l ? l[0] : null;
        _rollerShop = AssetLib.Model("res://assets/ph/models/rollershutter_window_02/rollershutter_window_02.gltf", "graffiti");
        var asphalt = Tex("asphalt_02", 4f);
        var concrete = Tex("brushed_concrete", 3f, new Color(0.82f, 0.81f, 0.79f));
        var facade = Tex("concrete_tile_facade", 3f);
        var brick = Tex("brick_wall_001", 2.4f);
        var beige = Tex("beige_wall_001", 3f);
        var rust = Tex("rusty_metal_02", 2.5f, null, 0.5f);
        var roofFlat = Tex("rusty_metal_02", 3f, new Color(0.45f, 0.44f, 0.43f), 0.4f);
        var military = Tex("brushed_concrete", 3f, new Color(0.55f, 0.6f, 0.48f));
        var wood = Tex("wood_planks_dirt", 2f);

        // ---- The six cities.
        for (var ti = 0; ti < Towns.Length; ti++)
            Town(Towns[ti], new Godot.RandomNumberGenerator { Seed = (ulong)(Seed + 1000 + ti) }, asphalt, concrete, facade, brick, beige, roofFlat);

        // ---- Distrito Industrial.
        IndustrialDistrict(R("Distrito Industrial").Center, asphalt, concrete, roofFlat, rust);

        // ---- Aeroporto Santa Cruz: runway with markings, hangars, terminal and control tower.
        {
            var a = R("Aeroporto Santa Cruz").Center;
            var g = Height(a.X, a.Z);
            const float runwayYaw = 0.35f;
            Box(new Vector3(a.X, g - 0.46f, a.Z), new Vector3(46, 1, 440), runwayYaw, asphalt);
            Block(new Vector3(a.X, g, a.Z), 46, 440, runwayYaw);
            var white = new StandardMaterial3D { AlbedoColor = new Color(0.82f, 0.82f, 0.78f), Roughness = 0.8f };
            var rb = new Basis(Vector3.Up, runwayYaw);
            for (var z = -200f; z <= 200f; z += 24f)
                Box(new Vector3(a.X, g + 0.05f, a.Z) + rb * new Vector3(0, 0, z), new Vector3(0.6f, 0.04f, 12), runwayYaw, white, collide: false);
            var apron = new Vector3(a.X, g, a.Z) + rb * new Vector3(90, 0, 0);
            Box(apron + Vector3.Down * 0.46f, new Vector3(110, 1, 200), runwayYaw, concrete);
            Block(apron, 110, 200, runwayYaw);
            for (var k = -1; k <= 1; k++)
                Block(apron + rb * new Vector3(35, 0, k * 60), 40, 34, 11f, runwayYaw - Mathf.Pi / 2, rust, roofFlat, 4, "VehiclePart,Tool,Weapon,Rare", "Aeroporto Santa Cruz", 5, 6f);
            Block(apron + rb * new Vector3(-20, 0, -70), 36, 16, 6.5f, runwayYaw - Mathf.Pi / 2, facade, roofFlat, 4, "Food,Medical,Clothing,Ammo,Weapon", "Terminal Santa Cruz", 6);
            var tower = apron + rb * new Vector3(-25, 0, 40);
            Block(tower, 7, 7, 16f, runwayYaw, concrete, roofFlat, 4, "Rare,Weapon", "Torre de Controle", 2);
            Box(tower + Vector3.Up * 17.6f, new Vector3(8.5f, 2.6f, 8.5f), runwayYaw, Glass);
            Box(tower + Vector3.Up * 19.1f, new Vector3(9.5f, 0.4f, 9.5f), runwayYaw, roofFlat);
        }

        // ---- Base Militar Corvo.
        {
            var m = R("Base Militar Corvo").Center;
            var mg = Height(m.X, m.Z);
            const float half = 42;
            for (var i = -half; i <= half; i += 6)
            {
                if (Mathf.Abs(i) > 5) Box(new Vector3(m.X + i, mg + 1.5f, m.Z + half), new Vector3(6, 3, 0.15f), 0, null);
                Box(new Vector3(m.X + i, mg + 1.5f, m.Z - half), new Vector3(6, 3, 0.15f), 0, null);
                Box(new Vector3(m.X + half, mg + 1.5f, m.Z + i), new Vector3(0.15f, 3, 6), 0, null);
                Box(new Vector3(m.X - half, mg + 1.5f, m.Z + i), new Vector3(0.15f, 3, 6), 0, null);
            }
            Box(new Vector3(m.X, mg - 0.46f, m.Z), new Vector3(2 * half, 1, 2 * half), 0, Tex("brushed_concrete", 4f, new Color(0.62f, 0.62f, 0.6f)));
            Block(new Vector3(m.X, mg, m.Z), 2 * half, 2 * half, 0);
            Block(new Vector3(m.X - 18, mg, m.Z - 12), 24, 9, 3.6f, 0, military, rust, 5, "Weapon,Ammo,MilitaryGear,Explosive", "Base Militar Corvo", 6);
            Block(new Vector3(m.X + 18, mg, m.Z - 12), 24, 9, 3.6f, 0, military, rust, 5, "Weapon,Ammo,MilitaryGear,Medical", "Base Militar Corvo", 6);
            Block(new Vector3(m.X, mg, m.Z + 18), 14, 10, 4.5f, Mathf.Pi, concrete, rust, 5, "Weapon,Explosive,Rare", "Base Militar Corvo", 4);
            foreach (var (tx, tz) in new[] { (-half + 3, -half + 3), (half - 3, -half + 3), (-half + 3, half - 3), (half - 3, half - 3) })
            {
                var b = new Vector3(m.X + tx, mg, m.Z + tz);
                foreach (var (ox, oz) in new[] { (-1.3f, -1.3f), (1.3f, -1.3f), (-1.3f, 1.3f), (1.3f, 1.3f) })
                    Box(b + new Vector3(ox, 3.5f, oz), new Vector3(0.25f, 7, 0.25f), 0, wood);
                Box(b + new Vector3(0, 7.1f, 0), new Vector3(3.4f, 0.2f, 3.4f), 0, wood);
                Box(b + new Vector3(0, 8.6f, 0), new Vector3(3.6f, 0.15f, 3.6f), 0, rust);
                AddLoot(b + new Vector3(0, 7.3f, 0), 5, "Ammo,Weapon", "Base Militar Corvo");
            }
            Lamp(new Vector3(m.X - 6, mg, m.Z + half + 1), 0);
            Lamp(new Vector3(m.X + 6, mg, m.Z + half + 1), 0);
        }

        // ---- Farms.
        foreach (var (name, seedOff) in new[] { ("Fazenda Boa Terra", 5), ("Sítio Serra Alta", 6), ("Fazenda Três Pinheiros", 7), ("Fazenda Vale Verde", 8) })
        {
            var f = R(name).Center;
            var fg = Height(f.X, f.Z);
            var rng = new Godot.RandomNumberGenerator { Seed = (ulong)(Seed + seedOff) };
            Block(new Vector3(f.X - 12, fg, f.Z), 18, 12, 6.5f, Mathf.Pi / 2, wood, rust, 1, "Food,Tool,BuildingMaterial,Weapon", name, 4, 5f);
            House(new Vector3(f.X + 14, fg, f.Z + 10), 10, 8, Mathf.Pi, rng, 1, "Food,Clothing,Medical,Weapon", name, 2);
            House(new Vector3(f.X + 16, fg, f.Z - 14), 8, 7, 0, rng, 1, "Food,Tool", name, 2);
        }

        // ---- Gas stations.
        foreach (var name in new[] { "Posto Rota 9", "Posto Norte", "Posto Serra" })
            GasStation(R(name).Center, name, asphalt, beige, roofFlat);

        // ---- Zona Contaminada: abandoned labs in green fog.
        {
            var z = R("Zona Contaminada").Center;
            var zg = Height(z.X, z.Z);
            Block(new Vector3(z.X, zg, z.Z), 20, 13, 4.8f, 0.4f, concrete, rust, 4, "Rare,Medical,MilitaryGear", "Zona Contaminada", 5);
            Block(new Vector3(z.X + 32, Height(z.X + 32, z.Z + 20), z.Z + 20), 14, 10, 4f, -0.3f, facade, rust, 4, "Rare,Medical", "Zona Contaminada", 4);
            for (var i = 0; i < 8; i++)
            {
                var a = i / 8f * Mathf.Tau;
                var p = Ground(z.X + Mathf.Cos(a) * 45, z.Z + Mathf.Sin(a) * 45);
                AddLoot(p + Vector3.Up * 0.1f, 4, "Rare,Medical,Ammo", "Zona Contaminada");
            }
            if (_visuals)
            {
                var fog = new FogMaterial { Density = 0.025f, Albedo = new Color(0.55f, 0.65f, 0.25f), Emission = new Color(0.04f, 0.06f, 0.0f) };
                _root.AddChild(new FogVolume { Size = new Vector3(R("Zona Contaminada").Radius * 2, 24, R("Zona Contaminada").Radius * 2), Material = fog, Position = new Vector3(z.X, zg + 8, z.Z), Shape = RenderingServer.FogVolumeShape.Ellipsoid });
            }
        }

        Favela(new Godot.RandomNumberGenerator { Seed = (ulong)Seed + 4100 });
        SafeZone(concrete, rust, roofFlat);
        Wrecks(new Godot.RandomNumberGenerator { Seed = (ulong)Seed + 5200 });

        // ---- Scattered low-tier loot in the wild (camps, ditches, abandoned cars).
        var wild = new Godot.RandomNumberGenerator { Seed = (ulong)Seed + 2 };
        for (var i = 0; i < 1400 * AreaScale; i++)
        {
            var x = wild.RandfRange(-Half + 260, Half - 260);
            var z = wild.RandfRange(-Half + 260, Half - 260);
            if (Height(x, z) < WaterLevel + 0.5f || NearSite(x, z, 0)) continue;
            AddLoot(Ground(x, z) + Vector3.Up * 0.1f, 1, "Food,Tool,Ammo,Clothing,Weapon", "Floresta");
        }
    }

    /// <summary>
    /// Brazilian roadside fuel station: a concrete forecourt under a deep white canopy with a coloured fascia and
    /// lights underneath, two pump islands with kerbs, bollards and twin-hose pumps, a price totem by the road, the
    /// convenience shop behind with the oil rack and the air/water post, bins, a tyre stack and an abandoned car.
    /// </summary>
    void GasStation(Vector3 c0, string name, Material asphalt, Material beige, Material roofFlat)
    {
        var g = Height(c0.X, c0.Z);
        var c = c0 with { Y = g };
        Sights.Add(("posto", c, Vector3.Back));
        var concrete = Tex("brushed_concrete", 4f, new Color(0.7f, 0.7f, 0.68f));
        Box(c + Vector3.Down * 0.44f, new Vector3(44, 1, 32), 0, concrete);
        Block(c, 44, 32, 0);
        var brand = name.Contains("Norte") ? new Color(0.1f, 0.3f, 0.65f) : name.Contains("Serra") ? new Color(0.1f, 0.5f, 0.25f) : new Color(0.75f, 0.1f, 0.08f);
        var brandM = Flat(brand, 0.45f);
        var white = Flat(new Color(0.93f, 0.93f, 0.91f), 0.5f);
        // Canopy over the pumps on four clad columns.
        var cc = c + new Vector3(4, 0, 5);
        var steelM = Flat(new Color(0.62f, 0.63f, 0.64f), 0.3f, 0.9f);
        foreach (var (px, pz) in new[] { (-6f, -3.5f), (6f, -3.5f), (-6f, 3.5f), (6f, 3.5f) })
        {
            Box(cc + new Vector3(px, 2.6f, pz), new Vector3(0.5f, 5.2f, 0.5f), 0, white);
            if (!_visuals) continue;
            // Brand-coloured cladding up to 2.4 m, steel kick plate, concrete guard ring at the foot.
            Box(cc + new Vector3(px, 1.35f, pz), new Vector3(0.56f, 2.1f, 0.56f), 0, brandM, collide: false);
            Box(cc + new Vector3(px, 0.2f, pz), new Vector3(0.58f, 0.4f, 0.58f), 0, steelM, collide: false);
            Box(cc + new Vector3(px, 2.42f, pz), new Vector3(0.58f, 0.04f, 0.58f), 0, steelM, collide: false);
        }
        // Deck: grey ribbed soffit underneath, fascia all round (white band over the brand stripe, steel drip edge).
        var soffit = Flat(new Color(0.78f, 0.79f, 0.8f), 0.55f, 0.2f);
        Box(cc + new Vector3(0, 5.65f, 0), new Vector3(20, 0.9f, 13), 0, _visuals ? soffit : white);
        if (_visuals)
        {
            // Roof deck seen from above: grey membrane inside the fascia, with drains and an access hatch.
            Box(cc + new Vector3(0, 6.105f, 0), new Vector3(19.8f, 0.01f, 12.8f), 0, Flat(new Color(0.46f, 0.47f, 0.46f), 0.85f), collide: false);
            Box(cc + new Vector3(-7, 6.13f, -4), new Vector3(1.0f, 0.06f, 1.0f), 0, Flat(new Color(0.35f, 0.36f, 0.37f), 0.6f, 0.5f), collide: false);
            var seam = Flat(new Color(0.68f, 0.69f, 0.7f), 0.6f);
            for (var sx = -9.0f; sx <= 9.1f; sx += 1.0f)
                Box(cc + new Vector3(sx, 5.195f, 0), new Vector3(0.03f, 0.01f, 12.8f), 0, seam, collide: false);
            foreach (var sz in new[] { -1f, 1f })
            {
                Box(cc + new Vector3(0, 5.5f, sz * 6.53f), new Vector3(20.1f, 0.6f, 0.06f), 0, brandM, collide: false);
                Box(cc + new Vector3(0, 5.95f, sz * 6.53f), new Vector3(20.1f, 0.3f, 0.06f), 0, white, collide: false);
                Box(cc + new Vector3(0, 6.12f, sz * 6.56f), new Vector3(20.2f, 0.05f, 0.08f), 0, steelM, collide: false);
                Box(cc + new Vector3(0, 5.19f, sz * 6.56f), new Vector3(20.2f, 0.03f, 0.08f), 0, steelM, collide: false);
            }
            foreach (var sx in new[] { -1f, 1f })
            {
                Box(cc + new Vector3(sx * 10.03f, 5.5f, 0), new Vector3(0.06f, 0.6f, 13.1f), 0, brandM, collide: false);
                Box(cc + new Vector3(sx * 10.03f, 5.95f, 0), new Vector3(0.06f, 0.3f, 13.1f), 0, white, collide: false);
                Box(cc + new Vector3(sx * 10.06f, 6.12f, 0), new Vector3(0.08f, 0.05f, 13.2f), 0, steelM, collide: false);
            }
            // Recessed LED floodlights in the soffit (dead panels in a dark housing).
            var lit = Flat(new Color(0.55f, 0.55f, 0.5f), 0.6f);   // dead: no power for years
            var housing = Flat(new Color(0.25f, 0.26f, 0.27f), 0.5f, 0.6f);
            for (var lx = -7.5f; lx <= 7.6f; lx += 2.5f)
                foreach (var lz in new[] { -4.2f, -1.4f, 1.4f, 4.2f })
                {
                    Box(cc + new Vector3(lx, 5.185f, lz), new Vector3(0.7f, 0.03f, 0.7f), 0, housing, collide: false);
                    Box(cc + new Vector3(lx, 5.17f, lz), new Vector3(0.56f, 0.01f, 0.56f), 0, lit, collide: false);
                }
            Sign(new Transform3D(Basis.Identity, cc + new Vector3(0, 5.5f, 6.6f)), name.ToUpperInvariant(), brand.Darkened(0.2f), 9f);
            // Rain streaks down the fascia.
            var streak = Flat(new Color(0.3f, 0.3f, 0.3f, 1), 0.9f);
            var sr = VisualRng(cc);
            for (var n = 0; n < 10; n++)
            {
                var sx = sr.RandfRange(-9.5f, 9.5f);
                foreach (var sz in new[] { -1f, 1f })
                    Box(cc + new Vector3(sx, 5.62f, sz * 6.565f), new Vector3(sr.RandfRange(0.05f, 0.18f), sr.RandfRange(0.3f, 0.8f), 0.01f), 0, streak, collide: false);
            }
            // Forecourt: expansion joints every 4 m, oil stains where cars stood, painted island kerbs.
            var joint = Flat(new Color(0.22f, 0.22f, 0.21f), 0.9f);
            for (var jx = -20f; jx <= 20.1f; jx += 4f)
                Box(c + new Vector3(jx, 0.065f, 0), new Vector3(0.04f, 0.01f, 31.8f), 0, joint, collide: false);
            for (var jz = -14f; jz <= 14.1f; jz += 4f)
                Box(c + new Vector3(0, 0.065f, jz), new Vector3(43.8f, 0.01f, 0.04f), 0, joint, collide: false);
            foreach (var px in new[] { -3.2f, 3.2f })
                foreach (var lane in new[] { -1.9f, 1.9f })
                    foreach (var pz in new[] { -1.5f, 1.5f })
                        if (sr.Randf() < 0.8f)
                            Instance(Fixtures.OilStain(sr.RandiRange(0, 99)), new Transform3D(new Basis(Vector3.Up, sr.RandfRange(-0.4f, 0.4f)), cc + new Vector3(px + lane, 0.06f, pz + sr.RandfRange(-0.5f, 0.5f))), 90);
        }
        // Pump islands: raised kerb with hazard paint, two dispensers (displays towards the lanes), bollards, bin kit.
        foreach (var px in new[] { -3.2f, 3.2f })
        {
            var ic = cc + new Vector3(px, 0, 0);
            Box(ic + Vector3.Up * 0.12f, new Vector3(1.3f, 0.24f, 6.5f), 0, Plinth);
            foreach (var pz in new[] { -1.5f, 1.5f })
            {
                AddExplosive("pump", new Transform3D(new Basis(Vector3.Up, Mathf.Pi / 2), ic + new Vector3(0, 0.24f, pz)), brand);
                Collider(SharedBox(new Vector3(0.62f, 2.3f, 1.15f)), new Transform3D(Basis.Identity, ic + new Vector3(0, 1.39f, pz)));
            }
            if (_visuals)
            {
                var hazard = Flat(new Color(0.9f, 0.72f, 0.1f), 0.6f);
                var black = Flat(new Color(0.06f, 0.06f, 0.06f), 0.7f);
                foreach (var sx in new[] { -1f, 1f })
                    for (var n = 0; n < 13; n++)
                        Box(ic + new Vector3(sx * 0.652f, 0.12f, -3.0f + n * 0.5f), new Vector3(0.01f, 0.24f, 0.5f), 0, n % 2 == 0 ? hazard : black, collide: false);
                foreach (var bz in new[] { -3.0f, 3.0f })
                    Instance(Fixtures.Bollard, new Transform3D(Basis.Identity, ic + new Vector3(0, 0.24f, bz)), 120);
                Instance(Fixtures.PumpIslandKit, new Transform3D(new Basis(Vector3.Up, Mathf.Pi / 2), ic + new Vector3(0, 0.24f, 0)), 100);
            }
        }
        // Convenience shop at the back of the forecourt.
        Block(c + new Vector3(-12, 0, -9), 14, 9, 3.8f, 0, beige, roofFlat, 2, "VehiclePart,Food,Tool", name, 4, 3.2f, fit: "CONVENIÊNCIA",
            sign: "CONVENIÊNCIA", signColor: brand.Darkened(0.15f));
        if (_visuals)
        {
            // Shop front: gas cylinders in a steel cage, an ice chest and a newspaper/charcoal rack by the door.
            var front = c + new Vector3(-12, 0, -9 + 4.5f + 0.9f);
            var cage = Flat(new Color(0.3f, 0.32f, 0.33f), 0.5f, 0.7f);
            var gc = front + new Vector3(-5.2f, 0, 0.2f);
            Box(gc + new Vector3(0, 0.75f, 0), new Vector3(1.6f, 0.04f, 0.7f), 0, cage, collide: false);
            Box(gc + new Vector3(0, 1.5f, 0), new Vector3(1.6f, 0.04f, 0.7f), 0, cage, collide: false);
            for (var gx = -0.78f; gx <= 0.79f; gx += 0.13f)
                Box(gc + new Vector3(gx, 0.75f, 0.35f), new Vector3(0.015f, 1.5f, 0.015f), 0, cage, collide: false);
            for (var n = 0; n < 4; n++)
                Instance(Fixtures.GasCylinder(new Color(0.15f, 0.35f, 0.65f)), new Transform3D(Basis.Identity, gc + new Vector3(-0.55f + n * 0.37f, 0.02f, 0)), 80);
            var ice = front + new Vector3(4.6f, 0, 0.1f);
            Box(ice + new Vector3(0, 0.5f, 0), new Vector3(1.4f, 1.0f, 0.75f), 0, Flat(new Color(0.9f, 0.92f, 0.94f), 0.35f), collide: false);
            Box(ice + new Vector3(0, 0.62f, 0.38f), new Vector3(1.2f, 0.32f, 0.01f), 0, Flat(new Color(0.2f, 0.45f, 0.75f), 0.4f), collide: false);
        }
        {
            // Solid on the server too (same colliders everywhere).
            var front = c + new Vector3(-12, 0, -9 + 4.5f + 0.9f);
            Collider(SharedBox(new Vector3(1.6f, 1.5f, 0.7f)), new Transform3D(Basis.Identity, front + new Vector3(-5.2f, 0.75f, 0.2f)));
            Collider(SharedBox(new Vector3(1.4f, 1.0f, 0.75f)), new Transform3D(Basis.Identity, front + new Vector3(4.6f, 0.5f, 0.1f)));
        }
        // Price totem by the road.
        var tp = c + new Vector3(19, 0, 13);
        Box(tp + Vector3.Up * 3.5f, new Vector3(0.5f, 7f, 0.5f), 0, Flat(new Color(0.3f, 0.3f, 0.32f), 0.5f, 0.5f));
        if (_visuals)
        {
            Box(tp + Vector3.Up * 6.2f, new Vector3(2.4f, 3.6f, 0.4f), 0, white, collide: false);
            Box(tp + new Vector3(0, 7.6f, 0.21f), new Vector3(2.4f, 0.8f, 0.02f), 0, brandM, collide: false);
            var prices = new[] { "GASOLINA  6,29", "ETANOL    4,19", "DIESEL S10  5,99" };
            for (var i = 0; i < prices.Length; i++)
                foreach (var side in new[] { 1f, -1f })
                    _root.AddChild(new Label3D
                    {
                        Text = prices[i], FontSize = 48, PixelSize = 0.0062f, Modulate = new Color(0.1f, 0.1f, 0.1f), OutlineSize = 0, Shaded = true,
                        DoubleSided = false, VisibilityRangeEnd = 120,
                        Transform = new Transform3D(new Basis(Vector3.Up, side > 0 ? 0 : Mathf.Pi), tp + new Vector3(0, 6.9f - i * 0.8f, side * 0.21f)),
                    });
        }
        // Air and water post, oil rack, bins, tyres, an abandoned car with its doors left open.
        if (_visuals)
        {
            Box(c + new Vector3(-3, 0.6f, -12.5f), new Vector3(0.4f, 1.2f, 0.3f), 0, brandM, collide: false);
            Instance(Fixtures.WallShelf(new Color(0.75f, 0.75f, 0.78f), true, 3), new Transform3D(Basis.Identity, c + new Vector3(-6, 0, -13.2f)), 120);
            var tyre = AssetLib.Meshes(P("old_tyre"));
            if (tyre.Count > 0)
                for (var i = 0; i < 4; i++)
                    Instance(tyre[0], new Transform3D(Basis.Identity, c + new Vector3(-19.5f, 0.12f + i * 0.22f, -2)), 120);
        }
        Lamp(c + new Vector3(-20, 0, 14), 0);
        Lamp(c + new Vector3(20, 0, -14), Mathf.Pi);
        Wreck(c + new Vector3(12, 0, -10), 0.4f, 1, name);
    }

    /// <summary>Corrugated steel sheet cladding: vertical ribs, shaded so they read in any light, some streaking.</summary>
    static Material Corrugated(Color paint)
    {
        const int n = 256;
        var img = Image.CreateEmpty(n, n, false, Image.Format.Rgb8);
        var rng = new Godot.RandomNumberGenerator { Seed = (ulong)paint.ToRgba32() };
        var streak = new float[n];
        for (var x = 0; x < n; x++) streak[x] = rng.RandfRange(-0.05f, 0.05f);
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                var rib = 0.5f + 0.5f * Mathf.Cos(x / (float)n * Mathf.Tau * 16);
                var c = paint.Darkened(0.28f * (1 - rib)).Lightened(0.06f * rib);
                c = c.Darkened(Mathf.Max(0, streak[x] + 0.06f * y / n));
                img.SetPixel(x, y, c);
            }
        img.GenerateMipmaps();
        return new StandardMaterial3D
        {
            AlbedoTexture = ImageTexture.CreateFromImage(img), Roughness = 0.5f, Metallic = 0.35f, Uv1Triplanar = true, Uv1WorldTriplanar = true,
            Uv1Scale = new Vector3(0.2f, 0.2f, 0.2f), TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
        };
    }

    /// <summary>Factory shed: a Block body clad in corrugated sheet over a concrete base, a gabled steel roof with
    /// translucent skylight strips, roller doors on the front and a loading dock.</summary>
    void Shed(Vector3 pos, float w, float d, float h, float yaw, Material clad, Material roofM, int tier, string categories, string region, int loot)
    {
        var basis = new Basis(Vector3.Up, yaw);
        Transform3D X(float lx, float ly, float lz) => new(basis, pos + basis * new Vector3(lx, ly, lz));
        Block(pos, w, d, h, yaw, clad, roofM, tier, categories, region, loot, 6f);
        var top = 0.35f + h + 0.3f;
        const float pitch = 0.18f;
        var half = w / 2 + 0.5f;
        var slope = half / Mathf.Cos(pitch);
        var rise = half * Mathf.Tan(pitch);
        foreach (var dir in new[] { 1f, -1f })
            BoxT(new Transform3D(basis * new Basis(Vector3.Back, -dir * pitch), pos + basis * new Vector3(dir * half / 2, top + rise / 2, 0)), new Vector3(slope, 0.15f, d + 0.8f), roofM, collide: false);
        if (!_visuals) return;
        foreach (var z in new[] { -d / 2, d / 2 })
        {
            _batch.Triangle(clad, pos + basis * new Vector3(-w / 2, top - 0.05f, z), pos + basis * new Vector3(w / 2, top - 0.05f, z), pos + basis * new Vector3(0, top + rise, z));
            _batch.Triangle(clad, pos + basis * new Vector3(w / 2, top - 0.05f, z), pos + basis * new Vector3(-w / 2, top - 0.05f, z), pos + basis * new Vector3(0, top + rise, z));
        }
        var sky = new StandardMaterial3D { AlbedoColor = new Color(0.85f, 0.88f, 0.82f, 0.8f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, Roughness = 0.3f };
        foreach (var dir in new[] { 1f, -1f })
            for (var z = -d / 2 + 4; z < d / 2 - 3; z += 8)
                BoxT(new Transform3D(basis * new Basis(Vector3.Back, -dir * pitch), pos + basis * new Vector3(dir * half / 2, top + rise / 2 + 0.09f, z)), new Vector3(slope * 0.5f, 0.02f, 1.6f), sky, collide: false);
        // Concrete base course and roller doors along the front.
        var baseM = Tex("brushed_concrete", 2f, new Color(0.6f, 0.6f, 0.58f));
        foreach (var z in new[] { -d / 2 - 0.06f, d / 2 + 0.06f })
            BoxT(X(0, 0.35f + 0.9f, z), new Vector3(w, 1.8f, 0.1f), baseM, collide: false);
        foreach (var x in new[] { -w / 2 - 0.06f, w / 2 + 0.06f })
            BoxT(X(x, 0.35f + 0.9f, 0), new Vector3(0.1f, 1.8f, d), baseM, collide: false);
        var doorPaint = Flat(new Color(0.62f, 0.64f, 0.66f), 0.5f, 0.5f);
        for (var x = -w / 2 + 6; x < w / 2 - 5; x += 12)
        {
            if (Mathf.Abs(x) < 3) continue;
            BoxT(X(x, 0.35f + 2.4f, d / 2 + 0.12f), new Vector3(4.2f, 4.8f, 0.08f), doorPaint, collide: false);
            for (var y = 0.5f; y < 4.8f; y += 0.25f) BoxT(X(x, 0.35f + y, d / 2 + 0.17f), new Vector3(4.2f, 0.03f, 0.02f), Flat(new Color(0.45f, 0.46f, 0.48f), 0.5f, 0.5f), collide: false);
            BoxT(X(x, 0.35f + 5.0f, d / 2 + 0.25f), new Vector3(4.6f, 0.4f, 0.4f), doorPaint, collide: false);
        }
        // Loading dock along one side.
        BoxT(X(w / 2 + 1.8f, 0.6f, 0), new Vector3(3.4f, 1.2f, d * 0.6f), baseM);
    }

    /// <summary>
    /// Industrial estate: an asphalt service road through a fenced plot with a gatehouse, three factory sheds and a
    /// warehouse on their own concrete yards (grass and gravel between, not one paved square), stacked shipping
    /// containers, parked box trucks, pallets and crates, a brick chimney and a water tower.
    /// </summary>
    void IndustrialDistrict(Vector3 c0, Material asphalt, Material concrete, Material roofM, Material rust)
    {
        var g = Height(c0.X, c0.Z);
        var c = c0 with { Y = g };
        Sights.Add(("industrial", c, Vector3.Back));
        Block(c, 190, 160, 0);
        // Service road through the middle (E–W) and a spur to each yard.
        Box(c + Vector3.Down * 0.45f, new Vector3(190, 1, 10), 0, asphalt);
        var yard = Tex("brushed_concrete", 4f, new Color(0.68f, 0.67f, 0.64f));
        var gravel = Tex("rocky_terrain_02", 1.2f, new Color(0.7f, 0.68f, 0.64f));
        var clads = new[] { Corrugated(new Color(0.72f, 0.74f, 0.76f)), Corrugated(new Color(0.55f, 0.62f, 0.7f)), Corrugated(new Color(0.78f, 0.72f, 0.6f)), Corrugated(new Color(0.6f, 0.66f, 0.58f)) };
        var roofSheet = Corrugated(new Color(0.6f, 0.6f, 0.6f));
        var sheds = new (float X, float Z, float W, float D, float H, float Yaw, string Cat, int Loot)[]
        {
            (-55, -38, 46, 26, 9, 0, "Tool,BuildingMaterial,VehiclePart", 7),
            (25, -40, 36, 24, 8, 0, "Tool,VehiclePart,Explosive", 6),
            (-30, 42, 56, 24, 10, Mathf.Pi, "BuildingMaterial,Tool,Rare", 7),
            (40, 40, 30, 20, 7, Mathf.Pi, "Food,Tool,Clothing,VehiclePart", 6),
        };
        for (var i = 0; i < sheds.Length; i++)
        {
            var sd = sheds[i];
            var at = c + new Vector3(sd.X, 0, sd.Z);
            var front = sd.Yaw == 0 ? 1f : -1f;
            // Its own yard between the building and the road, gravel round the back.
            var yardD = Mathf.Abs(sd.Z) - sd.D / 2 - 5;
            Box(c + new Vector3(sd.X, -0.45f + 0.02f, sd.Z + front * (sd.D / 2 + yardD / 2)), new Vector3(sd.W + 8, 1, yardD + 0.5f), 0, yard);
            Box(at + new Vector3(0, -0.46f + 0.01f, -front * 4), new Vector3(sd.W + 10, 1, sd.D + 6), 0, gravel, collide: false);
            Shed(at, sd.W, sd.D, sd.H, sd.Yaw, clads[i], roofSheet, 3, sd.Cat, "Distrito Industrial", sd.Loot);
        }
        // Gatehouse and barrier at the west entrance, fence round the plot.
        var gate = c + new Vector3(-92, 0, 8);
        Block(gate, 4, 3.5f, 3.0f, Mathf.Pi / 2, Tex("plastered_wall", 2f, new Color(0.85f, 0.84f, 0.8f)), roofM, 2, "Food,Tool", "Distrito Industrial", 1);
        if (_visuals)
        {
            Box(gate + new Vector3(3, 1.0f, -5.5f), new Vector3(0.3f, 1.0f, 0.3f), 0, Flat(new Color(0.9f, 0.75f, 0.1f)), collide: false);
            Box(gate + new Vector3(3, 1.45f, -1.5f), new Vector3(0.12f, 0.12f, 8.0f), 0, Flat(new Color(0.85f, 0.2f, 0.15f)), collide: false);
        }
        var fencePost = Flat(new Color(0.45f, 0.46f, 0.47f), 0.5f, 0.6f);
        var mesh = new StandardMaterial3D { AlbedoColor = new Color(0.55f, 0.56f, 0.57f, 0.35f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, Metallic = 0.6f, Roughness = 0.5f };
        foreach (var (ax, az, bx, bz) in new[] { (-95f, -80f, 95f, -80f), (-95f, 80f, 95f, 80f), (95f, -80f, 95f, 80f), (-95f, -80f, -95f, -2f), (-95f, 14f, -95f, 80f) })
        {
            var len = new Vector2(bx - ax, bz - az).Length();
            var dir = new Vector2(bx - ax, bz - az) / len;
            var yaw = Mathf.Atan2(dir.X, dir.Y);
            for (var s2 = 0f; s2 < len; s2 += 3f)
            {
                var p = new Vector2(ax, az) + dir * (s2 + 1.5f);
                var gy = Height(c.X + p.X, c.Z + p.Y);
                var xf = new Transform3D(new Basis(Vector3.Up, yaw), new Vector3(c.X + p.X, gy + 1.1f, c.Z + p.Y));
                if (_visuals)
                {
                    BoxT(xf, new Vector3(0.02f, 2.2f, 3f), mesh, collide: false);
                    BoxT(xf * new Transform3D(Basis.Identity, new Vector3(0, 0, -1.5f)), new Vector3(0.07f, 2.4f, 0.07f), fencePost, collide: false);
                }
                Collider(SharedBox(new Vector3(0.1f, 2.2f, 3f)), xf);
            }
        }
        // Shipping containers (some stacked two high), box trucks at the docks, pallets of crates.
        var rng = new Godot.RandomNumberGenerator { Seed = (ulong)(Seed + 777) };
        var colours = new[] { new Color(0.6f, 0.15f, 0.1f), new Color(0.12f, 0.3f, 0.55f), new Color(0.2f, 0.45f, 0.25f), new Color(0.75f, 0.55f, 0.15f), new Color(0.5f, 0.5f, 0.52f) };
        for (var i = 0; i < 9; i++)
        {
            var at = c + new Vector3(68 + (i % 3) * 3.0f, 0, -70 + (i / 3) * 7f);
            var high = i % 4 == 1 ? 2 : 1;
            for (var k = 0; k < high; k++)
            {
                var xf = new Transform3D(new Basis(Vector3.Up, Mathf.Pi / 2 + rng.RandfRange(-0.03f, 0.03f)), Ground(at.X, at.Z) + Vector3.Up * (k * 2.6f));
                if (_visuals) Instance(Fixtures.ShipContainer(colours[(i + k) % colours.Length]), xf, 500);
                Collider(SharedBox(new Vector3(2.45f, 2.6f, 6.1f)), xf * new Transform3D(Basis.Identity, Vector3.Up * 1.3f));
            }
            AddLoot(Ground(at.X - 1.6f, at.Z) + Vector3.Up * 0.1f, 3, "Tool,BuildingMaterial,VehiclePart,Weapon", "Distrito Industrial");
        }
        foreach (var (tx, tz, ty) in new[] { (-28f, -18f, 0f), (-10f, -18f, 0.1f), (8f, 20f, Mathf.Pi), (55f, 22f, Mathf.Pi - 0.1f) })
        {
            var xf = new Transform3D(new Basis(Vector3.Up, ty), Ground(c.X + tx, c.Z + tz));
            if (_visuals) Instance(Fixtures.BoxTruck((int)(tx + tz)), xf, 500);
            Collider(SharedBox(new Vector3(2.4f, 3.2f, 7.5f)), xf * new Transform3D(Basis.Identity, Vector3.Up * 1.6f));
            AddLoot(xf * new Vector3(1.7f, 0.1f, -1.5f), 3, "VehiclePart,Tool,Food", "Distrito Industrial");
        }
        if (_visuals)
        {
            var crates = AssetLib.Meshes(P("wooden_crate_01"));
            if (crates.Count > 0)
                for (var i = 0; i < 14; i++)
                {
                    var p = c + new Vector3(rng.RandfRange(-70, 60), 0, (i % 2 == 0 ? -1 : 1) * rng.RandfRange(8, 12));
                    Instance(crates[0], new Transform3D(new Basis(Vector3.Up, rng.Randf() * 3), Ground(p.X, p.Z)), 150);
                }
        }
        // Brick chimney and a water tower.
        var ch = c + new Vector3(-82, 0, -55);
        Box(ch + Vector3.Up * 14, new Vector3(2.6f, 28, 2.6f), 0, Tex("brick_4", 2f, new Color(0.75f, 0.55f, 0.45f)));
        if (_visuals) Box(ch + Vector3.Up * 28.3f, new Vector3(3.0f, 0.6f, 3.0f), 0, Flat(new Color(0.2f, 0.2f, 0.2f)), collide: false);
        var wt = c + new Vector3(82, 0, 60);
        foreach (var (lx, lz) in new[] { (-1.8f, -1.8f), (1.8f, -1.8f), (-1.8f, 1.8f), (1.8f, 1.8f) })
            Box(wt + new Vector3(lx, 7, lz), new Vector3(0.3f, 14, 0.3f), 0, fencePost);
        if (_visuals) Instance(Fixtures.WaterTank, new Transform3D(Basis.Identity, wt + Vector3.Up * 14), 700);
        BlackMarket(c + new Vector3(62, 0, 42 + 20), rust, roofM);
        Lamp(c + new Vector3(-40, 0, 6), 0);
        Lamp(c + new Vector3(0, 0, -6), Mathf.Pi);
        Lamp(c + new Vector3(40, 0, 6), 0);
    }

    /// <summary>Abandoned car (or a crashed helicopter) with loot beside it; solid.</summary>
    void Wreck(Vector3 at, float yaw, int tier, string region, bool heli = false)
    {
        var p = Ground(at.X, at.Z);
        var basis = new Basis(Vector3.Up, yaw);
        if (heli)
        {
            if (_visuals)
            {
                Instance(Fixtures.WreckHeli, new Transform3D(basis, p), 500);
                // The real airframe, dusty and dull, rolled onto its side with the nose dug in.
                var roll = new Transform3D(basis, p + Vector3.Up * 0.82f) * new Transform3D(new Basis(Vector3.Forward, 1.32f) * new Basis(Vector3.Right, 0.06f), Vector3.Zero)
                    * new Transform3D(Basis.Identity, Vector3.Down * 1.2f);
                Instance(VehicleModels.WreckBody("Helicopter", new Color(0.27f, 0.31f, 0.22f)), roll, 500);
            }
            Collider(SharedBox(new Vector3(2.4f, 2.4f, 6f)), new Transform3D(basis, p + Vector3.Up * 1.2f));
            Sights.Add(("heli", p, basis.Z));
            for (var i = 0; i < 3; i++)
                AddLoot(p + basis * new Vector3(i == 1 ? 0 : (i == 0 ? -2.6f : 2.6f), 0.1f, i * 1.5f - 1.5f), Math.Max(4, tier), "Weapon,Ammo,MilitaryGear,Medical,Rare", region);
            return;
        }
        if (_visuals)
        {
            // The road car models, faded and dusty, on flat tyres; now and then one wheel is gone and that corner
            // rests on the hub.
            var seed = Math.Abs((int)(p.X * 13 + p.Z * 7));
            var type = seed % 3 == 0 ? "Pickup4x4" : "Sedan";
            var paints = new[] { new Color(0.42f, 0.13f, 0.11f), new Color(0.2f, 0.27f, 0.36f), new Color(0.62f, 0.62f, 0.6f), new Color(0.27f, 0.31f, 0.22f), new Color(0.12f, 0.12f, 0.12f), new Color(0.55f, 0.5f, 0.4f) };
            var paint = paints[seed / 3 % paints.Length].Lerp(new Color(0.48f, 0.44f, 0.38f), 0.35f);
            var l = VehicleModels.Layouts[type];
            const float flat = 0.07f;
            var missing = seed % 5 == 0 ? (seed / 5) % 4 : -1;
            var tilt = missing < 0 ? Basis.Identity : new Basis(Vector3.Forward, (missing % 2 == 0 ? 1 : -1) * 0.035f) * new Basis(Vector3.Right, (missing < 2 ? 1 : -1) * 0.03f);
            var bodyT = new Transform3D(basis * tilt, p + Vector3.Down * flat);
            Sights.Add(("carro", p, basis.X));
            Instance(VehicleModels.WreckBody(type, paint), bodyT, 400);
            var corners = new[] { (l.Track, l.FrontAxleZ), (-l.Track, l.FrontAxleZ), (l.Track, l.RearAxleZ), (-l.Track, l.RearAxleZ) };
            for (var i = 0; i < 4; i++)
            {
                if (i == missing) continue;
                var (x, z) = corners[i];
                Instance(VehicleModels.Wheel(type, x < 0), bodyT * new Transform3D(Basis.Identity, new Vector3(x, l.WheelRadius, z)), 250);
            }
        }
        Collider(SharedBox(new Vector3(1.75f, 1.4f, 4.1f)), new Transform3D(basis, p + Vector3.Up * 0.7f));
        AddLoot(p + basis * new Vector3(1.4f, 0.1f, 0.3f), tier, "VehiclePart,Tool,Food,Ammo,Weapon,Clothing", region);
    }

    /// <summary>
    /// What a collapse leaves behind: cars abandoned along the roads and in town streets (some nose to nose as a
    /// roadblock with concrete barriers), and helicopters that came down near the cities, each with loot.
    /// </summary>
    void Wrecks(Godot.RandomNumberGenerator rng)
    {
        // Along the roads between towns.
        foreach (var (a, b, width) in _roads)
        {
            var len = a.DistanceTo(b);
            var dir = (b - a).Normalized();
            var perp = new Vector2(-dir.Y, dir.X);
            for (var s = rng.RandfRange(80, 260); s < len - 60; s += rng.RandfRange(160, 420))
            {
                var p = a + dir * s;
                if (NearSite(p.X, p.Y, 20) || Height(p.X, p.Y) < WaterLevel + 0.5f) continue;
                var side = rng.Randf() < 0.5f ? -1f : 1f;
                var q = p + perp * side * (width / 2 + rng.RandfRange(0.5f, 2.5f));
                Wreck(new Vector3(q.X, 0, q.Y), Mathf.Atan2(dir.X, dir.Y) + rng.RandfRange(-0.5f, 0.5f) + (rng.Randf() < 0.5f ? Mathf.Pi : 0), 1, "Estrada");
            }
        }
        // In town: a few cars left in the streets, sometimes a roadblock across one.
        foreach (var t in Towns)
        {
            var c = new Vector2(t.X, t.Z);
            var mine = _streets.Where(st => st.A.DistanceTo(c) < t.R + 10 && st.B.DistanceTo(c) < t.R + 10 && st.Width > 6).ToList();
            if (mine.Count == 0) continue;
            for (var i = 0; i < (t.City ? 7 : 4); i++)
            {
                var (sa, sb, w) = mine[rng.RandiRange(0, mine.Count - 1)];
                var dir = (sb - sa).Normalized();
                var p = sa.Lerp(sb, rng.RandfRange(0.1f, 0.9f)) + new Vector2(-dir.Y, dir.X) * rng.RandfRange(-2.2f, 2.2f);
                if (p.DistanceTo(c) < 40) continue;
                Wreck(new Vector3(p.X, 0, p.Y), Mathf.Atan2(dir.X, dir.Y) + rng.RandfRange(-0.4f, 0.4f), t.Tier, t.Name);
            }
            if (t.City && mine.Count > 2)
            {
                // Roadblock: two cars and a line of concrete barriers across the street.
                var (sa, sb, w) = mine[rng.RandiRange(0, mine.Count - 1)];
                var dir = (sb - sa).Normalized();
                var perp = new Vector2(-dir.Y, dir.X);
                var p = sa.Lerp(sb, 0.5f);
                Wreck(new Vector3(p.X + perp.X * 2.5f, 0, p.Y + perp.Y * 2.5f), Mathf.Atan2(perp.X, perp.Y) + 0.2f, t.Tier, t.Name);
                Wreck(new Vector3(p.X - perp.X * 2.5f, 0, p.Y - perp.Y * 2.5f), Mathf.Atan2(perp.X, perp.Y) - 0.3f, t.Tier, t.Name);
                var barrier = _visuals ? AssetLib.Meshes(P("concrete_road_barrier")) : [];
                for (var k = -2; k <= 2; k++)
                {
                    var bp = p + dir * 4f + perp * (k * 2.1f);
                    var xf = new Transform3D(new Basis(Vector3.Up, Mathf.Atan2(perp.X, perp.Y) + Mathf.Pi / 2), Ground(bp.X, bp.Y));
                    if (barrier.Count > 0) Instance(barrier[0], xf, 220);
                    Collider(SharedBox(new Vector3(2f, 1f, 0.6f)), xf * new Transform3D(Basis.Identity, Vector3.Up * 0.5f));
                }
            }
        }
        // Helicopters down near the cities (and two out in the wild).
        var spots = Towns.Where(t => t.City).Select(t => new Vector2(t.X, t.Z)).ToList();
        spots.Add(new Vector2(-1300, 1900));
        spots.Add(new Vector2(1500, 2000));
        foreach (var s in spots)
            for (var tries = 0; tries < 30; tries++)
            {
                var a = rng.RandfRange(0, Mathf.Tau);
                var r = rng.RandfRange(260, 420);
                var p = s + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r;
                if (!GroundFree(p.X, p.Y) || NearSite(p.X, p.Y, 30) || RoadDistance(p.X, p.Y) < 20) continue;
                Wreck(new Vector3(p.X, 0, p.Y), rng.RandfRange(0, Mathf.Tau), 4, "Destroços", heli: true);
                Block(new Vector3(p.X, 0, p.Y), 10, 12, 0);
                break;
            }
    }

    // -----------------------------------------------------------------------
    // Favela and safe zone
    // -----------------------------------------------------------------------

    static readonly Color[] FavelaPaint =
    [
        // Sun-faded, dusty paint: the colours people pick, after years of sun and rain.
        new(0.78f, 0.58f, 0.56f), new(0.86f, 0.77f, 0.52f), new(0.52f, 0.68f, 0.68f), new(0.62f, 0.7f, 0.54f),
        new(0.86f, 0.84f, 0.78f), new(0.84f, 0.64f, 0.46f), new(0.66f, 0.6f, 0.7f), new(0.55f, 0.63f, 0.74f),
        new(0.86f, 0.72f, 0.64f), new(0.5f, 0.62f, 0.52f), new(0.8f, 0.8f, 0.74f), new(0.74f, 0.7f, 0.62f),
    ];

    /// <summary>
    /// Self-built houses packed on the hillside along narrow alleys: exposed brick (often only the ground floor
    /// plastered and painted), one to three storeys on concrete slabs, flat roofs with rebar left for the next floor,
    /// blue water tanks and corrugated sheets. Each floor is a room with a door and real window openings.
    /// </summary>
    void Favela(Godot.RandomNumberGenerator rng)
    {
        var (name, fx, fz, fr) = FavelaSpec;
        var brick = Tex("brick_4", 1.6f);
        var rawBrick = Tex("brick_4", 1.6f, new Color(0.86f, 0.74f, 0.66f));
        var slab = Tex("brushed_concrete", 2f, new Color(0.86f, 0.85f, 0.81f));
        var frame = Tex("brushed_concrete", 1.5f, new Color(0.58f, 0.57f, 0.55f));
        var render = Tex("plastered_wall", 2.2f, new Color(0.62f, 0.61f, 0.58f));   // grey cement render (chapisco)
        var path = Tex("brushed_concrete", 3f, new Color(0.55f, 0.53f, 0.5f));
        var tank = new StandardMaterial3D { AlbedoColor = new Color(0.14f, 0.33f, 0.62f), Roughness = 0.45f };
        var rebar = new StandardMaterial3D { AlbedoColor = new Color(0.26f, 0.17f, 0.12f), Roughness = 0.7f, Metallic = 0.4f };
        var sheet = Tex("rusty_metal_02", 2.5f, new Color(0.7f, 0.68f, 0.64f), 0.4f);
        var grille = new StandardMaterial3D { AlbedoColor = new Color(0.12f, 0.12f, 0.12f), Roughness = 0.5f, Metallic = 0.6f };
        var inner = Tex("plastered_wall", 2.4f, new Color(0.82f, 0.8f, 0.76f));
        Material[] cloth =
        [
            new StandardMaterial3D { AlbedoColor = new Color(0.75f, 0.2f, 0.2f), Roughness = 0.95f },
            new StandardMaterial3D { AlbedoColor = new Color(0.2f, 0.35f, 0.7f), Roughness = 0.95f },
            new StandardMaterial3D { AlbedoColor = new Color(0.9f, 0.88f, 0.8f), Roughness = 0.95f },
            new StandardMaterial3D { AlbedoColor = new Color(0.85f, 0.7f, 0.2f), Roughness = 0.95f },
        ];
        const float lot = 6.2f, t = 0.2f, storey = 2.75f;

        // Winding alleys (becos and stairways): one spine across the hill and branches climbing it. Houses are packed
        // wall to wall in between, fronts opening onto the nearest alley.
        float Alley(float lx, float lz)
        {
            var dist = Mathf.Abs(lz - 7f * Mathf.Sin(lx / 21f) - 4f);
            var i = 0;
            foreach (var ax in new[] { -58f, -24f, 8f, 41f, 70f })
            {
                dist = Mathf.Min(dist, Mathf.Abs(lx - ax - 6f * Mathf.Sin(lz / 15f + i * 1.7f)));
                i++;
            }
            // A ring path half way out, and short dead ends.
            dist = Mathf.Min(dist, Mathf.Abs(new Vector2(lx, lz).Length() - fr * 0.62f));
            return dist;
        }
        var houses = 0;
        var anchors = new List<Vector3>();   // where each house takes its power from the street (front, under the roof)
        for (var gx = -fr; gx <= fr; gx += lot)
        for (var gz = -fr; gz <= fr; gz += lot)
        {
            // Houses stand wall to wall on the lot grid (only a hand-width between neighbours).
            var x = fx + gx + rng.RandfRange(-0.04f, 0.04f);
            var z = fz + gz + rng.RandfRange(-0.04f, 0.04f);
            if (new Vector2(gx, gz).Length() > fr - 3) continue;
            if (RoadDistance(x, z) < 7.5f) continue;
            var alley = Alley(gx, gz);
            if (alley < 3.6f || rng.Randf() < 0.012f)
            {
                if (alley < 3.6f)
                {
                    FavelaAlleys.Add(Ground(x, z));
                    Block(new Vector3(x, 0, z), lot - 1.2f, lot - 1.2f, 0);   // bare concrete: no grass or bushes in the beco
                }
                // Alley ground: a concrete path laid on the slope (no grass), stepping down the hill.
                if (_visuals && alley < 3.6f)
                {
                    var hx = Height(x + 1, z) - Height(x - 1, z);
                    var hz = Height(x, z + 1) - Height(x, z - 1);
                    var n = new Vector3(-hx / 2, 1, -hz / 2).Normalized();
                    var tiltAxis = Vector3.Up.Cross(n);
                    var tb = tiltAxis.LengthSquared() > 1e-6f ? new Basis(tiltAxis.Normalized(), Vector3.Up.AngleTo(n)) : Basis.Identity;
                    BoxT(new Transform3D(tb, Ground(x, z) + n * -0.06f), new Vector3(lot + 0.3f, 0.2f, lot + 0.3f), path, collide: false);
                }
                continue;
            }
            // The front faces the closest alley.
            var best = 0;
            var bestD = float.MaxValue;
            for (var k = 0; k < 4; k++)
            {
                var a = k * Mathf.Pi / 2;
                var probe = Alley(gx + Mathf.Sin(a) * 4, gz + Mathf.Cos(a) * 4);
                if (probe < bestD) { bestD = probe; best = k; }
            }
            var yaw = best * Mathf.Pi / 2 + rng.RandfRange(-0.07f, 0.07f) * 0f;
            var basis = new Basis(Vector3.Up, yaw);
            var onAlley = bestD < 3.6f;
            // Lots are filled nearly to the edge: neighbours share walls, only a crack between them.
            var w = lot - rng.RandfRange(0.12f, 0.18f);
            var d = lot - rng.RandfRange(0.12f, 0.3f);
            // Fronts on an alley reach out into the alley cell, so becos are ~3 m wide rather than a whole lot.
            var reach = onAlley ? 1.6f : 0f;
            d += reach;
            var pos0 = new Vector3(x, 0, z) + basis * new Vector3(0, 0, reach / 2);
            float hi = float.MinValue, lo = float.MaxValue;
            foreach (var (cx, cz) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) })
            {
                var p = pos0 + basis * new Vector3(cx * w / 2, 0, cz * d / 2);
                var hh = Height(p.X, p.Z);
                hi = Mathf.Max(hi, hh);
                lo = Mathf.Min(lo, hh);
            }
            if (hi - lo > 5f || lo < WaterLevel + 0.5f) continue;
            var floorY = hi + 0.15f;
            var pos = pos0 with { Y = floorY };
            Vector3 W(Vector3 at, float lx, float ly, float lz) => at + basis * new Vector3(lx, ly, lz);
            Block(pos, w + 0.6f, d + 0.6f, yaw);
            _footprints.Add((pos, w / 2, d / 2, yaw));
            var baseH = floorY - lo + 0.6f;
            BoxT(new Transform3D(basis, W(pos, 0, -baseH / 2, 0)), new Vector3(w + 0.1f, baseH, d + 0.1f), slab);

            var floors = rng.Randf() < 0.22f ? 1 : rng.Randf() < 0.62f ? 2 : rng.Randf() < 0.75f ? 3 : 4;
            var finish = rng.Randf();
            var paintMat = Tex("plastered_wall", 2.2f, FavelaPaint[rng.RandiRange(0, FavelaPaint.Length - 1)]);
            var unfinishedTop = floors >= 2 && rng.Randf() < 0.3f;
            var groundDoorX = 0f;
            for (var k = 0; k < floors; k++)
            {
                var y0 = k * storey;
                var last = k == floors - 1;
                // Upper floors often reach out over the alley on a cantilevered slab.
                var over = k > 0 && onAlley && rng.Randf() < 0.45f ? rng.RandfRange(0.5f, 0.9f) : 0f;
                var dk = d + over;
                var at = W(pos, 0, 0, over / 2);
                Transform3D X(float lx, float ly, float lz) => new(basis, W(at, lx, ly, lz));
                // Half-built top storey: the concrete frame stands, brick only half way, rebar on top.
                if (last && unfinishedTop)
                {
                    foreach (var (px, pz) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) })
                    {
                        BoxT(X(px * (w / 2 - 0.12f), y0 + storey / 2, pz * (dk / 2 - 0.12f)), new Vector3(0.24f, storey, 0.24f), frame);
                        BoxT(X(px * (w / 2 - 0.12f), y0 + storey + 0.5f, pz * (dk / 2 - 0.12f)), new Vector3(0.03f, 1f, 0.03f), rebar, collide: false);
                    }
                    var half = rng.RandfRange(0.6f, 1.4f);
                    BoxT(X(0, y0 + half / 2, -dk / 2 + t / 2), new Vector3(w, half, t), rawBrick);
                    BoxT(X(-w / 2 + t / 2, y0 + half / 2, 0), new Vector3(t, half, dk), rawBrick);
                    BoxT(X(0, y0 + storey - 0.15f, -dk / 2 + 0.12f), new Vector3(w, 0.3f, 0.24f), frame, collide: false);
                    BoxT(X(-w / 2 + 0.12f, y0 + storey - 0.15f, 0), new Vector3(0.24f, 0.3f, dk), frame, collide: false);
                    break;
                }
                // Finish: painted render on the ground floor (sometimes all the way), grey render, or bare brick.
                // Most houses are never finished: bare brick is the commonest face of the morro.
                var wall = finish < 0.34f ? (k == 0 || rng.Randf() < 0.6f ? paintMat : rawBrick)
                    : finish < 0.55f ? (k == 0 || rng.Randf() < 0.5f ? render : rawBrick)
                    : k == 0 && rng.Randf() < 0.5f ? brick : rawBrick;
                var front = new List<Hole>();
                var back = new List<Hole>();
                var left = new List<Hole>();
                var right = new List<Hole>();
                const float dw = 0.9f, dh = 2.05f, ww = 0.8f, wh = 0.95f;
                var doorX = rng.RandfRange(-w / 2 + 1.0f, w / 2 - 1.0f);
                if (k == 0)
                {
                    groundDoorX = doorX;
                    front.Add(new Hole(doorX, dw, y0, y0 + dh, true));
                    if (rng.Randf() < 0.6f) AddDoor(X(doorX - dw / 2, y0, dk / 2 - t / 2), dw, dh);
                    BoxT(X(doorX, -0.1f, dk / 2 + 0.3f), new Vector3(dw + 0.3f, 0.3f, 0.5f), slab);
                }
                void Win(List<Hole> list, float along, bool alongX, float fixedCoord, float outward)
                {
                    var b = y0 + 1.0f;
                    list.Add(new Hole(along, ww, b, b + wh));
                    var pick = rng.Randf();
                    if (pick < 0.5f) WindowFill(basis, at, alongX, fixedCoord, along, ww, b, b + wh, t, outward, Glass);
                    else
                    {
                        // Burglar bars (or a bare opening on the newer floors).
                        if (pick < 0.85f)
                        {
                            // Glazed behind, a welded grille in front: flat frame with vertical bars.
                            WindowFill(basis, at, alongX, fixedCoord, along, ww, b, b + wh, t, outward, Glass);
                            var n = fixedCoord + outward * (t / 2 + 0.02f);
                            Vector3 G(float a, float y) => alongX ? new Vector3(along + a, y, n) : new Vector3(n, y, along + a);
                            Vector3 GS(float a, float y) => alongX ? new Vector3(a, y, 0.025f) : new Vector3(0.025f, y, a);
                            for (var gb = -ww / 2 + 0.12f; gb < ww / 2 - 0.05f; gb += 0.14f)
                            {
                                var lp = G(gb, b + wh / 2);
                                BoxT(X(lp.X, lp.Y, lp.Z), GS(0.018f, wh), grille, collide: false);
                            }
                            foreach (var y in new[] { b + 0.02f, b + wh - 0.02f, b + wh / 2 })
                            {
                                var lp = G(0, y);
                                BoxT(X(lp.X, lp.Y, lp.Z), GS(ww, 0.035f), grille, collide: false);
                            }
                            // The bars still stop a body once the glass behind is shot out.
                            var gc = G(0, b + wh / 2);
                            if (_collision) BodyBlocker(ExactBox(GS(ww, wh)), X(gc.X, gc.Y, gc.Z));
                        }
                        // Concrete lintel over the opening.
                        var lt = alongX ? new Vector3(along, b + wh + 0.06f, fixedCoord) : new Vector3(fixedCoord, b + wh + 0.06f, along);
                        BoxT(X(lt.X, lt.Y, lt.Z), alongX ? new Vector3(ww + 0.3f, 0.12f, t + 0.02f) : new Vector3(t + 0.02f, 0.12f, ww + 0.3f), frame, collide: false);
                    }
                }
                var fw = Mathf.Abs(doorX) > 0.2f ? -Mathf.Sign(doorX) * (w / 4 + 0.2f) : w / 4 + 0.4f;
                if (k > 0 || Mathf.Abs(fw - doorX) > dw / 2 + ww / 2 + 0.25f) Win(front, k > 0 ? rng.RandfRange(-w / 4, w / 4) : fw, true, dk / 2 - t / 2, 1);
                if (k > 0 && rng.Randf() < 0.5f) Win(front, Mathf.Clamp(-front[^1].C, -w / 2 + 0.7f, w / 2 - 0.7f), true, dk / 2 - t / 2, 1);
                if (rng.Randf() < 0.4f) Win(back, rng.RandfRange(-w / 4, w / 4), true, -dk / 2 + t / 2, -1);
                if (rng.Randf() < 0.3f) Win(left, rng.RandfRange(-dk / 4, dk / 4), false, -w / 2 + t / 2, -1);
                if (rng.Randf() < 0.3f) Win(right, rng.RandfRange(-dk / 4, dk / 4), false, w / 2 - t / 2, 1);
                // Overlapping wins on the same wall are dropped (keep the first).
                for (var i = front.Count - 1; i > 0; i--)
                    if (Mathf.Abs(front[i].C - front[0].C) < (front[i].W + front[0].W) / 2 + 0.3f) front.RemoveAt(i);
                OpenWall(basis, at, true, dk / 2 - t / 2, -w / 2, w / 2, y0, storey, t, front, wall);
                OpenWall(basis, at, true, -dk / 2 + t / 2, -w / 2, w / 2, y0, storey, t, back, wall);
                OpenWall(basis, at, false, -w / 2 + t / 2, -dk / 2 + t, dk / 2 - t, y0, storey, t, left, wall);
                OpenWall(basis, at, false, w / 2 - t / 2, -dk / 2 + t, dk / 2 - t, y0, storey, t, right, wall);
                // Weathering: grime at the base of the ground floor, rain streaks under the windows and the slab.
                if (_visuals)
                {
                    var wr = VisualRng(at + new Vector3(k * 1.7f, 0, 0.3f));
                    if (k == 0) Stain(basis, at, 0, y0 + 0.8f, dk / 2 + 0.006f, 0, w, 0.8f, grime: true);
                    foreach (var hole in front) if (!hole.Pass) Stain(basis, at, hole.C, hole.B - 0.05f, dk / 2 + 0.006f, 0, hole.W * wr.RandfRange(0.7f, 1.1f), wr.RandfRange(0.5f, 1.1f));
                    for (var i = 0; i < 2; i++) Stain(basis, at, wr.RandfRange(-w / 2 + 0.4f, w / 2 - 0.4f), y0 + storey, dk / 2 + 0.006f, 0, wr.RandfRange(0.4f, 1.1f), wr.RandfRange(0.8f, 1.8f));
                }
                // Exposed concrete frame: corner columns and the slab edge beam.
                if (_visuals)
                    foreach (var (px, pz) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) })
                        BoxT(X(px * (w / 2 - 0.1f), y0 + storey / 2, pz * (dk / 2 - 0.1f)), new Vector3(0.26f, storey, 0.26f), frame, collide: false);
                BoxT(X(0, y0 + storey + 0.1f, 0), new Vector3(w + 0.14f, 0.22f, dk + 0.14f), slab);
                if (_visuals) BoxT(X(0, y0 + storey - 0.03f, 0), new Vector3(w - 2 * t, 0.02f, dk - 2 * t), inner, collide: false);
                // Clothesline across a front window now and then.
                if (_visuals && k > 0 && VisualRng(at + new Vector3(0, y0, 7.7f)) is var cr && cr.Randf() < 0.25f)
                    for (var c = 0; c < 3; c++)
                        BoxT(X(-0.7f + c * 0.6f, y0 + 1.2f, dk / 2 + 0.18f), new Vector3(0.45f, 0.6f, 0.02f), cloth[cr.RandiRange(0, cloth.Length - 1)], collide: false);
            }
            var built = unfinishedTop ? floors - 1 : floors;
            var top = built * storey + 0.21f;
            var topAt = pos;
            if (!unfinishedTop)
            {
                if (rng.Randf() < 0.5f)
                {
                    // Corrugated fibre-cement roof on a low wall at the back, pitched to the front and overhanging it,
                    // weighed down with bricks.
                    var pitch = rng.RandfRange(0.1f, 0.17f);
                    var tilt = new Basis(Vector3.Right, pitch);
                    var rise = Mathf.Tan(pitch) * (d + 0.6f) / 2;
                    var roofAt = W(topAt, 0, top + 0.12f + rise, 0.2f);
                    var rb = basis * tilt;
                    if (_visuals) Instance(Fixtures.CorrugatedRoof(w + 0.3f, d + 0.7f, (int)(x * 3 + z)), new Transform3D(rb, roofAt), 400, chunkSize: PropChunk);
                    Collider(SharedBox(new Vector3(w + 0.3f, 0.06f, d + 0.7f)), new Transform3D(rb, roofAt));
                    BoxT(new Transform3D(basis, W(topAt, 0, top + rise, -d / 2 + 0.08f)), new Vector3(w, 2 * rise, 0.16f), rawBrick, collide: false);
                    if (_visuals)
                    {
                        // Visual-only randomness: the server builds no visuals, and its rng must stay in step (door ids).
                        var br = VisualRng(roofAt);
                        for (var b = 0; b < 4; b++)
                            BoxT(new Transform3D(rb, roofAt + rb * new Vector3(br.RandfRange(-w / 3, w / 3), 0.07f, br.RandfRange(-d / 3, d / 3))), new Vector3(0.19f, 0.09f, 0.09f), rawBrick, collide: false);
                    }
                }
                else
                {
                    // Flat slab (laje) with a low parapet; rebar left for the next floor.
                    var ph = rng.RandfRange(0.3f, 0.9f);
                    BoxT(new Transform3D(basis, W(topAt, 0, top + ph / 2, d / 2 - 0.08f)), new Vector3(w, ph, 0.16f), rawBrick, collide: false);
                    BoxT(new Transform3D(basis, W(topAt, 0, top + ph / 2, -d / 2 + 0.08f)), new Vector3(w, ph, 0.16f), rawBrick, collide: false);
                    BoxT(new Transform3D(basis, W(topAt, w / 2 - 0.08f, top + ph / 2, 0)), new Vector3(0.16f, ph, d), rawBrick, collide: false);
                    BoxT(new Transform3D(basis, W(topAt, -w / 2 + 0.08f, top + ph / 2, 0)), new Vector3(0.16f, ph, d), rawBrick, collide: false);
                    if (rng.Randf() < 0.6f)
                        foreach (var (px, pz) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) })
                            BoxT(new Transform3D(basis, W(topAt, px * (w / 2 - 0.1f), top + 0.55f, pz * (d / 2 - 0.1f))), new Vector3(0.03f, 1.1f, 0.03f), rebar, collide: false);
                }
            }
            if (rng.Randf() < 0.75f)
            {
                // Blue water tank (caixa d'água) with its lid.
                var tx = rng.RandfRange(-w / 4, w / 4);
                var tz = rng.RandfRange(-d / 4, d / 4);
                // Round polyethylene tank (the 1000 L kind) with a ribbed side and a domed lid.
                if (_visuals) Instance(Fixtures.RoofTank, new Transform3D(basis, W(topAt, tx, top + 0.05f, tz)), 220, chunkSize: PropChunk);
            }
            if (_visuals && VisualRng(pos + new Vector3(3.3f, 0, 0)).Randf() < 0.3f)
                BoxT(new Transform3D(basis, W(topAt, w / 2 - 0.4f, top + 1.3f, -d / 2 + 0.4f)), new Vector3(0.04f, 2.6f, 0.04f), grille, collide: false);   // TV antenna
            if (rng.Randf() < 0.85f) AddLoot(W(pos, 0, 0.05f, -d / 4), 2, "Food,Clothing,Tool,Ammo,Weapon,Medical", name);
            if (_visuals) FavelaDecor(pos, basis, w, d, built, storey, top, onAlley, groundDoorX);
            anchors.Add(W(pos, w / 2 - 0.35f, top - 0.3f, d / 2 + 0.06f));
            houses++;
        }
        // Concrete poles down the middle of the alleys, and from them the tangle the favela is known for: every house
        // pulls its own cable (often a "gato", an illegal tap), so dozens of sagging wires cross over each alley.
        var poles = new List<Vector3>();
        for (var gx = -fr + 6; gx <= fr - 6; gx += 3f)
        for (var gz = -fr + 6; gz <= fr - 6; gz += 3f)
        {
            if (new Vector2(gx, gz).Length() > fr - 6 || Alley(gx, gz) > 0.5f) continue;
            // Stand it against the house fronts at the side of the beco, never in the middle of the path.
            var grad = new Vector2(Alley(gx + 0.25f, gz) - Alley(gx - 0.25f, gz), Alley(gx, gz + 0.25f) - Alley(gx, gz - 0.25f));
            if (grad.LengthSquared() < 1e-6f) continue;
            var edge = new Vector2(gx, gz) + grad.Normalized() * 1.25f;
            if (Alley(edge.X, edge.Y) < 0.9f) continue;   // a junction: no clear edge here
            var p = Ground(fx + edge.X, fz + edge.Y);
            if (RoadDistance(p.X, p.Z) < 8f || poles.Exists(o => o.DistanceSquaredTo(p) < 17f * 17f)) continue;
            poles.Add(p);
            PoleSpots.Add(p);
            Collider(new CylinderShape3D { Radius = 0.14f, Height = 9.6f }, new Transform3D(Basis.Identity, p + Vector3.Up * 4.8f));
            var face = new Vector3(Mathf.Sin(gx * 0.7f + gz), 0, Mathf.Cos(gx * 0.7f + gz));
            Instance(Fixtures.UtilityPole(poles.Count % 4 == 0), new Transform3D(new Basis(Vector3.Up, Mathf.Atan2(face.X, face.Z)), p), 300);
            LampPositions.Add(p + Vector3.Up * 7.75f + face * 1.8f);
        }
        if (_visuals)
        {
            var vr = VisualRng(new Vector3(fx, 0, fz));
            for (var i = 0; i < poles.Count; i++)
                for (var j = i + 1; j < poles.Count; j++)
                    if (poles[i].DistanceTo(poles[j]) < 26f)
                        for (var c = 0; c < 3; c++)
                            Wire(poles[i] + Vector3.Up * (9.2f - c * 0.9f), poles[j] + Vector3.Up * (9.2f - c * 0.9f), 0.5f + c * 0.25f, 0.025f);
            foreach (var a in anchors)
            {
                // The nearest pole feeds the house; some houses have a second line (or a gato) to another pole.
                var near = poles.OrderBy(p => p.DistanceSquaredTo(a)).Take(2).ToList();
                if (near.Count == 0 || near[0].DistanceTo(a) > 34f) continue;
                var from = near[0] + Vector3.Up * vr.RandfRange(6.8f, 7.6f) + new Vector3(vr.RandfRange(-0.1f, 0.1f), 0, vr.RandfRange(-0.1f, 0.1f));
                Wire(from, a, vr.RandfRange(0.4f, 1.1f), 0.02f, 8);
                if (near.Count > 1 && near[1].DistanceTo(a) < 30f && vr.Randf() < 0.35f)
                    Wire(near[1] + Vector3.Up * vr.RandfRange(6.6f, 7.4f), a + Vector3.Down * 0.2f, vr.RandfRange(0.6f, 1.4f), 0.018f, 8);
            }
        }
        if (_visuals) GD.Print($"[world] favela: {houses} houses");
    }

    /// <summary>
    /// Walled survivor camp in the middle of the map: concrete wall with two gates, watchtowers, floodlights, tents and
    /// the black market, a container shop with a trader behind the counter.
    /// </summary>
    void SafeZone(Material concrete, Material rust, Material roofFlat)
    {
        var (name, sx, sz, sr) = SafeZoneSpec;
        var c = new Vector3(sx, Height(sx, sz), sz);
        var g = c.Y;
        var half = sr - 8;
        var wall = Tex("brushed_concrete", 2.5f, new Color(0.7f, 0.69f, 0.65f));
        var wood = Tex("wood_planks_dirt", 2f);
        Box(new Vector3(c.X, g - 0.46f, c.Z), new Vector3(2 * half, 1, 2 * half), 0, concrete);
        Block(c, 2 * half, 2 * half, 0);
        // Perimeter wall (3 m), gates on the north and south sides where the roads come in.
        const float gate = 7f, wallH = 3.2f;
        foreach (var side in new[] { -1f, 1f })
        {
            foreach (var part in new[] { -1f, 1f })
            {
                var len = half - gate / 2;
                Box(new Vector3(c.X + part * (gate / 2 + len / 2), g + wallH / 2, c.Z + side * half), new Vector3(len, wallH, 0.4f), 0, wall);
            }
            Box(new Vector3(c.X + side * half, g + wallH / 2, c.Z), new Vector3(0.4f, wallH, 2 * half), 0, wall);
            // Gate frame with the sign over it.
            Box(new Vector3(c.X - gate / 2 - 0.3f, g + 2.5f, c.Z + side * half), new Vector3(0.6f, 5, 0.6f), 0, rust);
            Box(new Vector3(c.X + gate / 2 + 0.3f, g + 2.5f, c.Z + side * half), new Vector3(0.6f, 5, 0.6f), 0, rust);
            Box(new Vector3(c.X, g + 5.2f, c.Z + side * half), new Vector3(gate + 1.2f, 0.4f, 0.5f), 0, rust, collide: false);
            var facing = side > 0 ? 0f : Mathf.Pi;
            Sign(new Transform3D(new Basis(Vector3.Up, facing), new Vector3(c.X, g + 6.1f, c.Z + side * (half + 0.3f))), "ZONA SEGURA", new Color(0.1f, 0.42f, 0.2f), 8.5f);
        }
        // Watchtowers in the corners.
        foreach (var (tx, tz) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) })
        {
            var b = new Vector3(c.X + tx * (half - 2.5f), g, c.Z + tz * (half - 2.5f));
            foreach (var (ox, oz) in new[] { (-1.2f, -1.2f), (1.2f, -1.2f), (-1.2f, 1.2f), (1.2f, 1.2f) })
                Box(b + new Vector3(ox, 3.2f, oz), new Vector3(0.22f, 6.4f, 0.22f), 0, wood);
            Box(b + new Vector3(0, 6.5f, 0), new Vector3(3.2f, 0.2f, 3.2f), 0, wood);
            Box(b + new Vector3(0, 8.2f, 0), new Vector3(3.4f, 0.15f, 3.4f), 0, rust);
            Lamp(b + new Vector3(-tx * 2.2f, 0, 0), 0);
        }
        // Main street from gate to gate (gravel) with the plaza in the middle: flag, benches and a fire barrel.
        var gravel = new StandardMaterial3D { AlbedoColor = new Color(0.42f, 0.4f, 0.36f), Roughness = 1f };
        Box(new Vector3(c.X, g + 0.02f, c.Z), new Vector3(6, 0.04f, 2 * half), 0, gravel, collide: false);
        Box(new Vector3(c.X, g + 0.025f, c.Z), new Vector3(16, 0.04f, 16), 0, gravel, collide: false);
        if (_visuals)
        {
            Instance(Fixtures.FlagPole, new Transform3D(Basis.Identity, c), 220);
            for (var i = 0; i < 4; i++)
            {
                var a = Mathf.Pi / 4 + i * Mathf.Pi / 2;
                var at = c + new Vector3(Mathf.Sin(a), 0, Mathf.Cos(a)) * 6.5f;
                Instance(Fixtures.Bench(new Color(0.35f, 0.25f, 0.16f)), new Transform3D(new Basis(Vector3.Up, a + Mathf.Pi), at), 90);
            }
        }
        Collider(new CylinderShape3D { Radius = 0.15f, Height = 8 }, new Transform3D(Basis.Identity, c + Vector3.Up * 4));
        foreach (var z in new[] { -30f, -12f, 12f, 30f })
        {
            Lamp(c + new Vector3(-4.2f, 0, z), Mathf.Pi / 2);
            Lamp(c + new Vector3(4.2f, 0, z), -Mathf.Pi / 2);
        }

        // Licensed merchants along the west side of the street: legal, safe and 50 % dearer than the black market.
        var stalls = new (string Title, string[] Cats, Color A, Color B, Color Sign)[]
        {
            ("ARMAS E MUNIÇÃO", ["Weapon", "Ammo"], new Color(0.25f, 0.3f, 0.2f), new Color(0.75f, 0.7f, 0.55f), new Color(0.2f, 0.25f, 0.15f)),
            ("ROUPAS E MOCHILAS", ["Clothing", "MilitaryGear"], new Color(0.15f, 0.3f, 0.55f), new Color(0.9f, 0.9f, 0.85f), new Color(0.12f, 0.25f, 0.5f)),
            ("MANTIMENTOS E REMÉDIOS", ["Food", "Medical", "Tool"], new Color(0.7f, 0.2f, 0.15f), new Color(0.92f, 0.88f, 0.75f), new Color(0.55f, 0.15f, 0.1f)),
            ("BAÚS E COFRES", ["Storage"], new Color(0.22f, 0.22f, 0.24f), new Color(0.8f, 0.78f, 0.7f), new Color(0.15f, 0.15f, 0.17f)),
        };
        for (var i = 0; i < stalls.Length; i++)
        {
            var (title, cats, ca, cb, signColor) = stalls[i];
            const float sw = 9f;
            var yaw = Mathf.Pi / 2;   // customers on the street side (+X)
            var basis = new Basis(Vector3.Up, yaw);
            var p = c + new Vector3(-12.5f, 0, -20 + i * 15);
            Transform3D X(float x, float y, float z) => new(basis, p + basis * new Vector3(x, y, z));
            if (_visuals) Instance(Fixtures.Stall(sw, ca, cb), new Transform3D(basis, p), 200);
            Collider(ExactBox(new Vector3(sw - 0.4f, 1.1f, 0.6f)), X(0, 0.55f, 0.9f));
            Collider(ExactBox(new Vector3(sw, 2.5f, 0.2f)), X(0, 1.25f, -1.6f));
            foreach (var side in new[] { -1f, 1f }) Collider(ExactBox(new Vector3(0.12f, 2f, 2.8f)), X(side * (sw / 2 - 0.08f), 1f, -0.2f));
            Sign(X(0, 3.26f, 1.25f), title, signColor, sw - 0.8f);   // resting on the front posts and the roof edge
            Traders.Add(new TraderSpot(X(0, 0, -0.5f).Origin, yaw + Mathf.Pi, "legal", title, cats));
            _footprints.Add((p, sw / 2, 1.6f, yaw));
            if (!_visuals) continue;
            var ammo = AssetLib.Model(P("ammo_box"));
            var med = AssetLib.Model(P("medical_box"));
            var crate = AssetLib.Model(P("wooden_military_crate"));
            switch (i)
            {
                case 0:
                    Instance(Fixtures.GunRack, X(-2.3f, 0, -1.3f), 90);
                    Instance(Fixtures.GunRack, X(2.3f, 0, -1.3f), 90);
                    if (ammo is not null) for (var k = 0; k < 5; k++) Instance(ammo, X(-3 + k * 0.6f, 1.06f, 0.95f), 60);
                    if (crate is not null) Instance(crate, X(0, 0, -1f), 90);
                    break;
                case 1:
                    Instance(Fixtures.ClothesRack(i), X(-2.2f, 0, -0.9f), 90);
                    Instance(Fixtures.ClothesRack(i + 3), X(1.2f, 0, -0.9f), 90);
                    Instance(Fixtures.Mannequin(5), X(3.6f, 0, -0.5f), 90);
                    Instance(Fixtures.Mannequin(2), X(-3.7f, 0, -0.5f), 90);
                    break;
                case 3:
                    // Containers on show (the real models): the big ones against the back wall, small ones on the counter.
                    foreach (var (kid, x, onCounter) in new[] { ("stor_cofre_forte", -3.3f, false), ("stor_cofre_armas", -2.1f, false), ("stor_cofre_medio", -1.0f, false),
                                 ("stor_bau_militar", 1.2f, false), ("stor_armario_aco", 3.6f, false), ("stor_caixote_armas", 2.4f, false),
                                 ("stor_cofre_pequeno", -3.0f, true), ("stor_caixa_municao", -1.9f, true), ("stor_caixa_ferramentas", 2.2f, true), ("stor_caixa_termica", 3.4f, true) })
                    {
                        var spec = StorageKinds.Get(kid);
                        var at = onCounter ? X(x, 1.1f, 0.9f) : X(x, 0, -1.45f + spec.D / 2 + 0.02f);
                        var sc = Chest.Create("display_" + kid, at.Origin, yaw, kid);
                        sc.CollisionLayer = 0;
                        _root.AddChild(sc);
                    }
                    break;
                default:
                    Instance(Fixtures.Supplies(i), X(-2.6f, 0, -1f), 90);
                    Instance(Fixtures.Supplies(i + 4), X(2f, 0, -1f), 90);
                    if (med is not null) for (var k = 0; k < 3; k++) Instance(med, X(-2 + k * 1.6f, 1.06f, 0.95f), 60);
                    break;
            }
        }

        // Survivors' camp on the east side: two rows of ridge tents facing the street, a field hospital at the end.
        var canvasCol = new Color(0.36f, 0.4f, 0.28f);
        for (var i = 0; i < 6; i++)
        {
            var row = i % 2;
            var p = c + new Vector3(13 + row * 13, 0, -28 + (i / 2) * 14);
            var basis = new Basis(Vector3.Up, -Mathf.Pi / 2);   // door towards the street (-X)
            if (_visuals) Instance(Fixtures.Tent(6, canvasCol.Darkened(i % 3 * 0.06f), false), new Transform3D(basis, p), 220);
            Collider(ExactBox(new Vector3(4f, 2.2f, 6f)), new Transform3D(basis, p + Vector3.Up * 1.1f));
            _footprints.Add((p, 2f, 3f, -Mathf.Pi / 2));
            if (_visuals && AssetLib.Model(P(i % 2 == 0 ? "metal_jerrycan" : "wooden_crate_01")) is { } extra)
                Instance(extra, new Transform3D(basis, p + basis * new Vector3(1.6f, 0, 3.6f)), 70);
        }
        {
            var p = c + new Vector3(20, 0, 18);
            var basis = new Basis(Vector3.Up, -Mathf.Pi / 2);
            if (_visuals) Instance(Fixtures.Tent(10, new Color(0.82f, 0.82f, 0.78f), true), new Transform3D(basis, p), 240);
            Collider(ExactBox(new Vector3(4f, 2.2f, 10f)), new Transform3D(basis, p + Vector3.Up * 1.1f));
            _footprints.Add((p, 2f, 5f, -Mathf.Pi / 2));
            if (_visuals)
            {
                if (AssetLib.Model(P("portable_generator")) is { } gen) Instance(gen, new Transform3D(Basis.Identity, p + new Vector3(4, 0, -4)), 80);
                if (AssetLib.Model(P("flood_lights")) is { } fl) Instance(fl, new Transform3D(new Basis(Vector3.Up, Mathf.Pi), p + new Vector3(-7, 0, -4.5f)), 100);
                if (AssetLib.Model(P("medical_box")) is { } mb)
                    for (var k = 0; k < 3; k++) Instance(mb, new Transform3D(Basis.Identity, p + new Vector3(-6.5f, k * 0.3f, 3.5f)), 60);
            }
        }
        // Supply dump in the north-west corner and barriers by the gates.
        if (_visuals)
        {
            var milCrate = AssetLib.Model(P("wooden_military_crate"));
            var barrier = AssetLib.Model(P("concrete_road_barrier_02"));
            for (var k = 0; k < 6; k++)
                if (milCrate is not null) Instance(milCrate, new Transform3D(new Basis(Vector3.Up, k * 0.3f), c + new Vector3(-36 + k % 3 * 1.6f, k / 3 * 0.75f, -38)), 90);
            if (AssetLib.Model(P("metal_jerrycan")) is { } can)
                for (var k = 0; k < 4; k++) Instance(can, new Transform3D(new Basis(Vector3.Up, k * 0.5f), c + new Vector3(-30 + k * 0.5f, 0, -38)), 70);
            if (barrier is not null)
                foreach (var side in new[] { -1f, 1f })
                    foreach (var x in new[] { -6f, 6f })
                        Instance(barrier, new Transform3D(Basis.Identity, c + new Vector3(x, 0, side * (half - 4))), 120);
        }
    }

    /// <summary>
    /// Black market: an open shipping container with a counter, crates of goods and a trader behind it, hidden in the
    /// industrial district (outside the safe zone — trade there at your own risk). Buys loot and sells at street prices.
    /// </summary>
    void BlackMarket(Vector3 shop, Material rust, Material roofFlat)
    {
        var wood = Tex("wood_planks_dirt", 2f);
        const float cw = 12f, cd = 4.4f, ch = 2.9f;
        Box(shop + new Vector3(0, ch / 2, -cd / 2), new Vector3(cw, ch, 0.12f), 0, rust);
        Box(shop + new Vector3(-cw / 2, ch / 2, 0), new Vector3(0.12f, ch, cd), 0, rust);
        Box(shop + new Vector3(cw / 2, ch / 2, 0), new Vector3(0.12f, ch, cd), 0, rust);
        Box(shop + new Vector3(0, ch + 0.06f, 0.4f), new Vector3(cw + 0.4f, 0.12f, cd + 1.2f), 0, roofFlat);
        Box(shop + new Vector3(0, 0.5f, 0.9f), new Vector3(cw - 2, 1.0f, 0.6f), 0, wood);         // counter
        Box(shop + new Vector3(0, 1.03f, 0.9f), new Vector3(cw - 1.8f, 0.06f, 0.75f), 0, wood, collide: false);
        Sign(new Transform3D(Basis.Identity, shop + new Vector3(0, ch + 0.75f, cd / 2 + 0.85f)), "MERCADO NEGRO", new Color(0.45f, 0.05f, 0.05f), 9f);
        Traders.Add(new TraderSpot(shop + new Vector3(0, 0, -0.4f), Mathf.Pi, "black", "MERCADO NEGRO", []));   // facing the counter (+Z)
        _footprints.Add((shop, cw / 2, cd / 2, 0));
        if (_visuals)
        {
            var crate = AssetLib.Model(P("wooden_crate_01"));
            var milCrate = AssetLib.Model(P("wooden_military_crate"));
            var ammo = AssetLib.Model(P("ammo_box"));
            var med = AssetLib.Model(P("medical_box"));
            for (var i = 0; i < 5; i++)
                if (crate is not null) Instance(crate, new Transform3D(new Basis(Vector3.Up, i * 0.4f), shop + new Vector3(-5 + i * 2.4f, 0, -1.5f)), 120);
            if (milCrate is not null) Instance(milCrate, new Transform3D(Basis.Identity, shop + new Vector3(4.5f, 0, -0.9f)), 120);
            if (ammo is not null)
                for (var i = 0; i < 4; i++) Instance(ammo, new Transform3D(new Basis(Vector3.Up, i * 0.3f), shop + new Vector3(-3 + i * 0.5f, 1.06f, 0.9f)), 60);
            if (med is not null) Instance(med, new Transform3D(Basis.Identity, shop + new Vector3(2.5f, 1.06f, 0.9f)), 60);
        }
        Lamp(shop + new Vector3(-cw / 2 - 1.2f, 0, cd / 2 + 1), 0);
    }

    // -----------------------------------------------------------------------
    // Set dressing (Poly Haven CC0 props)
    // -----------------------------------------------------------------------

    const string PH = "res://assets/ph/models/";
    static string P(string id) => $"{PH}{id}/{id}.gltf";

    /// <summary>Ground props placed so far (centre and footprint half size), for the floating-prop audit.</summary>
    public readonly List<(Vector3 Pos, Vector2 Half, float Yaw)> GroundProps = [];
    /// <summary>Every utility pole, for the audit (none may stand on a road).</summary>
    public readonly List<Vector3> PoleSpots = [];

    /// <summary>
    /// A year without anyone sweeping or weeding: tufts pushing up along the kerb and the foot of the walls and out
    /// of cracks in the paving, some in the gutter at the street's edge, and rubbish blown against them. Visual only.
    /// </summary>
    void Neglect(Vector3 mid, float w, float d, float top, float street)
    {
        if (!_visuals) return;
        var vr = VisualRng(mid + new Vector3(0.9f, 0, 2.1f));
        var alongX = w > d;
        var len = alongX ? w : d;
        var half = (alongX ? d : w) / 2;
        Vector3 At(float s, float across, float y) => alongX ? new Vector3(mid.X + s, y, mid.Z + across) : new Vector3(mid.X + across, y, mid.Z + s);
        for (var s = -len / 2 + 0.4f; s < len / 2 - 0.4f; s += vr.RandfRange(0.8f, 3.0f))
        {
            // Edges of the sidewalk (either side), now and then the middle, and the gutter just off the kerb.
            var pick = vr.Randf();
            var across = pick < 0.4f ? -half + 0.12f : pick < 0.8f ? half - 0.12f : vr.RandfRange(-half + 0.3f, half - 0.3f);
            var scale = vr.RandfRange(0.7f, 1.35f);
            Instance(Plants.Weed(vr.RandiRange(0, 3)), new Transform3D(new Basis(Vector3.Up, vr.Randf() * Mathf.Tau).Scaled(Vector3.One * scale), At(s, across, top)), 70, shadows: false, chunkSize: Chunk);
            if (vr.Randf() < 0.6f)
                Instance(Plants.Weed(vr.RandiRange(0, 3)), new Transform3D(new Basis(Vector3.Up, vr.Randf() * Mathf.Tau), At(s + vr.RandfRange(-0.6f, 0.6f), (across < 0 ? -half - 0.18f : half + 0.18f), street + 0.02f)), 70, shadows: false, chunkSize: Chunk);
            // Grime, spilt oil and the odd dried blood pool on the paving; rubbish bags split open where they fell.
            var flat = new Basis(Vector3.Right, -Mathf.Pi / 2);
            if (vr.Randf() < 0.3f)
                _batch.Panel(FloorDirt, new Transform3D(new Basis(Vector3.Up, vr.Randf() * Mathf.Tau) * flat, At(s, vr.RandfRange(-half + 0.5f, half - 0.5f), top + 0.012f)),
                    new Vector2(vr.RandfRange(1.0f, 2.6f), vr.RandfRange(0.8f, 1.8f)));
            if (vr.Randf() < 0.05f)
                _batch.Panel(BloodStain, new Transform3D(new Basis(Vector3.Up, vr.Randf() * Mathf.Tau) * flat, At(s, vr.RandfRange(-half + 0.5f, half - 0.5f), top + 0.016f)),
                    new Vector2(vr.RandfRange(0.6f, 1.4f), vr.RandfRange(0.5f, 1.2f)));
            if (vr.Randf() < 0.07f && AssetLib.Model(P("trashbag")) is { } bag)
                Instance(bag, new Transform3D(new Basis(Vector3.Up, vr.Randf() * Mathf.Tau), At(s, (across < 0 ? -half + 0.35f : half - 0.35f), top + 0.01f)), 60, shadows: false, chunkSize: Chunk);
            if (vr.Randf() < 0.12f)
                Instance(Fixtures.FloorClutter(vr.RandiRange(0, 5)), new Transform3D(new Basis(Vector3.Up, vr.Randf() * Mathf.Tau), At(s, vr.RandfRange(-half + 0.4f, half - 0.4f), top + 0.005f)), 45, shadows: false, chunkSize: Chunk);
        }
    }

    /// <summary>Raised town sidewalks (x0, x1, z0, z1, top) — street furniture stands on them, not in the air.</summary>
    readonly List<(float X0, float X1, float Z0, float Z1, float Top)> _walks = new();

    float? WalkTop(Vector2 p, float margin = 0.35f)
    {
        foreach (var w in _walks)
            if (p.X > w.X0 + margin && p.X < w.X1 - margin && p.Y > w.Z0 + margin && p.Y < w.Z1 - margin) return w.Top;
        return null;
    }

    /// <summary>A prop standing on a sidewalk (its exact top) or, where the street has no sidewalk on that side, on the ground.</summary>
    void WalkProp(Mesh? mesh, Vector2 p, float yaw, Vector3? collider, float range, float scale = 1)
    {
        if (WalkTop(p) is { } top)
        {
            var basis = new Basis(Vector3.Up, yaw);
            var at = new Vector3(p.X, top, p.Y);
            if (collider is { } c) Collider(ExactBox(c * scale), new Transform3D(basis, at + Vector3.Up * c.Y * scale / 2));
            if (mesh is not null) Instance(mesh, new Transform3D(basis.Scaled(Vector3.One * scale), at), range);
            GroundProps.Add((at, Vector2.One * 0.3f * scale, yaw));
        }
        else Prop(mesh, p.X, p.Y, yaw, collider, range, scale);
    }

    void Prop(Mesh? mesh, float x, float z, float yaw, Vector3? collider = null, float range = 220, float scale = 1, float lift = 0)
    {
        var basis = new Basis(Vector3.Up, yaw);
        // Sit it on the lowest point under its footprint, so on a slope no corner hangs in the air (the high side
        // sinks a little into the ground instead).
        var half = mesh is not null ? new Vector2(Mathf.Max(Mathf.Abs(mesh.GetAabb().Position.X), Mathf.Abs(mesh.GetAabb().End.X)), Mathf.Max(Mathf.Abs(mesh.GetAabb().Position.Z), Mathf.Abs(mesh.GetAabb().End.Z))) * scale
            : collider is { } cc ? new Vector2(cc.X, cc.Z) * scale / 2 : Vector2.Zero;
        var y = Height(x, z);
        foreach (var (sx, sz) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) })
        {
            var corner = basis * new Vector3(sx * half.X * 0.9f, 0, sz * half.Y * 0.9f);
            y = Mathf.Min(y, Height(x + corner.X, z + corner.Z));
        }
        y = Mathf.Max(y, Height(x, z) - 0.5f);
        var p = new Vector3(x, y, z) + Vector3.Up * lift;
        if (lift == 0) GroundProps.Add((p, half, yaw));
        // Models whose origin is not at their base (a tyre lying flat has it at its middle) rest on the ground too.
        var meshAt = mesh is not null && mesh.GetAabb().Position.Y < -0.01f ? p + Vector3.Up * -mesh.GetAabb().Position.Y * scale : p;
        if (collider is { } c) Collider(ExactBox(c * scale), new Transform3D(basis, p + Vector3.Up * c.Y * scale / 2));
        if (mesh is not null) Instance(mesh, new Transform3D(basis.Scaled(Vector3.One * scale), meshAt), range);
    }

    void BuildDressing()
    {
        var rng = new Godot.RandomNumberGenerator { Seed = (ulong)Seed + 77 };
        var car = AssetLib.Model(P("covered_car"));
        var hydrant = AssetLib.Model(P("fire_hydrant"), "aged");
        var trash = AssetLib.Model(P("metal_trash_can"), "rust");
        var tyre = AssetLib.Model(P("old_tyre"));
        var barrel = AssetLib.Model(P("Barrel_01"));
        var barrels = AssetLib.Model(P("wooden_barrels_01"));
        var jerry = AssetLib.Model(P("metal_jerrycan"));
        var propane = AssetLib.Model(P("propane_tank"));
        var box = AssetLib.Model(P("cardboard_box_01"));
        var bag = AssetLib.Model(P("trashbag"));
        var milCrate = AssetLib.Model(P("wooden_military_crate"));
        var generator = AssetLib.Model(P("portable_generator"));
        var floods = AssetLib.Model(P("flood_lights"));
        var barrier = AssetLib.Part(P("concrete_road_barrier_02"), "concrete_road_barrier_02");
        var carBox = new Vector3(1.85f, 1.45f, 4.4f);

        // Abandoned cars along every road (and parked in towns).
        foreach (var (a, b, _) in _roads)
        {
            var len = a.DistanceTo(b);
            var dir = (b - a) / len;
            var normal = new Vector2(-dir.Y, dir.X);
            for (var s = 40f; s < len - 40; s += rng.RandfRange(60, 140))
            {
                var p = a + dir * s + normal * rng.RandfRange(2.5f, 5.5f) * (rng.Randf() < 0.5f ? 1 : -1);
                if (NearSite(p.X, p.Y, 10) && rng.Randf() < 0.5f) continue;
                var yaw = Mathf.Atan2(-dir.X, -dir.Y) + rng.RandfRange(-0.4f, 0.4f) + (rng.Randf() < 0.5f ? Mathf.Pi : 0);
                Prop(car, p.X, p.Y, yaw, carBox, 450);
                if (rng.Randf() < 0.3f) Prop(tyre, p.X + rng.RandfRange(-3, 3), p.Y + rng.RandfRange(-3, 3), rng.Randf() * 3, null, 120, 1);
            }
        }

        // Countryside between the towns: power lines along every highway (concrete poles, sagging wires, no lamps) and
        // farmhouses / roadside homes set back from the road, each with a little yard.
        var rural = new List<Vector2>();
        foreach (var (a, b, _) in _roads)
        {
            var len = a.DistanceTo(b);
            var dir = (b - a) / len;
            var normal = new Vector2(-dir.Y, dir.X);
            Vector3? prevPole = null;
            for (var s = 24f; s < len - 24; s += 46)
            {
                var q = a + dir * s + normal * 7.5f;
                if (NearSite(q.X, q.Y, 25) || Height(q.X, q.Y) < WaterLevel + 0.4f) { prevPole = null; continue; }
                var p3 = Ground(q.X, q.Y);
                prevPole = RoadPole(p3, new Vector3(-normal.X, 0, -normal.Y), prevPole) ? p3 : null;
            }
            for (var s = 120f; s < len - 120; s += rng.RandfRange(170, 340))
            {
                var side = rng.Randf() < 0.5f ? 1f : -1f;
                var p = a + dir * s + normal * side * rng.RandfRange(22, 34);
                var yaw = Mathf.Atan2(-normal.X * side, -normal.Y * side) + rng.RandfRange(-0.15f, 0.15f);   // facing the road
                var w = rng.RandfRange(8f, 11f);
                var d = rng.RandfRange(7f, 9.5f);
                var two = rng.Randf() < 0.2f;
                var loot = rng.RandiRange(1, 2);
                if (rng.Randf() > 0.85f || NearSite(p.X, p.Y, 60) || RoadDistance(p.X, p.Y) < 14) continue;
                if (rural.Exists(r => r.DistanceSquaredTo(p) < 100 * 100)) continue;
                var basis = new Basis(Vector3.Up, yaw);
                float hi = float.MinValue, lo = float.MaxValue;
                foreach (var (cx, cz) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) })
                {
                    var c3 = new Vector3(p.X, 0, p.Y) + basis * new Vector3(cx * (w / 2 + 3), 0, cz * (d / 2 + 3));
                    var hh = Height(c3.X, c3.Z);
                    hi = Mathf.Max(hi, hh);
                    lo = Mathf.Min(lo, hh);
                }
                if (hi - lo > 1.4f || lo < WaterLevel + 0.8f || !GroundFree(p.X, p.Y)) continue;
                rural.Add(p);
                RuralHomes.Add((new Vector3(p.X, hi, p.Y), yaw));
                var near = Regions.OrderBy(r => new Vector2(r.Center.X - p.X, r.Center.Z - p.Y).LengthSquared()).First();
                House(new Vector3(p.X, hi, p.Y), w, d, yaw, rng, 1, "Food,Medical,Tool,Clothing,Ammo,Weapon", near.Name, loot, two);
                // Yard: a water tank on a stand or a woodpile, barrels, a tyre, a parked car.
                var back = new Vector2(Mathf.Sin(yaw), Mathf.Cos(yaw)) * -(d / 2 + 4);
                var aside = new Vector2(Mathf.Cos(yaw), -Mathf.Sin(yaw)) * (w / 2 + 3.5f);
                Prop(barrel, p.X + back.X + aside.X, p.Y + back.Y + aside.Y, yaw, new Vector3(0.56f, 0.9f, 0.56f), 160);
                Prop(barrels, p.X + back.X - aside.X * 0.6f, p.Y + back.Y - aside.Y * 0.6f, yaw + 1.2f, new Vector3(1.4f, 1f, 0.8f), 160);
                Prop(tyre, p.X + aside.X * 1.2f, p.Y + aside.Y * 1.2f, yaw * 2, null, 110, 1);
                if (_visuals)
                {
                    // Banana plants behind the house, flowering shrubs by the front corners.
                    var vrr = VisualRng(new Vector3(p.X, 0, p.Y));
                    var bx = p.X + back.X * 1.3f - aside.X * 1.1f; var bz = p.Y + back.Y * 1.3f - aside.Y * 1.1f;
                    for (var bi = vrr.RandiRange(1, 3); bi > 0; bi--)
                    {
                        var ox = bx + vrr.RandfRange(-1.5f, 1.5f); var oz = bz + vrr.RandfRange(-1.5f, 1.5f);
                        Instance(Plants.BananaPlant(vrr.RandiRange(0, 3)), new Transform3D(new Basis(Vector3.Up, vrr.Randf() * Mathf.Tau).Scaled(Vector3.One * vrr.RandfRange(0.8f, 1.15f)), new Vector3(ox, Height(ox, oz) - 0.05f, oz)), 260);
                    }
                    var front = new Vector2(Mathf.Sin(yaw), Mathf.Cos(yaw)) * (d / 2 + 1.2f);
                    var kind = vrr.RandiRange(0, Plants.ShrubKinds - 1);
                    foreach (var sgn in new[] { -1f, 1f })
                    {
                        var sx = p.X + front.X + aside.X * sgn * 0.75f; var sz = p.Y + front.Y + aside.Y * sgn * 0.75f;
                        Instance(Plants.Shrub(kind, 1.2f), new Transform3D(new Basis(Vector3.Up, vrr.Randf() * Mathf.Tau), new Vector3(sx, Height(sx, sz) - 0.03f, sz)), 140);
                    }
                }
                var drive = new Vector2(Mathf.Sin(yaw), Mathf.Cos(yaw)) * (d / 2 + 6) + aside * 0.9f;
                Prop(car, p.X + drive.X, p.Y + drive.Y, yaw + Mathf.Pi / 2, carBox, 450);
            }
        }

        // Town street furniture.
        foreach (var spec in Towns)
        {
            var t = new Vector3(spec.X, 0, spec.Z);
            var n = (int)MathF.Ceiling(spec.R / TownGrid);
            for (var k = -n; k <= n; k++)
            foreach (var vertical in new[] { false, true })
            {
                var (slo, shi) = Span(spec, k, vertical);
                if (shi <= slo) continue;
                var line = k * TownGrid;
                for (var s = slo + 12; s <= shi - 12; s += 16)
                {
                    if (Mathf.Abs(s - Mathf.Round(s / TownGrid) * TownGrid) < 10) continue;   // keep junctions clear
                    {
                        var side = rng.Randf() < 0.5f ? 1f : -1f;
                        Vector2 At(float along, float across) => vertical ? new Vector2(t.X + line + across, t.Z + along) : new Vector2(t.X + along, t.Z + line + across);
                        var streetYaw = vertical ? 0f : Mathf.Pi / 2;
                        // Cars parked along the kerb, some badly.
                        if (rng.Randf() < 0.28f)
                        {
                            var p = At(s, side * (Street / 2 - 1.3f));
                            Prop(car, p.X, p.Y, streetYaw + (rng.Randf() < 0.5f ? 0 : Mathf.Pi) + rng.RandfRange(-0.12f, 0.12f), carBox, 450);
                        }
                        // Sidewalk clutter: bins, hydrants, rubbish.
                        var walkP = At(s + rng.RandfRange(-3, 3), side * (Street / 2 + 1.4f));
                        switch (rng.RandiRange(0, 5))
                        {
                            case 0: WalkProp(trash, walkP, rng.Randf() * Mathf.Tau, new Vector3(0.6f, 0.9f, 0.6f), 160); break;
                            case 1: WalkProp(hydrant, walkP, streetYaw, new Vector3(0.3f, 0.8f, 0.3f), 140); break;
                            case 2: WalkProp(bag, walkP, rng.Randf() * Mathf.Tau, null, 100, rng.RandfRange(0.8f, 1.2f)); break;
                            case 3: WalkProp(box, walkP, rng.Randf() * Mathf.Tau, null, 100, rng.RandfRange(0.9f, 1.2f)); break;
                        }
                    }
                }
            }
        }

        // Gas stations.
        foreach (var name in new[] { "Posto Rota 9", "Posto Norte", "Posto Serra" })
        {
            var g = R(name).Center;
            Prop(car, g.X + 9, g.Z + 6, 0.1f, carBox, 450);
            for (var i = 0; i < 4; i++) Prop(jerry, g.X + 2 + i * 0.45f, g.Z - 2.2f, rng.RandfRange(-0.3f, 0.3f), null, 90);
            for (var i = 0; i < 3; i++)
            {
                Prop(null, g.X - 2.6f + i * 0.4f, g.Z - 2.4f, 0, new Vector3(0.35f, 0.55f, 0.35f), 120);
                AddExplosive("propane", new Transform3D(Basis.Identity, Ground(g.X - 2.6f + i * 0.4f, g.Z - 2.4f)), Colors.White, propane);
            }
            for (var i = 0; i < 4; i++) Prop(barrel, g.X - 16 + (i % 2) * 0.62f, g.Z - 3 + (i / 2) * 0.62f, rng.Randf() * 3, new Vector3(0.56f, 0.9f, 0.56f), 180);
            for (var i = 0; i < 4; i++) Prop(tyre, g.X - 17.5f, g.Z + 2, 0, null, 120, 1, 0.3f + i * 0.17f);
        }

        // Industrial yard and airport apron clutter.
        foreach (var name in new[] { "Distrito Industrial", "Aeroporto Santa Cruz" })
        {
            var c = R(name).Center;
            for (var i = 0; i < 40; i++)
            {
                var x = c.X + rng.RandfRange(-70, 70);
                var z = c.Z + rng.RandfRange(-60, 60);
                switch (rng.RandiRange(0, 3))
                {
                    case 0: Prop(barrel, x, z, rng.Randf() * 3, new Vector3(0.56f, 0.9f, 0.56f), 200); break;
                    case 1: Prop(milCrate, x, z, rng.Randf() * 3, new Vector3(1.24f, 0.45f, 0.52f), 160); break;
                    case 2: Prop(barrier, x, z, rng.Randf() * 3, new Vector3(1.57f, 1.11f, 0.44f), 280); break;
                    default: Prop(tyre, x, z, rng.Randf() * 3, null, 120, 1); break;
                }
            }
        }

        // Farms.
        foreach (var name in new[] { "Fazenda Boa Terra", "Sítio Serra Alta", "Fazenda Três Pinheiros", "Fazenda Vale Verde" })
        {
            var f = R(name).Center;
            Prop(barrels, f.X - 2, f.Z - 10, 0.3f, new Vector3(1.6f, 0.95f, 1.6f), 200);
            Prop(barrel, f.X - 1, f.Z + 8, 0.5f, new Vector3(0.56f, 0.9f, 0.56f), 180);
            for (var i = 0; i < 3; i++) Prop(tyre, f.X + 5 + i * 0.7f, f.Z - 6, Mathf.Pi / 2, null, 120, 1);
        }

        // Military base: chain-link fence, gate chicane, generators, floodlights, crates.
        var m = R("Base Militar Corvo").Center;
        var mg = Height(m.X, m.Z);
        const float half = 42;
        var panel = AssetLib.Part(P("modular_chainlink_fence"), "modular_chainlink_fence_double");
        if (panel is not null)
        {
            var chain = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/chainlink.gdshader") };
            for (var si = 0; si < panel.GetSurfaceCount(); si++)
                if (panel.SurfaceGetMaterial(si)?.ResourceName.Contains("wire") == true) panel.SurfaceSetMaterial(si, chain);
        }
        var post = AssetLib.Part(P("modular_chainlink_fence"), "modular_chainlink_fence_post");
        const float span2 = 1.91f;
        for (var s = -half; s < half - 0.1f; s += span2)
        {
            var mid = s + span2 / 2;
            foreach (var (px, pz, yaw, gate) in new[]
                     {
                         (m.X + mid, m.Z + half, 0f, Mathf.Abs(mid) < 5), (m.X + mid, m.Z - half, 0f, false),
                         (m.X + half, m.Z + mid, Mathf.Pi / 2, false), (m.X - half, m.Z + mid, Mathf.Pi / 2, false),
                     })
            {
                if (!gate && panel is not null) Instance(panel, new Transform3D(new Basis(Vector3.Up, yaw), new Vector3(px, mg, pz)), 260);
                if (post is not null)
                {
                    var off = new Basis(Vector3.Up, yaw) * new Vector3(-span2 / 2, 0, 0);
                    Instance(post, new Transform3D(new Basis(Vector3.Up, yaw), new Vector3(px, mg, pz) + off), 260);
                }
            }
        }
        foreach (var (dx, dz, yaw) in new[] { (-3.2f, half + 4, 0f), (2.5f, half + 7, 0f), (-3.2f, half + 10, 0f), (6f, half + 2, 0.3f), (-7f, half + 1.5f, -0.3f) })
            Prop(barrier, m.X + dx, m.Z + dz, yaw, new Vector3(1.57f, 1.11f, 0.44f), 280);
        Prop(generator, m.X - 8, m.Z + 6, 0.4f, new Vector3(0.82f, 0.6f, 0.56f), 180);
        Prop(generator, m.X + 25, m.Z + 2, -0.7f, new Vector3(0.82f, 0.6f, 0.56f), 180);
        Prop(floods, m.X - 6, m.Z + 8, 0.5f, null, 200);
        Prop(floods, m.X + 10, m.Z - 26, -2.6f, null, 200);
        for (var i = 0; i < 6; i++)
            Prop(milCrate, m.X + 8 + (i % 3) * 1.3f, m.Z + 4, 0, new Vector3(1.24f, 0.45f, 0.52f), 160, 1, (i / 3) * 0.45f);
    }

    // -----------------------------------------------------------------------
    // Vegetation and natural props
    // -----------------------------------------------------------------------

    List<Mesh>? _broad0;

    /// <summary>
    /// Broadleaf shade tree, photo-scanned (Poly Haven island_tree_02, reduced by tools/build-trees.mjs; Godot generates the distance LODs on import):
    /// real bark, leaf cards and twisting branches. The scan is ~3.4 m tall, so it is scaled up to a 7–9 m tree.
    /// </summary>
    void BroadTree(Vector3 at, float yaw, float scale, bool collide = true)
    {
        if (_visuals && _broad0 is null)
        {
            const string G = "res://assets/generated/trees/";
            _broad0 = AssetLib.Meshes($"{G}island_tree_02_lod0.gltf");
        }
        var t = new Transform3D(new Basis(Vector3.Up, yaw).Scaled(Vector3.One * scale), at);
        if (_broad0 is { Count: > 0 })
        {
            // Few and scattered, so one node per tree: Godot's own mesh LOD (generated on import) thins each tree by its
            // own distance. Per-LOD MultiMesh blocks like the firs added thousands of nodes and crashed the client.
            var node = new MeshInstance3D { Mesh = _broad0[0], Transform = t, CastShadow = GeometryInstance3D.ShadowCastingSetting.On,
                VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self };
            _root.AddChild(node);
            _ranged.Add((node, 0, 230, false));
            // Beyond ~230 m a ~50-triangle crown stands in (hundreds of full trees on the horizon cost millions of triangles).
            Instance(Plants.FarBroad(_broad0[0].GetAabb()), t, 800, shadows: false, rangeBegin: 222, chunkSize: 256);
        }
        if (collide && _collision) Collider(SharedCylinder(0.22f * scale, 2.4f * scale), new Transform3D(Basis.Identity, at + Vector3.Up * 1.2f * scale));
    }

    void BuildForest()
    {
        var rng = new Godot.RandomNumberGenerator { Seed = (ulong)(Seed * 31 + 5) };
        const string G = "res://assets/generated/trees/";
        var firLod0 = new List<Mesh>();
        var firLod1 = new List<Mesh>();
        var firLod2 = new List<Mesh>();
        var sapLod0 = new List<Mesh>();
        var sapLod1 = new List<Mesh>();
        foreach (var v in new[] { "a", "b", "c" })
        {
            firLod0.AddRange(AssetLib.Meshes($"{G}fir_tree_01_{v}_lod0.gltf"));
            firLod1.AddRange(AssetLib.Meshes($"{G}fir_tree_01_{v}_lod1.gltf"));
            firLod2.AddRange(AssetLib.Meshes($"{G}fir_tree_01_{v}_lod2.gltf"));
            sapLod0.AddRange(AssetLib.Meshes($"{G}fir_sapling_{v}_lod0.gltf"));
            sapLod1.AddRange(AssetLib.Meshes($"{G}fir_sapling_{v}_lod1.gltf"));
        }

        // Trees: dense forests in patches, thin elsewhere.
        var placed = 0;
        var broad = 0;
        for (var tries = 0; tries < 480000 * AreaScale && placed < 50000 * AreaScale; tries++)
        {
            var x = rng.RandfRange(-Half + 6, Half - 6);
            var z = rng.RandfRange(-Half + 6, Half - 6);
            if (rng.Randf() > ForestDensity(x, z) * 0.9f + 0.045f) continue;   // + lone trees and copses in the fields
            var y = Height(x, z);
            if (y < WaterLevel + 0.6f || NearSite(x, z, 6) || !GroundFree(x, z)) continue;
            var variant = rng.RandiRange(0, 2);
            var s = rng.RandfRange(0.75f, 1.15f);
            // Out in the fields and at the edge of the woods: broadleaf trees instead of firs.
            if (broad < 1800 * AreaScale && ForestDensity(x, z) < 0.3f && rng.Randf() < 0.25f)
            {
                broad++;
                BroadTree(new Vector3(x, y - 0.1f, z), rng.RandfRange(0, Mathf.Tau), rng.RandfRange(2.0f, 2.7f));
                placed++;
                continue;
            }
            var t = new Transform3D(new Basis(Vector3.Up, rng.RandfRange(0, Mathf.Tau)).Scaled(Vector3.One * s), new Vector3(x, y - 0.15f, z));
            if (_collision) Collider(SharedCylinder(0.4f * s, 8), new Transform3D(Basis.Identity, new Vector3(x, y + 4, z)));
            // The visible LODs do not cast shadows themselves: the light LOD2 (~15k triangles) stands in for them in the
            // shadow maps, which are re-rendered for each cascade (the full tree is ~167k triangles).
            if (variant < firLod0.Count) Instance(firLod0[variant], t, 24, shadows: false, chunkSize: Chunk);
            if (variant < firLod1.Count) Instance(firLod1[variant], t, 95, shadows: false, rangeBegin: 20, chunkSize: Chunk);
            // LOD2 (~15k triangles) to 300 m, then a ~60-triangle silhouette to the horizon; the shadow maps get the
            // LOD2 close by and the silhouette further out.
            if (variant < firLod2.Count)
            {
                var far = Plants.FarFir(firLod2[variant].GetAabb(), variant);
                Instance(firLod2[variant], t, 210, shadows: false, rangeBegin: 90, chunkSize: PropChunk);
                Instance(far, t, 900, shadows: false, rangeBegin: 202, chunkSize: 256);
                Instance(firLod2[variant], t, 70, chunkSize: Chunk, shadowProxy: true);
                Instance(far, t, 200, chunkSize: PropChunk, shadowProxy: true, rangeBegin: 62);
            }
            placed++;
        }

        var ferns = AssetLib.Meshes(P("fern_02"));
        var shrubs = AssetLib.Meshes(P("shrub_02"));
        var nettles = AssetLib.Meshes(P("nettle_plant"));
        var mossRocks = new List<Mesh>(AssetLib.Meshes(P("rock_moss_set_01")));
        mossRocks.AddRange(AssetLib.Meshes(P("rock_moss_set_02")));
        var boulders = AssetLib.Meshes(P("boulder_01"));
        var trunks = AssetLib.Meshes(P("dead_tree_trunk"));
        var stumps = AssetLib.Meshes(P("tree_stump_01"));

        void Scatter(List<Mesh> meshes, int count, float minDensity, float range, bool shadows, float scaleMin, float scaleMax,
            Func<float, Shape3D?>? collider = null, List<Mesh>? farMeshes = null, float nearRange = 0)
        {
            if (meshes.Count == 0) return;
            count = (int)(count * AreaScale);
            for (var i = 0; i < count * 4 && count > 0; i++)
            {
                var x = rng.RandfRange(-Half + 6, Half - 6);
                var z = rng.RandfRange(-Half + 6, Half - 6);
                if (ForestDensity(x, z) < minDensity || NearSite(x, z, 2) || !GroundFree(x, z)) continue;
                var s = rng.RandfRange(scaleMin, scaleMax);
                var y = Height(x, z);
                var rot = new Basis(Vector3.Up, rng.RandfRange(0, Mathf.Tau));
                var pick = rng.RandiRange(0, meshes.Count - 1);
                // Logs, rocks and stumps rest on the lowest point under them, so on a slope no end hangs in the air.
                var box = meshes[pick].GetAabb();
                var centre = y;
                foreach (var (ax, az) in new[] { (box.Position.X, box.Position.Z), (box.End.X, box.Position.Z), (box.Position.X, box.End.Z), (box.End.X, box.End.Z) })
                {
                    var o = rot * new Vector3(ax * s * 0.85f, 0, az * s * 0.85f);
                    y = Mathf.Min(y, Height(x + o.X, z + o.Z));
                }
                y = Mathf.Max(y, centre - 0.6f);
                var t = new Transform3D(rot.Scaled(Vector3.One * s), new Vector3(x, y - 0.05f, z));
                if (farMeshes is not null && nearRange > 0)
                {
                    Instance(meshes[pick], t, nearRange, shadows, chunkSize: Chunk);
                    Instance(farMeshes[Math.Min(pick, farMeshes.Count - 1)], t, range, shadows, nearRange - 8);
                }
                else Instance(meshes[pick], t, range, shadows, chunkSize: range < 100 ? Chunk : PropChunk);
                if (_collision && collider?.Invoke(s) is { } shape) Collider(shape, new Transform3D(Basis.Identity, new Vector3(x, y + 0.4f * s, z)));
                count--;
            }
        }

        Scatter(sapLod0, 9000, 0.15f, 220, true, 0.9f, 2.2f, farMeshes: sapLod1, nearRange: 45);
        Scatter(ferns, 26000, 0.25f, 70, false, 0.8f, 1.4f);
        Scatter(shrubs, 13000, 0.0f, 140, true, 0.7f, 1.3f);
        Scatter(nettles, 10000, 0.1f, 55, false, 0.9f, 1.5f);
        Scatter(mossRocks, 3600, 0.0f, 320, true, 0.5f, 1.1f, s => SharedSphere(0.9f * s));
        Scatter(boulders, 2000, 0.0f, 320, true, 0.8f, 1.6f, s => SharedSphere(0.7f * s));
        Scatter(trunks, 1500, 0.2f, 160, true, 0.9f, 1.2f, s => SharedBox(new Vector3(3f * s, 0.3f * s, 0.3f * s)));
        Scatter(stumps, 1300, 0.3f, 160, true, 0.8f, 1.2f, s => SharedCylinder(0.45f * s, 0.8f * s));
    }
}
