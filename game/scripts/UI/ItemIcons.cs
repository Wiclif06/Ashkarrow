using System;
using System.Collections.Generic;
using Ashkarrow.Core;
using Ashkarrow.World;
using Godot;

namespace Ashkarrow.UI;

/// <summary>
/// Inventory pictures: each item's 3D model rendered once in an off-screen studio and cached.
/// Clothing gets a drawn silhouette in the item's colour instead (see <see cref="ItemIcon"/>).
/// </summary>
public partial class ItemIcons : SubViewport
{
    static ItemIcons? _instance;
    static readonly Dictionary<string, Texture2D> Cache = new();
    static readonly Dictionary<string, List<Action<Texture2D>>> Waiting = new();
    readonly Queue<string> _queue = new();
    Node3D _stage = null!;
    Camera3D _camera = null!;
    string? _current;
    int _frames;

    public static bool IsClothing(string defId) => ItemRules.Clothing.ContainsKey(defId);

    public static void Request(Node from, string defId, Action<Texture2D> done)
    {
        if (Cache.TryGetValue(defId, out var cached)) { done(cached); return; }
        if (_instance is null || !IsInstanceValid(_instance))
        {
            _instance = new ItemIcons();
            from.GetTree().Root.AddChild(_instance);
        }
        if (!Waiting.TryGetValue(defId, out var list))
        {
            Waiting[defId] = list = [];
            _instance._queue.Enqueue(defId);
        }
        list.Add(done);
    }

    public override void _Ready()
    {
        Size = new Vector2I(192, 192);
        OwnWorld3D = true;
        TransparentBg = true;
        Msaa3D = Msaa.Msaa4X;
        RenderTargetUpdateMode = UpdateMode.Always;
        AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.ClearColor, AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color(0.75f, 0.75f, 0.78f), AmbientLightEnergy = 0.55f, TonemapMode = Godot.Environment.ToneMapper.Filmic,
            },
        });
        AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-50, 35, 0), LightEnergy = 1.6f });
        AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-20, -140, 0), LightEnergy = 0.5f, LightColor = new Color(0.8f, 0.85f, 1f) });
        _stage = new Node3D();
        AddChild(_stage);
        _camera = new Camera3D { Projection = Camera3D.ProjectionType.Orthogonal, Current = true, Near = 0.01f, Far = 20 };
        AddChild(_camera);
    }

    public override void _Process(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("ItemIcons.I");
        if (_current is null)
        {
            if (_queue.Count == 0) return;
            _current = _queue.Dequeue();
            // "veh:<type>" asks for a vehicle (staff panel); anything else is an item definition.
            var model = _current.StartsWith("veh:") && Ashkarrow.Net.VehicleSpecs.All.ContainsKey(_current[4..])
                ? Ashkarrow.Net.Vehicle.Preview(_current[4..])
                : GroundItems.Build(_current, "icon");
            model.Rotation = Vector3.Zero;
            _stage.AddChild(model);
            Frame(model, ItemRules.Weapons.ContainsKey(_current), _current.StartsWith("veh:"));
            _frames = 3;   // let the meshes upload and render before reading back
            return;
        }
        if (--_frames > 0) return;
        var tex = ImageTexture.CreateFromImage(GetTexture().GetImage());
        Cache[_current] = tex;
        if (Waiting.Remove(_current, out var list))
            foreach (var done in list) done(tex);
        foreach (var c in _stage.GetChildren()) c.QueueFree();
        _current = null;
    }

    void Frame(Node3D model, bool weapon, bool vehicle)
    {
        var box = new Aabb();
        var first = true;
        foreach (var n in model.FindChildren("*", "MeshInstance3D", true, false))
        {
            if (n is not MeshInstance3D { Mesh: not null } mi) continue;
            var b = mi.GlobalTransform * mi.Mesh.GetAabb();
            box = first ? b : box.Merge(b);
            first = false;
        }
        var center = box.GetCenter();
        // Weapons from the side (how a gun is recognised), vehicles three-quarter front, the rest from above.
        var dir = (weapon ? new Vector3(0.05f, 0.22f, 1f) : vehicle ? new Vector3(0.9f, 0.45f, 1f) : new Vector3(0.55f, 0.75f, 1f)).Normalized();
        _camera.Position = center + dir * 5;
        _camera.LookAt(center, Vector3.Up);
        _camera.Size = Mathf.Max(weapon ? Mathf.Max(Mathf.Max(box.Size.X, box.Size.Y), box.Size.Z) * 0.72f : box.Size.Length() * (vehicle ? 0.62f : 0.92f), 0.05f);
    }
}

