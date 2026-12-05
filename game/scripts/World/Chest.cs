using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.World;

/// <summary>
/// A placed wooden storage chest: plank body with iron bands, corner caps and a hasp, a lid hinged at the back that
/// swings up when the chest is open. It collides (you cannot walk through it). Front = local +Z.
/// </summary>
public partial class Chest : StaticBody3D
{
    public const float W = 0.95f, D = 0.55f, H = 0.5f, LidH = 0.14f;
    public string Id { get; private set; } = "";
    public bool IsOpen { get; private set; }
    Node3D _lid = null!;
    float _angle, _target;

    static Material? _wood, _iron;

    public static Chest Create(string id, Vector3 pos, float yaw)
    {
        var c = new Chest { Id = id, CollisionLayer = WorldGen.LayerWorld, CollisionMask = 0, Name = $"Chest_{id[..8]}", Transform = new Transform3D(new Basis(Vector3.Up, yaw), pos) };
        _wood ??= (Material?)AssetLib.Surface("brown_planks_05", 0.5f, new Color(0.72f, 0.55f, 0.38f)) ?? new StandardMaterial3D { AlbedoColor = new Color(0.4f, 0.26f, 0.14f), Roughness = 0.8f };
        _iron ??= new StandardMaterial3D { AlbedoColor = new Color(0.16f, 0.15f, 0.14f), Metallic = 0.85f, Roughness = 0.45f };
        c.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(W, H + LidH, D) }, Position = new Vector3(0, (H + LidH) / 2, 0) });
        void Box(Node3D parent, Material m, Vector3 at, Vector3 size) => parent.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size }, MaterialOverride = m, Position = at, VisibilityRangeEnd = 80 });
        // Body: base, sides, inner dark floor.
        Box(c, _wood, new Vector3(0, H / 2, 0), new Vector3(W, H, D));
        Box(c, new StandardMaterial3D { AlbedoColor = new Color(0.08f, 0.06f, 0.04f) }, new Vector3(0, H + 0.001f, 0), new Vector3(W - 0.08f, 0.002f, D - 0.08f));
        foreach (var x in new[] { -W / 2 + 0.12f, W / 2 - 0.12f })
        {
            // Iron bands round the body, and the feet.
            Box(c, _iron, new Vector3(x, H / 2, D / 2 + 0.004f), new Vector3(0.05f, H, 0.008f));
            Box(c, _iron, new Vector3(x, H / 2, -D / 2 - 0.004f), new Vector3(0.05f, H, 0.008f));
            Box(c, _iron, new Vector3(x, 0.02f, 0), new Vector3(0.07f, 0.04f, D + 0.02f));
        }
        foreach (var sx in new[] { -1f, 1f })
            foreach (var sz in new[] { -1f, 1f })
                Box(c, _iron, new Vector3(sx * (W / 2 - 0.02f), H - 0.03f, sz * (D / 2 - 0.02f)), new Vector3(0.06f, 0.06f, 0.06f));
        // Handles on the ends.
        foreach (var sx in new[] { -1f, 1f }) Box(c, _iron, new Vector3(sx * (W / 2 + 0.02f), H * 0.6f, 0), new Vector3(0.02f, 0.03f, 0.18f));
        // Lid: hinged on the back top edge.
        c._lid = new Node3D { Position = new Vector3(0, H, -D / 2) };
        c.AddChild(c._lid);
        Box(c._lid, _wood, new Vector3(0, LidH / 2, D / 2), new Vector3(W + 0.02f, LidH, D + 0.02f));
        foreach (var x in new[] { -W / 2 + 0.12f, W / 2 - 0.12f })
            Box(c._lid, _iron, new Vector3(x, LidH + 0.004f, D / 2), new Vector3(0.05f, 0.008f, D + 0.03f));
        Box(c._lid, _iron, new Vector3(0, LidH / 2 - 0.02f, D + 0.02f), new Vector3(0.08f, 0.12f, 0.015f));   // hasp
        return c;
    }

    public void SetOpen(bool open, bool instant = false)
    {
        IsOpen = open;
        _target = open ? 1.75f : 0;
        if (instant) { _angle = _target; _lid.Rotation = new Vector3(-_angle, 0, 0); }
        else if (IsInsideTree()) Sfx.PlayAt(GetParent(), "click", GlobalPosition + Vector3.Up * 0.5f, -8, open ? 0.5f : 0.4f, 20);
    }

    public override void _Process(double delta)
    {
        if (Mathf.IsEqualApprox(_angle, _target)) return;
        _angle = Mathf.MoveToward(_angle, _target, (float)delta * 3.5f);
        _lid.Rotation = new Vector3(-_angle, 0, 0);
    }

    /// <summary>Where a player must stand: in front of the chest (local +Z side), within reach.</summary>
    public static bool InFront(Vector3 chestPos, float yaw, Vector3 player, float reach = 2.0f)
    {
        var fwd = new Basis(Vector3.Up, yaw) * Vector3.Back;
        var d = (player - chestPos) with { Y = 0 };
        if (d.Length() > reach || Mathf.Abs(player.Y - chestPos.Y) > 1.6f) return false;
        return d.Normalized().Dot(fwd) > 0.35f;
    }
}
