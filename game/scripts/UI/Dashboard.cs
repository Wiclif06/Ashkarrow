using Godot;

namespace Ashkarrow.UI;

/// <summary>What the instrument cluster shows (filled by the client from the vehicle being driven).</summary>
public record struct DashState(
    string Kind, float Kmh, float Rpm, float Redline, string Gear, bool Manual, bool Running, float Crank,
    float Clutch, bool Handbrake, float Damage, float Altitude, float Rotor, float Fuel = 1, float FuelL = 0);

/// <summary>
/// Instrument cluster in the bottom-right corner while driving: a tachometer with the red zone, the gear in its
/// centre, a digital speedometer, warning lamps (engine, clutch, handbrake, damage) and the controls you need.
/// The helicopter shows the rotor speed and the height instead of revs and gear.
/// </summary>
public partial class Dashboard : Control
{
    DashState _s;
    float _needle;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsAndOffsetsPreset(LayoutPreset.BottomRight);
        OffsetLeft = -430; OffsetTop = -252; OffsetRight = -26; OffsetBottom = -22;
        Visible = false;
    }

    public void Set(DashState s)
    {
        _s = s;
        if (!Visible) Visible = true;
        QueueRedraw();
    }

    public void Clear() { if (Visible) Visible = false; }

    public override void _Process(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("Dashboard.I");
        if (!Visible) return;
        var target = _s.Kind == "heli" ? _s.Rotor : Mathf.Clamp(_s.Rpm / 7000f, 0, 1.02f);
        _needle = Mathf.Lerp(_needle, target, 1 - Mathf.Exp(-(float)delta * 14));
        QueueRedraw();
    }

    static readonly Color Face = new(0.03f, 0.035f, 0.035f, 0.72f);
    static readonly Color Tick = new(0.9f, 0.9f, 0.86f, 0.85f);
    static readonly Color Red = new(0.9f, 0.18f, 0.12f);
    static readonly Color Amber = new(0.95f, 0.62f, 0.12f);
    static readonly Color Green = new(0.35f, 0.85f, 0.4f);
    static readonly Color Off = new(1, 1, 1, 0.13f);

    public override void _Draw()
    {
        var font = GetThemeDefaultFont();
        var heli = _s.Kind == "heli";
        // Backing plate.
        DrawStyleBox(new StyleBoxFlat
        {
            BgColor = new Color(0.02f, 0.022f, 0.022f, 0.55f), CornerRadiusTopLeft = 18, CornerRadiusTopRight = 18, CornerRadiusBottomLeft = 18, CornerRadiusBottomRight = 18,
            ShadowColor = new Color(0, 0, 0, 0.25f), ShadowSize = 10,
        }, new Rect2(Vector2.Zero, Size));

        // Tachometer (or rotor gauge): 240° sweep from bottom-left to bottom-right.
        var c = new Vector2(104, 104);
        const float r = 84;
        const float a0 = Mathf.Pi * 0.75f, sweep = Mathf.Pi * 1.5f;
        DrawCircle(c, r + 6, Face);
        DrawArc(c, r, a0, a0 + sweep, 64, new Color(1, 1, 1, 0.18f), 2, true);
        if (!heli)
        {
            var redFrom = _s.Redline / 7000f;
            DrawArc(c, r - 5, a0 + sweep * redFrom, a0 + sweep, 24, Red, 8, true);
            for (var k = 0; k <= 70; k += 5)
            {
                var a = a0 + sweep * k / 70f;
                var dir = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                var major = k % 10 == 0;
                DrawLine(c + dir * (r - (major ? 14 : 8)), c + dir * (r - 1), major ? Tick : new Color(Tick, 0.5f), major ? 2.5f : 1.5f, true);
                if (major) DrawString(font, c + dir * (r - 28) + new Vector2(-6, 6), (k / 10).ToString(), HorizontalAlignment.Center, 12, 14, Tick);
            }
            DrawString(font, c + new Vector2(-40, 44), "x1000 rpm", HorizontalAlignment.Center, 80, 10, new Color(1, 1, 1, 0.45f));
        }
        else
        {
            DrawArc(c, r - 5, a0 + sweep * 0.9f, a0 + sweep, 12, Green, 8, true);
            for (var k = 0; k <= 10; k++)
            {
                var a = a0 + sweep * k / 10f;
                var dir = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                DrawLine(c + dir * (r - (k % 5 == 0 ? 14 : 8)), c + dir * (r - 1), Tick, 2, true);
            }
            DrawString(font, c + new Vector2(-40, 44), "rotor %", HorizontalAlignment.Center, 80, 10, new Color(1, 1, 1, 0.45f));
        }
        // Needle.
        var na = a0 + sweep * Mathf.Clamp(_needle, 0, 1.02f);
        var nd = new Vector2(Mathf.Cos(na), Mathf.Sin(na));
        DrawLine(c - nd * 12, c + nd * (r - 6), new Color(1f, 0.4f, 0.2f), 3.5f, true);
        DrawCircle(c, 7, new Color(0.15f, 0.15f, 0.15f));
        // Gear (or height) in the middle.
        var mid = heli ? $"{_s.Altitude:0}" : _s.Gear;
        var gearColor = _s.Gear == "R" ? Amber : _s.Gear == "N" ? new Color(0.6f, 0.9f, 0.6f) : Colors.White;
        DrawString(font, c + new Vector2(-40, -18), mid, HorizontalAlignment.Center, 80, heli ? 26 : 38, heli ? Colors.White : gearColor);
        if (heli) DrawString(font, c + new Vector2(-40, 0), "m altura", HorizontalAlignment.Center, 80, 10, new Color(1, 1, 1, 0.5f));
        else if (!_s.Manual) DrawString(font, c + new Vector2(-40, 2), "AUTO", HorizontalAlignment.Center, 80, 10, new Color(1, 1, 1, 0.45f));

        // Digital speed.
        var x0 = 218f;
        DrawString(font, new Vector2(x0, 92), $"{Mathf.RoundToInt(_s.Kmh):000}", HorizontalAlignment.Left, 170, 64, Colors.White);
        DrawString(font, new Vector2(x0 + 4, 114), "km/h", HorizontalAlignment.Left, 80, 14, new Color(1, 1, 1, 0.55f));

        // Lamps.
        var lamps = new (string Label, Color On, bool Lit)[]
        {
            (heli ? "TURBINA" : "MOTOR", _s.Running ? Green : Red, true),
            ("EMBREAGEM", Amber, _s.Clutch > 0.5f),
            ("FREIO", Red, _s.Handbrake),
            ("AVARIA", _s.Damage >= 1 ? Red : Amber, _s.Damage >= 0.5f),
            ("RESERVA", _s.Fuel <= 0.01f ? Red : Amber, _s.Fuel < 0.12f),
        };
        var ly = 140f;
        var lx = x0;
        foreach (var (label, on, lit) in lamps)
        {
            if (!_s.Manual && label == "EMBREAGEM") continue;
            if (heli && label is "EMBREAGEM" or "FREIO") continue;
            var w = label.Length * 7.2f + 18;
            if (lx + w > Size.X - 10) { lx = x0; ly += 22; }
            DrawCircle(new Vector2(lx + 5, ly - 4), 4, lit ? on : Off);
            DrawString(font, new Vector2(lx + 13, ly), label, HorizontalAlignment.Left, -1, 11, lit ? new Color(1, 1, 1, 0.9f) : new Color(1, 1, 1, 0.3f));
            lx += w;
        }

        // Fuel gauge: a bar from E to F with the litres left.
        {
            var fy = ly + 22; var fx = x0; const float fw = 150;
            DrawString(font, new Vector2(fx, fy), "E", HorizontalAlignment.Left, -1, 11, new Color(1, 1, 1, 0.6f));
            DrawRect(new Rect2(fx + 12, fy - 9, fw, 8), new Color(1, 1, 1, 0.12f));
            var fc = _s.Fuel < 0.12f ? (_s.Fuel <= 0.01f ? Red : Amber) : new Color(0.85f, 0.85f, 0.82f);
            DrawRect(new Rect2(fx + 12, fy - 9, fw * Mathf.Clamp(_s.Fuel, 0, 1), 8), fc);
            DrawString(font, new Vector2(fx + fw + 16, fy), $"F  {_s.FuelL:0} L", HorizontalAlignment.Left, -1, 11, new Color(1, 1, 1, 0.6f));
        }

        // Controls line under the gauges.
        var hint = heli
            ? (_s.Running ? "Espaço sobe · Ctrl desce · W/S inclina · A/D gira · G turbina · V câmera · F sai" : "[G] ligar a turbina · F sai")
            : !_s.Running
                ? (_s.Crank > 0.05f ? "Girando a chave…" : _s.Manual ? "[G] segure para dar a partida (em N ou com a embreagem)" : "[G] segure para dar a partida")
                : _s.Manual ? "Shift embreagem · Q/E marcha · W acelera · S freia · Espaço freio de mão · V câmera"
                : "W acelera · S freia · Espaço freio de mão · G desliga · V câmera";
        DrawString(font, new Vector2(16, Size.Y - 12), hint, HorizontalAlignment.Left, Size.X - 24, 11, new Color(1, 1, 1, 0.62f));
    }
}