/// <summary>An item picture: rendered model, or a drawn silhouette for clothing.</summary>
public partial class ItemIcon : Control
{
    string _def = "";
    Texture2D? _tex;

    public string Definition
    {
        get => _def;
        set
        {
            _def = value;
            _tex = null;
            if (!ItemIcons.IsClothing(value) && value != "" && IsInsideTree())
                ItemIcons.Request(this, value, t => { if (IsInstanceValid(this) && _def == value) { _tex = t; QueueRedraw(); } });
            QueueRedraw();
        }
    }

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        if (_def != "") Definition = _def;
    }

    public override void _Draw()
    {
        if (_def == "") return;
        var s = Mathf.Min(Size.X, Size.Y);
        var o = (Size - new Vector2(s, s)) / 2;
        if (_tex is not null) { DrawTextureRect(_tex, new Rect2(o, new Vector2(s, s)), false); return; }
        if (!ItemRules.Clothing.TryGetValue(_def, out var cloth)) return;
        var c = GroundItems.ClothColor(_def).Lightened(0.08f);
        Vector2 P(float x, float y) => o + new Vector2(x, y) * s;
        Vector2[] shape = cloth.Slot switch
        {
            "Torso" => [P(.3f, .18f), P(.42f, .14f), P(.5f, .2f), P(.58f, .14f), P(.7f, .18f), P(.9f, .38f), P(.8f, .48f), P(.72f, .4f), P(.72f, .86f), P(.28f, .86f), P(.28f, .4f), P(.2f, .48f), P(.1f, .38f)],
            "Legs" => [P(.3f, .12f), P(.7f, .12f), P(.74f, .88f), P(.56f, .88f), P(.5f, .4f), P(.44f, .88f), P(.26f, .88f)],
            "Feet" => [P(.22f, .2f), P(.46f, .2f), P(.48f, .58f), P(.8f, .66f), P(.84f, .8f), P(.2f, .8f)],
            "Head" => _def == "cloth_cap"
                ? [P(.22f, .62f), P(.26f, .42f), P(.4f, .3f), P(.6f, .3f), P(.74f, .42f), P(.76f, .58f), P(.92f, .64f), P(.92f, .7f), P(.22f, .7f)]
                : [P(.2f, .7f), P(.22f, .5f), P(.32f, .34f), P(.5f, .27f), P(.68f, .34f), P(.78f, .5f), P(.8f, .7f)],
            "Hands" => [P(.3f, .85f), P(.3f, .45f), P(.22f, .3f), P(.3f, .26f), P(.38f, .38f), P(.38f, .2f), P(.46f, .18f), P(.5f, .32f), P(.54f, .16f), P(.62f, .18f), P(.62f, .34f), P(.7f, .26f), P(.76f, .32f), P(.68f, .6f), P(.66f, .85f)],
            "Vest" => [P(.28f, .14f), P(.4f, .14f), P(.44f, .3f), P(.56f, .3f), P(.6f, .14f), P(.72f, .14f), P(.8f, .3f), P(.78f, .86f), P(.22f, .86f), P(.2f, .3f)],
            _ => [P(.28f, .24f), P(.72f, .24f), P(.78f, .34f), P(.78f, .86f), P(.22f, .86f), P(.22f, .34f)],
        };
        DrawColoredPolygon(shape, c);
        var outline = new Vector2[shape.Length + 1];
        shape.CopyTo(outline, 0);
        outline[^1] = shape[0];
        DrawPolyline(outline, c.Darkened(0.45f), Mathf.Max(1.5f, s * 0.02f), true);
        if (cloth.Slot == "Back")   // backpack flap and pocket
        {
            DrawRect(new Rect2(P(.3f, .4f), new Vector2(.4f, .14f) * s), c.Darkened(0.25f));
            DrawRect(new Rect2(P(.34f, .62f), new Vector2(.32f, .18f) * s), c.Darkened(0.15f));
        }
        if (_def == "cloth_flannel")   // tartan hint
            for (var i = 1; i < 4; i++)
            {
                DrawLine(P(.28f, .4f + i * .11f), P(.72f, .4f + i * .11f), c.Darkened(0.35f), 2);
                DrawLine(P(.28f + i * .11f, .4f), P(.28f + i * .11f, .86f), c.Darkened(0.35f), 2);
            }
    }
}
