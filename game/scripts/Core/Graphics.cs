using System;
using Godot;

namespace Ashkarrow.Core;

/// <summary>Realistic = "Ultra realista": Ultra plus high-quality indirect light (SSIL) and ambient occlusion, soft
/// contact-hardening sun shadows, the longest shadow and draw distances and the densest grass.</summary>
public enum Quality { Low, Medium, High, Ultra, Realistic }

/// <summary>
/// Player graphics options (saved in user://graphics.cfg): a quality preset, 3D render scale with AMD FSR 2 upscaling,
/// V-Sync and an FPS cap. Every system that renders reads from here and re-applies on <see cref="Changed"/>.
/// </summary>
public static class Graphics
{
    const string File = "user://graphics.cfg";

    public static Quality Preset { get; private set; } = Quality.High;
    /// <summary>Fraction of the window resolution the 3D scene is rendered at (FSR 2 upscales the rest).</summary>
    public static float RenderScale { get; private set; } = 1f;
    public static bool VSync { get; private set; } = true;
    public static int MaxFps { get; private set; }
    public static bool ShowFps { get; private set; }

    public static event Action? Changed;

    public static readonly string[] PresetNames = ["Baixo", "Médio", "Alto", "Ultra", "Ultra realista"];
    public static readonly int[] FpsCaps = [0, 30, 60, 90, 120, 144];

    // ---- what each preset means
    public static int GrassRadius => Preset switch { Quality.Low => 1, Quality.Medium => 2, Quality.High => 3, Quality.Ultra => 4, _ => 5 };
    public static int GrassPerCell => Preset switch { Quality.Low => 70, Quality.Medium => 110, Quality.High => 150, Quality.Ultra => 190, _ => 230 };
    public static float ShadowDistance => Preset switch { Quality.Low => 45, Quality.Medium => 80, Quality.High => 120, Quality.Ultra => 170, _ => 240 };
    public static float DrawDistanceScale => Preset switch { Quality.Low => 0.65f, Quality.Medium => 0.85f, Quality.High => 1f, Quality.Ultra => 1.3f, _ => 1.6f };
    public static bool Volumetric => Preset >= Quality.High;
    public static bool Ssao => Preset >= Quality.Medium;
    public static bool Ssil => Preset >= Quality.Ultra;
    public static bool Ssr => Preset >= Quality.High;
    public static bool Glow => Preset >= Quality.Medium;

    static bool _loaded;

    public static void Load()
    {
        if (_loaded) return;
        _loaded = true;
        var cfg = new ConfigFile();
        // Autotests can pick a preset without touching the player's saved choice: ASH_QUALITY=0..4.
        if (int.TryParse(OS.GetEnvironment("ASH_QUALITY"), out var forced)) { Preset = (Quality)Math.Clamp(forced, 0, 4); return; }
        if (cfg.Load(File) != Error.Ok) return;
        Preset = (Quality)Math.Clamp((int)cfg.GetValue("graphics", "preset", (int)Quality.High), 0, 4);
        RenderScale = Math.Clamp((float)cfg.GetValue("graphics", "render_scale", 1f), 0.5f, 1f);
        VSync = (bool)cfg.GetValue("graphics", "vsync", true);
        MaxFps = (int)cfg.GetValue("graphics", "max_fps", 0);
        ShowFps = (bool)cfg.GetValue("graphics", "show_fps", false);
    }

    public static void Set(Quality? preset = null, float? renderScale = null, bool? vsync = null, int? maxFps = null, bool? showFps = null)
    {
        Load();
        if (preset is { } p) Preset = p;
        if (renderScale is { } s) RenderScale = Math.Clamp(s, 0.5f, 1f);
        if (vsync is { } v) VSync = v;
        if (maxFps is { } m) MaxFps = Math.Max(0, m);
        if (showFps is { } f) ShowFps = f;
        var cfg = new ConfigFile();
        cfg.SetValue("graphics", "preset", (int)Preset);
        cfg.SetValue("graphics", "render_scale", RenderScale);
        cfg.SetValue("graphics", "vsync", VSync);
        cfg.SetValue("graphics", "max_fps", MaxFps);
        cfg.SetValue("graphics", "show_fps", ShowFps);
        cfg.Save(File);
        Changed?.Invoke();
    }

