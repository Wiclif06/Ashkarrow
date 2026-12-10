using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.World;

/// <summary>
/// Hides far-away static geometry (instanced props, batched interiors) outright instead of leaving every chunk
/// to the renderer's per-frame culling: a hidden instance leaves the scene index, so the engine only walks what is
/// near the camera. Each frame re-checks a slice of the list, so the whole world is revisited several times a second.
/// </summary>
public partial class RangeStreamer : Node
{
    GeometryInstance3D[] _nodes = [];
    Vector3[] _centers = [];
    float[] _radii = [];
    float[] _reachSq = [];
    bool[] _shown = [];
    int _cursor;
    Vector3 _lastEye = new(1e9f, 0, 0);
    const int PerFrame = 12000;
    const float Slack = 12f;

    public int Shown { get; private set; }
    public int Total => _nodes.Length;

    public static RangeStreamer Attach(Node3D root)
    {
        var nodes = new System.Collections.Generic.List<GeometryInstance3D>();
        var centers = new System.Collections.Generic.List<Vector3>();
        var radii = new System.Collections.Generic.List<float>();
        foreach (var child in root.GetChildren())
            if (child is GeometryInstance3D g && g.VisibilityRangeEnd > 0)
            {
                var box = g is MultiMeshInstance3D mm && mm.Multimesh is { } m ? m.GetAabb()
                    : g is MeshInstance3D mi && mi.Mesh is { } mesh ? mesh.GetAabb() : new Aabb();
                var world = g.Transform * box;
                nodes.Add(g); centers.Add(world.GetCenter()); radii.Add(world.Size.Length() / 2);
            }
        var s = new RangeStreamer
        {
            Name = "RangeStreamer", _nodes = nodes.ToArray(), _centers = centers.ToArray(), _radii = radii.ToArray(),
            _reachSq = new float[nodes.Count], _shown = new bool[nodes.Count],
        };
        for (var i = 0; i < s._shown.Length; i++) s._shown[i] = true;
        s.Shown = nodes.Count;
        s.Recompute();
        root.AddChild(s);
        return s;
    }

    /// <summary>Re-reads each node's draw distance (after a graphics preset change).</summary>
    public void Recompute()
    {
        for (var i = 0; i < _nodes.Length; i++)
        {
            var n = _nodes[i];
            if (!IsInstanceValid(n)) { _reachSq[i] = -1; continue; }
            var reach = n.VisibilityRangeEnd + n.VisibilityRangeEndMargin + _radii[i] + Slack;
            _reachSq[i] = reach * reach;
        }
    }

    /// <summary>Debug: hide every streamed node (off) or restore the streamed state (on).</summary>
    public void ForceAll(bool on)
    {
        SetProcess(on);
        for (var i = 0; i < _nodes.Length; i++)
            if (IsInstanceValid(_nodes[i])) _nodes[i].Visible = on && _shown[i];
    }

    /// <summary>Re-checks every node at once (after a teleport or respawn).</summary>
    public void Refresh() => Step(_nodes.Length);

    public override void _Ready() => Graphics.Changed += Recompute;
    public override void _ExitTree() => Graphics.Changed -= Recompute;

    public override void _Process(double delta) => Step(PerFrame);

    void Step(int count)
    {
        if (_nodes.Length == 0 || GetViewport()?.GetCamera3D() is not { } cam) return;
        var eye = cam.GlobalPosition;
        // A jump (teleport, respawn, entering a vehicle camera far away) re-checks everything at once.
        if (eye.DistanceSquaredTo(_lastEye) > 40 * 40) count = _nodes.Length;
        _lastEye = eye;
        count = Mathf.Min(count, _nodes.Length);
        for (var k = 0; k < count; k++)
        {
            if (_cursor >= _nodes.Length) _cursor = 0;
            var i = _cursor++;
            if (_reachSq[i] < 0) continue;
            var show = _centers[i].DistanceSquaredTo(eye) < _reachSq[i];
            if (show == _shown[i]) continue;
            if (!IsInstanceValid(_nodes[i])) { _reachSq[i] = -1; continue; }
            _shown[i] = show;
            _nodes[i].Visible = show;
            Shown += show ? 1 : -1;
        }
    }
}
