using System;
using System.Collections.Generic;
using System.Linq;
using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.World;

/// <summary>
/// The player bases the staff hand out: 3 small, 5 medium, 3 large buildings and a steel vault bunker. Each is a
/// shell (floor slab, walls with barred windows, a flat, pitched or sloping roof), a lockable front door and, from
/// the medium size up, inner walls with doorways. Local frame: floor at y = 0, centred, the door in the front (+Z).
/// <para>
/// Raiding: every wall is split into sections about 1.4 m wide (<see cref="Cells"/>). C4 charges that go off against
/// the same section add up; at <see cref="Spec.C4"/> charges the section is blown out (a breach a person walks
/// through, rubble on both sides). The door is a section too. A base with C4 = 0 is a vault: explosives do nothing,
/// the only way in is a door left open.
/// </para>
/// </summary>
public static class BasePrefabs
{
    /// <summary>
    /// Style: brick, wood, concrete, plaster, metal, container or vault (wall dressing). Roof: flat, wire (flat with
    /// barbed wire), gable (pitched, ridge along the front) or shed (single slope, high at the front).
    /// </summary>
    public record Spec(string Id, string Name, string Size, float W, float D, float H, string Wall, float WallTile, Color Tint,
        bool InnerWall, int WindowsPerSide, int C4 = 4, string Style = "brick", string Roof = "flat", string RoofTex = "clay_roof_tiles");

    public static readonly Dictionary<string, Spec> All = new()
    {
        ["pequena_2"] = new("pequena_2", "Cabana de madeira", "Pequena", 5.6f, 4.6f, 2.7f, "brown_planks_05", 1.4f, new Color(0.82f, 0.72f, 0.6f), false, 1, 4, "wood", "gable", "grey_roof_tiles"),
        ["pequena_1"] = new("pequena_1", "Barraco de alvenaria", "Pequena", 5.0f, 4.2f, 2.8f, "brick_wall_001", 1.5f, new Color(0.95f, 0.9f, 0.86f), false, 1, 5, "brick", "shed"),
        ["pequena_3"] = new("pequena_3", "Bunker de concreto", "Pequena", 5.2f, 5.2f, 2.6f, "brushed_concrete", 2.0f, new Color(0.78f, 0.78f, 0.76f), false, 0, 6, "concrete", "flat"),
        ["media_1"] = new("media_1", "Casa de alvenaria", "Média", 9.0f, 7.0f, 3.0f, "plastered_wall", 2.0f, new Color(0.92f, 0.88f, 0.8f), true, 2, 6, "plaster", "gable"),
        ["media_2"] = new("media_2", "Galpão fortificado", "Média", 11.0f, 8.0f, 3.4f, "rusty_metal_02", 2.5f, new Color(0.85f, 0.85f, 0.85f), true, 2, 7, "metal", "shed"),
        ["media_3"] = new("media_3", "Casa de tijolos aparentes", "Média", 10.0f, 8.0f, 3.2f, "brick_4", 1.6f, new Color(0.92f, 0.86f, 0.82f), true, 2, 7, "brick", "gable", "red_slate_roof_tiles_01"),
        ["media_4"] = new("media_4", "Casa de contêineres", "Média", 12.2f, 5.0f, 2.9f, "rusty_metal_02", 1.2f, new Color(0.45f, 0.6f, 0.75f), true, 2, 8, "container", "flat"),
        ["media_5"] = new("media_5", "Posto de guarda fortificado", "Média", 9.0f, 9.0f, 3.0f, "concrete_tile_facade", 3.0f, new Color(0.82f, 0.82f, 0.8f), true, 1, 9, "concrete", "wire"),
        ["grande_1"] = new("grande_1", "Armazém reforçado", "Grande", 16.0f, 11.0f, 4.2f, "rusty_metal_02", 2.5f, new Color(0.75f, 0.78f, 0.8f), true, 3, 10, "metal", "shed"),
        ["grande_2"] = new("grande_2", "Casarão", "Grande", 14.0f, 11.0f, 3.4f, "beige_wall_001", 2.2f, new Color(0.96f, 0.92f, 0.84f), true, 3, 11, "plaster", "gable", "clay_roof_tiles"),
        ["grande_3"] = new("grande_3", "Complexo bunker", "Grande", 15.0f, 13.0f, 3.0f, "brushed_concrete", 2.4f, new Color(0.7f, 0.71f, 0.69f), true, 2, 12, "concrete", "wire"),
        ["cofre_1"] = new("cofre_1", "Bunker-cofre (à prova de C4)", "Cofre", 8.0f, 7.0f, 3.0f, "brushed_concrete", 1.6f, new Color(0.5f, 0.52f, 0.52f), true, 0, 0, "vault", "flat"),
    };

    public const float Thick = 0.25f, DoorW = 1.1f, DoorH = 2.15f, Floor = 0.15f;
    /// <summary>A blown-out section: the hole is this high from the floor.</summary>
    public const float BreachH = 2.1f;

    /// <summary>World transform of a base placed at <paramref name="origin"/> turned by <paramref name="yaw"/>.</summary>
    public static Transform3D Frame(Vector3 origin, float yaw) => new(new Basis(Vector3.Up, yaw), origin);

    /// <summary>Radius that keeps other bases away (metres from the centre).</summary>
    public static float Radius(Spec s) => Mathf.Sqrt(s.W * s.W + s.D * s.D) / 2;

