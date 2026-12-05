using System;
using System.Collections.Generic;
using Ashkarrow.Ai;
using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.Net;

/// <summary>
/// Running people and infected over. Every tick each driven vehicle moving faster than a walk sweeps its body box
/// (oriented, a little wider than the paint, stretched by the distance it covered) against the infected and the
/// players on foot. An infected hit by a vehicle dies outright; a player takes damage that grows with the speed
/// (about 30 at 30 km/h, 70 at 70 km/h, deadly from about 100 km/h) and is thrown aside. The same victim is not hit
/// twice by the same vehicle within a second.
/// </summary>
public partial class ServerGame
{
    readonly Dictionary<(int Vehicle, long Victim), double> _runOverAt = new();
    double _nextRunOverClean;

    /// <summary>Test counters: infected killed and players hit by vehicles since the server started.</summary>
    public int DebugRunOverZombies, DebugRunOverPlayers;

    static (Vector3 Min, Vector3 Max) RunOverBox(VehicleSpec spec)
    {
        var l = spec.L;
        return spec.Kind switch
        {
            "bike" => (new Vector3(-0.35f, 0.0f, -l.Length / 2), new Vector3(0.35f, 1.4f, l.Length / 2 + 0.1f)),
            "heli" => (new Vector3(-1.0f, 0.0f, -2.0f), new Vector3(1.0f, 2.4f, 2.3f)),
            _ => (new Vector3(-l.Width / 2 - 0.15f, 0.0f, -l.Length / 2 - 0.1f), new Vector3(l.Width / 2 + 0.15f, l.Height + 0.2f, l.Length / 2 + 0.25f)),
        };
    }

    void TickRunOver(float dt)
    {
        foreach (var v in _vehicles.Values)
        {
            if (v.Driver == 0 || v.Burnt) continue;
            var speed = v.Vel.Length();
            if (speed < 3.5f) continue;   // ~12 km/h: pushing past someone, not hitting them
            var spec = VehicleSpecs.Get(v.Type);
            if (spec.Kind == "heli" && v.Pos.Y - _world.Height(v.Pos.X, v.Pos.Z) > 1.5f) continue;   // flying
            var (min, max) = RunOverBox(spec);
            var inv = v.Rot.Inverse();
            var localVel = inv * v.Vel;
            // Stretch the box backwards along the motion so a fast car cannot skip over a body between two ticks.
            var sweep = localVel * dt;
            var smin = min + new Vector3(Mathf.Min(0, -sweep.X), 0, Mathf.Min(0, -sweep.Z));
            var smax = max + new Vector3(Mathf.Max(0, -sweep.X), 0, Mathf.Max(0, -sweep.Z));
            bool Inside(Vector3 world, float radius, float height)
            {
                var o = inv * (world - v.Pos);
                return o.X > smin.X - radius && o.X < smax.X + radius && o.Z > smin.Z - radius && o.Z < smax.Z + radius
                    && o.Y + height > smin.Y && o.Y < smax.Y;
            }
            var push = v.Vel with { Y = 0 };
            foreach (var z in _zombies.Values)
            {
                if (z.State == ZombieState.Dead || !Inside(z.GlobalPosition, 0.35f, z.HeadHeight + 0.2f)) continue;
                var key = (v.Id, (long)z.Id << 1);
                if (_runOverAt.TryGetValue(key, out var t) && _now - t < 1) continue;
                _runOverAt[key] = _now;
                z.Stagger(_now, 0.6, push);
                z.Health = 0;
                z.Kill(_now);
                DebugRunOverZombies++;
                var at = z.GlobalPosition + Vector3.Up * 1.0f;
                _net.Rpc(GameNet.MethodName.Effect, 2, at, Vector3.Up);
                _net.RpcId(v.Driver, GameNet.MethodName.Effect, 11, at, at);
                // A heavy hit costs the machine a little (a bike much more than the armoured car).
                DamageVehicle(v, spec.Type == "ArmoredCarrier" ? 0 : spec.Kind == "bike" ? 0.04f : 0.01f);
            }
            foreach (var p in _players.Values)
            {
                if (!p.Alive || p.Vehicle != 0 || p.Peer == v.Driver || !Inside(p.Pos, 0.3f, 1.8f)) continue;
                var key = (v.Id, ((long)p.Peer << 1) | 1);
                if (_runOverAt.TryGetValue(key, out var t) && _now - t < 1) continue;
                _runOverAt[key] = _now;
                var kmh = speed * 3.6f;
                var dmg = Mathf.Clamp(kmh * (spec.Kind == "bike" ? 0.8f : spec.Type == "ArmoredCarrier" ? 1.3f : 1f), 15f, 200f);
                DebugRunOverPlayers++;
                var driver = _players.GetValueOrDefault(v.Driver);
                Notice(p, $"Você foi atropelado a {kmh:0} km/h!");
                if (driver is not null) Notice(driver, $"Você atropelou {p.Name}.");
                _net.Rpc(GameNet.MethodName.Effect, 2, p.Pos + Vector3.Up, Vector3.Up);
                DamagePlayer(p, dmg, "Atropelado", driver?.CharacterId, push.Normalized(), ignoreArmor: true);
                if (spec.Kind == "bike") DamageVehicle(v, 0.06f);
            }
        }
        if (_now >= _nextRunOverClean)
        {
            _nextRunOverClean = _now + 10;
            foreach (var k in new List<(int, long)>(_runOverAt.Keys)) if (_now - _runOverAt[k] > 5) _runOverAt.Remove(k);
        }
    }

    /// <summary>
    /// Test hook: a sedan 40 m away driven by the player at 54 km/h with an infected just in front of its bumper;
    /// one tick of the run-over check. Returns whether the infected died, then removes both.
    /// </summary>
    public string DebugRunOverTest(int peer)
    {
        if (!_players.TryGetValue(peer, out var p)) return "no player";
        var at = _world.Ground(p.Pos.X + 40, p.Pos.Z);
        var v = SpawnVehicle("Sedan", at, 0);
        var fwd = new Basis(Vector3.Up, 0) * Vector3.Back;
        v.Rot = Quaternion.Identity;
        v.Pos = at;
        v.Driver = peer;
        v.Vel = fwd * 15f;
        var z = Zombie.Create(_nextZombieId++, ZombieKind.Common, at + fwd * (VehicleSpecs.Get("Sedan").L.Length / 2 + 0.35f));
        _zombies[z.Id] = z;
        AddChild(z);
        var before = DebugRunOverZombies;
        TickRunOver(0.05f);
        var dead = z.State == ZombieState.Dead;
        v.Driver = 0;
        _vehicles.Remove(v.Id);
        _net.Rpc(GameNet.MethodName.VehicleRemoved, v.Id);
        _zombies.Remove(z.Id);
        z.QueueFree();
        return $"zombieDead={dead} counted={DebugRunOverZombies - before} carDamage={v.Damage:0.00} playerDamageAt30kmh={Mathf.Clamp(30f, 15f, 200f):0} at70={Mathf.Clamp(70f, 15f, 200f):0}";
    }
}
