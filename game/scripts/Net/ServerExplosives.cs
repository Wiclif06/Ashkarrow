using System;
using System.Collections.Generic;
using System.Linq;
using Ashkarrow.Ai;
using Ashkarrow.Core;
using Ashkarrow.World;
using Godot;

namespace Ashkarrow.Net;

/// <summary>
/// Things that blow up: LPG bottles behind houses, the propane rack and the fuel pumps at gas stations (they take a
/// few hits, then explode), and vehicles (shot or crashed past a dead engine they catch fire and explode). A blast
/// hurts and kills by distance, sets off what is near it (chain reactions) and wrecks vehicles; bottles come back
/// after half an hour, burnt-out vehicles are towed away after ten minutes.
/// </summary>
public partial class ServerGame
{
    float[] _exHp = [];
    double[] _exGone = [];
    const double ExplosiveRespawn = 1800, WreckLifetime = 600;
    /// <summary>Vehicle damage scale: 1 = dead engine, BurnAt = on fire, ExplodeAt = it blows up.</summary>
    public const float BurnAt = 1.3f, ExplodeAt = 1.6f;
    public int DebugExplosions;

    /// <summary>Fires on the ground: a burning pump, a gas bottle's flash fire, a burning wreck. Standing in one sets you alight.</summary>
    readonly List<(Vector3 At, float Radius, double Until)> _fires = new();
    double _nextFire;
    public int DebugFireCount => _fires.Count(f => f.Until > _now);
    public void DebugAddFire(Vector3 at, float radius, double seconds) => _fires.Add((at, radius, _now + seconds));

    /// <summary>Burning players and infected: 4 s after leaving the flames you still burn (prone rolls it out
    /// three times faster); 11 health a second, infected die in a few seconds.</summary>
    void TickFire(float dt)
    {
        _fires.RemoveAll(f => f.Until <= _now);
        foreach (var v in _vehicles.Values)
            if (!v.Burnt && v.Damage >= BurnAt) _fires.Add((v.Pos + Vector3.Up * 0.5f, 1.6f, _now + 0.3));
        foreach (var p in _players.Values.ToList())
        {
            if (!p.Alive) { p.BurnUntil = 0; continue; }
            var feet = p.Pos;
            foreach (var f in _fires)
                if (new Vector2(feet.X - f.At.X, feet.Z - f.At.Z).Length() < f.Radius && Mathf.Abs(feet.Y - f.At.Y) < 2.5f)
                {
                    if (p.BurnUntil < _now) _net.RpcId(p.Peer, GameNet.MethodName.Notice, "Você está pegando fogo! Saia das chamas e deite (Ctrl) para apagar.");
                    p.BurnUntil = Math.Max(p.BurnUntil, _now + 4);
                }
            if (p.BurnUntil <= _now) continue;
            if (p.Prone) p.BurnUntil -= dt * 2;
            if (p.Pos.Y < WorldGen.WaterLevel - 0.6f) p.BurnUntil = 0;   // jumped in the water
            DamagePlayer(p, 11f * dt, "Morreu queimado", null, Vector3.Up, ignoreArmor: true);
        }
        foreach (var z in _zombies.Values)
        {
            if (z.State == ZombieState.Dead) continue;
            foreach (var f in _fires)
                if (z.GlobalPosition.DistanceTo(f.At) < f.Radius + 0.3f)
                {
                    z.Health -= 30f * dt;
                    if (z.Health <= 0) z.Kill(_now);
                    break;
                }
        }
    }

    static float ExplosiveHp(string kind) => kind == "pump" ? 140 : 45;
    static float ExplosiveRadius(string kind) => kind == "pump" ? 0.55f : 0.24f;
    static Vector3 ExplosiveCenter(WorldGen.ExplosiveSpot s) => s.T.Origin + Vector3.Up * (s.Kind == "pump" ? 1.0f : 0.3f);

    void InitExplosives()
    {
        var n = _world.Explosives.Count;
        _exHp = new float[n];
        _exGone = new double[n];
        for (var i = 0; i < n; i++) _exHp[i] = ExplosiveHp(_world.Explosives[i].Kind);
    }

