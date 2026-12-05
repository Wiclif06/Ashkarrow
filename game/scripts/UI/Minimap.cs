using System;
using System.Collections.Generic;
using Godot;

namespace Ashkarrow.UI;

/// <summary>
/// Round minimap in the top-left corner: the satellite map around you, turning with your heading (up is where you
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
        var want = Mathf.Lerp(160f, 420f, Mathf.Clamp(Speed / 25f, 0, 1));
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
        // Rim and shadow.
        DrawCircle(c + new Vector2(0, 2), R + 5, new Color(0, 0, 0, 0.35f));
        DrawCircle(c, R + 3, new Color(0.08f, 0.085f, 0.08f, 0.9f));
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
        // Soft inner vignette and range rings.
        DrawArc(c, R - 1, 0, Mathf.Tau, 72, new Color(0, 0, 0, 0.45f), 3, true);
        DrawArc(c, R * 0.5f, 0, Mathf.Tau, 48, new Color(1, 1, 1, 0.12f), 1, true);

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

        // North on the rim.
        var north = c + new Vector2(0, -1).Rotated(_yaw) * (R + 0.5f);
        DrawCircle(north, 9, new Color(0.08f, 0.085f, 0.08f, 0.95f));
        DrawString(font, north + new Vector2(-6, 5), "N", HorizontalAlignment.Center, 12, 12, Ui.Accent);

        // You: an arrow pointing up.
        var arrow = new[] { c + new Vector2(0, -10), c + new Vector2(7, 8), c + new Vector2(0, 4), c + new Vector2(-7, 8) };
        DrawColoredPolygon(arrow, Ui.Accent);
        DrawPolyline([.. arrow, arrow[0]], new Color(0, 0, 0, 0.85f), 1.5f, true);

        // Place name and scale under the dial.
        var place = Place?.Invoke() ?? "";
        DrawStringOutline(font, new Vector2(0, R * 2 + 26), place, HorizontalAlignment.Center, R * 2 + 8, 13, 4, new Color(0, 0, 0, 0.6f));
        DrawString(font, new Vector2(0, R * 2 + 26), place, HorizontalAlignment.Center, R * 2 + 8, 13, new Color(1, 1, 1, 0.9f));
        var m = _range > 300 ? 200 : 100;
        var bar = m * scale;
        var b0 = new Vector2(c.X - bar / 2, R * 2 + 36);
        DrawLine(b0, b0 + new Vector2(bar, 0), new Color(1, 1, 1, 0.7f), 2);
        DrawString(font, b0 + new Vector2(bar + 5, 4), $"{m} m", HorizontalAlignment.Left, -1, 10, new Color(1, 1, 1, 0.6f));
    }
}
