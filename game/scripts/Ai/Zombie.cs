using System;
using System.Collections.Generic;
using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.Ai;

public enum ZombieKind { Common, Runner, Military, Brute }
public enum ZombieState { Idle = 0, Wander = 1, Chase = 2, Attack = 3, Dead = 4, Stagger = 5 }

/// <summary>Server-side infected. Reacts to nearby movement, sprinting and gunfire; chases and attacks players.</summary>
public partial class Zombie : CharacterBody3D
{
    public const uint Layer = 8;
    public int Id { get; init; }
    public ZombieKind Kind { get; init; }
    public float Health { get; set; }
    public ZombieState State { get; private set; } = ZombieState.Idle;
    public int TargetPeer { get; private set; } = -1;
    public double DiedAt { get; private set; }
    public float Yaw { get; private set; }

    Vector3 _wanderTo;
    Vector3 _home;
    double _nextAttack;
    double _nextDecision;
    double _alertUntil;
    Vector3? _noise;
    readonly RandomNumberGenerator _rng = new();

    public float WalkSpeed => Kind switch { ZombieKind.Runner => 1.6f, ZombieKind.Brute => 1.0f, _ => 1.2f };
    public float RunSpeed => Kind switch { ZombieKind.Runner => 6.6f, ZombieKind.Military => 4.6f, ZombieKind.Brute => 3.4f, _ => 4.0f };
    public float Damage => Kind switch { ZombieKind.Brute => 24, ZombieKind.Military => 15, ZombieKind.Runner => 9, _ => 11 };
    public static float MaxHealth(ZombieKind k) => k switch { ZombieKind.Brute => 320, ZombieKind.Military => 140, ZombieKind.Runner => 70, _ => 100 };
    public float HeadHeight => Kind == ZombieKind.Brute ? 1.9f : 1.48f;

    public static Zombie Create(int id, ZombieKind kind, Vector3 pos)
    {
        var z = new Zombie { Id = id, Kind = kind, Health = MaxHealth(kind), CollisionLayer = Layer, CollisionMask = 1 };
        var scale = kind == ZombieKind.Brute ? 1.3f : 1f;
        z.AddChild(new CollisionShape3D { Shape = new CapsuleShape3D { Radius = 0.32f * scale, Height = 1.8f * scale }, Position = new Vector3(0, 0.9f * scale, 0) });
        z.Position = pos;
        z._home = pos;
        z._wanderTo = pos;
        z.SetMeta("zombie", id);
        return z;
    }

    double _staggerUntil;
    Vector3 _knock;

    /// <summary>Hit reaction: short knock-back during which the infected cannot attack.</summary>
    public void Stagger(double now, double seconds, Vector3 away)
    {
        if (State == ZombieState.Dead) return;
        _staggerUntil = Math.Max(_staggerUntil, now + seconds * (Kind == ZombieKind.Brute ? 0.4 : 1));
        _knock = away.LengthSquared() > 0.001f ? away.Normalized() * (Kind == ZombieKind.Brute ? 0.8f : 2.2f) : Vector3.Zero;
        _nextAttack = Math.Max(_nextAttack, _staggerUntil + 0.2);
    }

    public void Hear(Vector3 source, double now)
    {
        if (State == ZombieState.Dead) return;
        _noise = source;
        _alertUntil = now + 12;
    }

