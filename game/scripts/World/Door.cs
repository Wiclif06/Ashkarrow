using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.World;

/// <summary>A hinged door in the generated world (house front doors, building entrances). Ids are the index in <see cref="WorldGen.Doors"/>.</summary>
public record DoorDef(int Id, Transform3D Hinge, float Width, float Height, float Swing = 1)
{
    /// <summary>Middle of the closed leaf at hand height (where a player stands to use it).</summary>
    public Vector3 Center => Hinge * new Vector3(Width / 2, 1.0f, 0);
}

/// <summary>
/// Door leaf hinged on its left edge; the leaf extends along local +X and swings inwards (towards local -Z) when open.
/// The server owns the state; clients animate it. Collides on the world layer so closed doors stop players and infected.
/// </summary>
public partial class Door : StaticBody3D
{
    const float OpenAngle = 1.5f;
    public int Id { get; private set; }
    public bool IsOpen { get; private set; }
    Node3D _leaf = null!;
    CollisionShape3D? _shape;
    float _angle;

    static Material? _wood, _metal;

    public static Door Create(DoorDef def, bool visuals, bool collision)
    {
        var d = new Door { Id = def.Id, Transform = def.Hinge, CollisionLayer = collision ? WorldGen.LayerWorld : 0, CollisionMask = 0, Name = $"Door_{def.Id}" };
        d._leaf = new Node3D();
        d.AddChild(d._leaf);
        if (collision)
        {
            d._shape = new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(def.Width - 0.04f, def.Height - 0.03f, 0.06f) }, Position = new Vector3(def.Width / 2, def.Height / 2, 0) };
            d.AddChild(d._shape);
            d._shapeOffset = d._shape.Position;
        }
        d._visual = visuals;
        d._swing = def.Swing;
        if (visuals)
        {
            _wood ??= AssetLib.Surface("brown_planks_05", 1.2f, new Color(0.78f, 0.7f, 0.6f));
            _metal ??= new StandardMaterial3D { AlbedoColor = new Color(0.55f, 0.53f, 0.48f), Metallic = 0.9f, Roughness = 0.35f };
            var leaf = new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(def.Width - 0.04f, def.Height - 0.03f, 0.05f) }, MaterialOverride = _wood,
                Position = new Vector3(def.Width / 2, def.Height / 2, 0), VisibilityRangeEnd = 140,
            };
            d._leaf.AddChild(leaf);
            // Panels and the handle on both faces.
            foreach (var side in new[] { 1f, -1f })
            {
                d._leaf.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.04f, 0.04f, 0.06f) }, MaterialOverride = _metal, Position = new Vector3(def.Width - 0.12f, def.Height * 0.46f, side * 0.04f), VisibilityRangeEnd = 40 });
                d._leaf.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.13f, 0.025f, 0.025f) }, MaterialOverride = _metal, Position = new Vector3(def.Width - 0.16f, def.Height * 0.46f, side * 0.07f), VisibilityRangeEnd = 40 });
            }
        }
        return d;
    }

    static Material? _steel, _vaultSteel;

    /// <summary>
    /// Base doors match the building: a painted steel door on bunkers, sheds and containers, and on the vault a thick
    /// plate with a locking wheel, bolts and heavy hinges.
    /// </summary>
    public void Dress(string style, float width, float height)
    {
        if (!_visual || style is not ("vault" or "concrete" or "metal" or "container")) return;
        var vault = style == "vault";
        _steel ??= new StandardMaterial3D { AlbedoColor = new Color(0.3f, 0.33f, 0.3f), Metallic = 0.6f, Roughness = 0.55f };
        _vaultSteel ??= new StandardMaterial3D { AlbedoColor = new Color(0.46f, 0.47f, 0.47f), Metallic = 0.85f, Roughness = 0.38f };
        var mat = vault ? _vaultSteel : _steel;
        if (_leaf.GetChildOrNull<MeshInstance3D>(0) is { } leaf) { leaf.MaterialOverride = mat; if (vault) leaf.Scale = new Vector3(1, 1, 2.4f); }
        MeshInstance3D Part(Mesh m, Vector3 at, Vector3 rot = default) { var n = new MeshInstance3D { Mesh = m, MaterialOverride = _metal, Position = at, Rotation = rot, VisibilityRangeEnd = 50 }; _leaf.AddChild(n); return n; }
        foreach (var side in new[] { 1f, -1f })
        {
            // Raised frame (stiffener) on both faces.
            foreach (var y in new[] { 0.25f, height - 0.25f, height * 0.5f })
                Part(new BoxMesh { Size = new Vector3(width - 0.16f, 0.06f, 0.02f) }, new Vector3(width / 2, y, side * (vault ? 0.07f : 0.035f))).MaterialOverride = mat;
            if (!vault) continue;
            // Locking wheel with four spokes, and a ring of bolts.
            var c = new Vector3(width / 2, height * 0.5f, side * 0.1f);
            Part(new TorusMesh { InnerRadius = 0.15f, OuterRadius = 0.18f, Rings = 16, RingSegments = 6 }, c, new Vector3(Mathf.Pi / 2, 0, 0));
            for (var k = 0; k < 4; k++)
                Part(new BoxMesh { Size = new Vector3(0.32f, 0.025f, 0.025f) }, c, new Vector3(0, 0, k * Mathf.Pi / 4));
            Part(new CylinderMesh { TopRadius = 0.04f, BottomRadius = 0.04f, Height = 0.06f, RadialSegments = 10 }, c, new Vector3(Mathf.Pi / 2, 0, 0));
            for (var k = 0; k < 10; k++)
            {
                var a = k * Mathf.Tau / 10;
                Part(new SphereMesh { Radius = 0.018f, Height = 0.036f, RadialSegments = 6, Rings = 3 }, new Vector3(width / 2 + Mathf.Cos(a) * (width / 2 - 0.1f), height / 2 + Mathf.Sin(a) * (height / 2 - 0.12f), side * 0.065f));
            }
        }
        if (vault)
            foreach (var y in new[] { 0.35f, height / 2, height - 0.35f })
                Part(new CylinderMesh { TopRadius = 0.04f, BottomRadius = 0.04f, Height = 0.22f, RadialSegments = 10 }, new Vector3(0.0f, y, 0));
    }

    public void SetOpen(bool open, bool instant = false)
    {
        IsOpen = open;
        if (instant) Apply(open ? OpenAngle * _swing : 0);
        // Only a swinging door needs the physics tick (thousands of doors stand still).
        SetPhysicsProcess(!instant);
        if (!instant && _visual && IsInsideTree()) Sfx.PlayAt(GetParent(), open ? "door_open" : "door_close", GlobalTransform * new Vector3(0.5f, 1, 0), -6, (float)GD.RandRange(0.92, 1.06), 25);
    }

    void Apply(float angle)
    {
        _angle = angle;
        var r = new Basis(Vector3.Up, angle);
        _leaf.Basis = r;
        if (_shape is not null) _shape.Transform = new Transform3D(r, r * _shapeOffset);
    }

    Vector3 _shapeOffset;
    bool _visual;
    float _swing = 1;

    public override void _PhysicsProcess(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("Door.P");
        var target = IsOpen ? OpenAngle * _swing : 0f;
        if (Mathf.IsEqualApprox(_angle, target)) { SetPhysicsProcess(false); return; }
        Apply(Mathf.MoveToward(_angle, target, (float)delta * 4.5f));
    }
}
