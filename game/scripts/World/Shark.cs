using Godot;

namespace Ashkarrow.World;

/// <summary>
/// The shark of the open sea (seen by the swimmer it hunts): its fin cuts the water in tightening circles, then it
/// lunges; or, if the swimmer makes it back towards the shore, it turns away and sinks out of sight.
/// </summary>
public partial class Shark : Node3D
{
    public Node3D? Prey;
    public enum Phase { Circling, Attack, Leaving }
    public Phase State = Phase.Circling;
    float _t, _angle;
    Vector3 _leaveDir;
    Node3D _tail = null!;

    static StandardMaterial3D? _skin, _belly, _fin, _foam;
    CpuParticles3D _wake = null!;

    public override void _Ready()
    {
        _skin ??= new StandardMaterial3D { AlbedoColor = new Color(0.16f, 0.19f, 0.22f), Roughness = 0.55f, SpecularMode = BaseMaterial3D.SpecularModeEnum.SchlickGgx };
        // The fin a shade darker than the water ever is, so it reads against the swell at a distance.
        _fin ??= new StandardMaterial3D { AlbedoColor = new Color(0.07f, 0.08f, 0.09f), Roughness = 0.4f, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
        _foam ??= new StandardMaterial3D
        {
            AlbedoColor = new Color(0.95f, 0.97f, 0.98f, 0.75f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled,
            AlbedoTexture = new GradientTexture2D { Fill = GradientTexture2D.FillEnum.Radial, FillFrom = new Vector2(0.5f, 0.5f), FillTo = new Vector2(1f, 0.5f),
                Gradient = new Gradient { Colors = [new Color(1, 1, 1, 1), new Color(1, 1, 1, 0)] } },
        };
        _belly ??= new StandardMaterial3D { AlbedoColor = new Color(0.36f, 0.38f, 0.39f), Roughness = 0.6f };
        // Body along -Z (its nose), ~3.8 m long.
        AddChild(new MeshInstance3D { Mesh = new SphereMesh { Radius = 0.45f, Height = 0.9f, Material = _skin }, Scale = new Vector3(1f, 0.85f, 4.2f) });
        AddChild(new MeshInstance3D { Mesh = new SphereMesh { Radius = 0.42f, Height = 0.84f, Material = _belly }, Scale = new Vector3(0.95f, 0.6f, 3.6f), Position = new Vector3(0, -0.1f, -0.1f) });
        // Dorsal fin: the triangle that shows above the surface.
        AddChild(new MeshInstance3D
        {
            Mesh = new PrismMesh { Size = new Vector3(0.95f, 1.5f, 0.09f), LeftToRight = 0.12f, Material = _fin },
            Position = new Vector3(0, 1.1f, 0.1f), Rotation = new Vector3(0, Mathf.Pi / 2, 0),
        });
        // The wake: white water churned up where the fin cuts the surface.
        _wake = new CpuParticles3D
        {
            Amount = 40, Lifetime = 1.4, LocalCoords = false, Position = new Vector3(0, 1.0f, 0.3f),
            Mesh = new QuadMesh { Size = new Vector2(0.35f, 0.35f), Material = _foam },
            EmissionShape = CpuParticles3D.EmissionShapeEnum.Box, EmissionBoxExtents = new Vector3(0.15f, 0.05f, 0.3f),
            Direction = Vector3.Up, Spread = 60, InitialVelocityMin = 0.2f, InitialVelocityMax = 0.6f, Gravity = new Vector3(0, -0.6f, 0),
            ScaleAmountMin = 0.6f, ScaleAmountMax = 1.8f,
        };
        AddChild(_wake);
        // Pectoral fins.
        foreach (var s in new[] { -1f, 1f })
            AddChild(new MeshInstance3D
            {
                Mesh = new PrismMesh { Size = new Vector3(0.5f, 0.7f, 0.04f), LeftToRight = 0.1f, Material = _skin },
                Position = new Vector3(s * 0.55f, -0.2f, -0.55f), Rotation = new Vector3(Mathf.Pi / 2, 0, s * 1.2f),
            });
        // Tail on a pivot so it can sweep.
        _tail = new Node3D { Position = new Vector3(0, 0, 1.85f) };
        AddChild(_tail);
        _tail.AddChild(new MeshInstance3D
        {
            Mesh = new PrismMesh { Size = new Vector3(0.6f, 1.2f, 0.06f), LeftToRight = 0.0f, Material = _skin },
            Position = new Vector3(0, 0.15f, 0.3f), Rotation = new Vector3(-0.5f, Mathf.Pi / 2, 0),
        });
        if (Prey is not null) _angle = Mathf.Atan2(GlobalPosition.Z - Prey.GlobalPosition.Z, GlobalPosition.X - Prey.GlobalPosition.X);
    }

    public override void _Process(double delta)
    {
        var dt = (float)delta;
        _t += dt;
        _tail.Rotation = new Vector3(0, Mathf.Sin(_t * (State == Phase.Attack ? 14f : 5f)) * 0.45f, 0);
        var water = WorldGen.WaterLevel;
        if (State == Phase.Leaving)
        {
            GlobalPosition += _leaveDir * 6f * dt + Vector3.Down * 0.6f * dt;
            _wake.Emitting = _t < 1.5f;
            if (_t > 7f) QueueFree();
            return;
        }
        if (Prey is null || !IsInstanceValid(Prey)) { Leave(); return; }
        var center = Prey.GlobalPosition;
        if (State == Phase.Circling)
        {
            // Tightening circles round the swimmer, the fin out of the water.
            var radius = Mathf.Max(5f, 16f - _t * 1.4f);
            _angle += dt * (5.5f / radius);
            var at = new Vector3(center.X + Mathf.Cos(_angle) * radius, 0, center.Z + Mathf.Sin(_angle) * radius);
            // The body a metre down riding the swell, only the fin cutting the surface.
            at.Y = Waves.Surface(at) - 1.0f;
            var dir = new Vector3(-Mathf.Sin(_angle), 0, Mathf.Cos(_angle));
            GlobalPosition = GlobalPosition.Lerp(at, Mathf.Min(1, dt * 3));
            LookAt(GlobalPosition + dir, Vector3.Up);   // the nose (-Z) along the swim direction
        }
        else
        {
            // Lunge: straight at the swimmer, rising out of the water with the jaws open.
            var target = center + Vector3.Up * 0.6f;
            var to = target - GlobalPosition;
            if (to.Length() > 0.3f)
            {
                GlobalPosition += to.Normalized() * Mathf.Min(to.Length(), 11f * dt);
                LookAt(target, Vector3.Up);
            }
            if (_t > 2.5f) Leave();
        }
    }

    public void Attack() { State = Phase.Attack; _t = 0; }

    public void Leave()
    {
        if (State == Phase.Leaving) return;
        State = Phase.Leaving;
        _t = 0;
        var away = Prey is not null && IsInstanceValid(Prey) ? GlobalPosition - Prey.GlobalPosition : Vector3.Forward;
        _leaveDir = (away with { Y = 0 }).Normalized();
        if (_leaveDir == Vector3.Zero) _leaveDir = Vector3.Forward;
        LookAt(GlobalPosition + _leaveDir, Vector3.Up);
    }
}