    /// <summary>Window/viewport level options: resolution scale, anti-aliasing, LOD aggressiveness, shadow maps, frame pacing.</summary>
    public static void ApplyViewport(Viewport vp)
    {
        Load();
        var upscale = RenderScale < 0.99f;
        // Temporal anti-aliasing is what removes the "pixelated" look: grass blades, leaves, fences and power lines
        // stop crawling and stair-stepping. High/Ultra run FSR 2 even at 100 % scale (its native-AA mode, with
        // sharpening so the image stays crisp); Medium uses the engine's cheaper TAA; Low keeps FXAA.
        var temporal = upscale || Preset >= Quality.High;
        vp.Scaling3DMode = temporal ? Viewport.Scaling3DModeEnum.Fsr2 : Viewport.Scaling3DModeEnum.Bilinear;
        vp.Scaling3DScale = RenderScale;
        vp.FsrSharpness = upscale ? 0.25f : 0.4f;   // lower = sharper (0..2)
        vp.Msaa3D = Viewport.Msaa.Disabled;         // FSR 2 resolves edges itself; MSAA would only cost frames
        vp.ScreenSpaceAA = Preset == Quality.Low && !temporal ? Viewport.ScreenSpaceAAEnum.Fxaa : Viewport.ScreenSpaceAAEnum.Disabled;
        vp.UseTaa = !temporal && Preset == Quality.Medium;
        vp.UseDebanding = Preset >= Quality.High;
        vp.MeshLodThreshold = Preset switch { Quality.Low => 4f, Quality.Medium => 2f, Quality.High => 1f, Quality.Ultra => 0.75f, _ => 0.5f };
        vp.AnisotropicFilteringLevel = Preset >= Quality.High ? Viewport.AnisotropicFiltering.Anisotropy16X : Viewport.AnisotropicFiltering.Anisotropy4X;
        vp.PositionalShadowAtlasSize = Preset >= Quality.High ? 4096 : 2048;

        RenderingServer.DirectionalShadowAtlasSetSize(Preset switch { Quality.Low => 2048, Quality.Medium => 2048, Quality.High => 4096, _ => 8192 }, true);
        RenderingServer.DirectionalSoftShadowFilterSetQuality(Preset switch
        {
            Quality.Low => RenderingServer.ShadowQuality.Hard, Quality.Medium => RenderingServer.ShadowQuality.SoftVeryLow,
            Quality.High => RenderingServer.ShadowQuality.SoftLow, Quality.Ultra => RenderingServer.ShadowQuality.SoftMedium,
            _ => RenderingServer.ShadowQuality.SoftHigh,
        });
        RenderingServer.EnvironmentSetSsaoQuality(Preset >= Quality.Realistic ? RenderingServer.EnvironmentSsaoQuality.Ultra : Preset >= Quality.Ultra ? RenderingServer.EnvironmentSsaoQuality.High : RenderingServer.EnvironmentSsaoQuality.Medium,
            true, 0.5f, 2, 50, 300);
        if (Preset >= Quality.Realistic)
            RenderingServer.EnvironmentSetSsilQuality(RenderingServer.EnvironmentSsilQuality.High, true, 0.5f, 4, 50, 300);
        var fog = Preset >= Quality.Realistic ? 160 : Preset >= Quality.Ultra ? 128 : 64;
        RenderingServer.EnvironmentSetVolumetricFogVolumeSize(fog, Preset >= Quality.Realistic ? 128 : fog);
        RenderingServer.EnvironmentSetVolumetricFogFilterActive(true);

        DisplayServer.WindowSetVsyncMode(VSync ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled);
        Engine.MaxFps = MaxFps;
    }
}
