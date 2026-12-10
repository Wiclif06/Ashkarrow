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
    /// <summary>Test hook: the infected stand still (no AI).</summary>
    public static bool DebugFrozen;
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

    public float WalkSpeed => Kind switch { ZombieKind.Runner => 1.1f, ZombieKind.Brute => 0.6f, _ => 0.75f } * LegFactor;
    // Dead bodies do not sprint: most infected lurch after a survivor at a fast walk (a jogging survivor outpaces
    // them, a walking one does not); only the fresh "runners" really run.
    public float RunSpeed => Kind switch { ZombieKind.Runner => 4.4f, ZombieKind.Military => 2.5f, ZombieKind.Brute => 2.0f, _ => 2.3f } * LegFactor;
    /// <summary>Shots in the legs: each one slows the infected (it drags the leg), down to about a third.</summary>
    public int LegHits { get; set; }
    float LegFactor => LegHits switch { 0 => 1f, 1 => 0.6f, _ => 0.36f };
    public float Damage => Kind switch { ZombieKind.Brute => 24, ZombieKind.Military => 15, ZombieKind.Runner => 9, _ => 11 };
    public static float MaxHealth(ZombieKind k) => k switch { ZombieKind.Brute => 320, ZombieKind.Military => 140, ZombieKind.Runner => 70, _ => 100 };
    public float HeadHeight => Kind == ZombieKind.Brute ? 1.9f : 1.48f;

    public static Zombie Create(int id, ZombieKind kind, Vector3 pos)
    {
        var z = new Zombie { Id = id, Kind = kind, Health = MaxHealth(kind), CollisionLayer = Layer, CollisionMask = 1 | World.WorldGen.LayerBodyOnly };
        var scale = kind == ZombieKind.Brute ? 1.3f : 1f;
        z.AddChild(new CollisionShape3D { Shape = new CapsuleShape3D { Radius = 0.27f * scale, Height = 1.8f * scale }, Position = new Vector3(0, 0.9f * scale, 0) });
        z.Position = pos;
        z._home = pos;
        z._wanderTo = pos;
        z.SetMeta("zombie", id);
        return z;
    }

    double _staggerUntil;
    Vector3 _knock;
    int _throttle;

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
        if (State == ZombieState.Dead || DebugFrozen) return null;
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
        // Far from everyone (60-150 m): think and move at a third of the rate, in bigger steps.
        var step = 1f;
        if (nearest > 60f * 60f && now >= _staggerUntil)
        {
            if (++_throttle % 3 != 0) return null;
            step = 3f;
            dt *= 3f;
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
            if (dist < 1.6f && Mathf.Abs(target.Pos.Y - GlobalPosition.Y) < 1.4f && CanReach(target.Pos))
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

        // Wall following: blocked earlier, it walks along the obstacle (same side) until the way to the target is
        // clear, or until the way straight through the wall opens (a doorway, a gap in a fence) and it goes through.
        // After a long stretch without an opening it turns round and tries the other way.
        if (speed > 0 && now < _detourUntil)
        {
            if (Free(desired, 0.7f)) _detourUntil = 0;
            else if (_wallNormal != Vector3.Zero && -_wallNormal.Dot(desired) > 0.15f && Free(-_wallNormal, 0.8f))
            {
                _detourDir = -_wallNormal;
                _through = true;
                desired = _detourDir;
            }
            else
            {
                if (!_through && now - _followSince > 7)
                {
                    _detourSide = -_detourSide;
                    _detourDir = -_detourDir;
                    _followSince = now;
                }
                // Hug the wall a little so the opening is felt as it goes by.
                desired = _through || _wallNormal == Vector3.Zero ? _detourDir : (_detourDir - _wallNormal * 0.25f).Normalized();
            }
        }
        vel.X = desired.X * speed;
        vel.Z = desired.Z * speed;
        // Standing still on the floor: nothing to simulate.
        if (speed <= 0 && IsOnFloor() && _knock == Vector3.Zero)
        {
            Velocity = vel with { X = 0, Z = 0 };
            return hit;
        }
        Velocity = vel * new Vector3(step, 1, step);
        MoveAndSlide();
        Velocity = Velocity * new Vector3(1 / step, 1, 1 / step);
        for (var i = 0; i < GetSlideCollisionCount(); i++)
        {
            var nrm = GetSlideCollision(i).GetNormal();
            if (Mathf.Abs(nrm.Y) < 0.5f) _wallNormal = (nrm with { Y = 0 }).Normalized();
        }
        // Blocked (a wall, a fence, a car): start (or keep) following it — along the wall on the side it already
        // took, else the nearest free heading to the one wanted. A low obstacle with nothing free: hop.
        if (speed > 0 && GetRealVelocity().Length() < speed * 0.5f && IsOnFloor() && TryStep(desired)) { }
        else if (speed > 0 && GetRealVelocity().Length() < speed * 0.3f && IsOnFloor())
        {
            var following = now < _detourUntil;
            var found = false;
            if (!following && _wallNormal != Vector3.Zero) _detourSide = PickSide(desired);
            if (_wallNormal != Vector3.Zero)
                foreach (var sgn in new[] { _detourSide, -_detourSide })
                {
                    var tan = _wallNormal.Cross(Vector3.Up) * sgn;
                    if (!Free(tan, 0.45f)) continue;
                    _detourDir = tan;
                    _detourSide = sgn;
                    found = true;
                    break;
                }
            if (!found)
                foreach (var deg in new[] { 25f, 55f, 90f, 120f, 150f })
                {
                    foreach (var sgn in new[] { _detourSide, -_detourSide })
                    {
                        var dir = desired.Rotated(Vector3.Up, Mathf.DegToRad(deg * sgn));
                        if (!Free(dir, 0.45f)) continue;
                        _detourDir = dir;
                        _detourSide = sgn;
                        found = true;
                        break;
                    }
                    if (found) break;
                }
            if (found)
            {
                if (!following) _followSince = now;
                _through = false;
                _detourUntil = now + 12;
            }
            else Velocity = Velocity with { Y = 4.5f };
        }
        return hit;
    }

    /// <summary>Highest step (kerb, doorstep, low ledge) the infected walks up without a hop.</summary>
    public const float StepHeight = 0.45f;

    /// <summary>
    /// Kerbs and steps: when the body is stopped by something low, lift it onto it — if there is head room above and
    /// the way ahead is clear at that height (a real wall stays a wall).
    /// </summary>
    bool TryStep(Vector3 desired)
    {
        if (desired == Vector3.Zero) return false;
        var flat = (desired with { Y = 0 }).Normalized();
        var at = GlobalTransform;
        // Something in the way just above the feet? (Not a slope or nothing at all.)
        if (!TestMove(at.Translated(Vector3.Up * 0.03f), flat * 0.3f)) return false;
        if (TestMove(at, Vector3.Up * StepHeight)) return false;                         // no head room
        var raised = at.Translated(Vector3.Up * StepHeight);
        if (TestMove(raised, flat * 0.35f)) return false;                                // still blocked up there: a wall
        GlobalPosition += Vector3.Up * StepHeight + flat * 0.18f;
        Velocity = Velocity with { Y = -1f };
        _detourUntil = 0;
        return true;
    }

    /// <summary>
    /// Which way to follow the wall just hit: feel along it both ways (up to 8 m) for an opening and take the nearer;
    /// with none in reach, the side the target is on.
    /// </summary>
    float PickSide(Vector3 desired)
    {
        var tan = _wallNormal.Cross(Vector3.Up);
        var toward = desired.Dot(tan) >= 0 ? 1f : -1f;
        for (var d = 0.5f; d <= 8f; d += 0.5f)
            foreach (var sgn in new[] { toward, -toward })
            {
                var at = GlobalTransform.Translated(tan * sgn * d + Vector3.Up * 0.35f);
                if (!TestMove(at, -_wallNormal * 0.8f) && !TestMove(GlobalTransform.Translated(Vector3.Up * 0.35f), tan * sgn * d)) return sgn;
            }
        return toward;
    }

    double _detourUntil, _followSince;
    bool _through;
    Vector3 _detourDir;
    Vector3 _wallNormal;
    float _detourSide = 1;

    /// <summary>Whether the body could move <paramref name="dist"/> metres that way (checked a little above the floor,
    /// so kerbs and slopes do not count as walls).</summary>
    bool Free(Vector3 dir, float dist) => !TestMove(GlobalTransform.Translated(Vector3.Up * 0.35f), dir * dist);

    /// <summary>Capsule radius (for tests).</summary>
    public const float BodyRadius = 0.27f;

    public float SpeedNow => new Vector2(Velocity.X, Velocity.Z).Length();

    /// <summary>Nothing solid between this body and the survivor (walls, doors, fences stop the blows).</summary>
    bool CanReach(Vector3 feet)
    {
        var space = GetWorld3D().DirectSpaceState;
        foreach (var h in new[] { 1.2f, 0.6f })
        {
            var q = PhysicsRayQueryParameters3D.Create(GlobalPosition + Vector3.Up * h, feet + Vector3.Up * h, 1);
            q.Exclude = [GetRid()];
            if (space.IntersectRay(q).Count == 0) return true;
        }
        return false;
    }

    public void Kill(double now)
    {
        State = ZombieState.Dead;
        DiedAt = now;
        Velocity = Vector3.Zero;
        CollisionLayer = 0;
        // Falls where it stood: onto whatever is really underneath (it may have died mid-hop or on a step).
        var q = PhysicsRayQueryParameters3D.Create(GlobalPosition + Vector3.Up * 0.6f, GlobalPosition + Vector3.Down * 40f, 1);
        q.Exclude = [GetRid()];
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(q);
        if (hit.Count > 0) GlobalPosition = (Vector3)hit["position"];
    }
}