    /// <summary>True when a point is inside the base's walls (and under its roof).</summary>
    public static bool Inside(Spec s, Vector3 origin, float yaw, Vector3 point)
    {
        var l = Frame(origin, yaw).AffineInverse() * point;
        return Mathf.Abs(l.X) < s.W / 2 && Mathf.Abs(l.Z) < s.D / 2 && l.Y > -0.5f && l.Y < s.H + 0.5f;
    }

    /// <summary>The front door's hinge (left edge of the gap seen from outside, leaf along +X, swinging inwards).</summary>
    public static Transform3D DoorHinge(Spec s, Vector3 origin, float yaw) =>
        Frame(origin, yaw) * new Transform3D(Basis.Identity, new Vector3(-DoorW / 2, Floor, s.D / 2 - Thick / 2));

    /// <summary>The wall section that holds the front door.</summary>
    public static string DoorCellKey(Spec s) => Cells(s, 0).First(c => c.Type == CellType.Door).Key;

    public static Vector3 DoorCenter(Spec s, Vector3 origin, float yaw) => DoorHinge(s, origin, yaw) * new Vector3(DoorW / 2, 1.0f, 0);

    // ------------------------------------------------------------------ wall sections

    public enum CellType { Solid, Window, Door, Breach }

    /// <summary>One wall section: on face 0 front (+Z), 1 back, 2 left (−X), 3 right; From..To along the face.</summary>
    public readonly record struct Cell(int Face, int Index, float From, float To, CellType Type)
    {
        public float Mid => (From + To) / 2;
        public float Width => To - From;
        public string Key => $"{Face}:{Index}";
    }

    public static float FaceLength(Spec s, int face) => face <= 1 ? s.W : s.D - 2 * Thick;

    /// <summary>Middle of a face's wall (local), the direction along it and the outward normal.</summary>
    public static (Vector3 Mid, Vector3 Along, Vector3 Out) FaceFrame(Spec s, int face) => face switch
    {
        0 => (new Vector3(0, 0, s.D / 2 - Thick / 2), Vector3.Right, Vector3.Back),
        1 => (new Vector3(0, 0, -s.D / 2 + Thick / 2), Vector3.Right, Vector3.Forward),
        2 => (new Vector3(-s.W / 2 + Thick / 2, 0, 0), Vector3.Back, Vector3.Left),
        _ => (new Vector3(s.W / 2 - Thick / 2, 0, 0), Vector3.Back, Vector3.Right),
    };

    public static List<Cell> Cells(Spec s, int face, ICollection<string>? breaches = null)
    {
        var len = FaceLength(s, face);
        var list = new List<Cell>();
        void Split(float a, float b, int windows)
        {
            var n = Math.Max(1, (int)MathF.Round((b - a) / 1.4f));
            var win = new HashSet<int>();
            for (var i = 0; i < windows; i++) win.Add(Math.Clamp((int)MathF.Round((i + 1) * (n + 1) / (float)(windows + 1)) - 1, 0, n - 1));
            for (var i = 0; i < n; i++)
            {
                var from = a + (b - a) * i / n;
                var to = a + (b - a) * (i + 1) / n;
                list.Add(new Cell(face, list.Count, from, to, win.Contains(i) && to - from >= 0.9f ? CellType.Window : CellType.Solid));
            }
        }
        if (face == 0)
        {
            var dh = (DoorW + 0.2f) / 2;
            var frontWindows = s.WindowsPerSide >= 2 && len / 2 - dh >= 2.6f ? 1 : 0;
            Split(-len / 2, -dh, frontWindows);
            list.Add(new Cell(0, list.Count, -dh, dh, CellType.Door));
            Split(dh, len / 2, frontWindows);
        }
        else Split(-len / 2, len / 2, s.WindowsPerSide);
        if (breaches is { Count: > 0 })
            for (var i = 0; i < list.Count; i++)
                if (breaches.Contains(list[i].Key)) list[i] = list[i] with { Type = CellType.Breach };
        return list;
    }

    /// <summary>The wall section a point on (or within <paramref name="slack"/> m of) a wall belongs to, in base-local coordinates.</summary>
    public static Cell? CellAt(Spec s, Vector3 local, float slack = 0.6f)
    {
        Cell? best = null;
        var bestD = slack + Thick / 2;
        for (var face = 0; face < 4; face++)
        {
            var (mid, along, n) = FaceFrame(s, face);
            var d = Mathf.Abs((local - mid).Dot(n));
            var t = (local - mid).Dot(along);
            if (d > bestD || Mathf.Abs(t) > FaceLength(s, face) / 2 + 0.05f || local.Y < Floor - 0.4f || local.Y > Floor + s.H + 0.2f) continue;
            foreach (var c in Cells(s, face))
                if (t >= c.From - 0.001f && t <= c.To + 0.001f) { best = c; bestD = d; break; }
        }
        return best;
    }

    /// <summary>World centre of a wall section at chest height.</summary>
    public static Vector3 CellCenter(Spec s, Vector3 origin, float yaw, Cell c)
    {
        var (mid, along, _) = FaceFrame(s, c.Face);
        return Frame(origin, yaw) * (mid + along * c.Mid + Vector3.Up * (Floor + 1.1f));
    }

    // ------------------------------------------------------------------ geometry

    /// <summary>Kind: 0 wall, 1 floor, 2 roof / ceiling slab, 3 window bars, 4 footing (these collide);
    /// 5 trim, 6 rubble, 7 broken edge (visual only).</summary>
    public readonly record struct Piece(Vector3 C, Vector3 S, int Kind, Vector3 Rot = default);

