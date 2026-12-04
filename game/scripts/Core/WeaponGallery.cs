using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Godot;

namespace Ashkarrow.Core;

/// <summary>
/// Debug/test view (autotest mode "galeria"): every weapon model laid out on a grid, lit like a product shot, with its
/// name and axes, photographed from the side and from above. Used to check orientation, scale and grip placement.
/// </summary>
public static class WeaponGallery
{
    public static async Task Run(Node host, string dir, IReadOnlyList<(string Name, Mesh Mesh)> items, string prefix, Action<string> log, int cols = 6, int views = 3)
    {
        var root = new Node3D();
        host.AddChild(root);
        var env = new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(0.62f, 0.64f, 0.66f),
                AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = new Color(0.8f, 0.8f, 0.82f), AmbientLightEnergy = 0.7f,
                TonemapMode = Godot.Environment.ToneMapper.Filmic,
            },
        };
        root.AddChild(env);
        var sun = new DirectionalLight3D { LightEnergy = 1.6f, ShadowEnabled = false };
        root.AddChild(sun);
        sun.RotationDegrees = new Vector3(-40, 30, 0);
        var fill = new DirectionalLight3D { LightEnergy = 0.5f };
        root.AddChild(fill);
        fill.RotationDegrees = new Vector3(-20, 200, 0);

        var cell = cols == 6 ? 1.4f : 1.0f;
        var rows = (items.Count + cols - 1) / cols;
        for (var i = 0; i < items.Count; i++)
        {
            var (name, mesh) = items[i];
            var at = new Vector3((i % cols) * cell, -(i / cols) * cell, 0);
            var mi = new MeshInstance3D { Mesh = mesh };
            root.AddChild(mi);
            mi.Position = at;
            var box = mesh.GetAabb();
            log($"{name}: aabb pos {box.Position} size {box.Size}");
            var label = new Label3D { Text = $"{name}\n{box.Size.X:0.00}×{box.Size.Y:0.00}×{box.Size.Z:0.00}", FontSize = 40, PixelSize = 0.0022f, Modulate = Colors.Black, OutlineSize = 0 };
            root.AddChild(label);
            label.Position = at + new Vector3(0, -cell * 0.36f, 0.3f);
            foreach (var (axis, color) in new[] { (Vector3.Right, Colors.Red), (Vector3.Up, Colors.Green), (Vector3.Back, Colors.Blue) })
            {
                var stick = new MeshInstance3D
                {
                    Mesh = new BoxMesh { Size = (axis * 0.12f).Abs() + Vector3.One * 0.006f },
                    MaterialOverride = new StandardMaterial3D { AlbedoColor = color, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, NoDepthTest = true },
                };
                root.AddChild(stick);
                stick.Position = at + axis * 0.06f;
            }
        }
        var cam = new Camera3D { Projection = Camera3D.ProjectionType.Orthogonal, Size = Mathf.Max(rows * cell, cols * cell * 9 / 16f) + 0.2f, Far = 50 };
        root.AddChild(cam);
        var centre = new Vector3((cols - 1) * cell / 2, -(rows - 1) * cell / 2, 0);
        foreach (var (view, offset) in new[] { ("lado", new Vector3(0, 0, 10)), ("cima", new Vector3(0, 10, 0.001f)), ("frente", new Vector3(10, 0, 0)) }[..views])
        {
            if (view == "cima")
            {
                // From above each row overlaps the next, so lay the models flat: rotate the whole grid instead.
                cam.Position = centre + new Vector3(0, 0, 10);
                foreach (var n in root.GetChildren()) if (n is MeshInstance3D m && m.Mesh is not BoxMesh) m.RotationDegrees = new Vector3(90, 0, 0);
            }
            else if (view == "frente")
            {
                cam.Position = centre + new Vector3(0, 0, 10);
                foreach (var n in root.GetChildren()) if (n is MeshInstance3D m && m.Mesh is not BoxMesh) m.RotationDegrees = new Vector3(0, -90, 0);
            }
            else cam.Position = centre + offset;
            cam.LookAt(centre);
            cam.MakeCurrent();
            await host.ToSignal(host.GetTree().CreateTimer(1.0), SceneTreeTimer.SignalName.Timeout);
            host.GetViewport().GetTexture().GetImage().SavePng(Path.Combine(dir, $"{prefix}_{view}.png"));
            log($"screenshot {prefix}_{view}.png");
        }
        root.QueueFree();
    }
}
