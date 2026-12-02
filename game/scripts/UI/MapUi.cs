using System;
using System.Threading.Tasks;
using Ashkarrow.World;
using Godot;

namespace Ashkarrow.UI;

/// <summary>
/// Full-screen world map (M): shaded terrain picture generated from the world, place names, the player's position
/// and heading. Mouse wheel zooms around the cursor, dragging pans, Space re-centres on the player.
/// </summary>
public partial class MapUi : Control
{
    const int ImageSize = 2048;
    const float MinZoom = 1, MaxZoom = 12;

    public bool IsOpen => Visible;
    /// <summary>Current position and yaw of the local player (null when there is none).</summary>
    public Func<(Vector3 Pos, float Yaw)?>? Player;

    WorldGen? _world;
    Task<Image>? _build;
    ImageTexture? _texture;
    MapView _view = null!;
    Label _coords = null!;
    float _zoom = 1;
    Vector2 _center;          // world X/Z at the middle of the view
    bool _dragging;

    public override void _Ready()
    {
        Visible = false;
        MouseFilter = MouseFilterEnum.Stop;
        SetAnchorsPreset(LayoutPreset.FullRect, true);
        AddChild(new ColorRect { Color = new Color(0.02f, 0.025f, 0.02f, 0.94f), MouseFilter = MouseFilterEnum.Ignore, AnchorRight = 1, AnchorBottom = 1 });

        var title = Ui.Label("MAPA", 22, Ui.Text);
        title.Position = new Vector2(36, 22);
        AddChild(title);
        var help = Ui.Label("M ou Esc fechar   ·   roda do mouse: zoom   ·   arrastar: mover   ·   Espaço: centralizar em você", 13, Ui.Muted);
        help.SetAnchorsPreset(LayoutPreset.TopRight, true);
        help.HorizontalAlignment = HorizontalAlignment.Right;
        help.OffsetLeft = -900; help.OffsetRight = -36; help.OffsetTop = 28; help.OffsetBottom = 50;
        AddChild(help);
        _coords = Ui.Label("", 13, Ui.Muted);
        _coords.SetAnchorsPreset(LayoutPreset.BottomRight, true);
        _coords.HorizontalAlignment = HorizontalAlignment.Right;
        _coords.OffsetLeft = -500; _coords.OffsetRight = -36; _coords.OffsetTop = -40; _coords.OffsetBottom = -16;
        AddChild(_coords);

        _view = new MapView { Owner_ = this, ClipContents = true, MouseFilter = MouseFilterEnum.Stop };
        _view.SetAnchorsPreset(LayoutPreset.FullRect, true);
        _view.OffsetLeft = 36; _view.OffsetTop = 64; _view.OffsetRight = -36; _view.OffsetBottom = -48;
        AddChild(_view);
    }

    /// <summary>Starts rendering the map picture in the background (call once the world is built).</summary>
    public void Prepare(WorldGen world)
    {
        _world = world;
        _build = Task.Run(() => world.MapImage(ImageSize));
    }

    public bool Ready => _texture is not null;

    public void Open()
    {
        Visible = true;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        CenterOnPlayer();
        _zoom = Mathf.Max(_zoom, 2.5f);
        ClampView();
    }

    public void Close()
    {
        Visible = false;
        _dragging = false;
        Input.MouseMode = Input.MouseModeEnum.Captured;
    }

    public void Toggle() { if (Visible) Close(); else Open(); }

    void CenterOnPlayer()
    {
        if (Player?.Invoke() is { } p) _center = new Vector2(p.Pos.X, p.Pos.Z);
    }

    public override void _Process(double delta)
    {
        if (_texture is null && _build is { IsCompleted: true } b)
        {
            if (!b.IsFaulted) _texture = ImageTexture.CreateFromImage(b.Result);
            else GD.PushError($"map image failed: {b.Exception}");
            _build = null;
        }
        if (!Visible) return;
        if (Player?.Invoke() is { } p)
        {
            var region = _world?.RegionAt(p.Pos);
            _coords.Text = $"{region?.Name ?? "Floresta"}   ·   X {p.Pos.X:0}  Z {p.Pos.Z:0}   ·   zoom {_zoom:0.0}×";
        }
        _view.QueueRedraw();
    }

    // ----------------------------------------------------------------- view maths

    float Scale => Mathf.Min(_view.Size.X, _view.Size.Y) / WorldGen.Size * _zoom;   // pixels per metre

    Vector2 ToScreen(float x, float z) => _view.Size / 2 + (new Vector2(x, z) - _center) * Scale;

    Vector2 ToWorld(Vector2 screen) => _center + (screen - _view.Size / 2) / Scale;

    void ClampView()
    {
        _zoom = Mathf.Clamp(_zoom, MinZoom, MaxZoom);
        var halfView = _view.Size / 2 / Scale;
        const float half = WorldGen.Size / 2f;
        _center.X = halfView.X >= half ? 0 : Mathf.Clamp(_center.X, -half + halfView.X, half - halfView.X);
        _center.Y = halfView.Y >= half ? 0 : Mathf.Clamp(_center.Y, -half + halfView.Y, half - halfView.Y);
    }

    void ZoomAt(Vector2 screen, float factor)
    {
        var anchor = ToWorld(screen);
        _zoom = Mathf.Clamp(_zoom * factor, MinZoom, MaxZoom);
        _center = anchor - (screen - _view.Size / 2) / Scale;
        ClampView();
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (!Visible) return;
        if (e is InputEventKey { Pressed: true, Echo: false, PhysicalKeycode: Key.Space })
        {
            CenterOnPlayer();
            ClampView();
            GetViewport().SetInputAsHandled();
        }
    }

