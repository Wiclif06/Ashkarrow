using Godot;

namespace Ashkarrow.World;

/// <summary>
/// The sea surface height, the same sum of waves as shaders/ocean.gdshader (wave()), so a swimmer rides the swell
/// and the camera knows when it has gone under.
/// </summary>
public static class Waves
{
    static float Fract(float x) => x - Mathf.Floor(x);

    static float Hash(float px, float py)
    {
        float x = Fract(px * 0.1031f), y = Fract(py * 0.1031f), z = Fract(px * 0.1031f);
        var d = x * (y + 33.33f) + y * (z + 33.33f) + z * (x + 33.33f);
        x += d; y += d; z += d;
        return Fract((x + y) * z);
    }

    static float Noise(float px, float py)
    {
        float ix = Mathf.Floor(px), iy = Mathf.Floor(py);
        float fx = px - ix, fy = py - iy;
        fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
        var a = Mathf.Lerp(Hash(ix, iy), Hash(ix + 1, iy), fx);
        var b = Mathf.Lerp(Hash(ix, iy + 1), Hash(ix + 1, iy + 1), fx);
        return Mathf.Lerp(a, b, fy);
    }

    /// <summary>The shader's TIME (seconds since start, rolling over every hour).</summary>
    public static float Now => (float)(Time.GetTicksMsec() / 1000.0 % 3600.0);

    /// <summary>Height of the water surface above the water level at (x, z).</summary>
    public static float Height(float x, float z, float t)
    {
        float ax = x * x, az = z * z;
        var e = Mathf.Pow(ax * ax + az * az, 0.25f);
        var sea = Mathf.SmoothStep(WorldGen.CoastR - 450f, WorldGen.CoastR + 40f, e);
        var g = new Vector2(Mathf.Sign(x) * ax * Mathf.Abs(x), Mathf.Sign(z) * az * Mathf.Abs(z));
        var toShore = -(g + new Vector2(1e-6f, 1e-6f)).Normalized();
        var along = x * toShore.X + z * toShore.Y;
        var h = 0f;
        h += sea * 0.45f * Mathf.Sin(along * 0.09f - t * 0.9f + Noise(x * 0.004f, z * 0.004f) * 6f);
        h += sea * 0.22f * Mathf.Sin(along * 0.17f - t * 1.3f + Noise(x * 0.01f + 3f, z * 0.01f + 3f) * 4f);
        h += (0.05f + 0.12f * sea) * Mathf.Sin(x * 0.31f + z * 0.12f - t * 1.9f);
        h += (0.04f + 0.10f * sea) * Mathf.Sin(-x * 0.17f + z * 0.36f - t * 2.3f);
        h += (0.03f + 0.06f * sea) * Mathf.Sin(x * 0.52f - z * 0.41f - t * 3.1f);
        return h;
    }

    public static float Surface(Vector3 p) => WorldGen.WaterLevel + Height(p.X, p.Z, Now);
}
