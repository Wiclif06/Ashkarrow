using Godot;

namespace Ashkarrow.UI;

/// <summary>
/// Full-screen loading screen shown from the moment you press play until the world is built and streamed in:
/// a photo of the world drifting slowly behind a dark cinematic grade, the logo, a rotating survival tip, the current
/// step and a progress bar. The progress creeps forward on its own while the main thread is busy so it never looks frozen.
/// </summary>
public partial class LoadingScreen : Control
{
    static readonly string[] Tips =
    [
        "Beba água sempre que puder: a sede mata mais rápido que a fome.",
        "Infectados ouvem tiros de longe. Prefira a faca ou um silenciador quando estiver sozinho.",
        "Marque um destino no mapa (M) com o botão direito para seguir a luz.",
        "Deitado (segure Ctrl) você fica quase invisível no capim alto.",
        "Roupas quentes seguram a temperatura à noite e na chuva. Frio e chuva dão febre.",
        "Sangrando? Use um curativo antes que a vida acabe.",
        "O mercado negro fica na zona segura: lá ninguém pode atirar.",
        "Botijões e bombas de combustível explodem com tiros. Fique longe deles num tiroteio.",
        "Carros são manuais: pise na embreagem (Shift esquerdo) e troque a marcha com Q e E.",
        "Gire a chave (G) para ligar o motor antes de sair dirigindo.",
        "Miras e empunhaduras se acoplam pelo inventário: clique no acessório e escolha a arma.",
        "Tiro na cabeça mata na hora. Um capacete pode salvar sua vida.",
    ];

    /// <summary>The world photo used behind the menu and the loading screen (captured by the "fundo" autotest).</summary>
    public const string BackdropPath = "res://assets/ui/backdrop.jpg";

    public static Texture2D? Backdrop()
    {
        if (!FileAccess.FileExists(BackdropPath) && !ResourceLoader.Exists(BackdropPath)) return null;
        if (ResourceLoader.Exists(BackdropPath)) return GD.Load<Texture2D>(BackdropPath);
        var img = Image.LoadFromFile(BackdropPath);
        return img is null ? null : ImageTexture.CreateFromImage(img);
    }

    /// <summary>Darkening overlays: a left-to-right shade and a vignette, shared with the menu.</summary>
    public static TextureRect Shade(Color dark, float left, float mid, float right, bool vertical = false)
    {
        var t = new TextureRect
        {
            Texture = new GradientTexture2D
            {
                Gradient = new Gradient { Offsets = [0f, 0.5f, 1f], Colors = [new Color(dark, left), new Color(dark, mid), new Color(dark, right)] },
                FillFrom = vertical ? new Vector2(0.5f, 0) : new Vector2(0, 0.5f), FillTo = vertical ? new Vector2(0.5f, 1) : new Vector2(1, 0.5f),
                Width = vertical ? 4 : 256, Height = vertical ? 256 : 4,
            },
            StretchMode = TextureRect.StretchModeEnum.Scale, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = MouseFilterEnum.Ignore,
        };
        t.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        return t;
    }

    public static TextureRect Vignette(float strength)
    {
        var t = new TextureRect
        {
            Texture = new GradientTexture2D
            {
                Gradient = new Gradient { Offsets = [0.45f, 1f], Colors = [new Color(0, 0, 0, 0), new Color(0, 0, 0, strength)] },
                Fill = GradientTexture2D.FillEnum.Radial, FillFrom = new Vector2(0.5f, 0.5f), FillTo = new Vector2(1.05f, 0.5f), Width = 256, Height = 256,
            },
            StretchMode = TextureRect.StretchModeEnum.Scale, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = MouseFilterEnum.Ignore,
        };
        t.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        return t;
    }

    Label _step = null!, _tip = null!, _pct = null!;
    ColorRect _fill = null!, _glint = null!;
    Control _track = null!, _photoHolder = null!;
    TextureRect? _photo;
    float _progress, _target;
    double _tipTimer, _t;
    int _tipIndex;
    bool _closing;

    public override void _Ready()
    {
        // keep_offsets=false would preserve the zero-size rect: anchors AND offsets must both follow the preset.
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        var bg = new ColorRect { Color = new Color(0.03f, 0.033f, 0.03f) };
        bg.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(bg);

        _photoHolder = new Control { ClipContents = true, MouseFilter = MouseFilterEnum.Ignore };
        _photoHolder.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_photoHolder);
        if (Backdrop() is { } tex)
        {
            _photo = new TextureRect { Texture = tex, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered, MouseFilter = MouseFilterEnum.Ignore };
            _photo.Modulate = new Color(0.78f, 0.78f, 0.76f);
            _photoHolder.AddChild(_photo);
        }
        AddChild(Shade(new Color(0.02f, 0.022f, 0.02f), 0.92f, 0.55f, 0.15f));
        AddChild(Shade(new Color(0.01f, 0.01f, 0.01f), 0.0f, 0.15f, 0.9f, vertical: true));
        AddChild(Vignette(0.7f));