    static Piece Seg(Spec s, int face, float a, float b, float y0, float y1, int kind, float thick = Thick, float outset = 0)
    {
        var (mid, along, n) = FaceFrame(s, face);
        var len = b - a;
        var c = mid + along * ((a + b) / 2) + n * outset + Vector3.Up * ((y0 + y1) / 2);
        var size = along == Vector3.Right ? new Vector3(len, y1 - y0, thick) : new Vector3(thick, y1 - y0, len);
        return new Piece(c, size, kind);
    }

    /// <summary>Wall pieces, slabs, trims and rubble in the local frame. <paramref name="breaches"/>: blown-out sections ("face:index").</summary>
    public static List<Piece> Pieces(Spec s, ICollection<string>? breaches = null)
    {
        var p = new List<Piece>();
        float hw = s.W / 2, hd = s.D / 2, h = s.H, t = Thick, f = Floor;
        p.Add(new Piece(new Vector3(0, f / 2, 0), new Vector3(s.W, f, s.D), 1));
        p.Add(new Piece(new Vector3(0, -0.6f, 0), new Vector3(s.W + 0.1f, 1.2f, s.D + 0.1f), 4));   // footing reaches down to uneven ground
        if (s.Roof is "flat" or "wire")
        {
            p.Add(new Piece(new Vector3(0, f + h + 0.1f, 0), new Vector3(s.W + 0.3f, 0.2f, s.D + 0.3f), 2));
            foreach (var sx in new[] { -1f, 1f })
            {
                p.Add(new Piece(new Vector3(sx * (hw + 0.1f), f + h + 0.4f, 0), new Vector3(0.1f, 0.4f, s.D + 0.3f), 0));
                p.Add(new Piece(new Vector3(0, f + h + 0.4f, sx * (hd + 0.1f)), new Vector3(s.W + 0.3f, 0.4f, 0.1f), 0));
                p.Add(new Piece(new Vector3(sx * (hw + 0.1f), f + h + 0.62f, 0), new Vector3(0.16f, 0.04f, s.D + 0.36f), 5));   // coping
                p.Add(new Piece(new Vector3(0, f + h + 0.62f, sx * (hd + 0.1f)), new Vector3(s.W + 0.36f, 0.04f, 0.16f), 5));
            }
        }
        else p.Add(new Piece(new Vector3(0, f + h + 0.08f, 0), new Vector3(s.W, 0.16f, s.D), 2));   // ceiling under a pitched roof

        const float sill = 1.0f, wh = 0.9f;
        var rng = new RandomNumberGenerator();
        for (var face = 0; face < 4; face++)
        {
            float? runFrom = null, runTo = null;
            void FlushRun()
            {
                if (runFrom is { } a && runTo is { } b)
                {
                    p.Add(Seg(s, face, a, b, f, f + h, 0));
                    p.Add(Seg(s, face, a, b, f - 0.05f, f + 0.32f, 5, t + 0.05f));   // plinth band
                }
                runFrom = runTo = null;
            }
            foreach (var c in Cells(s, face, breaches))
            {
                if (c.Type == CellType.Solid) { runFrom ??= c.From; runTo = c.To; continue; }
                FlushRun();
                switch (c.Type)
                {
                    case CellType.Window:
                    {
                        var ww = Mathf.Min(1.0f, c.Width - 0.3f);
                        var pw = (c.Width - ww) / 2;
                        var top = sill + wh;
                        p.Add(Seg(s, face, c.From, c.To, f, f + sill, 0));
                        p.Add(Seg(s, face, c.From, c.To, f + top, f + h, 0));
                        p.Add(Seg(s, face, c.From, c.From + pw, f + sill, f + top, 0));
                        p.Add(Seg(s, face, c.To - pw, c.To, f + sill, f + top, 0));
                        p.Add(Seg(s, face, c.From + pw, c.To - pw, f + sill, f + top, 3));
                        p.Add(Seg(s, face, c.From, c.To, f - 0.05f, f + 0.32f, 5, t + 0.05f));
                        p.Add(Seg(s, face, c.From + pw - 0.06f, c.To - pw + 0.06f, f + sill - 0.07f, f + sill, 5, t + 0.14f));    // sill ledge
                        p.Add(Seg(s, face, c.From + pw - 0.08f, c.To - pw + 0.08f, f + top, f + top + 0.12f, 5, t + 0.05f)); // lintel
                        break;
                    }
                    case CellType.Door:
                    {
                        var pw = (c.Width - DoorW) / 2;
                        p.Add(Seg(s, face, c.From, c.From + pw, f, f + h, 0));
                        p.Add(Seg(s, face, c.To - pw, c.To, f, f + h, 0));
                        p.Add(Seg(s, face, c.From, c.To, f + DoorH, f + h, 0));
                        break;
                    }
                    case CellType.Breach:
                    {
                        // The hole, a ragged stub each side, the wall over it, chunks hanging off the edges, rubble both sides.
                        const float stub = 0.07f;
                        var gapTop = Mathf.Min(f + BreachH, f + h - 0.25f);
                        p.Add(Seg(s, face, c.From, c.From + stub, f, f + h, 0));
                        p.Add(Seg(s, face, c.To - stub, c.To, f, f + h, 0));
                        p.Add(Seg(s, face, c.From, c.To, gapTop, f + h, 0));
                        rng.Seed = (ulong)(face * 977 + c.Index * 131 + 7);
                        var (mid, along, n) = FaceFrame(s, face);
                        Vector3 At(float u, float y, float o) => mid + along * u + n * o + Vector3.Up * y;
                        for (var i = 0; i < 9; i++)
                        {
                            var edge = i % 3;
                            var u = edge == 0 ? c.From + stub + rng.RandfRange(0, 0.12f) : edge == 1 ? c.To - stub - rng.RandfRange(0, 0.12f) : rng.RandfRange(c.From + 0.2f, c.To - 0.2f);
                            var y = edge == 2 ? gapTop - rng.RandfRange(0.02f, 0.1f) : rng.RandfRange(f + 0.2f, gapTop - 0.1f);
                            var sz = rng.RandfRange(0.12f, 0.26f);
                            p.Add(new Piece(At(u, y, rng.RandfRange(-0.06f, 0.06f)), new Vector3(sz, sz * rng.RandfRange(0.6f, 1.2f), t * rng.RandfRange(0.5f, 0.9f)), 7,
                                new Vector3(rng.RandfRange(-0.5f, 0.5f), rng.RandfRange(-0.4f, 0.4f), rng.RandfRange(-0.7f, 0.7f))));
                        }
                        for (var i = 0; i < 14; i++)
                        {
                            var outside = i % 2 == 0;
                            var sz = rng.RandfRange(0.12f, 0.34f);
                            var o = (outside ? 1 : -1) * rng.RandfRange(0.25f, 1.1f);
                            var baseY = outside ? 0 : f;
                            p.Add(new Piece(At(rng.RandfRange(c.From - 0.2f, c.To + 0.2f), baseY + sz * 0.3f, o), new Vector3(sz, sz * 0.6f, sz * rng.RandfRange(0.7f, 1.3f)), 6,
                                new Vector3(rng.RandfRange(-0.4f, 0.4f), rng.RandfRange(-3f, 3f), rng.RandfRange(-0.4f, 0.4f))));
                        }
                        break;
                    }
                }
            }
            FlushRun();
        }
        if (s.InnerWall)
        {
            // Inner wall across the house at 42 % from the back, with a doorway in the middle; large ones also split
            // the back part in two.
            var z = -hd + s.D * 0.42f;
            const float gap = 1.0f;
            var seg = (s.W - 2 * t - gap) / 2;
            p.Add(new Piece(new Vector3(-hw + t + seg / 2, f + h / 2, z), new Vector3(seg, h, 0.15f), 0));
            p.Add(new Piece(new Vector3(hw - t - seg / 2, f + h / 2, z), new Vector3(seg, h, 0.15f), 0));
            p.Add(new Piece(new Vector3(0, f + DoorH + (h - DoorH) / 2, z), new Vector3(gap, h - DoorH, 0.15f), 0));
            if (s.W >= 14)
            {
                var x = -hw + s.W * 0.38f;
                var z0 = -hd + t;
                var len = z - 0.075f - z0;
                var part = (len - gap) / 2;
                p.Add(new Piece(new Vector3(x, f + h / 2, z0 + part / 2), new Vector3(0.15f, h, part), 0));
                p.Add(new Piece(new Vector3(x, f + h / 2, z - 0.075f - part / 2), new Vector3(0.15f, h, part), 0));
                p.Add(new Piece(new Vector3(x, f + DoorH + (h - DoorH) / 2, z0 + len / 2), new Vector3(0.15f, h - DoorH, gap), 0));
            }
        }
        return p;
    }

