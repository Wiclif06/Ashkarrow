using System.Collections.Generic;
using Ashkarrow.UI;
using Godot;

namespace Ashkarrow.World;

/// <summary>
/// Map waypoints shown in the world as tall columns of light with a glowing ring on the ground: amber for the
/// temporary waypoint, cyan for pinned ones. The column widens with distance so it stays visible from far away,
/// and fades out as you walk into it.
/// </summary>
public partial class MarkerBeams : Node3D
{
    MapUi? _map;
    WorldGen? _world;
    int _version = -1;
    readonly List<(Node3D Root, MeshInstance3D Beam, StandardMaterial3D Mat, Color Color)> _beams = new();
    static Texture2D? _fade, _ring;

    public void Attach(MapUi map, WorldGen world)
    {
        _map = map;
        _world = world;
    }

    public override void _Process(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("MarkerBeams.I");
        if (_map is null || _world is null) return;
        if (_version != _map.Version)
        {
            _version = _map.Version;
            Rebuild();
        }
        var cam = GetViewport().GetCamera3D();
        if (cam is null) return;
        var eye = cam.GlobalPosition;
        foreach (var (root, beam, mat, color) in _beams)
        {
            var d = new Vector2(root.GlobalPosition.X - eye.X, root.GlobalPosition.Z - eye.Z).Length();
            var w = Mathf.Max(1f, d * 0.006f);
            beam.Scale = new Vector3(w, 1, w);
            // Fade as you arrive (gone inside 6 m) and keep it soft far away.
            var a = Mathf.Clamp((d - 6f) / 30f, 0, 1);
            mat.AlbedoColor = color with { A = 0.75f * a };
        }
    }

    void Rebuild()
    {
        foreach (var b in _beams) b.Root.QueueFree();
        _beams.Clear();
        if (_map!.Marker is { } m) Add(m, MapUi.TempColor);
        foreach (var p in _map.Pinned) Add(p, MapUi.PinnedColor);
    }

    static Texture2D Fade => _fade ??= new GradientTexture2D
    {
        // Bright at the foot of the column, fading out towards the sky (cylinder UV v runs top → bottom).
        Gradient = new Gradient { Offsets = [0f, 0.7f, 1f], Colors = [new Color(1, 1, 1, 0), new Color(1, 1, 1, 0.35f), new Color(1, 1, 1, 1)] },
        FillFrom = new Vector2(0, 0), FillTo = new Vector2(0, 1), Width = 4, Height = 128,
    };

    static Texture2D Ring => _ring ??= new GradientTexture2D
    {
        Gradient = new Gradient { Offsets = [0f, 0.55f, 0.72f, 0.8f, 1f], Colors = [new Color(1, 1, 1, 0.25f), new Color(1, 1, 1, 0.1f), new Color(1, 1, 1, 0.9f), new Color(1, 1, 1, 0.2f), new Color(1, 1, 1, 0)] },
        Fill = GradientTexture2D.FillEnum.Radial, FillFrom = new Vector2(0.5f, 0.5f), FillTo = new Vector2(1f, 0.5f), Width = 128, Height = 128,
    };

    void Add(Vector2 at, Color color)
    {
        var root = new Node3D { Position = new Vector3(at.X, _world!.Height(at.X, at.Y), at.Y) };
        AddChild(root);
        const float height = 220f;
        var mat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add, CullMode = BaseMaterial3D.CullModeEnum.Disabled, DisableFog = true,
            AlbedoColor = color with { A = 0.55f }, AlbedoTexture = Fade, NoDepthTest = false, DisableReceiveShadows = true,
        };
        var beam = new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 0.45f, BottomRadius = 0.45f, Height = height, RadialSegments = 12, Rings = 1, CapTop = false, CapBottom = false },
            MaterialOverride = mat, Position = new Vector3(0, height / 2, 0), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        root.AddChild(beam);
        var ring = new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = new Vector2(5, 5) },
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                BlendMode = BaseMaterial3D.BlendModeEnum.Add, AlbedoColor = color, AlbedoTexture = Ring, DisableReceiveShadows = true,
            },
            Position = new Vector3(0, 0.08f, 0), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        root.AddChild(ring);
        _beams.Add((root, beam, mat, color));
    }
}
