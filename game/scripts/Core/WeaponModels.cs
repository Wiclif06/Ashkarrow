using System.Collections.Generic;
using Godot;

namespace Ashkarrow.Core;

/// <summary>
/// Meshes for held weapons, shared by the first-person view model, the third-person hand attachment, the ground
/// model and the inventory icon. Pistols and knives are photo-scanned (Poly Haven); long guns and the axe are built
/// from parts at real size. Every model has its grip at the origin, the barrel along +X and the top along +Y.
/// </summary>
public static class WeaponModels
{
    const string P = "res://assets/ph/models/";

    /// <param name="AdsOffset">View-model position while aiming down the sights (camera space).</param>
    /// <param name="ViewOffset">View-model position at the hip (camera space).</param>
    public record Look(Mesh Mesh, Vector3 FirstPersonRotation, float FirstPersonScale, Vector3 HandRotation, Vector3 HandOffset, float HandScale,
        Vector3 ViewOffset, Vector3 AdsOffset, bool TwoHanded, float Length)
    {
        /// <summary>Where the hand closes, relative to the model origin in first-person metres (forward, up, right).
        /// Zero for guns (the grip is at the origin); blades move the hand down onto the handle.</summary>
        public Vector3 GripShift { get; init; }
    }

    static readonly Dictionary<string, Look?> Cache = new();

    public static Look? For(string weaponId)
    {
        if (string.IsNullOrEmpty(weaponId) || weaponId == "fists") return null;
        if (Cache.TryGetValue(weaponId, out var cached)) return cached;
        return Cache[weaponId] = Build(weaponId);
    }

    static readonly Vector3 HipPistol = new(0.17f, -0.17f, -0.36f);
    static readonly Vector3 HipRifle = new(0.15f, -0.17f, -0.24f);

    static Look? Build(string id)
    {
        var fpRot = new Vector3(0, 90, 0);
        var handRot = new Vector3(0, 0, 90);
        if (id is "melee_knife" or "melee_machete")
        {
            var knife = AssetLib.Model($"{P}fish_knife/fish_knife.gltf") ?? new BoxMesh { Size = new Vector3(0.03f, 0.03f, 0.25f) };
            var big = id == "melee_machete" ? 1.9f : 1.0f;
            // The scanned knife stands along +Y: handle centre 5 cm below the origin, blade above it.
            var fpScale = 1.25f * big;
            return new Look(knife, new Vector3(0, 90, -20), fpScale, handRot, new Vector3(0, 0.08f, 0.02f), 1.3f * big, HipPistol, HipPistol, false, 0.3f)
            {
                GripShift = new Vector3(0.02f, -0.05f * fpScale + 0.02f, 0),
            };
        }
        if (id == "melee_axe") return new Look(Axe(), new Vector3(0, 90, -25), 1f, handRot, new Vector3(0, 0.03f, 0.02f), 1f, HipPistol + new Vector3(0, 0.02f, 0.05f), HipPistol, false, 0.8f);
        if (id.StartsWith("pistol"))
        {
            var gun = AssetLib.Model($"{P}service_pistol/service_pistol.gltf", "_b", "magazine", "bullet") ?? new BoxMesh { Size = new Vector3(0.22f, 0.12f, 0.05f) };
            return new Look(gun, fpRot, 1.15f, handRot, new Vector3(0, 0.07f, 0.03f), 1.1f, HipPistol, Ads(gun, fpRot, 1.15f, 0.34f), false, 0.22f);
        }
        var mesh = id switch
        {
            "smg_rook" => Smg(),
            "rifle_ranger" => Rifle(wood: false, length: 1f),
            "rifle_kestrel" => Rifle(wood: true, length: 1.12f),
            "shotgun_brakk" => Shotgun(),
            "sniper_harrow" => Sniper(heavy: false),
            "sniper_longwatch" => Sniper(heavy: true),
            _ => Rifle(wood: false, length: 1f),
        };
        var len = mesh.GetAabb().Size.X;
        return new Look(mesh, fpRot, 1f, handRot, new Vector3(0, 0.02f, 0.02f), 1f, HipRifle, Ads(mesh, fpRot, 1f, 0.2f), true, len);
    }

    /// <summary>Aim-down-sights position: the middle of the top of the gun on the screen centre, a little below the eye.</summary>
    static Vector3 Ads(Mesh mesh, Vector3 rotDeg, float scale, float distance)
    {
        var box = mesh.GetAabb();
        var sight = new Vector3(box.GetCenter().X * 0.35f, box.End.Y - 0.012f, box.GetCenter().Z);
        var basis = Basis.FromEuler(rotDeg * Mathf.Pi / 180f) * Basis.FromScale(Vector3.One * scale);
        var p = basis * sight;
        return new Vector3(-p.X, -p.Y - 0.004f, -p.Z - distance);
    }