    void ViewInput(InputEvent e)
    {
        switch (e)
        {
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp } wu: ZoomAt(wu.Position, 1.2f); break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown } wd: ZoomAt(wd.Position, 1 / 1.2f); break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } mb: _dragging = mb.Pressed; break;
            case InputEventMouseMotion mm when _dragging:
                _center -= mm.Relative / Scale;
                ClampView();
                break;
        }
    }

    /// <summary>Test hook: zoom level and centre in world metres.</summary>
    public void DebugView(float zoom, Vector2? center = null)
    {
        _zoom = zoom;
        if (center is { } c) _center = c; else CenterOnPlayer();
        ClampView();
    }

    // ----------------------------------------------------------------- drawing

    void DrawMap(Control v)
    {
        var font = ThemeDB.FallbackFont;
        if (_texture is null || _world is null)
        {
            v.DrawString(font, v.Size / 2 - new Vector2(120, 0), "Gerando mapa…", HorizontalAlignment.Center, 240, 18, Ui.Muted);
            return;
        }
        const float half = WorldGen.Size / 2f;
        var tl = ToScreen(-half, -half);
        var br = ToScreen(half, half);
        v.DrawTextureRect(_texture, new Rect2(tl, br - tl), false);
        v.DrawRect(new Rect2(tl, br - tl), new Color(0, 0, 0, 0.6f), false, 2);

        // Grid every 500 m.
        var grid = new Color(1, 1, 1, 0.07f);
        for (var g = -2000; g <= 2000; g += 500)
        {
            v.DrawLine(ToScreen(g, -half), ToScreen(g, half), grid, 1);
            v.DrawLine(ToScreen(-half, g), ToScreen(half, g), grid, 1);
        }

        // Building labels once zoomed in.
        if (_zoom >= 4)
            foreach (var (text, pos, _) in _world.Landmarks)
            {
                var p = ToScreen(pos.X, pos.Z);
                if (!new Rect2(Vector2.Zero, v.Size).Grow(40).HasPoint(p)) continue;
                v.DrawCircle(p, 3, new Color(0.95f, 0.88f, 0.6f));
                Text(v, font, p + new Vector2(0, -7), text, 11, new Color(0.95f, 0.9f, 0.75f));
            }

        // Place names: cities big, towns medium, everything else small.
        foreach (var r in _world.Regions)
        {
            var town = Array.Find(WorldGen.Towns, t => t.Name == r.Name);
            var size = town is null ? 13 : town.City ? 22 : 18;
            var p = ToScreen(r.Center.X, r.Center.Z);
            if (town is null) p += new Vector2(0, -r.Radius * Scale - 6);
            var color = r.DangerTier >= 4 ? new Color(1f, 0.62f, 0.5f) : Colors.White;
            Text(v, font, p, r.Name, size, color);
            if (town is not null) Text(v, font, p + new Vector2(0, size * 0.95f), town.City ? "cidade" : "vila", 11, new Color(1, 1, 1, 0.7f));
        }

        // Player arrow.
        if (Player?.Invoke() is { } me)
        {
            var p = ToScreen(me.Pos.X, me.Pos.Z);
            var pulse = 9 + 4 * (float)Math.Sin(Time.GetTicksMsec() / 250.0);
            v.DrawArc(p, pulse, 0, Mathf.Tau, 32, new Color(Ui.Accent, 0.6f), 2);
            var rot = -me.Yaw;
            Vector2 R(float x, float y) => p + new Vector2(x, y).Rotated(rot);
            var arrow = new[] { R(0, -12), R(8, 9), R(0, 4), R(-8, 9) };
            v.DrawColoredPolygon(arrow, Ui.Accent);
            v.DrawPolyline([.. arrow, arrow[0]], new Color(0, 0, 0, 0.8f), 1.5f, true);
        }

        // North marker and scale bar.
        Text(v, font, new Vector2(v.Size.X - 34, 30), "N", 18, Colors.White);
        v.DrawLine(new Vector2(v.Size.X - 34, 34), new Vector2(v.Size.X - 34, 56), Colors.White, 2);
        var meters = _zoom >= 6 ? 100 : _zoom >= 2.5f ? 250 : 500;
        var bar = meters * Scale;
        var b0 = new Vector2(20, v.Size.Y - 20);
        v.DrawRect(new Rect2(b0 - new Vector2(4, 22), new Vector2(bar + 54, 30)), new Color(0, 0, 0, 0.45f));
        v.DrawLine(b0, b0 + new Vector2(bar, 0), Colors.White, 3);
        v.DrawLine(b0 - new Vector2(0, 5), b0 + new Vector2(0, 2), Colors.White, 2);
        v.DrawLine(b0 + new Vector2(bar, -5), b0 + new Vector2(bar, 2), Colors.White, 2);
        v.DrawString(font, b0 + new Vector2(bar + 6, 5), $"{meters} m", HorizontalAlignment.Left, -1, 12, Colors.White);
    }

    static void Text(Control v, Font font, Vector2 center, string text, int size, Color color)
    {
        var w = font.GetStringSize(text, HorizontalAlignment.Left, -1, size).X;
        var at = center - new Vector2(w / 2, -size * 0.35f);
        v.DrawStringOutline(font, at, text, HorizontalAlignment.Left, -1, size, 4, new Color(0, 0, 0, 0.85f));
        v.DrawString(font, at, text, HorizontalAlignment.Left, -1, size, color);
    }

    partial class MapView : Control
    {
        public MapUi Owner_ = null!;
        public override void _Draw() => Owner_.DrawMap(this);
        public override void _GuiInput(InputEvent e) => Owner_.ViewInput(e);
    }
}
