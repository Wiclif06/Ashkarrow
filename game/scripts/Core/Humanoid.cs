using Godot;

namespace Ashkarrow.Core;

public enum HumanoidStyle { Survivor, Infected, InfectedRunner, InfectedMilitary, InfectedBrute }

/// <summary>Placeholder character model built from primitives, with procedural walk/attack animation.
/// Origin is at the feet. Will be replaced by rigged art assets.</summary>
public partial class Humanoid : Node3D
{
    Node3D _legL = null!, _legR = null!, _armL = null!, _armR = null!, _torso = null!, _head = null!;
    float _phase;
    public float Speed { get; set; }
    public bool Dead { get; set; }
    public bool Attacking { get; set; }
    public bool Crouching { get; set; }
    float _deadT;

    public static Humanoid Create(HumanoidStyle style)
    {
        var h = new Humanoid();
        h.Build(style);
        return h;
    }

    static StandardMaterial3D M(Color c, float rough = 0.9f) => new() { AlbedoColor = c, Roughness = rough };

    void Build(HumanoidStyle style)
    {
        var (skin, top, bottom, scale) = style switch
        {
            HumanoidStyle.Survivor => (new Color(0.50f, 0.40f, 0.33f), new Color(0.22f, 0.25f, 0.17f), new Color(0.15f, 0.15f, 0.16f), 1f),
            HumanoidStyle.InfectedRunner => (new Color(0.42f, 0.45f, 0.38f), new Color(0.30f, 0.26f, 0.22f), new Color(0.20f, 0.19f, 0.18f), 0.95f),
            HumanoidStyle.InfectedMilitary => (new Color(0.40f, 0.43f, 0.37f), new Color(0.24f, 0.27f, 0.19f), new Color(0.20f, 0.22f, 0.16f), 1.02f),
            HumanoidStyle.InfectedBrute => (new Color(0.38f, 0.40f, 0.35f), new Color(0.18f, 0.16f, 0.15f), new Color(0.14f, 0.13f, 0.12f), 1.3f),
            _ => (new Color(0.45f, 0.48f, 0.41f), new Color(0.27f, 0.24f, 0.22f), new Color(0.18f, 0.17f, 0.17f), 1f),
        };
        Scale = Vector3.One * scale;
        var skinM = M(skin, 0.7f);
        var topM = M(top);
        var bottomM = M(bottom);

        _torso = Part(new Vector3(0, 1.22f, 0), new CapsuleMesh { Radius = 0.21f, Height = 0.72f }, topM);
        _head = Part(new Vector3(0, 1.70f, 0), new SphereMesh { Radius = 0.105f, Height = 0.25f }, skinM);
        _legL = Limb(new Vector3(-0.11f, 0.9f, 0), 0.085f, 0.86f, bottomM);
        _legR = Limb(new Vector3(0.11f, 0.9f, 0), 0.085f, 0.86f, bottomM);
        _armL = Limb(new Vector3(-0.29f, 1.48f, 0), 0.065f, 0.66f, topM);
        _armR = Limb(new Vector3(0.29f, 1.48f, 0), 0.065f, 0.66f, topM);
        if (style != HumanoidStyle.Survivor)
        {
            // Infected: hunched, arms reaching forward.
            _torso.RotationDegrees = new Vector3(-14, 0, 0);
            _head.Position += new Vector3(0, -0.06f, -0.12f);
            _armL.RotationDegrees = new Vector3(-75, 0, 4);
            _armR.RotationDegrees = new Vector3(-70, 0, -4);
        }
    }

    Node3D Part(Vector3 pos, Mesh mesh, Material mat)
    {
        var mi = new MeshInstance3D { Mesh = mesh, MaterialOverride = mat, Position = pos };
        AddChild(mi);
        return mi;
    }

    /// <summary>Limb pivoting at its top joint.</summary>
    Node3D Limb(Vector3 joint, float radius, float length, Material mat)
    {
        var pivot = new Node3D { Position = joint };
        pivot.AddChild(new MeshInstance3D { Mesh = new CapsuleMesh { Radius = radius, Height = length }, MaterialOverride = mat, Position = new Vector3(0, -length / 2, 0) });
        AddChild(pivot);
        return pivot;
    }

    public override void _Process(double delta)
    {
        var d = (float)delta;
        if (Dead)
        {
            _deadT = Mathf.Min(1f, _deadT + d * 2.5f);
            Rotation = Rotation with { X = Mathf.Lerp(0, -Mathf.Pi / 2, _deadT) };
            Position = Position with { Y = Position.Y }; // lies where it fell
            return;
        }
        _deadT = 0;
        Rotation = Rotation with { X = 0 };
        _phase += d * Mathf.Clamp(Speed, 0, 8) * 2.2f;
        var swing = Mathf.Sin(_phase) * Mathf.Clamp(Speed / 4f, 0, 1) * 0.7f;
        _legL.Rotation = _legL.Rotation with { X = swing };
        _legR.Rotation = _legR.Rotation with { X = -swing };
        var baseArm = _armL.RotationDegrees.X < -40 ? -72f : 0f;
        var attack = Attacking ? Mathf.Sin(Time.GetTicksMsec() / 90f) * 25f : 0f;
        _armL.RotationDegrees = _armL.RotationDegrees with { X = baseArm - swing * 25f + attack };
        _armR.RotationDegrees = _armR.RotationDegrees with { X = baseArm + swing * 25f - attack };
        Scale = Scale with { Y = Mathf.Lerp(Scale.Y, (Crouching ? 0.72f : 1f) * Scale.X, d * 10f) };
    }
}
