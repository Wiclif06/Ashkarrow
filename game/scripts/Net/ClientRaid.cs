using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Ashkarrow.Core;
using Ashkarrow.World;
using Godot;

namespace Ashkarrow.Net;

/// <summary>
/// Client side of raiding: the armed C4 charges stuck to walls (two taped blocks, a detonator with a red countdown
/// and a blinking light, beeping faster at the end), their blast with chunks of wall flying, and the wall section
/// caving in when a breach opens.
/// </summary>
public partial class ClientGame
{
    sealed class ChargeView
    {
        public Node3D Node = null!;
        public Label3D Timer = null!;
        public MeshInstance3D Led = null!;
        public double ExplodeAt;
        public double NextBeep;
    }

    readonly Dictionary<int, ChargeView> _chargeViews = new();
    static StandardMaterial3D? _ledOn, _ledOff;
    public int DebugChargeViews => _chargeViews.Count;
    public int DebugBreachAnims;

    double Clock => Time.GetTicksMsec() / 1000.0;

    public void OnCharges(string json)
    {
        var seen = new HashSet<int>();
        foreach (var c in JsonDocument.Parse(json).RootElement.EnumerateArray())
        {
            var id = c.GetProperty("id").GetInt32();
            seen.Add(id);
            var left = c.GetProperty("left").GetDouble();
            if (_chargeViews.TryGetValue(id, out var have)) { have.ExplodeAt = Clock + left; continue; }
            var pos = new Vector3(c.GetProperty("x").GetSingle(), c.GetProperty("y").GetSingle(), c.GetProperty("z").GetSingle());
            var n = new Vector3(c.GetProperty("nx").GetSingle(), c.GetProperty("ny").GetSingle(), c.GetProperty("nz").GetSingle());
            var view = BuildCharge(pos, n);
            view.ExplodeAt = Clock + left;
            _chargeViews[id] = view;
            Sfx.PlayAt(this, "click", pos, -4, 1.6f, 25);
        }
        foreach (var gone in _chargeViews.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            _chargeViews[gone].Node.QueueFree();
            _chargeViews.Remove(gone);
        }
    }

