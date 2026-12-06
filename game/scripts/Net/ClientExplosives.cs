using Ashkarrow.World;
using Godot;

namespace Ashkarrow.Net;

/// <summary>Client side of the explosives: the bottles and pumps as separate objects, the blasts and the wrecks.</summary>
public partial class ClientGame
{
    MeshInstance3D?[] _exNodes = [];
    Node3D? _exRoot;
    public int DebugBlastsSeen;

    void BuildExplosives(Node3D worldRoot)
    {
        _exRoot = new Node3D { Name = "Explosives" };
        worldRoot.AddChild(_exRoot);
        _exNodes = new MeshInstance3D?[_world!.Explosives.Count];
        foreach (var s in _world.Explosives)
        {
            var mesh = s.Kind switch { "gas" => Fixtures.GasCylinder(s.Paint), "pump" => Fixtures.FuelPump(s.Paint), _ => s.Mesh };
            if (mesh is null) continue;
            var mi = new MeshInstance3D { Mesh = mesh, Transform = s.T, VisibilityRangeEnd = s.Kind == "pump" ? 220 : 85, VisibilityRangeEndMargin = 10 };
            _exRoot.AddChild(mi);
            _exNodes[s.Id] = mi;
        }
    }

    void Gone(int i, bool burning)
    {
        if (i < 0 || i >= _exNodes.Length || _exNodes[i] is not { } n) return;
        if (_world!.Explosives[i].Kind == "pump")
        {
            // A pump does not vanish: it stays as a charred, gutted cabinet.
            n.MaterialOverride = Explosion.Charred;
            if (burning) Explosion.Burning(n, Vector3.Up * 0.8f, 45f, 1.2f);
        }
        else n.Visible = false;
    }

    public void OnExplode(int kind, Vector3 pos, int index)
    {
        DebugBlastsSeen++;
        var parent = _exRoot ?? (Node)this;
        switch (kind)
        {
            case 0: case 1:
                Gone(index, false);
                Explosion.Spawn(parent, pos, kind == 1 ? 1.15f : 1f, 4f);
                break;
            case 2:
                Gone(index, true);
                Explosion.Spawn(parent, pos, 1.8f, 0f);
                break;
            case 3:
                OnVehicleBurnt(index);
                Explosion.Spawn(parent, pos, 1.6f, 0f);
                break;
            case 4:
                C4Blast(pos, index);
                break;
        }
    }

    public void OnExplosiveRestored(int index)
    {
        if (index < 0 || index >= _exNodes.Length || _exNodes[index] is not { } n) return;
        n.Visible = true;
        n.MaterialOverride = null;
    }

    public void OnExplosivesGone(int[] ids)
    {
        foreach (var i in ids) Gone(i, false);
    }

    public void OnVehicleBurnt(int id)
    {
        if (_vehicles.TryGetValue(id, out var v))
        {
            if (_driving == v) StopDriving();
            v.SetBurnt();
        }
    }

    /// <summary>A blast near the local player: the view shakes and the ears ring (sound muffled for a moment).</summary>
    void BlastNear(float strength)
    {
        if (_me is null) return;
        _me.Shake(Mathf.Clamp(strength * 2.5f, 0.3f, 2.5f));
        _hud.Flash(new Color(1f, 0.85f, 0.6f), Mathf.Clamp(strength, 0.15f, 0.8f));
    }
}
