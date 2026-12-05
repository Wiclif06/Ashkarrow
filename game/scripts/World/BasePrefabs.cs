using System.Collections.Generic;
using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.World;

/// <summary>
/// The player bases the staff hand out: 3 small and 2 medium buildings. Each is a solid shell (floor slab, walls
/// with barred windows, flat roof with a parapet), a lockable front door and, for the medium ones, an inner wall
/// with a doorway. Local frame: floor at y = 0, centred, the door in the front wall (+Z).
/// </summary>
public static class BasePrefabs
{
    public record Spec(string Id, string Name, string Size, float W, float D, float H, string Wall, float WallTile, Color Tint, bool InnerWall, int WindowsPerSide);

    public static readonly Dictionary<string, Spec> All = new()
    {
        ["pequena_1"] = new("pequena_1", "Barraco de alvenaria", "Pequena", 5.0f, 4.2f, 2.8f, "brick_wall_001", 1.5f, new Color(0.95f, 0.9f, 0.86f), false, 1),
        ["pequena_2"] = new("pequena_2", "Cabana de madeira", "Pequena", 5.6f, 4.6f, 2.7f, "brown_planks_05", 1.4f, new Color(0.82f, 0.72f, 0.6f), false, 1),
        ["pequena_3"] = new("pequena_3", "Bunker de concreto", "Pequena", 5.2f, 5.2f, 2.6f, "brushed_concrete", 2.0f, new Color(0.78f, 0.78f, 0.76f), false, 0),
        ["media_1"] = new("media_1", "Casa de alvenaria", "Média", 9.0f, 7.0f, 3.0f, "plastered_wall", 2.0f, new Color(0.92f, 0.88f, 0.8f), true, 2),
        ["media_2"] = new("media_2", "Galpão fortificado", "Média", 11.0f, 8.0f, 3.4f, "rusty_metal_02", 2.5f, new Color(0.85f, 0.85f, 0.85f), true, 2),
    };

    public const float Thick = 0.25f, DoorW = 1.1f, DoorH = 2.15f;

    /// <summary>World transform of a base placed at <paramref name="origin"/> turned by <paramref name="yaw"/>.</summary>
    public static Transform3D Frame(Vector3 origin, float yaw) => new(new Basis(Vector3.Up, yaw), origin);

    /// <summary>The front door's hinge (left edge of the gap seen from outside, leaf along +X, swinging inwards).</summary>
    public static Transform3D DoorHinge(Spec s, Vector3 origin, float yaw) =>
        Frame(origin, yaw) * new Transform3D(Basis.Identity, new Vector3(-DoorW / 2, 0.15f, s.D / 2 - Thick / 2));

    public static Vector3 DoorCenter(Spec s, Vector3 origin, float yaw) => DoorHinge(s, origin, yaw) * new Vector3(DoorW / 2, 1.0f, 0);