    /// <returns>Damage dealt to a player this tick (peer, amount) or null.</returns>
    public (int Peer, float Damage)? Tick(double delta, double now, IReadOnlyDictionary<int, Net.ServerPlayer> players, bool night)
    {
        if (State == ZombieState.Dead) return null;
        var dt = (float)delta;
        // Dormant when no survivor is within 150 m: no AI, no physics (most of the 4 km map is empty at any time).
        var nearest = float.MaxValue;
        foreach (var p in players.Values)
            if (p.Alive) nearest = Mathf.Min(nearest, p.Pos.DistanceSquaredTo(GlobalPosition));
        if (nearest > 150f * 150f && now >= _alertUntil && now >= _staggerUntil)
        {
            if (State is ZombieState.Chase or ZombieState.Attack or ZombieState.Wander) State = ZombieState.Idle;
            TargetPeer = -1;
            Velocity = Vector3.Zero;
            return null;
        }
        var vel = Velocity;
        if (!IsOnFloor()) vel.Y -= 18f * dt;
        else vel.Y = -0.5f;

        if (now < _staggerUntil)
        {
            State = ZombieState.Stagger;
            _knock = _knock.MoveToward(Vector3.Zero, dt * 6f);
            Velocity = new Vector3(_knock.X, vel.Y, _knock.Z);
            MoveAndSlide();
            return null;
        }

        // Perception.
        Net.ServerPlayer? target = null;
        var best = float.MaxValue;
        foreach (var p in players.Values)
        {
            if (!p.Alive || p.Invisible) continue;
            var d = p.Pos.DistanceTo(GlobalPosition);
            var range = p.Sprint ? 30f : p.Crouch ? 7f : 16f;
            if (night) range *= 0.7f;
            if (p.Peer == TargetPeer) range *= 2.2f;                       // keeps chasing once engaged
            if (d < range && d < best) { best = d; target = p; }
        }

        var desired = Vector3.Zero;
        var speed = 0f;
        (int, float)? hit = null;
        if (target is not null)
        {
            TargetPeer = target.Peer;
            var to = target.Pos - GlobalPosition;
            to.Y = 0;
            var dist = to.Length();
            if (dist < 1.6f)
            {
                State = ZombieState.Attack;
                if (now >= _nextAttack)
                {
                    _nextAttack = now + (Kind == ZombieKind.Runner ? 0.8 : 1.25);
                    hit = (target.Peer, Damage);
                }
            }
            else
            {
                State = ZombieState.Chase;
                desired = to / dist;
                speed = RunSpeed;
            }
            Yaw = Mathf.Atan2(-to.X, -to.Z);
        }
        else
        {
            TargetPeer = -1;
            if (_noise is { } n && now < _alertUntil)
            {
                var to = n - GlobalPosition; to.Y = 0;
                if (to.Length() > 2) { desired = to.Normalized(); speed = RunSpeed * 0.7f; State = ZombieState.Chase; Yaw = Mathf.Atan2(-to.X, -to.Z); }
                else _noise = null;
            }
            else
            {
                if (now >= _nextDecision)
                {
                    _nextDecision = now + _rng.RandfRange(4, 10);
                    if (_rng.Randf() < 0.6f)
                    {
                        _wanderTo = _home + new Vector3(_rng.RandfRange(-14, 14), 0, _rng.RandfRange(-14, 14));
                        State = ZombieState.Wander;
                    }
                    else State = ZombieState.Idle;
                }
                if (State == ZombieState.Wander)
                {
                    var to = _wanderTo - GlobalPosition; to.Y = 0;
                    if (to.Length() < 1) State = ZombieState.Idle;
                    else { desired = to.Normalized(); speed = WalkSpeed; Yaw = Mathf.Atan2(-to.X, -to.Z); }
                }
            }
        }

        vel.X = desired.X * speed;
        vel.Z = desired.Z * speed;
        Velocity = vel;
        MoveAndSlide();
        // Simple obstacle handling: hop / side-step when blocked.
        if (speed > 0 && GetRealVelocity().Length() < speed * 0.3f && IsOnFloor())
            Velocity = Velocity with { Y = 4.5f };
        return hit;
    }

    public float SpeedNow => new Vector2(Velocity.X, Velocity.Z).Length();

    public void Kill(double now)
    {
        State = ZombieState.Dead;
        DiedAt = now;
        Velocity = Vector3.Zero;
        CollisionLayer = 0;
    }
}