    // ------------------------------------------------------------------ built models

    static Material? _steel, _polymer, _wood, _olive, _glass;
    static Material Steel => _steel ??= new StandardMaterial3D { AlbedoColor = new Color(0.13f, 0.13f, 0.14f), Metallic = 0.85f, Roughness = 0.38f };
    static Material Polymer => _polymer ??= new StandardMaterial3D { AlbedoColor = new Color(0.07f, 0.07f, 0.075f), Roughness = 0.72f };
    static Material Wood => _wood ??= AssetLib.Surface("brown_planks_05", 0.12f, new Color(0.62f, 0.42f, 0.26f)) ?? new StandardMaterial3D { AlbedoColor = new Color(0.36f, 0.21f, 0.11f), Roughness = 0.55f };
    static Material Olive => _olive ??= new StandardMaterial3D { AlbedoColor = new Color(0.27f, 0.28f, 0.2f), Roughness = 0.75f };
    static Material Lens => _glass ??= new StandardMaterial3D { AlbedoColor = new Color(0.1f, 0.18f, 0.2f), Metallic = 0.3f, Roughness = 0.05f };

    sealed class Kit
    {
        readonly Dictionary<Material, SurfaceTool> _parts = new();

        void Add(Mesh m, Transform3D t, Material mat)
        {
            if (!_parts.TryGetValue(mat, out var st))
            {
                st = new SurfaceTool();
                st.Begin(Mesh.PrimitiveType.Triangles);
                _parts[mat] = st;
            }
            st.AppendFrom(m, 0, t);
        }

        public Kit Box(Material mat, Vector3 center, Vector3 size, float rollDeg = 0)
        {
            Add(new BoxMesh { Size = size }, new Transform3D(new Basis(Vector3.Back, Mathf.DegToRad(rollDeg)), center), mat);
            return this;
        }

        /// <summary>Cylinder along X.</summary>
        public Kit Tube(Material mat, Vector3 center, float radius, float length, int sides = 14)
        {
            Add(new CylinderMesh { TopRadius = radius, BottomRadius = radius, Height = length, RadialSegments = sides, Rings = 1 },
                new Transform3D(new Basis(Vector3.Back, Mathf.Pi / 2), center), mat);
            return this;
        }