    /// <summary>Wall pieces (centre, size) in the local frame, including the slabs.</summary>
    public static List<(Vector3 C, Vector3 S, int Kind)> Pieces(Spec s)
    {
        // Kind: 0 wall, 1 floor, 2 roof, 3 window bars, 4 foundation skirt
        var p = new List<(Vector3, Vector3, int)>();
        float hw = s.W / 2, hd = s.D / 2, h = s.H, t = Thick, f = 0.15f;
        p.Add((new Vector3(0, f / 2, 0), new Vector3(s.W, f, s.D), 1));
        p.Add((new Vector3(0, -0.6f, 0), new Vector3(s.W + 0.1f, 1.2f, s.D + 0.1f), 4));   // footing reaches down to uneven ground
        p.Add((new Vector3(0, f + h + 0.1f, 0), new Vector3(s.W + 0.3f, 0.2f, s.D + 0.3f), 2));
        // Parapet on the roof.
        foreach (var sx in new[] { -1f, 1f })
        {
            p.Add((new Vector3(sx * (hw + 0.1f), f + h + 0.4f, 0), new Vector3(0.1f, 0.4f, s.D + 0.3f), 0));
            p.Add((new Vector3(0, f + h + 0.4f, sx * (hd + 0.1f)), new Vector3(s.W + 0.3f, 0.4f, 0.1f), 0));
        }
        // Front wall with the door gap and a lintel.
        var side = (s.W - DoorW) / 2;
        p.Add((new Vector3(-hw + side / 2, f + h / 2, hd - t / 2), new Vector3(side, h, t), 0));
        p.Add((new Vector3(hw - side / 2, f + h / 2, hd - t / 2), new Vector3(side, h, t), 0));
        p.Add((new Vector3(0, f + DoorH + (h - DoorH) / 2, hd - t / 2), new Vector3(DoorW, h - DoorH, t), 0));
        // Back wall.
        Windowed(p, s, new Vector3(0, 0, -hd + t / 2), s.W, Vector3.Right, s.WindowsPerSide);
        // Side walls.
        foreach (var sx in new[] { -1f, 1f })
            Windowed(p, s, new Vector3(sx * (hw - t / 2), 0, 0), s.D - 2 * t, Vector3.Back, s.WindowsPerSide);
        if (s.InnerWall)
        {
            // Inner wall across the house at 40 % from the back, with a doorway in the middle.
            var z = -hd + s.D * 0.42f;
            var gap = 1.0f;
            var seg = (s.W - 2 * t - gap) / 2;
            p.Add((new Vector3(-hw + t + seg / 2, f + h / 2, z), new Vector3(seg, h, 0.15f), 0));
            p.Add((new Vector3(hw - t - seg / 2, f + h / 2, z), new Vector3(seg, h, 0.15f), 0));
            p.Add((new Vector3(0, f + DoorH + (h - DoorH) / 2, z), new Vector3(gap, h - DoorH, 0.15f), 0));
        }
        return p;
    }

    /// <summary>A straight wall of length <paramref name="len"/> along <paramref name="along"/> through <paramref name="mid"/>,
    /// with <paramref name="windows"/> barred windows (sill at 1.0 m, 1.0 × 0.9 m).</summary>
    static void Windowed(List<(Vector3, Vector3, int)> p, Spec s, Vector3 mid, float len, Vector3 along, int windows)
    {
        const float f = 0.15f, sill = 1.0f, wh = 0.9f, ww = 1.0f;
        var t = Thick;
        Vector3 Size(float l, float h) => along == Vector3.Right ? new Vector3(l, h, t) : new Vector3(t, h, l);
        if (windows == 0)
        {
            p.Add((mid + new Vector3(0, f + s.H / 2, 0), Size(len, s.H), 0));
            return;
        }
        // Solid piers between the windows, full-height; a sill wall and a head wall over each window.
        var centres = new List<float>();
        for (var i = 0; i < windows; i++) centres.Add(-len / 2 + len * (i + 1) / (windows + 1));
        var from = -len / 2;
        foreach (var c in centres)
        {
            var a = c - ww / 2;
            if (a > from) p.Add((mid + along * ((from + a) / 2) + new Vector3(0, f + s.H / 2, 0), Size(a - from, s.H), 0));
            p.Add((mid + along * c + new Vector3(0, f + sill / 2, 0), Size(ww, sill), 0));
            var top = sill + wh;
            p.Add((mid + along * c + new Vector3(0, f + top + (s.H - top) / 2, 0), Size(ww, s.H - top), 0));
            p.Add((mid + along * c + new Vector3(0, f + sill + wh / 2, 0), Size(ww, wh), 3));   // bars fill the opening
            from = c + ww / 2;
        }
        p.Add((mid + along * ((from + len / 2) / 2) + new Vector3(0, f + s.H / 2, 0), Size(len / 2 - from, s.H), 0));
    }

    static readonly Dictionary<string, Material> Mats = new();

    static Material M(string key, System.Func<Material> make) => Mats.TryGetValue(key, out var m) ? m : Mats[key] = make();