    /// <summary>A bullet along <paramref name="d"/> that flies <paramref name="hitT"/> metres: hits on any bottle or pump on the way.</summary>
    public bool DebugTrace;

    /// <summary>Test hook: true when nothing solid lies between two points (world geometry only).</summary>
    public bool DebugClearLine(Vector3 from, Vector3 to, float slack)
    {
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(PhysicsRayQueryParameters3D.Create(from, to, WorldGen.LayerWorld));
        return hit.Count == 0 || from.DistanceTo((Vector3)hit["position"]) > from.DistanceTo(to) - slack;
    }

    /// <summary>Test hook: removes the infected around a point so a test shot is not blocked.</summary>
    public void DebugClearZombies(Vector3 at, float radius)
    {
        foreach (var z in _zombies.Values.Where(z => z.GlobalPosition.DistanceTo(at) < radius).ToList()) { _zombies.Remove(z.Id); z.QueueFree(); }
    }

    void ShotExplosives(Vector3 origin, Vector3 d, float hitT, float damage, ServerPlayer by)
    {
        if (_exHp.Length == 0) InitExplosives();
        if (DebugTrace)
        {
            var best = -1; var bd = 1e9f;
            for (var j = 0; j < _exHp.Length; j++) { var cc = ExplosiveCenter(_world.Explosives[j]); var tt = (cc - origin).Dot(d); var dd = (origin + d * Mathf.Max(tt, 0)).DistanceTo(cc); if (dd < bd) { bd = dd; best = j; } }
            GD.Print(FormattableString.Invariant($"[extrace] origin={origin} hitT={hitT:0.00} nearest={best} miss={bd:0.00} t={(ExplosiveCenter(_world.Explosives[best]) - origin).Dot(d):0.00} hp={_exHp[best]:0}"));
        }
        for (var i = 0; i < _exHp.Length; i++)
        {
            if (_exGone[i] > 0) continue;
            var s = _world.Explosives[i];
            var c = ExplosiveCenter(s);
            var t = (c - origin).Dot(d);
            // The bullet reaches it if it stops no closer than the front of the tank/pump body (its own collider stops the ray there).
            if (t < 0 || t - ExplosiveRadius(s.Kind) > hitT + 0.25f) continue;
            if ((origin + d * t).DistanceTo(c) > ExplosiveRadius(s.Kind)) continue;
            _exHp[i] -= damage;
            _net.Rpc(GameNet.MethodName.Effect, 3, origin + d * t, -d);
            if (_exHp[i] <= 0) ExplodeSpot(i, by);
        }
    }

    void ExplodeSpot(int i, ServerPlayer? by)
    {
        if (_exGone[i] > 0) return;
        var s = _world.Explosives[i];
        _exGone[i] = _now + ExplosiveRespawn;
        DebugExplosions++;
        var at = ExplosiveCenter(s);
        var kind = s.Kind switch { "gas" => 0, "propane" => 1, _ => 2 };
        _net.Rpc(GameNet.MethodName.Explode, kind, at, i);
        var ground = s.T.Origin + Vector3.Up * 0.2f;
        if (s.Kind == "pump") { Blast(at, 11f, 230f, by, -1); _fires.Add((ground, 3.2f, _now + 45)); }
        else { Blast(at, 7f, 150f, by, -1); _fires.Add((ground, 2.2f, _now + 4.5)); }
    }

