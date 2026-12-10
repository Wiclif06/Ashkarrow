using Godot;

namespace Ashkarrow.World;

/// <summary>The displaced sea patch: follows the camera in whole grid steps (so the waves do not swim with it)
/// and tells the far ocean plane where to leave its hole.</summary>
public partial class OceanPatch : MeshInstance3D
{
    public const float Radius = 300f;
    const float Step = 4f;
    readonly ShaderMaterial _far, _near;
    readonly float _level;

    public OceanPatch() : this(new ShaderMaterial(), new ShaderMaterial(), 0) { }

    public OceanPatch(ShaderMaterial far, ShaderMaterial near, float level)
    {
        _far = far; _near = near; _level = level;
        _far.SetShaderParameter("patch_r", Radius);
        _near.SetShaderParameter("patch_r", Radius);
    }

    public override void _Process(double delta)
    {
        var t = Waves.Now;
        _far.SetShaderParameter("wave_time", t);
        _near.SetShaderParameter("wave_time", t);
        if (GetViewport().GetCamera3D() is not { } cam) return;
        var c = cam.GlobalPosition;
        var at = new Vector3(Mathf.Round(c.X / Step) * Step, _level, Mathf.Round(c.Z / Step) * Step);
        // High above the sea (aircraft, the map) the flat plane alone is enough.
        // (The clock above runs every frame; only the patch's position is held back below.)
        var show = c.Y - _level < 400;
        if (Visible == show && GlobalPosition == at) return;
        Visible = show;
        GlobalPosition = at;
        var center = show ? at : new Vector3(1e7f, 0, 1e7f);
        _far.SetShaderParameter("patch_center", center);
        _near.SetShaderParameter("patch_center", center);
    }
}