    /// <summary>Builds the visible, colliding building (without the door, which is a <see cref="Door"/>).</summary>
    public static Node3D Build(Spec s, Vector3 origin, float yaw, bool collision = true)
    {
        var root = new Node3D { Name = $"Base_{s.Id}", Transform = Frame(origin, yaw) };
        var wall = M("wall" + s.Id, () => (Material?)AssetLib.Surface(s.Wall, s.WallTile, s.Tint) ?? new StandardMaterial3D { AlbedoColor = s.Tint * 0.6f, Roughness = 0.9f });
        var slab = M("slab", () => (Material?)AssetLib.Surface("brushed_concrete", 2.0f, new Color(0.7f, 0.7f, 0.68f)) ?? new StandardMaterial3D { AlbedoColor = new Color(0.5f, 0.5f, 0.48f) });
        var bars = M("bars", () => new StandardMaterial3D { AlbedoColor = new Color(0.12f, 0.12f, 0.12f), Metallic = 0.8f, Roughness = 0.5f });
        var body = new StaticBody3D { CollisionLayer = collision ? WorldGen.LayerWorld : 0, CollisionMask = 0 };
        root.AddChild(body);
        foreach (var (c, size, kind) in Pieces(s))
        {
            if (kind == 3)
            {
                // Window: dark glass behind vertical steel bars.
                root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size.X > size.Z ? size with { Z = 0.02f } : size with { X = 0.02f } },
                    MaterialOverride = M("glass", () => new StandardMaterial3D { AlbedoColor = new Color(0.1f, 0.13f, 0.14f, 0.55f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, Metallic = 0.6f, Roughness = 0.08f }), Position = c });
                var horizontal = size.X > size.Z;
                var len = horizontal ? size.X : size.Z;
                for (var i = 1; i < 8; i++)
                {
                    var off = -len / 2 + len * i / 8;
                    var at = c + (horizontal ? new Vector3(off, 0, 0) : new Vector3(0, 0, off));
                    root.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.014f, BottomRadius = 0.014f, Height = size.Y, RadialSegments = 6 }, MaterialOverride = bars, Position = at });
                }
                foreach (var y in new[] { -size.Y / 2 + 0.03f, size.Y / 2 - 0.03f })
                    root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = horizontal ? new Vector3(size.X, 0.04f, 0.04f) : new Vector3(0.04f, 0.04f, size.Z) }, MaterialOverride = bars, Position = c + new Vector3(0, y, 0) });
            }
            else
            {
                root.AddChild(new MeshInstance3D
                {
                    Mesh = new BoxMesh { Size = size }, Position = c,
                    MaterialOverride = kind is 1 or 2 or 4 ? slab : wall,
                });
            }
            if (collision) body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size }, Position = c });
        }
        // A door frame around the front opening, a lamp over it and a small number plate.
        var frame = M("frame", () => new StandardMaterial3D { AlbedoColor = new Color(0.2f, 0.18f, 0.16f), Roughness = 0.7f });
        var z = s.D / 2;
        foreach (var x in new[] { -DoorW / 2 - 0.04f, DoorW / 2 + 0.04f })
            root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.08f, DoorH, 0.05f) }, MaterialOverride = frame, Position = new Vector3(x, 0.15f + DoorH / 2, z + 0.01f) });
        root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(DoorW + 0.16f, 0.08f, 0.05f) }, MaterialOverride = frame, Position = new Vector3(0, 0.15f + DoorH + 0.04f, z + 0.01f) });
        // Keypad beside the door.
        root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.1f, 0.15f, 0.03f) }, MaterialOverride = M("keypad", () => new StandardMaterial3D { AlbedoColor = new Color(0.08f, 0.08f, 0.09f), Metallic = 0.5f, Roughness = 0.4f }), Position = new Vector3(DoorW / 2 + 0.25f, 1.35f, z + 0.02f) });
        root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.06f, 0.025f, 0.005f) }, MaterialOverride = M("keyled", () => new StandardMaterial3D { AlbedoColor = new Color(0.2f, 1f, 0.3f), EmissionEnabled = true, Emission = new Color(0.1f, 0.8f, 0.2f) }), Position = new Vector3(DoorW / 2 + 0.25f, 1.4f, z + 0.037f) });
        var lamp = new OmniLight3D { LightColor = new Color(1f, 0.82f, 0.6f), LightEnergy = 1.2f, OmniRange = 6, Position = new Vector3(0, 0.15f + DoorH + 0.35f, z + 0.3f) };
        root.AddChild(lamp);
        root.AddChild(new MeshInstance3D { Mesh = new SphereMesh { Radius = 0.07f, Height = 0.1f }, MaterialOverride = M("bulb", () => new StandardMaterial3D { AlbedoColor = new Color(1, 0.9f, 0.7f), EmissionEnabled = true, Emission = new Color(1, 0.8f, 0.5f), EmissionEnergyMultiplier = 2 }), Position = lamp.Position + new Vector3(0, 0.05f, -0.2f) });
        return root;
    }
}
