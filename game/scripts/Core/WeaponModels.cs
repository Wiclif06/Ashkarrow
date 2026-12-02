using Godot;

namespace Ashkarrow.Core;

/// <summary>Meshes for held weapons, shared by the first-person view model and the third-person hand attachment.</summary>
public static class WeaponModels
{
    const string P = "res://assets/ph/models/";

    public record Look(Mesh Mesh, Vector3 FirstPersonRotation, float FirstPersonScale, Vector3 HandRotation, Vector3 HandOffset, float HandScale);

    public static Look? For(string weaponId)
    {
        if (string.IsNullOrEmpty(weaponId) || weaponId == "fists") return null;
        if (ItemRules.Weapons.TryGetValue(weaponId, out var w) && w.Mode == FireMode.Melee)
        {
            var knife = AssetLib.Model($"{P}fish_knife/fish_knife.gltf") ?? new BoxMesh { Size = new Vector3(0.03f, 0.03f, 0.25f) };
            return new Look(knife, new Vector3(0, 90, -20), 1.4f, new Vector3(0, 0, 90), new Vector3(0, 0.08f, 0.02f), 1.3f);
        }
        var gun = AssetLib.Model($"{P}service_pistol/service_pistol.gltf", "_b", "magazine", "bullet") ?? new BoxMesh { Size = new Vector3(0.05f, 0.12f, 0.22f) };
        var big = !weaponId.StartsWith("pistol");   // long guns reuse the pistol scan, enlarged, until their own art exists
        return new Look(gun, new Vector3(0, 90, 0), big ? 1.7f : 1.15f, new Vector3(0, 0, 90), new Vector3(0, 0.07f, 0.03f), big ? 1.6f : 1.1f);
    }

    /// <summary>Which inventory weapon a number key draws: 1 = long gun, 2 = pistol, 3 = melee.</summary>
    public static bool InSlot(string weaponId, int slot)
    {
        if (!ItemRules.Weapons.TryGetValue(weaponId, out var w)) return false;
        return slot switch
        {
            1 => w.Mode != FireMode.Melee && !weaponId.StartsWith("pistol"),
            2 => weaponId.StartsWith("pistol"),
            3 => w.Mode == FireMode.Melee,
            _ => false,
        };
    }
}
