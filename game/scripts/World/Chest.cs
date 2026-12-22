using System.Collections.Generic;
using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.World;

/// <summary>
/// A placed storage container (<see cref="StorageKinds"/>): fifteen models from a market crate to a walk-up vault.
/// Lidded ones open with the lid swinging up on its back hinge; cabinets and safes open with a front door hinged on
/// the left (thick armoured doors with bolts, dials and wheels on the safes). It collides. Front = local +Z.
/// </summary>
public partial class Chest : StaticBody3D
{
    /// <summary>Legacy wooden chest size (the default kind).</summary>
    public const float W = 0.95f, D = 0.55f, H = 0.5f, LidH = 0.14f;
    public string Id { get; private set; } = "";
    public StorageKind Kind { get; private set; } = StorageKinds.Get(null);
    public bool IsOpen { get; private set; }
    Node3D _hinge = null!;
    float _angle, _target;

    static readonly Dictionary<string, Material> Mats = new();

    static Material Mat(string key)
    {
        if (Mats.TryGetValue(key, out var m)) return m;
        StandardMaterial3D Flat(Color c, float rough, float metal = 0) => new() { AlbedoColor = c, Roughness = rough, Metallic = metal };
        StandardMaterial3D Tex(string tex, float tile, Color tint, Color fallback, float metal = 0, float rough = -1)
        {
            var s = AssetLib.PlainSurface(tex, tile, tint, metal);
            if (s is null) return Flat(fallback, 0.8f, metal);
            if (rough >= 0) s.Roughness = rough;
            return s;
        }
        m = key switch
        {
            "wood" => Tex("brown_planks_05", 0.5f, new Color(0.72f, 0.55f, 0.38f), new Color(0.4f, 0.26f, 0.14f)),
            "crate" => Tex("wood_planks_dirt", 0.6f, new Color(0.95f, 0.85f, 0.7f), new Color(0.6f, 0.48f, 0.32f)),
            "olivewood" => Tex("wood_planks_dirt", 0.7f, new Color(0.46f, 0.5f, 0.3f), new Color(0.3f, 0.33f, 0.2f)),
            "olive" => Flat(new Color(0.24f, 0.27f, 0.17f), 0.6f, 0.35f),
            "galv" => Tex("rusty_metal_02", 1.2f, new Color(0.85f, 0.87f, 0.88f), new Color(0.55f, 0.57f, 0.58f), 0.7f, 0.45f),
            "iron" => Flat(new Color(0.16f, 0.15f, 0.14f), 0.45f, 0.85f),
            "steel_grey" => Flat(new Color(0.46f, 0.49f, 0.5f), 0.42f, 0.55f),
            "steel_green" => Flat(new Color(0.16f, 0.22f, 0.17f), 0.4f, 0.5f),
            "safe_black" => Flat(new Color(0.06f, 0.06f, 0.065f), 0.32f, 0.6f),
            "vault" => Flat(new Color(0.2f, 0.23f, 0.22f), 0.38f, 0.65f),
            "chrome" => Flat(new Color(0.85f, 0.86f, 0.88f), 0.15f, 1f),
            "brass" => Flat(new Color(0.78f, 0.6f, 0.28f), 0.25f, 1f),
            "red" => Flat(new Color(0.6f, 0.06f, 0.05f), 0.35f, 0.4f),
            "black_plastic" => Flat(new Color(0.05f, 0.05f, 0.05f), 0.55f),
            "white_plastic" => Flat(new Color(0.88f, 0.88f, 0.85f), 0.45f),
            "blue_plastic" => Flat(new Color(0.1f, 0.25f, 0.55f), 0.4f),
            "clear_plastic" => new StandardMaterial3D { AlbedoColor = new Color(0.75f, 0.8f, 0.85f, 0.55f), Roughness = 0.25f, Transparency = BaseMaterial3D.TransparencyEnum.Alpha },
            "yellow" => Flat(new Color(0.8f, 0.62f, 0.1f), 0.5f),
            "rope" => Flat(new Color(0.55f, 0.47f, 0.33f), 0.95f),
            "felt" => Flat(new Color(0.22f, 0.05f, 0.05f), 1f),
            "felt_grey" => Flat(new Color(0.2f, 0.2f, 0.21f), 1f),
            "dark" => Flat(new Color(0.05f, 0.045f, 0.04f), 1f),
            "screen" => new StandardMaterial3D { AlbedoColor = new Color(0.1f, 0.5f, 0.25f), EmissionEnabled = true, Emission = new Color(0.15f, 0.9f, 0.4f), EmissionEnergyMultiplier = 0.8f },
            _ => Flat(new Color(0.5f, 0.5f, 0.5f), 0.6f),
        };
        Mats[key] = m;
        return m;
    }

