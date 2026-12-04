using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.World;

/// <summary>
/// What an item looks like lying on the floor: the photo-scanned model that best matches it
/// (pistol, knife, ammo box, first-aid kit, jerrycan, tyre...) or folded fabric for clothing.
/// </summary>
public static class GroundItems
{
    static string P(string m) => $"res://assets/ph/models/{m}/{m}.gltf";

    public static Node3D Build(string defId, string seed)
    {
        var root = new Node3D { Name = "GroundItem" };
        var spin = (Mathf.Abs(seed.GetHashCode()) % 628) / 100f;
        root.Rotation = new Vector3(0, spin, 0);

        // Weapons: the same model as in the hands, lying on its side.
        if (ItemRules.Weapons.ContainsKey(defId) && WeaponModels.For(defId) is { } look)
        {
            var w = new MeshInstance3D
            {
                Mesh = look.Mesh, Scale = Vector3.One * (look.TwoHanded ? 1f : look.HandScale * 0.9f), RotationDegrees = new Vector3(90, 0, 0),
                VisibilityRangeEnd = 70, VisibilityRangeEndMargin = 8, VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self,
            };
            var wb = w.Transform * look.Mesh.GetAabb();
            w.Position = new Vector3(-wb.GetCenter().X, -wb.Position.Y + 0.005f, -wb.GetCenter().Z);
            root.AddChild(w);
            return root;
        }

        // Purpose-built model for the item (fishing rod, tin, bottle, backpack, tools, clothing...).
        if (Props.Item(defId) is { } prop)
        {
            foreach (var n in prop.FindChildren("*", "MeshInstance3D", true, false))
                if (n is MeshInstance3D m)
                {
                    m.VisibilityRangeEnd = 60; m.VisibilityRangeEndMargin = 6;
                    m.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self;
                    m.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                }
            root.AddChild(prop);
            return root;
        }

        var (path, hide, scale, tilt) = defId switch
        {
            var d when d.StartsWith("ammo_") => (P("ammo_box"), [], 1f, Vector3.Zero),
            var d when d.StartsWith("med_") => (P("medical_box"), [], 0.75f, Vector3.Zero),
            var d when d.StartsWith("food_") || d.StartsWith("drink_") => (P("cardboard_box_01"), [], 0.38f, Vector3.Zero),
            "veh_fuelcan" => (P("metal_jerrycan"), [], 1f, Vector3.Zero),
            "veh_tire" => (P("old_tyre"), [], 0.9f, Vector3.Zero),
            var d when d.StartsWith("veh_") || d.StartsWith("tool_") => (P("metal_tool_chest"), [], 0.6f, Vector3.Zero),
            var d when d.StartsWith("mat_") => (P("wooden_crate_02"), [], 0.5f, Vector3.Zero),
            var d when d.StartsWith("exp_") || d.StartsWith("rare_") => (P("old_military_crate"), new[] { "_b" }, 0.45f, Vector3.Zero),
            var d when d.StartsWith("cloth_") || d.StartsWith("mil_") => ("", [], 1f, Vector3.Zero),
            _ => (P("cardboard_box_01"), [], 0.45f, Vector3.Zero),
        };

        Mesh? mesh = path == "" ? null : AssetLib.Model(path, hide);
        var mi = new MeshInstance3D { VisibilityRangeEnd = 70, VisibilityRangeEndMargin = 8, VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self };
        if (mesh is not null)
        {
            mi.Mesh = mesh;
            mi.Scale = Vector3.One * scale;
            mi.RotationDegrees = tilt;
            // Rest on the floor: lift by the bottom of the (rotated, scaled) bounds.
            var box = mi.Transform * mesh.GetAabb();
            mi.Position = new Vector3(0, -box.Position.Y + 0.005f, 0);
        }
        else Fabric(mi, defId);
        root.AddChild(mi);
        return root;
    }

    /// <summary>Folded clothing / soft gear: a soft-edged slab tinted per item.</summary>
    static void Fabric(MeshInstance3D mi, string defId)
    {
        var size = defId switch
        {
            "mil_backpack" => new Vector3(0.42f, 0.22f, 0.32f),
            "mil_helmet" => new Vector3(0.26f, 0.16f, 0.3f),
            "mil_vest_l3" => new Vector3(0.45f, 0.08f, 0.38f),
            "cloth_boots" or "cloth_sneakers" => new Vector3(0.3f, 0.12f, 0.22f),
            "cloth_beanie" or "cloth_cap" or "cloth_gloves" => new Vector3(0.2f, 0.05f, 0.18f),
            _ => new Vector3(0.38f, 0.07f, 0.3f),
        };
        var color = ClothColor(defId);
        mi.Mesh = defId == "mil_helmet"
            ? new SphereMesh { Radius = 0.15f, Height = 0.16f, IsHemisphere = true }
            : new BoxMesh { Size = size };
        mi.MaterialOverride = new StandardMaterial3D { AlbedoColor = color, Roughness = 0.95f };
        mi.Position = new Vector3(0, defId == "mil_helmet" ? 0 : size.Y / 2, 0);
    }

    /// <summary>Main colour of a clothing item (ground model, inventory icon).</summary>
    public static Color ClothColor(string defId)
    {
        var military = defId.StartsWith("mil_");
        return defId switch
        {
            "cloth_jeans" => new Color(0.2f, 0.27f, 0.4f),
            "cloth_raincoat" => new Color(0.75f, 0.6f, 0.12f),
            "cloth_flannel" => new Color(0.55f, 0.16f, 0.13f),
            "cloth_jacket_leather" or "cloth_boots" => new Color(0.22f, 0.14f, 0.09f),
            "cloth_parka" => new Color(0.3f, 0.34f, 0.24f),
            "cloth_hoodie" => new Color(0.32f, 0.33f, 0.35f),
            "cloth_tshirt" or "cloth_sneakers" => new Color(0.82f, 0.82f, 0.78f),
            "bag_waist" => new Color(0.12f, 0.12f, 0.13f),
            "bag_school" or "bag_hiking" or "bag_expedition" => Props.BagLook(defId).Body,
            _ => military ? new Color(0.3f, 0.32f, 0.22f) : new Color(0.45f, 0.4f, 0.33f),
        };
    }
}