    ChargeView BuildCharge(Vector3 pos, Vector3 normal)
    {
        // Local frame: +Z out of the wall, +Y up along the wall.
        var up = Mathf.Abs(normal.Dot(Vector3.Up)) > 0.9f ? Vector3.Forward : Vector3.Up;
        var x = up.Cross(normal).Normalized();
        var y = normal.Cross(x).Normalized();
        var root = new Node3D { Name = "C4", Transform = new Transform3D(new Basis(x, y, normal), pos) };
        AddChild(root);
        StandardMaterial3D Mat(Color c, float rough, float metal = 0) => new() { AlbedoColor = c, Roughness = rough, Metallic = metal };
        var putty = Mat(new Color(0.8f, 0.77f, 0.66f), 0.85f);
        var wrap = Mat(new Color(0.3f, 0.33f, 0.22f), 0.7f);
        var tape = Mat(new Color(0.15f, 0.15f, 0.14f), 0.5f);
        var box = Mat(new Color(0.08f, 0.08f, 0.09f), 0.4f, 0.3f);
        void Box(Vector3 at, Vector3 size, Material m) => root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size }, MaterialOverride = m, Position = at, VisibilityRangeEnd = 60 });
        // Two blocks in olive wrapping, side by side, bound with black tape.
        foreach (var sx in new[] { -1f, 1f })
        {
            Box(new Vector3(sx * 0.056f, 0, 0.026f), new Vector3(0.105f, 0.27f, 0.05f), wrap);
            Box(new Vector3(sx * 0.056f, 0.137f, 0.026f), new Vector3(0.09f, 0.006f, 0.04f), putty);   // the putty showing at the cut end
        }
        foreach (var yy in new[] { -0.08f, 0.08f }) Box(new Vector3(0, yy, 0.028f), new Vector3(0.222f, 0.035f, 0.056f), tape);
        // Detonator: a small box with an LCD countdown, an LED and two wires into the blocks.
        Box(new Vector3(0, 0.02f, 0.068f), new Vector3(0.12f, 0.075f, 0.03f), box);
        Box(new Vector3(-0.012f, 0.03f, 0.0835f), new Vector3(0.075f, 0.03f, 0.002f), Mat(new Color(0.05f, 0.08f, 0.05f), 0.2f));
        var timer = new Label3D
        {
            Text = "3:00", FontSize = 48, PixelSize = 0.00045f, Modulate = new Color(1f, 0.2f, 0.15f), OutlineSize = 0,
            Position = new Vector3(-0.012f, 0.03f, 0.0855f), Shaded = false, DoubleSided = false, NoDepthTest = false,
        };
        root.AddChild(timer);
        _ledOn ??= new StandardMaterial3D { AlbedoColor = new Color(1f, 0.1f, 0.05f), EmissionEnabled = true, Emission = new Color(1f, 0.05f, 0.02f), EmissionEnergyMultiplier = 4f };
        _ledOff ??= Mat(new Color(0.25f, 0.03f, 0.02f), 0.3f);
        var led = new MeshInstance3D { Mesh = new SphereMesh { Radius = 0.007f, Height = 0.014f, RadialSegments = 8, Rings = 4 }, MaterialOverride = _ledOff, Position = new Vector3(0.042f, 0.03f, 0.085f) };
        root.AddChild(led);
        foreach (var (c, dx) in new[] { (new Color(0.75f, 0.1f, 0.08f), -0.03f), (new Color(0.1f, 0.2f, 0.7f), 0.03f) })
            root.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.003f, BottomRadius = 0.003f, Height = 0.09f, RadialSegments = 6 }, MaterialOverride = Mat(c, 0.5f),
                Position = new Vector3(dx, -0.045f, 0.07f), Rotation = new Vector3(0.5f, 0, dx * 6) });
        // Antenna.
        root.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.0015f, BottomRadius = 0.002f, Height = 0.12f, RadialSegments = 6 }, MaterialOverride = box, Position = new Vector3(0.05f, 0.11f, 0.07f) });
        return new ChargeView { Node = root, Timer = timer, Led = led };
    }

    /// <summary>Countdown, blinking and beeping (every second, then four a second over the last ten).</summary>
    void TickCharges()
    {
        if (_chargeViews.Count == 0) return;
        var now = Clock;
        foreach (var v in _chargeViews.Values)
        {
            var left = Math.Max(0, v.ExplodeAt - now);
            v.Timer.Text = $"{(int)left / 60}:{(int)left % 60:00}";
            var period = left < 10 ? 0.25 : 1.0;
            var on = (now % period) < period * 0.35;
            v.Led.MaterialOverride = on ? _ledOn : _ledOff;
            if (now >= v.NextBeep)
            {
                v.NextBeep = now + period;
                Sfx.PlayAt(this, "beep", v.Node.GlobalPosition, left < 10 ? -4 : -10, 1f, 22);
            }
        }
    }

    /// <summary>The prompt over an armed charge nearby.</summary>
    string? ChargePrompt()
    {
        if (_me is null) return null;
        foreach (var v in _chargeViews.Values)
            if (v.Node.GlobalPosition.DistanceTo(_me.GlobalPosition + Vector3.Up) < 3f)
                return $"C4 armada — {v.Timer.Text}. Afaste-se!";
        return null;
    }

    /// <summary>A C4 blast: fireball, dust and chunks of whatever it was stuck to.</summary>
    void C4Blast(Vector3 pos, int id)
    {
        var normal = _chargeViews.TryGetValue(id, out var v) ? v.Node.GlobalBasis.Z : Vector3.Up;
        if (v is not null) { v.Node.QueueFree(); _chargeViews.Remove(id); }
        Explosion.Spawn(this, pos, 1.25f, 0f);
        Debris(pos, normal, 16, null);
    }

    /// <summary>The wall section caves in: chunks of the wall tumble out and a dust cloud rolls off the hole.</summary>
    public void OnBaseBreach(int baseId, string cell)
    {
        DebugBreachAnims++;
        if (!_baseNodes.TryGetValue(baseId, out var b)) return;
        var parts = cell.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var face) || !int.TryParse(parts[1], out var index)) return;
        var c = BasePrefabs.Cells(b.Spec, face).FirstOrDefault(x => x.Index == index);
        var center = BasePrefabs.CellCenter(b.Spec, b.Pos, b.Yaw, c);
        var outward = BasePrefabs.Frame(b.Pos, b.Yaw).Basis * BasePrefabs.FaceFrame(b.Spec, face).Out;
        var mat = AssetLib.Surface(b.Spec.Wall, b.Spec.WallTile, b.Spec.Tint);
        Debris(center, outward, 26, mat);
        Debris(center, -outward, 14, mat);
        Explosion.MuzzleSmoke(this, center - Vector3.Up * 0.6f, outward, 9f);
        Explosion.MuzzleSmoke(this, center + Vector3.Up * 0.3f, -outward, 7f);
        Sfx.PlayAt(this, "boom", center, 2, 0.55f, 400);
    }

    /// <summary>Chunks thrown off a surface: they fly, tumble, bounce once and fade after a while.</summary>
    void Debris(Vector3 at, Vector3 normal, int count, Material? mat)
    {
        var rng = new RandomNumberGenerator();
        rng.Randomize();
        mat ??= new StandardMaterial3D { AlbedoColor = new Color(0.42f, 0.4f, 0.37f), Roughness = 0.95f };
        var ground = _world?.Height(at.X, at.Z) ?? at.Y - 1.2f;
        for (var i = 0; i < count; i++)
        {
            var size = rng.RandfRange(0.05f, 0.22f);
            var chunk = new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(size, size * rng.RandfRange(0.5f, 1f), size * rng.RandfRange(0.6f, 1.2f)) }, MaterialOverride = mat };
            AddChild(chunk);
            chunk.GlobalPosition = at + new Vector3(rng.RandfRange(-0.4f, 0.4f), rng.RandfRange(-0.6f, 0.6f), rng.RandfRange(-0.4f, 0.4f));
            var vel = (normal * rng.RandfRange(3f, 9f) + new Vector3(rng.RandfRange(-3f, 3f), rng.RandfRange(1f, 5f), rng.RandfRange(-3f, 3f)));
            var spin = new Vector3(rng.RandfRange(-12f, 12f), rng.RandfRange(-12f, 12f), rng.RandfRange(-12f, 12f));
            var floorY = Mathf.Max(ground, at.Y - 1.4f) + size * 0.3f;
            var last = Clock;
            var bounced = false;
            var tween = chunk.CreateTween();
            tween.TweenMethod(Callable.From<float>(_ =>
            {
                if (!IsInstanceValid(chunk)) return;
                var now = Clock;
                var step = (float)Math.Min(now - last, 0.1);   // real time, so slow frames do not leave chunks hanging
                last = now;
                vel += Vector3.Down * 9.8f * step;
                var p = chunk.GlobalPosition + vel * step;
                if (p.Y < floorY)
                {
                    p.Y = floorY;
                    if (!bounced) { vel = new Vector3(vel.X * 0.35f, -vel.Y * 0.25f, vel.Z * 0.35f); bounced = true; }
                    else { vel = Vector3.Zero; spin = Vector3.Zero; }
                }
                chunk.GlobalPosition = p;
                chunk.Rotation += spin * step;
            }), 0f, 1f, 4f);
            tween.TweenInterval(25);
            tween.TweenCallback(Callable.From(chunk.QueueFree));
        }
    }
}