    static void Box(Node3D parent, string mat, Vector3 at, Vector3 size, Vector3? rot = null) =>
        parent.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size }, MaterialOverride = Mat(mat), Position = at, Rotation = rot ?? Vector3.Zero, VisibilityRangeEnd = 90 });

    /// <summary>A cylinder along local Y, or along X / Z (axis 'x' / 'z').</summary>
    static void Cyl(Node3D parent, string mat, Vector3 at, float r, float h, char axis = 'y', int seg = 16) =>
        parent.AddChild(new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = r, BottomRadius = r, Height = h, RadialSegments = seg, Rings = 1 },
            MaterialOverride = Mat(mat), Position = at, VisibilityRangeEnd = 60,
            Rotation = axis == 'x' ? new Vector3(0, 0, Mathf.Pi / 2) : axis == 'z' ? new Vector3(Mathf.Pi / 2, 0, 0) : Vector3.Zero,
        });

    public static Chest Create(string id, Vector3 pos, float yaw, string? kind = null)
    {
        var k = StorageKinds.Get(kind);
        var c = new Chest { Id = id, Kind = k, CollisionLayer = WorldGen.LayerWorld, CollisionMask = 0, Name = id.StartsWith("display_") ? "Chest_" + id : $"Chest_{(id.Length >= 8 ? id[..8] : id)}", Transform = new Transform3D(new Basis(Vector3.Up, yaw), pos) };
        c.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(k.W, k.TotalH, k.D) }, Position = new Vector3(0, k.TotalH / 2, 0) });
        if (k.Opening == StorageOpening.Lid)
        {
            c._hinge = new Node3D { Position = new Vector3(0, k.H, -k.D / 2) };
            c.AddChild(c._hinge);
            LiddedBody(c, k);
        }
        else
        {
            c._hinge = new Node3D { Position = new Vector3(-k.W / 2, 0, k.D / 2) };
            c.AddChild(c._hinge);
            Cabinet(c, k);
        }
        return c;
    }

    // ------------------------------------------------------------------ lidded containers

    static void LiddedBody(Chest c, StorageKind k)
    {
        float w = k.W, d = k.D, h = k.H, lh = k.LidH;
        var lid = c._hinge;
        // Lid helper: a point on the lid in chest coordinates (y from the lid's underside) → hinge space.
        Vector3 L(float x, float y, float z) => new(x, y, z + d / 2);
        void Shell(string mat, float wall = 0.02f)
        {
            Box(c, mat, new Vector3(0, wall / 2, 0), new Vector3(w, wall, d));
            Box(c, mat, new Vector3(0, h / 2, d / 2 - wall / 2), new Vector3(w, h, wall));
            Box(c, mat, new Vector3(0, h / 2, -d / 2 + wall / 2), new Vector3(w, h, wall));
            Box(c, mat, new Vector3(-w / 2 + wall / 2, h / 2, 0), new Vector3(wall, h, d - 2 * wall));
            Box(c, mat, new Vector3(w / 2 - wall / 2, h / 2, 0), new Vector3(wall, h, d - 2 * wall));
            Box(c, "dark", new Vector3(0, wall + 0.002f, 0), new Vector3(w - 2 * wall - 0.004f, 0.002f, d - 2 * wall - 0.004f));
        }
        switch (k.Style)
        {
            case "crate":
            {
                // Slatted market crate: corner posts, three slats a side with gaps, a slatted lid.
                foreach (var sx in new[] { -1f, 1f })
                    foreach (var sz in new[] { -1f, 1f })
                        Box(c, "crate", new Vector3(sx * (w / 2 - 0.02f), h / 2, sz * (d / 2 - 0.02f)), new Vector3(0.04f, h, 0.04f));
                Box(c, "crate", new Vector3(0, 0.01f, 0), new Vector3(w, 0.02f, d));
                for (var i = 0; i < 3; i++)
                {
                    var y = 0.05f + i * (h - 0.08f) / 2.4f + 0.03f;
                    foreach (var sz in new[] { -1f, 1f }) Box(c, "crate", new Vector3(0, y, sz * (d / 2 - 0.006f)), new Vector3(w, 0.07f, 0.012f));
                    foreach (var sx in new[] { -1f, 1f }) Box(c, "crate", new Vector3(sx * (w / 2 - 0.006f), y, 0), new Vector3(0.012f, 0.07f, d - 0.02f));
                }
                Box(c, "dark", new Vector3(0, 0.022f, 0), new Vector3(w - 0.06f, 0.002f, d - 0.06f));
                for (var i = 0; i < 4; i++)
                    Box(lid, "crate", L(0, lh / 2, -d / 2 + 0.06f + i * (d - 0.12f) / 3f), new Vector3(w + 0.01f, lh, 0.08f));
                foreach (var sx in new[] { -1f, 1f }) Box(lid, "crate", L(sx * (w / 2 - 0.05f), -0.005f, 0), new Vector3(0.05f, 0.012f, d - 0.04f));
                break;
            }
            case "tote":
            {
                // Clear storage tote with a blue snap-on lid and yellow clip handles.
                Shell("clear_plastic", 0.012f);
                Box(c, "blue_plastic", new Vector3(0, 0.012f, 0), new Vector3(w - 0.03f, 0.024f, d - 0.03f));
                Box(c, "clear_plastic", new Vector3(0, h - 0.015f, 0), new Vector3(w + 0.02f, 0.03f, d + 0.02f));
                Box(lid, "blue_plastic", L(0, lh / 2, 0), new Vector3(w + 0.03f, lh, d + 0.03f));
                for (var i = -2; i <= 2; i++) Box(lid, "blue_plastic", L(i * w / 6, lh + 0.006f, 0), new Vector3(0.025f, 0.012f, d - 0.06f));
                foreach (var sx in new[] { -1f, 1f })
                    Box(c, "yellow", new Vector3(sx * (w / 2 + 0.012f), h - 0.03f, 0), new Vector3(0.025f, 0.08f, d * 0.45f));
                break;
            }
            case "cooler":
            {
                // Cooler: white body with a blue base band, thick insulated lid, grey swing handles and a latch.
                Shell("white_plastic", 0.045f);
                Box(c, "blue_plastic", new Vector3(0, 0.035f, 0), new Vector3(w + 0.012f, 0.07f, d + 0.012f));
                Box(c, "white_plastic", new Vector3(0, h - 0.02f, 0), new Vector3(w + 0.006f, 0.04f, d + 0.006f));
                Box(lid, "white_plastic", L(0, lh / 2, 0), new Vector3(w + 0.012f, lh, d + 0.012f));
                Box(lid, "blue_plastic", L(0, lh + 0.004f, 0), new Vector3(w - 0.08f, 0.008f, d - 0.08f));
                Box(lid, "black_plastic", L(0, lh * 0.4f, d / 2 + 0.012f), new Vector3(0.06f, 0.05f, 0.018f));
                foreach (var sx in new[] { -1f, 1f })
                {
                    Box(c, "steel_grey", new Vector3(sx * (w / 2 + 0.02f), h * 0.7f, 0), new Vector3(0.015f, 0.025f, d * 0.55f));
                    foreach (var sz in new[] { -1f, 1f }) Box(c, "steel_grey", new Vector3(sx * (w / 2 + 0.012f), h * 0.7f, sz * d * 0.27f), new Vector3(0.025f, 0.035f, 0.025f));
                }
                break;
            }
            case "toolbox":
            {
                // Red steel tool chest: black plinth, drawer lines on the front, chrome latches, folding top handle.
                Shell("red", 0.015f);
                Box(c, "black_plastic", new Vector3(0, 0.02f, 0), new Vector3(w + 0.01f, 0.04f, d + 0.01f));
                for (var i = 1; i <= 2; i++) Box(c, "iron", new Vector3(0, i * h / 3f, d / 2 + 0.002f), new Vector3(w - 0.04f, 0.006f, 0.004f));
                for (var i = 0; i < 3; i++) Box(c, "chrome", new Vector3(0, (i + 0.5f) * h / 3f, d / 2 + 0.006f), new Vector3(0.14f, 0.012f, 0.01f));
                Box(lid, "red", L(0, lh / 2, 0), new Vector3(w + 0.01f, lh, d + 0.01f));
                Box(lid, "iron", L(0, lh + 0.008f, 0), new Vector3(0.3f, 0.016f, 0.03f));
                foreach (var sx in new[] { -1f, 1f })
                {
                    Box(lid, "iron", L(sx * 0.15f, lh + 0.004f, 0), new Vector3(0.02f, 0.02f, 0.04f));
                    Box(c, "chrome", new Vector3(sx * w * 0.35f, h - 0.02f, d / 2 + 0.01f), new Vector3(0.05f, 0.05f, 0.012f));
                }
                break;
            }
            case "ammocan":
            {
                // Olive steel ammunition can: embossed ribs, a yellow band, the clamp lever on the front and a folded handle.
                Shell("olive", 0.012f);
                foreach (var sz in new[] { -1f, 1f })
                    for (var i = 0; i < 2; i++) Box(c, "olive", new Vector3(0, h * (0.3f + i * 0.35f), sz * (d / 2 + 0.004f)), new Vector3(w - 0.06f, 0.025f, 0.008f));
                Box(c, "yellow", new Vector3(0, h * 0.5f, d / 2 + 0.009f), new Vector3(w * 0.4f, 0.018f, 0.002f));
                Box(lid, "olive", L(0, lh / 2, 0), new Vector3(w + 0.02f, lh, d + 0.02f));
                Box(lid, "olive", L(0, lh + 0.012f, 0), new Vector3(w * 0.45f, 0.012f, 0.03f));
                Box(lid, "iron", L(0, lh * 0.3f, d / 2 + 0.02f), new Vector3(0.09f, 0.03f, 0.025f));
                Box(c, "iron", new Vector3(0, h - 0.04f, d / 2 + 0.01f), new Vector3(0.12f, 0.05f, 0.012f));
                break;
            }
            case "footlocker":
            {
                // Military footlocker: olive plywood, black steel corners and edge strips, two latches, rope-less end handles.
                Shell("olivewood", 0.018f);
                foreach (var sx in new[] { -1f, 1f })
                    foreach (var sz in new[] { -1f, 1f })
                    {
                        Box(c, "iron", new Vector3(sx * (w / 2 - 0.025f), 0.03f, sz * (d / 2 - 0.025f)), new Vector3(0.06f, 0.06f, 0.06f));
                        Box(c, "iron", new Vector3(sx * (w / 2 - 0.004f), h / 2, sz * (d / 2 - 0.004f)), new Vector3(0.02f, h, 0.02f));
                        Box(lid, "iron", L(sx * (w / 2 - 0.025f), lh - 0.02f, sz * (d / 2 - 0.025f)), new Vector3(0.06f, 0.05f, 0.06f));
                    }
                Box(c, "iron", new Vector3(0, h - 0.012f, d / 2 + 0.002f), new Vector3(w, 0.024f, 0.008f));
                Box(lid, "olivewood", L(0, lh / 2, 0), new Vector3(w + 0.012f, lh, d + 0.012f));
                Box(lid, "iron", L(0, 0.012f, d / 2 + 0.008f), new Vector3(w + 0.012f, 0.024f, 0.008f));
                foreach (var sx in new[] { -1f, 1f })
                {
                    Box(c, "chrome", new Vector3(sx * w * 0.3f, h - 0.03f, d / 2 + 0.012f), new Vector3(0.05f, 0.06f, 0.012f));
                    Box(c, "iron", new Vector3(sx * (w / 2 + 0.015f), h * 0.6f, 0), new Vector3(0.015f, 0.025f, 0.14f));
                }
                break;
            }
            case "metalcrate":
            {
                // Galvanised steel crate: pressed vertical ribs, corner posts, ribbed lid, two hasps with a padlock.
                Shell("galv", 0.018f);
                for (var i = -3; i <= 3; i++)
                    foreach (var sz in new[] { -1f, 1f })
                        Box(c, "galv", new Vector3(i * w / 7.5f, h / 2, sz * (d / 2 + 0.006f)), new Vector3(0.035f, h - 0.06f, 0.012f));
                foreach (var sx in new[] { -1f, 1f })
                    foreach (var sz in new[] { -1f, 1f })
                        Box(c, "steel_grey", new Vector3(sx * (w / 2 - 0.015f), h / 2, sz * (d / 2 - 0.015f)), new Vector3(0.05f, h + 0.01f, 0.05f));
                Box(lid, "galv", L(0, lh / 2, 0), new Vector3(w + 0.02f, lh, d + 0.02f));
                for (var i = -3; i <= 3; i++) Box(lid, "galv", L(i * w / 7.5f, lh + 0.008f, 0), new Vector3(0.035f, 0.016f, d - 0.04f));
                foreach (var sx in new[] { -1f, 1f })
                {
                    Box(lid, "iron", L(sx * w * 0.3f, lh * 0.2f, d / 2 + 0.016f), new Vector3(0.04f, 0.09f, 0.008f));
                    Box(c, "iron", new Vector3(sx * w * 0.3f, h - 0.04f, d / 2 + 0.02f), new Vector3(0.025f, 0.03f, 0.03f));
                }
                Box(c, "brass", new Vector3(w * 0.3f, h - 0.08f, d / 2 + 0.035f), new Vector3(0.05f, 0.06f, 0.02f));
                break;
            }
            case "weaponcrate":
            {
                // Long military rifle crate: olive boards with battens, rope handles, three latches, a yellow stencil band.
                Shell("olivewood", 0.02f);
                foreach (var x in new[] { -w / 2 + 0.06f, 0f, w / 2 - 0.06f })
                    foreach (var sz in new[] { -1f, 1f })
                        Box(c, "olivewood", new Vector3(x, h / 2, sz * (d / 2 + 0.01f)), new Vector3(0.07f, h, 0.02f));
                foreach (var sx in new[] { -1f, 1f }) Box(c, "olivewood", new Vector3(sx * (w / 2 + 0.01f), h / 2, 0), new Vector3(0.02f, h, d - 0.06f));
                Box(c, "yellow", new Vector3(-w * 0.22f, h * 0.55f, d / 2 + 0.021f), new Vector3(w * 0.25f, 0.04f, 0.002f));
                foreach (var sx in new[] { -1f, 1f }) Cyl(c, "rope", new Vector3(sx * (w / 2 + 0.03f), h * 0.6f, 0), 0.012f, 0.2f, 'z', 8);
                Box(lid, "olivewood", L(0, lh / 2, 0), new Vector3(w + 0.03f, lh, d + 0.03f));
                foreach (var x in new[] { -w / 2 + 0.06f, 0f, w / 2 - 0.06f }) Box(lid, "olivewood", L(x, lh + 0.01f, 0), new Vector3(0.07f, 0.02f, d));
                foreach (var x in new[] { -w * 0.3f, 0f, w * 0.3f })
                    Box(c, "iron", new Vector3(x, h - 0.03f, d / 2 + 0.024f), new Vector3(0.045f, 0.06f, 0.01f));
                break;
            }
            default:
            {
                // Wooden chest: plank body with iron bands, corner caps, end handles and a hasp.
                Box(c, "wood", new Vector3(0, h / 2, 0), new Vector3(w, h, d));
                Box(c, "dark", new Vector3(0, h + 0.001f, 0), new Vector3(w - 0.08f, 0.002f, d - 0.08f));
                foreach (var x in new[] { -w / 2 + 0.12f, w / 2 - 0.12f })
                {
                    Box(c, "iron", new Vector3(x, h / 2, d / 2 + 0.004f), new Vector3(0.05f, h, 0.008f));
                    Box(c, "iron", new Vector3(x, h / 2, -d / 2 - 0.004f), new Vector3(0.05f, h, 0.008f));
                    Box(c, "iron", new Vector3(x, 0.02f, 0), new Vector3(0.07f, 0.04f, d + 0.02f));
                    Box(lid, "iron", L(x, lh + 0.004f, 0), new Vector3(0.05f, 0.008f, d + 0.03f));
                }
                foreach (var sx in new[] { -1f, 1f })
                    foreach (var sz in new[] { -1f, 1f })
                        Box(c, "iron", new Vector3(sx * (w / 2 - 0.02f), h - 0.03f, sz * (d / 2 - 0.02f)), new Vector3(0.06f, 0.06f, 0.06f));
                foreach (var sx in new[] { -1f, 1f }) Box(c, "iron", new Vector3(sx * (w / 2 + 0.02f), h * 0.6f, 0), new Vector3(0.02f, 0.03f, 0.18f));
                Box(lid, "wood", L(0, lh / 2, 0), new Vector3(w + 0.02f, lh, d + 0.02f));
                Box(lid, "iron", L(0, lh / 2 - 0.02f, d / 2 + 0.01f), new Vector3(0.08f, 0.12f, 0.015f));
                break;
            }
        }
    }

    // ------------------------------------------------------------------ cabinets and safes

    static void Cabinet(Chest c, StorageKind k)
    {
        float w = k.W, d = k.D, h = k.H;
        var safe = k.Safe;
        var shell = k.Style switch { "locker" => "steel_grey", "gunlocker" => "steel_green", "vault" => "vault", _ => "safe_black" };
        var wall = k.Style switch { "vault" => 0.09f, "gunsafe" => 0.06f, "safe_small" or "safe_medium" => 0.05f, _ => 0.02f };
        var doorT = k.Style switch { "vault" => 0.14f, "gunsafe" => 0.09f, "safe_small" or "safe_medium" => 0.07f, _ => 0.02f };
        var foot = k.Style is "safe_medium" or "locker" ? 0.05f : k.Style == "vault" ? 0.08f : 0f;
        var top = h;
        var bodyD = d - doorT;   // the door closes flush with the front
        var zc = -doorT / 2;     // centre of the body behind the door
        // Shell: back, sides, top, bottom; interior lining; plinth / feet.
        var lining = k.Style switch { "gunsafe" => "felt_grey", "safe_small" or "safe_medium" => "felt", _ => "dark" };
        Box(c, shell, new Vector3(0, top - wall / 2, zc), new Vector3(w, wall, bodyD));
        Box(c, shell, new Vector3(0, foot + wall / 2, zc), new Vector3(w, wall, bodyD));
        Box(c, shell, new Vector3(0, (top + foot) / 2, -d / 2 + wall / 2), new Vector3(w, top - foot, wall));
        foreach (var sx in new[] { -1f, 1f }) Box(c, shell, new Vector3(sx * (w / 2 - wall / 2), (top + foot) / 2, zc), new Vector3(wall, top - foot, bodyD));
        var inW = w - 2 * wall; var inH = top - foot - 2 * wall; var inD = bodyD - wall;
        var inC = new Vector3(0, foot + wall + inH / 2, zc + wall / 2);
        Box(c, lining, inC + new Vector3(0, 0, -inD / 2 + 0.003f), new Vector3(inW, inH, 0.004f));
        Box(c, lining, inC + new Vector3(0, -inH / 2 + 0.003f, 0), new Vector3(inW, 0.004f, inD));
        if (foot > 0)
        {
            if (k.Style == "vault") Box(c, "iron", new Vector3(0, foot / 2, zc), new Vector3(w - 0.04f, foot, bodyD - 0.04f));
            else
                foreach (var sx in new[] { -1f, 1f })
                    foreach (var sz in new[] { -1f, 1f })
                        Box(c, "iron", new Vector3(sx * (w / 2 - 0.05f), foot / 2, zc + sz * (bodyD / 2 - 0.05f)), new Vector3(0.05f, foot, 0.05f));
        }
        // Interior: shelves, a rifle rack, drawers.
        void Shelf(float y) => Box(c, k.Style is "locker" or "gunlocker" ? shell : "steel_grey", new Vector3(0, y, inC.Z), new Vector3(inW, 0.015f, inD - 0.01f));
        switch (k.Style)
        {
            case "locker":
                Shelf(foot + inH * 0.78f);
                Shelf(foot + inH * 0.88f);
                Box(c, "chrome", new Vector3(0, foot + inH * 0.72f, inC.Z), new Vector3(inW - 0.02f, 0.012f, 0.012f));
                break;
            case "gunlocker":
            case "gunsafe":
            {
                Shelf(foot + wall + inH * 0.78f);
                // Butt rest with notches along the bottom and a top rail with slots.
                Box(c, k.Style == "gunsafe" ? "felt_grey" : "wood", new Vector3(0, foot + wall + 0.04f, inC.Z + 0.05f), new Vector3(inW - 0.02f, 0.08f, inD * 0.5f));
                var rail = foot + wall + inH * 0.55f;
                Box(c, k.Style == "gunsafe" ? "felt_grey" : "wood", new Vector3(0, rail, inC.Z - inD * 0.2f), new Vector3(inW - 0.02f, 0.04f, 0.06f));
                for (var i = 0; i < 5; i++)
                    Box(c, "dark", new Vector3(-inW / 2 + (i + 0.5f) * inW / 5, rail + 0.021f, inC.Z - inD * 0.2f + 0.02f), new Vector3(0.03f, 0.002f, 0.04f));
                break;
            }
            case "safe_small":
                Shelf(foot + wall + inH * 0.5f);
                break;
            case "safe_medium":
                Shelf(foot + wall + inH * 0.38f);
                Shelf(foot + wall + inH * 0.7f);
                break;
            case "vault":
                Shelf(foot + wall + inH * 0.5f);
                Shelf(foot + wall + inH * 0.78f);
                for (var i = 0; i < 2; i++)   // a pair of drawers at the bottom
                {
                    var dx = (i - 0.5f) * inW / 2;
                    Box(c, "steel_grey", new Vector3(dx, foot + wall + 0.12f, inC.Z + 0.02f), new Vector3(inW / 2 - 0.02f, 0.2f, inD - 0.05f));
                    Box(c, "chrome", new Vector3(dx, foot + wall + 0.14f, inC.Z + inD / 2 - 0.02f), new Vector3(0.12f, 0.02f, 0.02f));
                }
                break;
        }
        // Door (hinged on the left front edge; local +X runs across the door).
        var door = c._hinge;
        var dh = top - foot;
        var dy = foot + dh / 2;
        Box(door, shell, new Vector3(w / 2, dy, -doorT / 2), new Vector3(w, dh, doorT));
        Vector3 F(float x, float y, float z = 0) => new(x, y, z + 0.002f);   // on the door's outer face
        switch (k.Style)
        {
            case "locker":
                for (var i = 0; i < 6; i++)   // vent louvres top and bottom
                {
                    Box(door, "dark", F(w / 2, foot + dh * 0.9f - i * 0.025f), new Vector3(w * 0.5f, 0.008f, 0.004f));
                    Box(door, "dark", F(w / 2, foot + dh * 0.12f + i * 0.025f), new Vector3(w * 0.5f, 0.008f, 0.004f));
                }
                Box(door, "chrome", F(w - 0.07f, dy, 0.015f), new Vector3(0.025f, 0.2f, 0.02f));
                Box(door, "white_plastic", F(w / 2, foot + dh * 0.78f), new Vector3(0.1f, 0.05f, 0.004f));
                break;
            case "gunlocker":
                Box(door, "chrome", F(w - 0.08f, dy, 0.015f), new Vector3(0.03f, 0.18f, 0.025f));
                Cyl(door, "brass", F(w - 0.08f, dy + 0.16f, 0.006f), 0.014f, 0.012f, 'z');
                foreach (var y in new[] { 0.15f, 0.85f }) Box(door, "iron", F(0.02f, foot + dh * y, -0.004f), new Vector3(0.03f, 0.12f, 0.03f));
                break;
            default:
            {
                // Safes: recessed door panel, hinge barrels, combination dial, handle (lever, 3-spoke or 5-spoke wheel).
                Box(door, shell, F(w / 2, dy, 0.004f), new Vector3(w - 0.06f, dh - 0.06f, 0.008f));
                if (k.Style is "gunsafe" or "vault")
                {
                    // Gold pinstripe border on the door.
                    var inset = 0.05f;
                    Box(door, "brass", F(w / 2, top - inset, 0.009f), new Vector3(w - 2 * inset, 0.006f, 0.002f));
                    Box(door, "brass", F(w / 2, foot + inset, 0.009f), new Vector3(w - 2 * inset, 0.006f, 0.002f));
                    Box(door, "brass", F(inset, dy, 0.009f), new Vector3(0.006f, dh - 2 * inset, 0.002f));
                    Box(door, "brass", F(w - inset, dy, 0.009f), new Vector3(0.006f, dh - 2 * inset, 0.002f));
                }
                var hinges = k.Style is "safe_small" ? 2 : 3;
                for (var i = 0; i < hinges; i++)
                    Cyl(c, "iron", new Vector3(-w / 2 - 0.012f, foot + dh * (0.15f + 0.7f * i / (hinges - 1)), d / 2 - doorT / 2), 0.018f, Mathf.Min(0.12f, dh * 0.15f));
                var hubY = k.Style == "safe_small" ? dy : foot + dh * (k.Style == "vault" ? 0.52f : 0.55f);
                var hubX = k.Style == "safe_small" ? w * 0.62f : w * 0.58f;
                // Dial with a ring of marks.
                var dialY = k.Style == "safe_small" ? dy + 0.09f : hubY + (k.Style == "vault" ? 0.26f : 0.18f);
                Cyl(door, "chrome", F(hubX, dialY, 0.012f), k.Style == "vault" ? 0.07f : 0.045f, 0.02f, 'z', 24);
                Cyl(door, "safe_black", F(hubX, dialY, 0.024f), k.Style == "vault" ? 0.045f : 0.028f, 0.012f, 'z', 20);
                Box(door, "chrome", F(hubX, dialY + (k.Style == "vault" ? 0.08f : 0.055f), 0.012f), new Vector3(0.006f, 0.014f, 0.006f));
                switch (k.Style)
                {
                    case "safe_small":
                        Box(door, "chrome", F(hubX, dy - 0.07f, 0.02f), new Vector3(0.11f, 0.022f, 0.022f));
                        Cyl(door, "chrome", F(hubX - 0.05f, dy - 0.07f, 0.012f), 0.02f, 0.02f, 'z');
                        break;
                    case "safe_medium":
                    case "gunsafe":
                    case "vault":
                    {
                        var spokes = k.Style == "safe_medium" ? 3 : 5;
                        var len = k.Style == "vault" ? 0.2f : k.Style == "gunsafe" ? 0.15f : 0.1f;
                        Cyl(door, "chrome", F(hubX, hubY, 0.025f), k.Style == "vault" ? 0.05f : 0.035f, 0.05f, 'z');
                        for (var i = 0; i < spokes; i++)
                        {
                            var a = i * Mathf.Tau / spokes + 0.3f;
                            var dir = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0);
                            var spoke = new MeshInstance3D
                            {
                                Mesh = new CylinderMesh { TopRadius = 0.01f, BottomRadius = 0.01f, Height = len, RadialSegments = 8 },
                                MaterialOverride = Mat("chrome"), Position = F(hubX, hubY, 0.045f) + dir * len / 2,
                                Rotation = new Vector3(0, 0, a - Mathf.Pi / 2), VisibilityRangeEnd = 50,
                            };
                            door.AddChild(spoke);
                            door.AddChild(new MeshInstance3D { Mesh = new SphereMesh { Radius = 0.02f, Height = 0.04f, RadialSegments = 10, Rings = 6 }, MaterialOverride = Mat("chrome"), Position = F(hubX, hubY, 0.045f) + dir * len, VisibilityRangeEnd = 50 });
                        }
                        if (k.Style is "gunsafe")
                        {
                            Box(door, "black_plastic", F(hubX, dialY + 0.14f, 0.01f), new Vector3(0.09f, 0.12f, 0.02f));
                            Box(door, "screen", F(hubX, dialY + 0.17f, 0.021f), new Vector3(0.06f, 0.022f, 0.002f));
                        }
                        break;
                    }
                }
                // Locking bolts along the door's free edge (they show when it swings open), and a plate on the front.
                var bolts = k.Style switch { "vault" => 4, "gunsafe" => 4, "safe_medium" => 3, _ => 2 };
                for (var i = 0; i < bolts; i++)
                    Cyl(door, "chrome", new Vector3(w - 0.01f, foot + dh * (0.15f + 0.7f * i / Mathf.Max(1, bolts - 1)), -doorT / 2), k.Style == "vault" ? 0.025f : 0.016f, 0.05f, 'x');
                if (k.Style is "safe_medium" or "vault")
                    Box(door, "brass", F(w / 2, top - (k.Style == "vault" ? 0.18f : 0.1f), 0.01f), new Vector3(0.16f, 0.04f, 0.004f));
                break;
            }
        }
    }

    // ------------------------------------------------------------------ state

    public void SetOpen(bool open, bool instant = false)
    {
        IsOpen = open;
        _target = open ? (Kind.Opening == StorageOpening.Lid ? 1.75f : 1.9f) : 0;
        if (instant) { _angle = _target; Apply(); }
        else if (IsInsideTree())
            Sfx.PlayAt(GetParent(), "click", GlobalPosition + Vector3.Up * 0.5f, Kind.Safe ? -4 : -8, Kind.Safe ? (open ? 0.32f : 0.28f) : open ? 0.5f : 0.4f, 20);
    }

    void Apply() => _hinge.Rotation = Kind.Opening == StorageOpening.Lid ? new Vector3(-_angle, 0, 0) : new Vector3(0, -_angle, 0);

    public override void _Process(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("Chest.I");
        if (Mathf.IsEqualApprox(_angle, _target)) return;
        // Heavy safe doors swing slower.
        var speed = Kind.Style == "vault" ? 1.1f : Kind.Safe ? 1.8f : 3.5f;
        _angle = Mathf.MoveToward(_angle, _target, (float)delta * speed);
        Apply();
    }

    /// <summary>Where a player must stand: in front of the container (local +Z side), within reach.</summary>
    public static bool InFront(Vector3 chestPos, float yaw, Vector3 player, float reach = 2.0f)
    {
        var fwd = new Basis(Vector3.Up, yaw) * Vector3.Back;
        var d = (player - chestPos) with { Y = 0 };
        if (d.Length() > reach || Mathf.Abs(player.Y - chestPos.Y) > 1.6f) return false;
        return d.Normalized().Dot(fwd) > 0.35f;
    }
}
