using System;
using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.UI;

/// <summary>Graphics options (quality preset, render scale with FSR 2, V-Sync, FPS cap, FPS counter). Changes apply immediately.</summary>
public partial class GraphicsPanel : PanelContainer
{
    public Action? OnClose;

    OptionButton _preset = null!, _fps = null!;
    HSlider _scale = null!;
    Label _scaleLabel = null!, _hint = null!;
    CheckBox _vsync = null!, _showFps = null!;
    bool _syncing;

    public override void _Ready()
    {
        Graphics.Load();
        CustomMinimumSize = new Vector2(460, 0);
        var v = new VBoxContainer();
        v.AddThemeConstantOverride("separation", 10);
        AddChild(v);
        v.AddChild(Ui.Label("GRÁFICOS", 20, Ui.Text));
        v.AddChild(new HSeparator());

        v.AddChild(Ui.Label("QUALIDADE", 11, Ui.Muted));
        _preset = new OptionButton { CustomMinimumSize = new Vector2(0, 34), FocusMode = FocusModeEnum.None };
        foreach (var n in Graphics.PresetNames) _preset.AddItem(n);
        _preset.ItemSelected += i => Change(() => Graphics.Set(preset: (Quality)(int)i));
        v.AddChild(_preset);

        var scaleRow = new HBoxContainer();
        scaleRow.AddChild(Ui.Label("RESOLUÇÃO 3D (FSR 2)", 11, Ui.Muted));
        _scaleLabel = Ui.Label("", 11, Ui.Text, HorizontalAlignment.Right);
        _scaleLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scaleRow.AddChild(_scaleLabel);
        v.AddChild(scaleRow);
        _scale = new HSlider { MinValue = 50, MaxValue = 100, Step = 5, CustomMinimumSize = new Vector2(0, 24), FocusMode = FocusModeEnum.None };
        _scale.DragEnded += _ => Change(() => Graphics.Set(renderScale: (float)_scale.Value / 100f));
        _scale.ValueChanged += val => _scaleLabel.Text = val >= 100 ? "100% (nativa)" : $"{val:0}% + FSR 2";
        v.AddChild(_scale);

        v.AddChild(Ui.Label("LIMITE DE FPS", 11, Ui.Muted));
        _fps = new OptionButton { CustomMinimumSize = new Vector2(0, 34), FocusMode = FocusModeEnum.None };
        foreach (var f in Graphics.FpsCaps) _fps.AddItem(f == 0 ? "Sem limite" : $"{f} FPS");
        _fps.ItemSelected += i => Change(() => Graphics.Set(maxFps: Graphics.FpsCaps[i]));
        v.AddChild(_fps);

        _vsync = new CheckBox { Text = "V-Sync (sem cortes na imagem)", FocusMode = FocusModeEnum.None };
        _vsync.Toggled += on => Change(() => Graphics.Set(vsync: on));
        v.AddChild(_vsync);
        _showFps = new CheckBox { Text = "Mostrar FPS (F3)", FocusMode = FocusModeEnum.None };
        _showFps.Toggled += on => Change(() => Graphics.Set(showFps: on));
        // FPS readout removed from the game (the checkbox is kept off-screen for the saved setting).

        _hint = Ui.Label("", 12, Ui.Muted);
        _hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        v.AddChild(_hint);
        var close = Ui.Button("VOLTAR", () => OnClose?.Invoke(), 140);
        close.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        v.AddChild(close);

        Graphics.Changed += Sync;
        Sync();
    }

    public override void _ExitTree() => Graphics.Changed -= Sync;

    void Change(Action a)
    {
        if (!_syncing) a();
    }

    void Sync()
    {
        _syncing = true;
        _preset.Selected = (int)Graphics.Preset;
        _scale.Value = Mathf.Round(Graphics.RenderScale * 100);
        _scaleLabel.Text = _scale.Value >= 100 ? "100% (nativa)" : $"{_scale.Value:0}% + FSR 2";
        _fps.Selected = Math.Max(0, Array.IndexOf(Graphics.FpsCaps, Graphics.MaxFps));
        _vsync.ButtonPressed = Graphics.VSync;
        _showFps.ButtonPressed = Graphics.ShowFps;
        _hint.Text = Graphics.Preset switch
        {
            Quality.Low => "Baixo: sombras curtas, sem neblina volumétrica nem oclusão de ambiente, grama só perto. Para PCs fracos.",
            Quality.Medium => "Médio: sombras médias, oclusão de ambiente, sem neblina volumétrica.",
            Quality.High => "Alto: sombras em 4 camadas, neblina volumétrica, reflexos em tela.",
            Quality.Ultra => "Ultra: sombras longas e suaves, iluminação indireta (SSIL), mais grama. Exige placa de vídeo forte.",
            _ => "Ultra realista: luz indireta e oclusão de ambiente na qualidade máxima, sombras que endurecem no contato e suavizam com a distância, máxima distância de visão e grama densa. Para placas de vídeo topo de linha.",
        } + "  Se travar, reduza a resolução 3D para 75% — o FSR 2 mantém a imagem nítida.";
        _syncing = false;
    }
}

/// <summary>Top-right FPS / frame time readout, shown when enabled in the graphics options (F3 toggles it).</summary>
public partial class FpsCounter : Label
{
    double _next;

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.TopRight, true);
        OffsetLeft = -260; OffsetRight = -16; OffsetTop = 10; OffsetBottom = 34;
        HorizontalAlignment = HorizontalAlignment.Right;
        AddThemeFontSizeOverride("font_size", 13);
        AddThemeColorOverride("font_color", Ui.Olive);
        AddThemeColorOverride("font_outline_color", Colors.Black);
        AddThemeConstantOverride("outline_size", 4);
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public override void _Process(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("GraphicsPanel.I");
        Visible = Graphics.ShowFps;
        if (!Visible || Time.GetTicksMsec() < _next) return;
        _next = Time.GetTicksMsec() + 500;
        var fps = Engine.GetFramesPerSecond();
        Text = $"{fps:0} FPS · {1000.0 / Math.Max(fps, 1):0.0} ms · {Graphics.PresetNames[(int)Graphics.Preset]} {Graphics.RenderScale * 100:0}%";
    }
}
