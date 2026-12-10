using System;
using System.Collections.Generic;
using Godot;

namespace Ashkarrow.UI;

/// <summary>
/// Round minimap in the top-left corner: a clean, flat-coloured map around you (roads, buildings, water, woods), turning with your heading (up is where you
/// look), a north tick on the rim, the waypoints (clamped to the rim when far), the nearest place name and the
/// distance scale. Zooms out with speed so a car sees further ahead.
/// </summary>
public partial class Minimap : Control
{
    /// <summary>The map texture, the world size it covers (metres) and the player (position, yaw).</summary>
    public Func<Texture2D?>? Texture;
    public float WorldSize = 5000;
    public Func<(Vector3 Pos, float Yaw)?>? Player;
    public Func<Vector2?>? Marker;
    public Func<IReadOnlyList<Vector2>>? Pinned;
    public Func<string>? Place;
    /// <summary>Named places (towns, farms, landmarks) shown as labels when in range.</summary>
    public Func<IEnumerable<(string Name, Vector2 Pos, bool Big)>>? Places;
    public float Speed;
    float _range = 160, _yaw;

    const float R = 96;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsAndOffsetsPreset(LayoutPreset.TopLeft);
        OffsetLeft = 24; OffsetTop = 20; OffsetRight = 24 + R * 2 + 8; OffsetBottom = 20 + R * 2 + 40;
    }

    public override void _Process(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("Minimap.I");
        var want = Mathf.Lerp(190f, 460f, Mathf.Clamp(Speed / 25f, 0, 1));
        _range = Mathf.Lerp(_range, want, 1 - Mathf.Exp(-(float)delta * 1.5f));
        if (Player?.Invoke() is { } p) _yaw = Mathf.LerpAngle(_yaw, p.Yaw, 1 - Mathf.Exp(-(float)delta * 12));
        QueueRedraw();
    }

    public override void _Draw()
    {
        var tex = Texture?.Invoke();
        if (Player?.Invoke() is not { } me) return;
        var c = new Vector2(R + 4, R + 4);
        var font = GetThemeDefaultFont();
        // Soft drop shadow and a thin dark bezel.
        DrawCircle(c + new Vector2(0, 3), R + 6, new Color(0, 0, 0, 0.25f));
        DrawCircle(c, R + 4, new Color(0.06f, 0.065f, 0.06f, 0.92f));
        var pos = new Vector2(me.Pos.X, me.Pos.Z);
        var scale = R / _range;   // pixels per metre
        // Screen up = the way you face. Facing yaw: forward is (-sin, -cos) in X/Z.
        Vector2 WorldToScreen(Vector2 w)
        {
            var d = (w - pos) * scale;
            return c + d.Rotated(_yaw);
        }
        Vector2 ScreenToWorld(Vector2 sp) => pos + (sp - c).Rotated(-_yaw) / scale;
        if (tex is not null)
        {
            const int seg = 72;
            var pts = new Vector2[seg];
            var uvs = new Vector2[seg];
            var cols = new Color[seg];
            for (var i = 0; i < seg; i++)
            {
                var a = Mathf.Tau * i / seg;
                var sp = c + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * R;
                pts[i] = sp;
                var w = ScreenToWorld(sp);
                uvs[i] = new Vector2((w.X + WorldSize / 2) / WorldSize, (w.Y + WorldSize / 2) / WorldSize);
                cols[i] = Colors.White;
            }
            DrawPolygon(pts, cols, uvs, tex);
        }
        else DrawCircle(c, R, new Color(0.2f, 0.25f, 0.18f));
        // Inner shade at the edge and a fine light rim.
        DrawArc(c, R - 2, 0, Mathf.Tau, 96, new Color(0, 0, 0, 0.22f), 4, true);
        DrawArc(c, R + 1.5f, 0, Mathf.Tau, 96, new Color(1, 1, 1, 0.55f), 1.5f, true);
        // Place names in range (kept upright, faded near the rim).
        var here = Place?.Invoke() ?? "";
        if (Places?.Invoke() is { } places)
            foreach (var (name, wp, big) in places)
            {
                if (name == here) continue;   // already written under the dial
                var sp = WorldToScreen(wp);
                var dl = (sp - c).Length();
                if (dl > R - 14) continue;
                var size = big ? 12 : 10;
                var alpha = 1 - Mathf.SmoothStep(R * 0.6f, R - 14, dl);
                var w = font.GetStringSize(name, HorizontalAlignment.Left, -1, size).X;
                var at = sp + new Vector2(-w / 2, 4);
                DrawStringOutline(font, at, name, HorizontalAlignment.Left, -1, size, 4, new Color(1, 1, 1, 0.75f * alpha));
                DrawString(font, at, name, HorizontalAlignment.Left, -1, size, new Color(0.16f, 0.17f, 0.15f, alpha));
            }

        // Waypoints: inside, or clamped to the rim with a smaller dot.
        void Pin(Vector2 w, Color col)
        {
            var sp = WorldToScreen(w);
            var d = sp - c;
            var edge = d.Length() > R - 8;
            if (edge) sp = c + d.Normalized() * (R - 6);
            DrawCircle(sp, edge ? 4 : 5.5f, new Color(0, 0, 0, 0.6f));
            DrawCircle(sp, edge ? 3 : 4.5f, col);
        }
        if (Pinned?.Invoke() is { } pins) foreach (var p in pins) Pin(p, MapUi.PinnedColor);
        if (Marker?.Invoke() is { } mk) Pin(mk, MapUi.TempColor);

        // Cardinal points on the bezel (N highlighted).
        foreach (var (label, dir) in new[] { ("N", new Vector2(0, -1)), ("L", new Vector2(1, 0)), ("S", new Vector2(0, 1)), ("O", new Vector2(-1, 0)) })
        {
            var at = c + dir.Rotated(_yaw) * (R + 1);
            var isN = label == "N";
            DrawCircle(at, isN ? 9 : 7, new Color(0.06f, 0.065f, 0.06f, 0.95f));
            DrawString(font, at + new Vector2(-6, isN ? 4.5f : 4), label, HorizontalAlignment.Center, 12, isN ? 12 : 9, isN ? Ui.Accent : new Color(1, 1, 1, 0.7f));
        }

        // You: a white arrow with a dark outline and a faint view cone.
        DrawColoredPolygon([c, c + new Vector2(-30, -52), c + new Vector2(30, -52)], new Color(1, 1, 1, 0.08f));
        var arrow = new[] { c + new Vector2(0, -9), c + new Vector2(6.5f, 7), c + new Vector2(0, 3.5f), c + new Vector2(-6.5f, 7) };
        DrawCircle(c, 10, new Color(0, 0, 0, 0.18f));
        DrawColoredPolygon(arrow, Colors.White);
        DrawPolyline([.. arrow, arrow[0]], new Color(0.1f, 0.1f, 0.1f, 0.9f), 1.5f, true);

        // Place name and scale under the dial.
        var place = Place?.Invoke() ?? "";
        DrawStringOutline(font, new Vector2(0, R * 2 + 26), place, HorizontalAlignment.Center, R * 2 + 8, 13, 4, new Color(0, 0, 0, 0.6f));
        DrawString(font, new Vector2(0, R * 2 + 26), place, HorizontalAlignment.Center, R * 2 + 8, 13, new Color(1, 1, 1, 0.9f));
        var m = _range > 300 ? 200 : 100;
        var bar = m * scale;
        var b0 = new Vector2(c.X - bar / 2, R * 2 + 36);
        DrawLine(b0, b0 + new Vector2(bar, 0), new Color(1, 1, 1, 0.7f), 2);
        DrawLine(b0 + new Vector2(0, -3), b0 + new Vector2(0, 3), new Color(1, 1, 1, 0.7f), 1.5f);
        DrawLine(b0 + new Vector2(bar, -3), b0 + new Vector2(bar, 3), new Color(1, 1, 1, 0.7f), 1.5f);
        DrawString(font, b0 + new Vector2(bar + 5, 4), $"{m} m", HorizontalAlignment.Left, -1, 10, new Color(1, 1, 1, 0.6f));
    }
}