        public ArrayMesh Done()
        {
            var mesh = new ArrayMesh();
            foreach (var (mat, st) in _parts)
            {
                st.GenerateNormals();
                st.Commit(mesh);
                mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, mat);
            }
            return mesh;
        }
    }

    static Kit Grip(Kit k, Material m) => k.Box(m, new Vector3(-0.015f, -0.055f, 0), new Vector3(0.032f, 0.105f, 0.032f), 14);

    static ArrayMesh Rifle(bool wood, float length)
    {
        var furniture = wood ? Wood : Polymer;
        var k = new Kit();
        k.Box(Steel, new Vector3(0.07f, 0.035f, 0), new Vector3(0.30f, 0.065f, 0.05f));          // receiver
        k.Box(Steel, new Vector3(0.07f, 0.075f, 0), new Vector3(0.26f, 0.014f, 0.024f));         // top rail
        k.Box(furniture, new Vector3(0.33f * length, 0.042f, 0), new Vector3(0.24f * length, 0.058f, 0.056f));   // handguard
        k.Tube(Steel, new Vector3(0.5f * length + 0.04f, 0.045f, 0), 0.0105f, 0.26f * length);   // barrel
        k.Tube(Steel, new Vector3(0.64f * length + 0.07f, 0.045f, 0), 0.016f, 0.05f);            // muzzle device
        k.Box(Steel, new Vector3(0.43f * length, 0.085f, 0), new Vector3(0.015f, 0.04f, 0.012f)); // front sight
        k.Box(Polymer, new Vector3(0.1f, -0.065f, 0), new Vector3(0.036f, 0.15f, 0.024f), -9);     // magazine
        Grip(k, Polymer);
        k.Tube(Steel, new Vector3(-0.13f, 0.035f, 0), 0.015f, 0.14f);                             // buffer tube
        k.Box(furniture, new Vector3(-0.24f, 0.02f, 0), new Vector3(0.14f, 0.075f, 0.04f));       // stock
        k.Box(Polymer, new Vector3(0.05f, 0.1f, 0), new Vector3(0.07f, 0.035f, 0.034f));          // red-dot sight
        k.Box(Lens, new Vector3(0.087f, 0.102f, 0), new Vector3(0.004f, 0.026f, 0.026f));
        return k.Done();
    }

    static ArrayMesh Smg()
    {
        var k = new Kit();
        k.Box(Polymer, new Vector3(0.06f, 0.035f, 0), new Vector3(0.24f, 0.07f, 0.048f));
        k.Box(Steel, new Vector3(0.06f, 0.075f, 0), new Vector3(0.2f, 0.012f, 0.022f));
        k.Tube(Steel, new Vector3(0.22f, 0.04f, 0), 0.011f, 0.1f);
        k.Box(Steel, new Vector3(0.17f, 0.088f, 0), new Vector3(0.012f, 0.03f, 0.01f));
        k.Box(Steel, new Vector3(-0.02f, 0.088f, 0), new Vector3(0.012f, 0.03f, 0.02f));
        k.Box(Polymer, new Vector3(0.075f, -0.075f, 0), new Vector3(0.03f, 0.16f, 0.022f));
        Grip(k, Polymer);
        k.Box(Steel, new Vector3(-0.15f, 0.03f, 0), new Vector3(0.2f, 0.012f, 0.012f));
        k.Box(Steel, new Vector3(-0.25f, 0.005f, 0), new Vector3(0.015f, 0.06f, 0.035f));
        return k.Done();
    }

    static ArrayMesh Shotgun()
    {
        var k = new Kit();
        k.Box(Steel, new Vector3(0.05f, 0.035f, 0), new Vector3(0.2f, 0.065f, 0.048f));
        k.Tube(Steel, new Vector3(0.42f, 0.05f, 0), 0.013f, 0.56f);
        k.Tube(Steel, new Vector3(0.34f, 0.018f, 0), 0.011f, 0.42f);
        k.Box(Wood, new Vector3(0.3f, 0.02f, 0), new Vector3(0.17f, 0.045f, 0.05f));
        k.Box(Steel, new Vector3(0.69f, 0.07f, 0), new Vector3(0.01f, 0.01f, 0.008f));
        Grip(k, Wood);
        k.Box(Wood, new Vector3(-0.2f, -0.005f, 0), new Vector3(0.3f, 0.07f, 0.042f), 6);
        k.Box(Polymer, new Vector3(-0.36f, -0.02f, 0), new Vector3(0.02f, 0.1f, 0.045f), 6);
        return k.Done();
    }

    static ArrayMesh Sniper(bool heavy)
    {
        var s = heavy ? 1.25f : 1f;
        var k = new Kit();
        k.Box(heavy ? Steel : Olive, new Vector3(0.1f * s, 0.025f, 0), new Vector3(0.5f * s, 0.06f, 0.055f));
        k.Box(Steel, new Vector3(0.05f, 0.06f, 0), new Vector3(0.22f, 0.03f, 0.04f));
        k.Tube(Steel, new Vector3(0.62f * s, 0.045f, 0), 0.012f * s, 0.62f * s);
        if (heavy) k.Box(Steel, new Vector3(1.0f, 0.045f, 0), new Vector3(0.07f, 0.04f, 0.07f));
        k.Tube(Polymer, new Vector3(0.06f, 0.115f, 0), 0.02f, 0.3f);                               // scope
        k.Tube(Polymer, new Vector3(0.22f, 0.115f, 0), 0.026f, 0.06f);
        k.Tube(Polymer, new Vector3(-0.08f, 0.115f, 0), 0.024f, 0.05f);
        k.Box(Steel, new Vector3(0.0f, 0.085f, 0), new Vector3(0.02f, 0.03f, 0.02f));
        k.Box(Steel, new Vector3(0.12f, 0.085f, 0), new Vector3(0.02f, 0.03f, 0.02f));
        k.Box(Polymer, new Vector3(0.11f, -0.04f, 0), new Vector3(0.06f, 0.06f, 0.03f));
        Grip(k, heavy ? Polymer : Olive);
        k.Box(heavy ? Polymer : Olive, new Vector3(-0.23f, 0.0f, 0), new Vector3(0.3f, 0.08f, 0.045f), 4);
        return k.Done();
    }

    static ArrayMesh Axe()
    {
        var k = new Kit();
        k.Box(Wood, new Vector3(0, 0.32f, 0), new Vector3(0.035f, 0.78f, 0.03f));
        k.Box(new StandardMaterial3D { AlbedoColor = new Color(0.55f, 0.08f, 0.06f), Metallic = 0.6f, Roughness = 0.4f }, new Vector3(0.05f, 0.66f, 0), new Vector3(0.2f, 0.09f, 0.03f));
        k.Box(Steel, new Vector3(0.16f, 0.66f, 0), new Vector3(0.03f, 0.13f, 0.012f));
        k.Box(Steel, new Vector3(-0.06f, 0.67f, 0), new Vector3(0.07f, 0.03f, 0.03f));
        return k.Done();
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
