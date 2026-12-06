using System.Collections.Generic;
using System.Linq;
using Ashkarrow.Ai;
using Ashkarrow.World;
using Godot;

namespace Ashkarrow.Net;

/// <summary>
/// The night horde: after dark more infected come out. Every recycle tick, around each player on foot outside the
/// safe zone, extra infected (more runners among them) rise 60–140 m away until about 22 are near them; up to 450
/// extra across the map. At dawn the extra ones that nobody is watching (no player within 90 m) go back to where
/// they came from, a few each tick.
/// </summary>
public partial class ServerGame
{
    readonly HashSet<int> _nightZombies = new();
    double _nextNight;
    public const int NightExtraCap = 450, NightLocalTarget = 22;

    /// <summary>Night from 19:30 to 05:30 (the sky is dark then).</summary>
    public bool IsNight => _hour >= 19.5f || _hour < 5.5f;

    public int DebugNightZombies => _nightZombies.Count;

    void TickNight()
    {
        _nightZombies.RemoveWhere(id => !_zombies.ContainsKey(id));
        if (IsNight)
        {
            foreach (var p in _players.Values)
            {
                if (!p.Alive || _world.InSafeZone(p.Pos) || _nightZombies.Count >= NightExtraCap) continue;
                var near = _zombies.Values.Count(z => z.State != ZombieState.Dead && z.GlobalPosition.DistanceTo(p.Pos) < 140);
                for (var n = 0; n < NightLocalTarget - near && n < 8 && _nightZombies.Count < NightExtraCap; n++)
                {
                    for (var tries = 0; tries < 12; tries++)
                    {
                        var a = _rng.Randf() * Mathf.Tau;
                        var d = _rng.RandfRange(60, 140);
                        var pos = _world.Ground(p.Pos.X + Mathf.Cos(a) * d, p.Pos.Z + Mathf.Sin(a) * d);
                        if (pos.Y < WorldGen.WaterLevel + 0.3f || _world.InSafeZone(pos)) continue;
                        if (pos.DistanceTo(_world.SafeZoneCenter) < WorldGen.SafeZoneSpec.R + 60) continue;
                        if (_players.Values.Any(o => o.Pos.DistanceTo(pos) < 50)) continue;
                        var roll = _rng.Randf();
                        var kind = roll < 0.32f ? ZombieKind.Runner : roll < 0.38f ? ZombieKind.Brute : ZombieKind.Common;
                        var z = Zombie.Create(_nextZombieId++, kind, pos + Vector3.Up * 0.5f);
                        _zombies[z.Id] = z;
                        AddChild(z);
                        z.Hear(p.Pos, _now);   // they come looking
                        _nightZombies.Add(z.Id);
                        break;
                    }
                }
            }
        }
        else if (_nightZombies.Count > 0)
        {
            var gone = 0;
            foreach (var id in _nightZombies.ToList())
            {
                if (gone >= 40) break;
                var z = _zombies[id];
                if (_players.Values.Any(p => p.Pos.DistanceTo(z.GlobalPosition) < 90)) continue;
                _zombies.Remove(id);
                _nightZombies.Remove(id);
                z.QueueFree();
                gone++;
            }
        }
    }

    /// <summary>Test hook: runs the night spawner once now.</summary>
    public void DebugTickNight() => TickNight();
}

public partial class ServerGame
{
    /// <summary>
    /// Test hook: a 12 m wall across the line from <paramref name="zombieAt"/> to the player with one narrow gap of
    /// <paramref name="gap"/> metres, <paramref name="gapOffset"/> metres to the side of that line, and a common
    /// infected behind it. Returns the infected's id; remove both with <see cref="DebugRemoveGapTest"/>.
    /// </summary>
    public int DebugGapTest(int peer, Vector3 wallCentre, Vector3 across, float gap, float gapOffset, Vector3 zombieAt)
    {
        var wall = new StaticBody3D { Name = "GapTestWall", CollisionLayer = WorldGen.LayerWorld, CollisionMask = 0 };
        var side = across.Cross(Vector3.Up).Normalized();
        void Piece(float from, float to)
        {
            if (to - from < 0.05f) return;
            var mid = (from + to) / 2;
            var shape = new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(to - from, 3f, 0.25f) } };
            wall.AddChild(shape);
            var basis = new Basis(side, Vector3.Up, across.Normalized());
            shape.Transform = new Transform3D(basis, wallCentre + side * mid + Vector3.Up * 1.5f);
            var vis = new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(to - from, 3f, 0.25f) }, Transform = shape.Transform };
            wall.AddChild(vis);
        }
        AddChild(wall);
        Piece(-20, gapOffset - gap / 2);
        Piece(gapOffset + gap / 2, 20);
        _gapWall = wall;
        var z = Zombie.Create(_nextZombieId++, ZombieKind.Common, zombieAt);
        _zombies[z.Id] = z;
        AddChild(z);
        return z.Id;
    }

    StaticBody3D? _gapWall;

    /// <summary>Test hook: a raised slab (a kerb of the given height) covering the far side of a line, an infected on
    /// the low side. Remove with <see cref="DebugRemoveGapTest"/>.</summary>
    public int DebugStepTest(Vector3 lineCentre, Vector3 across, float height, Vector3 zombieAt)
    {
        var slab = new StaticBody3D { Name = "StepTest", CollisionLayer = WorldGen.LayerWorld, CollisionMask = 0 };
        var fwd = across.Normalized();
        var side = fwd.Cross(Vector3.Up).Normalized();
        var size = new Vector3(40f, height + 1f, 20f);
        var xf = new Transform3D(new Basis(side, Vector3.Up, fwd), lineCentre + fwd * 10f + Vector3.Up * (height - size.Y / 2));
        slab.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size }, Transform = xf });
        slab.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size }, Transform = xf });
        AddChild(slab);
        _gapWall = slab;
        var z = Zombie.Create(_nextZombieId++, ZombieKind.Common, zombieAt);
        _zombies[z.Id] = z;
        AddChild(z);
        return z.Id;
    }

    public Vector3? DebugZombiePos(int id) => _zombies.TryGetValue(id, out var z) ? z.GlobalPosition : null;

    public void DebugRemoveGapTest(int id)
    {
        _gapWall?.QueueFree();
        _gapWall = null;
        if (_zombies.Remove(id, out var z)) z.QueueFree();
    }
}