        // Logo block, left third, vertically centred.
        var col = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center, MouseFilter = MouseFilterEnum.Ignore };
        col.SetAnchorsAndOffsetsPreset(LayoutPreset.LeftWide);
        col.OffsetLeft = 110; col.OffsetRight = 900; col.OffsetBottom = -120;
        col.AddThemeConstantOverride("separation", 10);
        AddChild(col);
        var title = Ui.Label("A S H K A R R O W", 58, new Color(0.94f, 0.93f, 0.90f));
        title.AddThemeConstantOverride("outline_size", 0);
        title.AddThemeColorOverride("font_shadow_color", new Color(0, 0, 0, 0.6f));
        title.AddThemeConstantOverride("shadow_offset_y", 3);
        col.AddChild(title);
        var tag = new HBoxContainer();
        tag.AddThemeConstantOverride("separation", 12);
        tag.AddChild(new ColorRect { Color = Ui.Accent, CustomMinimumSize = new Vector2(34, 2), SizeFlagsVertical = SizeFlags.ShrinkCenter });
        tag.AddChild(Ui.Label("SOBREVIVA  ·  CONSTRUA  ·  RESISTA", 13, Ui.Accent));
        col.AddChild(tag);

        // Tip card and progress, along the bottom.
        var bottom = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        bottom.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomWide);
        bottom.OffsetTop = -190; bottom.OffsetBottom = -56; bottom.OffsetLeft = 110; bottom.OffsetRight = -110;
        bottom.AddThemeConstantOverride("separation", 10);
        AddChild(bottom);
        bottom.AddChild(Ui.Label("DICA DE SOBREVIVÊNCIA", 11, new Color(1, 1, 1, 0.45f)));
        _tip = Ui.Label(Tips[0], 18, new Color(0.88f, 0.87f, 0.82f));
        _tip.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _tip.CustomMinimumSize = new Vector2(0, 50);
        bottom.AddChild(_tip);
        var row = new HBoxContainer();
        bottom.AddChild(row);
        _step = Ui.Label("Preparando…", 13, new Color(1, 1, 1, 0.7f));
        _step.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(_step);
        _pct = Ui.Label("0%", 13, Ui.Accent, HorizontalAlignment.Right);
        row.AddChild(_pct);
        _track = new ColorRect { Color = new Color(1, 1, 1, 0.1f), CustomMinimumSize = new Vector2(0, 4) };
        bottom.AddChild(_track);
        _fill = new ColorRect { Color = Ui.Accent, Size = new Vector2(0, 4) };
        _track.AddChild(_fill);
        _glint = new ColorRect { Color = new Color(1, 0.85f, 0.6f, 0.55f), Size = new Vector2(60, 4) };
        _fill.ClipContents = true;
        _fill.AddChild(_glint);

        _tipIndex = (int)(GD.Randi() % (uint)Tips.Length);
        _tip.Text = Tips[_tipIndex];
    }

    /// <summary>Show a step and move the bar towards <paramref name="progress"/> (0..1).</summary>
    public void SetStep(string text, float progress)
    {
        if (_step is null) return;
        _step.Text = text;
        _target = Mathf.Max(_target, Mathf.Clamp(progress, 0, 1));
    }

    /// <summary>Fill the bar and fade out, then free the node.</summary>
    public void Finish()
    {
        if (_closing) return;
        _closing = true;
        _target = 1;
        SetStep("Pronto", 1);
        var tw = CreateTween();
        tw.TweenInterval(0.35);
        tw.TweenProperty(this, "modulate:a", 0.0, 0.8);
        tw.TweenCallback(Callable.From(QueueFree));
    }

    public override void _Process(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("LoadingScreen.I");
        var dt = (float)delta;
        _t += delta;
        // Slow push-in on the photo (Ken Burns), so the screen feels alive.
        if (_photo is not null)
        {
            var s = _photoHolder.Size;
            var zoom = 1.04f + 0.05f * Mathf.Sin((float)_t * 0.05f);
            _photo.Size = s * zoom;
            _photo.Position = -(s * (zoom - 1)) * new Vector2(0.5f + 0.3f * Mathf.Sin((float)_t * 0.04f), 0.5f);
        }
        // Creep a little past the last reported step so long synchronous work still shows movement.
        var creep = Mathf.Min(_target + 0.08f, 0.97f);
        _progress = Mathf.MoveToward(_progress, _closing ? 1 : Mathf.Max(_target, Mathf.Lerp(_progress, creep, dt * 0.25f)), dt * 1.2f);
        _fill.Size = new Vector2(_track.Size.X * _progress, 4);
        _glint.Position = new Vector2(Mathf.PosMod((float)_t * 260f, Mathf.Max(_fill.Size.X + 60, 1)) - 60, 0);
        _pct.Text = $"{Mathf.RoundToInt(_progress * 100)}%";
        _tipTimer += delta;
        if (_tipTimer > 7)
        {
            _tipTimer = 0;
            _tipIndex = (_tipIndex + 1) % Tips.Length;
            _tip.Text = Tips[_tipIndex];
        }
    }
}