    /// <summary>Damage by distance (with a lethal core), chain reactions and the noise every infected hears.</summary>
    void Blast(Vector3 at, float radius, float maxDamage, ServerPlayer? by, int skipVehicle)
    {
        foreach (var p in _players.Values.ToList())
        {
            if (!p.Alive) continue;
            var dist = (p.Pos + Vector3.Up * 0.9f).DistanceTo(at);
            if (dist >= radius) continue;
            var k = Mathf.Pow(1f - dist / radius, 1.4f);
            if (dist < radius * 0.55f) p.BurnUntil = Math.Max(p.BurnUntil, _now + 5);   // caught in the fireball
            DamagePlayer(p, maxDamage * k, by is not null && by != p ? $"Morto pela explosão causada por {by.Name}" : "Morto por uma explosão", by?.CharacterId, p.Pos - at);
            _net.RpcId(p.Peer, GameNet.MethodName.Effect, 14, at, new Vector3(k, 0, 0));
        }
        foreach (var z in _zombies.Values)
        {
            if (z.State == ZombieState.Dead) continue;
            var dist = z.GlobalPosition.DistanceTo(at);
            if (dist < radius)
            {
                z.Health -= maxDamage * 1.5f * Mathf.Pow(1f - dist / radius, 1.2f);
                if (z.Health <= 0) z.Kill(_now);
                else z.Stagger(_now, 0.8, (z.GlobalPosition - at) with { Y = 0 });
            }
            else if (dist < 320) z.Hear(at, _now);
        }
        foreach (var v in _vehicles.Values.ToList())
        {
            if (v.Id == skipVehicle || v.Burnt) continue;
            var dist = v.Pos.DistanceTo(at);
            if (dist < radius) DamageVehicle(v, 1.3f * (1f - dist / radius) + 0.05f);
        }
        // Chain reaction: bottles and pumps in the fire go off a moment later.
        for (var i = 0; i < _exGone.Length; i++)
        {
            if (_exGone[i] > 0) continue;
            var c = ExplosiveCenter(_world.Explosives[i]);
            var dist = c.DistanceTo(at);
            if (dist > radius * 0.75f) continue;
            var idx = i;
            _exHp[idx] = Math.Min(_exHp[idx], 1);
            GetTree().CreateTimer(0.18 + dist * 0.05).Timeout += () => { if (_exGone[idx] == 0) ExplodeSpot(idx, by); };
        }
    }

    /// <summary>The fuel tank goes up: the driver is thrown out (and most likely killed), the wreck stays burning.</summary>
    void ExplodeVehicle(ServerVehicle v)
    {
        if (v.Burnt) return;
        v.Burnt = true;
        v.Damage = ExplodeAt;
        DebugExplosions++;
        if (v.Driver != 0 && _players.TryGetValue(v.Driver, out var d)) ReleaseVehicle(d);
        var spec = VehicleSpecs.Get(v.Type);
        var at = v.Pos + Vector3.Up * 0.8f;
        _net.Rpc(GameNet.MethodName.Explode, 3, at, v.Id);
        Blast(at, spec.Kind == "bike" ? 6f : spec.Type == "ArmoredCarrier" ? 8f : 9f, spec.Kind == "bike" ? 140f : 190f, null, v.Id);
        _fires.Add((v.Pos + Vector3.Up * 0.4f, spec.Kind == "bike" ? 1.6f : 2.6f, _now + 120));
        var id = v.Id;
        GetTree().CreateTimer(WreckLifetime).Timeout += () =>
        {
            if (!_vehicles.Remove(id)) return;
            _net.Rpc(GameNet.MethodName.VehicleRemoved, id);
        };
    }

    void TickExplosives()
    {
        for (var i = 0; i < _exGone.Length; i++)
            if (_exGone[i] > 0 && _now >= _exGone[i])
            {
                _exGone[i] = 0;
                _exHp[i] = ExplosiveHp(_world.Explosives[i].Kind);
                _net.Rpc(GameNet.MethodName.ExplosiveRestored, i);
            }
    }

    /// <summary>Newcomers: which bottles and pumps are already blown up (no fireworks, just gone).</summary>
    void SendExplosivesTo(int peer)
    {
        if (_exHp.Length == 0) InitExplosives();
        var gone = Enumerable.Range(0, _exGone.Length).Where(i => _exGone[i] > 0).ToArray();
        if (gone.Length > 0) _net.RpcId(peer, GameNet.MethodName.ExplosivesGone, gone);
    }

    // ---------------------------------------------------------------- tests

    public int DebugExplosiveCount => _world.Explosives.Count;
    public bool DebugExplosiveGone(int i) => i < _exGone.Length && _exGone[i] > 0;
    public bool DebugVehicleBurnt(int id) => _vehicles.TryGetValue(id, out var v) && v.Burnt;
}