    static readonly Dictionary<string, Material> Mats = new();

    static Material M(string key, Func<Material> make) => Mats.TryGetValue(key, out var m) ? m : Mats[key] = make();
    static StandardMaterial3D Flat(Color c, float rough, float metal = 0) => new() { AlbedoColor = c, Roughness = rough, Metallic = metal };

    /// <summary>Builds the building (without the door, which is a <see cref="Door"/>): visible meshes and/or colliders.</summary>
    public static Node3D Build(Spec s, Vector3 origin, float yaw, bool collision = true, bool visuals = true, ICollection<string>? breaches = null)
    {
        var root = new Node3D { Name = $"Base_{s.Id}", Transform = Frame(origin, yaw) };
        var body = new StaticBody3D { CollisionLayer = collision ? WorldGen.LayerWorld : 0, CollisionMask = 0 };
        root.AddChild(body);
        var pieces = Pieces(s, breaches);
        if (collision)
            foreach (var pc in pieces)
                if (pc.Kind <= 4) body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = pc.S }, Position = pc.C });
        if (!visuals) return root;

        var wall = M("wall" + s.Id, () => (Material?)AssetLib.Surface(s.Wall, s.WallTile, s.Tint) ?? Flat(s.Tint * 0.6f, 0.9f));
        var slab = M("slab", () => (Material?)AssetLib.Surface("brushed_concrete", 2.0f, new Color(0.7f, 0.7f, 0.68f)) ?? Flat(new Color(0.5f, 0.5f, 0.48f), 0.9f));
        var bars = M("bars", () => Flat(new Color(0.12f, 0.12f, 0.12f), 0.5f, 0.8f));
        var trim = s.Style switch
        {
            "wood" => M("trim_wood", () => (Material?)AssetLib.Surface("wood_planks_dirt", 1.2f, new Color(0.55f, 0.45f, 0.35f)) ?? Flat(new Color(0.3f, 0.22f, 0.15f), 0.8f)),
            "plaster" => M("trim_plaster", () => Flat(new Color(0.88f, 0.86f, 0.8f), 0.7f)),
            "metal" or "container" => M("trim_metal", () => Flat(new Color(0.2f, 0.21f, 0.22f), 0.5f, 0.6f)),
            "vault" => M("trim_vault", () => Flat(new Color(0.16f, 0.17f, 0.18f), 0.4f, 0.7f)),
            _ => M("trim_concrete", () => (Material?)AssetLib.Surface("brushed_concrete", 1.5f, new Color(0.55f, 0.55f, 0.53f)) ?? Flat(new Color(0.45f, 0.45f, 0.43f), 0.9f)),
        };
        var glass = M("glass", () => new StandardMaterial3D { AlbedoColor = new Color(0.1f, 0.13f, 0.14f, 0.55f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, Metallic = 0.6f, Roughness = 0.08f });
        void Mesh(Mesh mesh, Material mat, Vector3 at, Vector3 rot = default, float range = 160) =>
            root.AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = mat, Position = at, Rotation = rot, VisibilityRangeEnd = range, VisibilityRangeEndMargin = 10 });
        void Box(Vector3 at, Vector3 size, Material mat, Vector3 rot = default, float range = 160) => Mesh(new BoxMesh { Size = size }, mat, at, rot, range);

        foreach (var pc in pieces)
        {
            switch (pc.Kind)
            {
                case 3:
                {
                    // Window: dark glass behind vertical steel bars.
                    var horizontal = pc.S.X > pc.S.Z;
                    Box(pc.C, horizontal ? pc.S with { Z = 0.02f } : pc.S with { X = 0.02f }, glass);
                    var len = horizontal ? pc.S.X : pc.S.Z;
                    for (var i = 1; i < 8; i++)
                    {
                        var off = -len / 2 + len * i / 8;
                        Mesh(new CylinderMesh { TopRadius = 0.014f, BottomRadius = 0.014f, Height = pc.S.Y, RadialSegments = 6 }, bars, pc.C + (horizontal ? new Vector3(off, 0, 0) : new Vector3(0, 0, off)), default, 90);
                    }
                    foreach (var y in new[] { -pc.S.Y / 2 + 0.03f, pc.S.Y / 2 - 0.03f })
                        Box(pc.C + new Vector3(0, y, 0), horizontal ? new Vector3(pc.S.X, 0.04f, 0.04f) : new Vector3(0.04f, 0.04f, pc.S.Z), bars, default, 90);
                    break;
                }
                case 5: Box(pc.C, pc.S, trim); break;
                case 6: case 7: Box(pc.C, pc.S, wall, pc.Rot, 90); break;
                default: Box(pc.C, pc.S, pc.Kind is 1 or 2 or 4 ? slab : wall); break;
            }
        }
        Roof(s, root, wall, trim);
        Dress(s, root, wall, trim, breaches);

        var doorGone = breaches?.Contains(Cells(s, 0).First(c => c.Type == CellType.Door).Key) == true;
        var z = s.D / 2;
        if (!doorGone)
        {
            // A door frame around the front opening and the keypad beside it.
            var frame = s.Style == "vault" ? M("vaultframe", () => Flat(new Color(0.35f, 0.36f, 0.37f), 0.3f, 0.9f)) : M("frame", () => Flat(new Color(0.2f, 0.18f, 0.16f), 0.7f));
            var fw = s.Style == "vault" ? 0.16f : 0.08f;
            foreach (var x in new[] { -DoorW / 2 - fw / 2, DoorW / 2 + fw / 2 })
                Box(new Vector3(x, Floor + DoorH / 2, z + 0.01f), new Vector3(fw, DoorH, 0.05f + fw * 0.4f), frame);
            Box(new Vector3(0, Floor + DoorH + fw / 2, z + 0.01f), new Vector3(DoorW + 2 * fw, fw, 0.05f + fw * 0.4f), frame);
            Box(new Vector3(DoorW / 2 + 0.25f + fw, 1.35f, z + 0.02f), new Vector3(0.1f, 0.15f, 0.03f), M("keypad", () => Flat(new Color(0.08f, 0.08f, 0.09f), 0.4f, 0.5f)));
            Box(new Vector3(DoorW / 2 + 0.25f + fw, 1.4f, z + 0.037f), new Vector3(0.06f, 0.025f, 0.005f), M("keyled", () => new StandardMaterial3D { AlbedoColor = new Color(0.2f, 1f, 0.3f), EmissionEnabled = true, Emission = new Color(0.1f, 0.8f, 0.2f) }));
        }
        var lamp = new OmniLight3D { LightColor = new Color(1f, 0.82f, 0.6f), LightEnergy = 1.2f, OmniRange = 6, Position = new Vector3(0, Floor + DoorH + 0.35f, z + 0.3f) };
        root.AddChild(lamp);
        Mesh(new SphereMesh { Radius = 0.07f, Height = 0.1f }, M("bulb", () => new StandardMaterial3D { AlbedoColor = new Color(1, 0.9f, 0.7f), EmissionEnabled = true, Emission = new Color(1, 0.8f, 0.5f), EmissionEnergyMultiplier = 2 }), lamp.Position + new Vector3(0, 0.05f, -0.2f));
        Box(lamp.Position + new Vector3(0, 0.05f, -0.27f), new Vector3(0.12f, 0.12f, 0.06f), bars);
        return root;
    }

    /// <summary>Pitched tile roof with gable ends, a single-slope sheet roof, or the flat roof's extras (water tank, wire).</summary>
    static void Roof(Spec s, Node3D root, Material wall, Material trim)
    {
        float hw = s.W / 2, hd = s.D / 2, top = Floor + s.H + 0.16f;
        void Add(Mesh mesh, Material mat, Vector3 at, Vector3 rot = default) =>
            root.AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = mat, Position = at, Rotation = rot, VisibilityRangeEnd = 220, VisibilityRangeEndMargin = 15 });
        var metal = M("gutter", () => Flat(new Color(0.32f, 0.33f, 0.33f), 0.45f, 0.7f));
        switch (s.Roof)
        {
            case "gable":
            {
                var tiles = M("roof_" + s.RoofTex, () => (Material?)AssetLib.Surface(s.RoofTex, 1.6f, new Color(0.9f, 0.85f, 0.8f)) ?? Flat(new Color(0.5f, 0.25f, 0.18f), 0.85f));
                const float ov = 0.45f;
                var rise = Mathf.Min(s.D * 0.3f, 2.4f);
                var run = hd + ov;
                var slope = Mathf.Atan2(rise, hd);
                var len = run / Mathf.Cos(slope);
                foreach (var side in new[] { -1f, 1f })
                {
                    var c = new Vector3(0, top + rise - Mathf.Tan(slope) * run / 2 + 0.02f, side * run / 2);
                    Add(new BoxMesh { Size = new Vector3(s.W + 2 * ov, 0.09f, len) }, tiles, c, new Vector3(side * slope, 0, 0));
                    // Gutter along the eave and a downpipe at each front / back corner.
                    var eaveY = top + rise - Mathf.Tan(slope) * run - 0.06f;
                    Add(new BoxMesh { Size = new Vector3(s.W + 2 * ov, 0.1f, 0.12f) }, metal, new Vector3(0, eaveY, side * (run + 0.02f)));
                    foreach (var sx in new[] { -1f, 1f })
                        Add(new CylinderMesh { TopRadius = 0.045f, BottomRadius = 0.045f, Height = eaveY, RadialSegments = 8 }, metal, new Vector3(sx * (hw + ov - 0.15f), eaveY / 2, side * (hd + 0.08f)));
                }
                Add(new BoxMesh { Size = new Vector3(s.W + 2 * ov + 0.04f, 0.12f, 0.26f) }, tiles, new Vector3(0, top + rise + 0.03f, 0));   // ridge cap
                // Gable ends: wall triangles on the side walls, and fascia boards under the roof edges.
                foreach (var sx in new[] { -1f, 1f })
                {
                    Add(new PrismMesh { Size = new Vector3(s.D, rise, Thick), LeftToRight = 0.5f }, wall, new Vector3(sx * (hw - Thick / 2), top + rise / 2 - 0.02f, 0), new Vector3(0, Mathf.Pi / 2, 0));
                    foreach (var side in new[] { -1f, 1f })
                        Add(new BoxMesh { Size = new Vector3(0.05f, 0.2f, len) }, trim, new Vector3(sx * (hw + ov), top + rise - Mathf.Tan(slope) * run / 2 - 0.08f, side * run / 2), new Vector3(side * slope, 0, 0));
                }
                break;
            }
            case "shed":
            {
                var sheet = M("roof_sheet", () => (Material?)AssetLib.Surface("rusty_metal_02", 1.0f, new Color(0.7f, 0.72f, 0.74f), 0.5f) ?? Flat(new Color(0.45f, 0.46f, 0.47f), 0.5f, 0.6f));
                const float ov = 0.4f;
                var rise = Mathf.Clamp(s.D * 0.12f, 0.5f, 1.3f);
                var slope = Mathf.Atan2(rise, s.D);
                var len = (s.D + 2 * ov) / Mathf.Cos(slope);
                Add(new BoxMesh { Size = new Vector3(s.W + 2 * ov, 0.06f, len) }, sheet, new Vector3(0, top + rise / 2 + 0.04f, 0), new Vector3(slope, 0, 0));
                // Corrugation ribs across the sheet.
                for (var x = -hw - ov + 0.3f; x < hw + ov; x += 0.6f)
                    Add(new BoxMesh { Size = new Vector3(0.05f, 0.04f, len) }, sheet, new Vector3(x, top + rise / 2 + 0.08f, 0), new Vector3(slope, 0, 0));
                // Front wall rises to the high edge; side triangles close the gap.
                Add(new BoxMesh { Size = new Vector3(s.W, rise, Thick) }, wall, new Vector3(0, top + rise / 2, hd - Thick / 2));
                foreach (var sx in new[] { -1f, 1f })
                    Add(new PrismMesh { Size = new Vector3(s.D, rise, Thick), LeftToRight = 1f }, wall, new Vector3(sx * (hw - Thick / 2), top + rise / 2, 0), new Vector3(0, -Mathf.Pi / 2, 0));
                var eaveY = top - 0.04f;
                Add(new BoxMesh { Size = new Vector3(s.W + 2 * ov, 0.1f, 0.12f) }, metal, new Vector3(0, eaveY, -hd - ov - 0.02f));
                foreach (var sx in new[] { -1f, 1f })
                    Add(new CylinderMesh { TopRadius = 0.045f, BottomRadius = 0.045f, Height = eaveY, RadialSegments = 8 }, metal, new Vector3(sx * (hw - 0.2f), eaveY / 2, -hd - 0.1f));
                break;
            }
            default:
            {
                // Flat roof: a water tank on a stand for houses, a vent box, barbed wire on the fortified ones.
                if (s.Style is "plaster" or "brick" or "container")
                {
                    var tank = M("watertank", () => Flat(new Color(0.15f, 0.32f, 0.55f), 0.5f));
                    var at = new Vector3(hw * 0.5f, top + 0.5f, -hd * 0.4f);
                    Add(new BoxMesh { Size = new Vector3(1.3f, 0.3f, 1.3f) }, trim, at - Vector3.Up * 0.35f);
                    Add(new CylinderMesh { TopRadius = 0.52f, BottomRadius = 0.62f, Height = 0.8f, RadialSegments = 20 }, tank, at + Vector3.Up * 0.2f);
                    Add(new CylinderMesh { TopRadius = 0.56f, BottomRadius = 0.56f, Height = 0.08f, RadialSegments = 20 }, tank, at + Vector3.Up * 0.64f);
                }
                Add(new BoxMesh { Size = new Vector3(0.8f, 0.5f, 0.6f) }, metal, new Vector3(-hw * 0.45f, top + 0.25f, hd * 0.2f));
                if (s.Roof == "wire")
                {
                    var wire = M("wire", () => Flat(new Color(0.4f, 0.4f, 0.38f), 0.4f, 0.9f));
                    var y0 = Floor + s.H + 0.64f;
                    foreach (var (a, b) in new[] { (new Vector3(-hw - 0.1f, 0, -hd - 0.1f), new Vector3(hw + 0.1f, 0, -hd - 0.1f)), (new Vector3(-hw - 0.1f, 0, hd + 0.1f), new Vector3(hw + 0.1f, 0, hd + 0.1f)),
                                 (new Vector3(-hw - 0.1f, 0, -hd - 0.1f), new Vector3(-hw - 0.1f, 0, hd + 0.1f)), (new Vector3(hw + 0.1f, 0, -hd - 0.1f), new Vector3(hw + 0.1f, 0, hd + 0.1f)) })
                    {
                        var len = a.DistanceTo(b);
                        var dir = (b - a).Normalized();
                        var rotY = Mathf.Atan2(dir.X, dir.Z);
                        for (var d = 0f; d <= len; d += 2f)
                            Add(new BoxMesh { Size = new Vector3(0.04f, 0.5f, 0.04f) }, wire, a + dir * d + Vector3.Up * (y0 + 0.25f));
                        // Concertina: a run of loops along the top.
                        for (var d = 0.15f; d < len; d += 0.3f)
                            Add(new TorusMesh { InnerRadius = 0.2f, OuterRadius = 0.215f, Rings = 10, RingSegments = 4 }, wire, a + dir * d + Vector3.Up * (y0 + 0.32f), new Vector3(Mathf.Pi / 2, rotY, 0.3f));
                    }
                }
                break;
            }
        }
    }

    /// <summary>Style dressing on the outside: corner posts, sandbags, container ribs, vault armour, window shutters.</summary>
    static void Dress(Spec s, Node3D root, Material wall, Material trim, ICollection<string>? breaches)
    {
        float hw = s.W / 2, hd = s.D / 2, f = Floor, h = s.H;
        void Box(Vector3 at, Vector3 size, Material mat, Vector3 rot = default, float range = 120) =>
            root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size }, MaterialOverride = mat, Position = at, Rotation = rot, VisibilityRangeEnd = range, VisibilityRangeEndMargin = 10 });
        switch (s.Style)
        {
            case "wood":
                foreach (var sx in new[] { -1f, 1f })
                    foreach (var sz in new[] { -1f, 1f })
                        root.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.13f, BottomRadius = 0.15f, Height = h + 0.2f, RadialSegments = 10 }, MaterialOverride = trim, Position = new Vector3(sx * (hw + 0.02f), f + h / 2, sz * (hd + 0.02f)), VisibilityRangeEnd = 160 });
                break;
            case "brick":
                // Concrete corner columns and a ring beam under the roof, like a real masonry house.
                foreach (var sx in new[] { -1f, 1f })
                    foreach (var sz in new[] { -1f, 1f })
                        Box(new Vector3(sx * (hw - 0.1f), f + h / 2, sz * (hd - 0.1f)), new Vector3(0.32f, h, 0.32f), trim);
                foreach (var sz in new[] { -1f, 1f }) Box(new Vector3(0, f + h - 0.1f, sz * (hd - 0.1f)), new Vector3(s.W + 0.04f, 0.22f, 0.3f), trim);
                foreach (var sx in new[] { -1f, 1f }) Box(new Vector3(sx * (hw - 0.1f), f + h - 0.1f, 0), new Vector3(0.3f, 0.22f, s.D + 0.04f), trim);
                break;
            case "concrete":
            {
                // Sandbag walls either side of the door.
                var bag = M("sandbag", () => (Material?)AssetLib.Surface("coast_sand_01", 0.8f, new Color(0.72f, 0.66f, 0.5f)) ?? Flat(new Color(0.55f, 0.5f, 0.38f), 0.95f));
                foreach (var side in new[] { -1f, 1f })
                    for (var row = 0; row < 3; row++)
                        for (var i = 0; i < 3; i++)
                        {
                            var x = side * (DoorW / 2 + 0.75f + i * 0.58f + (row % 2) * 0.29f);
                            if (Mathf.Abs(x) > hw - 0.2f) continue;
                            root.AddChild(new MeshInstance3D { Mesh = new CapsuleMesh { Radius = 0.15f, Height = 0.6f, RadialSegments = 8, Rings = 2 }, MaterialOverride = bag,
                                Position = new Vector3(x, 0.13f + row * 0.24f, hd + 0.55f), Rotation = new Vector3(0, 0, Mathf.Pi / 2), Scale = new Vector3(1, 1, 0.75f), VisibilityRangeEnd = 110 });
                        }
                break;
            }
            case "container":
            {
                // Corrugated container walls: vertical ribs, corner posts, top and bottom rails.
                var rib = M("rib" + s.Id, () => (Material?)AssetLib.Surface(s.Wall, s.WallTile, s.Tint.Darkened(0.12f), 0.4f) ?? Flat(s.Tint * 0.5f, 0.6f, 0.4f));
                foreach (var sz in new[] { -1f, 1f })
                    for (var x = -hw + 0.3f; x < hw - 0.2f; x += 0.42f)
                    {
                        if (sz > 0 && Mathf.Abs(x) < DoorW / 2 + 0.2f) continue;
                        Box(new Vector3(x, f + h / 2, sz * (hd + 0.02f)), new Vector3(0.12f, h - 0.3f, 0.05f), rib);
                    }
                foreach (var sx in new[] { -1f, 1f })
                    for (var z = -hd + 0.3f; z < hd - 0.2f; z += 0.42f)
                        Box(new Vector3(sx * (hw + 0.02f), f + h / 2, z), new Vector3(0.05f, h - 0.3f, 0.12f), rib);
                foreach (var sx in new[] { -1f, 1f })
                    foreach (var sz in new[] { -1f, 1f })
                        Box(new Vector3(sx * (hw - 0.04f), f + h / 2, sz * (hd - 0.04f)), new Vector3(0.18f, h + 0.1f, 0.18f), trim);
                foreach (var y in new[] { f + 0.08f, f + h - 0.08f })
                {
                    foreach (var sz in new[] { -1f, 1f }) Box(new Vector3(0, y, sz * (hd + 0.03f)), new Vector3(s.W, 0.16f, 0.08f), trim);
                    foreach (var sx in new[] { -1f, 1f }) Box(new Vector3(sx * (hw + 0.03f), y, 0), new Vector3(0.08f, 0.16f, s.D), trim);
                }
                break;
            }
            case "vault":
            {
                // Armoured: steel plates bolted over the concrete, hazard stripes by the door.
                var steel = M("vaultsteel", () => Flat(new Color(0.24f, 0.25f, 0.26f), 0.35f, 0.75f));
                var rivet = M("rivet", () => Flat(new Color(0.5f, 0.5f, 0.5f), 0.3f, 0.9f));
                for (var face = 0; face < 4; face++)
                {
                    var (mid, along, n) = FaceFrame(s, face);
                    var len = FaceLength(s, face) + (face <= 1 ? 0 : 0.5f);
                    var plates = Mathf.Max(1, Mathf.RoundToInt(len / 1.6f));
                    for (var i = 0; i < plates; i++)
                    {
                        var u = -len / 2 + (i + 0.5f) * len / plates;
                        if (face == 0 && Mathf.Abs(u) < DoorW / 2 + 0.4f) continue;
                        var at = mid + along * u + n * (Thick / 2 + 0.02f) + Vector3.Up * (f + h / 2);
                        Box(at, along == Vector3.Right ? new Vector3(len / plates - 0.04f, h - 0.1f, 0.03f) : new Vector3(0.03f, h - 0.1f, len / plates - 0.04f), steel);
                        foreach (var dy in new[] { -h / 2 + 0.15f, h / 2 - 0.15f })
                            foreach (var du in new[] { -len / plates / 2 + 0.12f, len / plates / 2 - 0.12f })
                                Box(at + along * du + Vector3.Up * dy + n * 0.02f, new Vector3(0.04f, 0.04f, 0.04f), rivet, default, 50);
                    }
                }
                var yellow = M("hazard_y", () => Flat(new Color(0.85f, 0.65f, 0.05f), 0.6f));
                var black = M("hazard_k", () => Flat(new Color(0.05f, 0.05f, 0.05f), 0.6f));
                for (var i = 0; i < 6; i++)
                    foreach (var side in new[] { -1f, 1f })
                        Box(new Vector3(side * (DoorW / 2 + 0.25f), 0.3f + i * 0.12f, hd + 0.04f), new Vector3(0.16f, 0.12f, 0.02f), i % 2 == 0 ? yellow : black, new Vector3(0, 0, 0.6f), 60);
                break;
            }
            case "plaster":
            {
                // Wooden shutters beside the windows.
                var shutter = M("shutter", () => Flat(new Color(0.18f, 0.32f, 0.22f), 0.75f));
                for (var face = 0; face < 4; face++)
                {
                    var (mid, along, n) = FaceFrame(s, face);
                    foreach (var c in Cells(s, face, breaches).Where(c => c.Type == CellType.Window))
                    {
                        var ww = Mathf.Min(1.0f, c.Width - 0.3f);
                        foreach (var side in new[] { -1f, 1f })
                        {
                            var at = mid + along * (c.Mid + side * (ww / 2 + 0.2f)) + n * (Thick / 2 + 0.03f) + Vector3.Up * (f + 1.45f);
                            Box(at, along == Vector3.Right ? new Vector3(0.36f, 0.95f, 0.04f) : new Vector3(0.04f, 0.95f, 0.36f), shutter);
                        }
                    }
                }
                break;
            }
            case "metal":
            {
                // Steel frame posts along the walls.
                for (var face = 0; face < 4; face++)
                {
                    var (mid, along, n) = FaceFrame(s, face);
                    var len = FaceLength(s, face);
                    for (var u = -len / 2; u <= len / 2 + 0.01f; u += len / Mathf.Max(1, Mathf.RoundToInt(len / 3f)))
                    {
                        if (face == 0 && Mathf.Abs(u) < DoorW / 2 + 0.3f) continue;
                        Box(mid + along * u + n * (Thick / 2 + 0.06f) + Vector3.Up * (f + h / 2), along == Vector3.Right ? new Vector3(0.16f, h, 0.12f) : new Vector3(0.12f, h, 0.16f), trim);
                    }
                }
                break;
            }
        }
    }
}
