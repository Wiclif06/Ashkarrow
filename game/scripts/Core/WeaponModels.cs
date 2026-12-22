using System.Collections.Generic;
using System.Linq;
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

        /// <summary>Surfaces of <see cref="Mesh"/> that are the magazine (hidden while it is out during a reload).</summary>
        public (int From, int Count) Mag { get; init; }

        Vector2? _support;
        /// <summary>Two-handed guns: where the support hand's wrist goes, in model units (forward along +X, up along +Y):
        /// under the handguard, just below the bore line (measured from the muzzle's height).</summary>
        public Vector2 Support => _support ??= SupportPoint(Mesh);
    }

    static Vector2 SupportPoint(Mesh gun)
    {
        var end = gun.GetAabb().End.X;
        var bore = MuzzleY(gun, end);
        return new Vector2(Mathf.Min(0.36f, end * 0.47f), bore - 0.05f);
    }

    static readonly Dictionary<string, Look?> Cache = new();

    /// <summary>Model id of a weapon with a suppressor screwed on (sent to clients as "rifle_ranger+sup"). Other
    /// accessories follow the same pattern: "rifle_ranger+sup+acog+vgrip+light" (see ItemRules.ViewId).</summary>
    public const string SuppressedSuffix = "+sup";
    public static string Base(string modelId) { var i = modelId.IndexOf('+'); return i < 0 ? modelId : modelId[..i]; }
    public static string[] Mods(string modelId) => modelId.Split('+').Skip(1).ToArray();
    public static bool Has(string modelId, string mod) => Mods(modelId).Contains(mod);

    public static Look? For(string weaponId)
    {
        if (string.IsNullOrEmpty(weaponId) || weaponId == "fists") return null;
        if (Cache.TryGetValue(weaponId, out var cached)) return cached;
        if (weaponId.Contains('+')) return Cache[weaponId] = WithMods(Base(weaponId), Mods(weaponId));
        return Cache[weaponId] = Build(weaponId);
    }

    static readonly string[] OpticMods = ["reddot", "holo", "acog", "scope8"];

    /// <summary>The M4's carry-handle sight with its windage and elevation knobs (all removed when an optic goes on the rail).</summary>
    static readonly string[] CarrySight = ["Sight", "Switch1", "Switch2"];

    /// <summary>The bare gun rebuilt with an optic on its rail (iron sights removed), then muzzle, grip and rail kit added.</summary>
    static Look? WithMods(string id, string[] mods)
    {
        var optic = mods.FirstOrDefault(m => OpticMods.Contains(m));
        Look? look;
        if (optic is not null && Specs.TryGetValue(id, out var spec))
        {
            var exclude = spec.Src == "ext:m4a1" ? [.. spec.Exclude ?? [], .. CarrySight] : spec.Src.StartsWith("own:") ? ["Sight"] : spec.Exclude;
            look = Build(id, spec with { Exclude = exclude, Extra = optic });
        }
        else look = For(id);
        if (look is null) return null;
        if (mods.Contains("sup")) look = WithSuppressor(look, id);
        if (mods.Contains("vgrip") || mods.Contains("agrip")) look = WithGrip(look, mods.Contains("agrip"));
        if (mods.Contains("laser") || mods.Contains("light")) look = WithRail(look, mods.Contains("light"), id.StartsWith("pistol"));
        return look;
    }

    /// <summary>Lowest point of the gun around <paramref name="x"/> (the underside of the handguard there).</summary>
    static float UnderSide(Mesh gun, float x)
    {
        var low = float.MaxValue;
        for (var s = 0; s < gun.GetSurfaceCount(); s++)
            foreach (var v in gun.SurfaceGetArrays(s)[(int)Mesh.ArrayType.Vertex].AsVector3Array())
                if (Mathf.Abs(v.X - x) < 0.025f && Mathf.Abs(v.Z) < 0.035f) low = Mathf.Min(low, v.Y);
        return low == float.MaxValue ? 0 : low;
    }

    /// <summary>Left side of the gun around <paramref name="x"/> (most negative Z, the side facing the screen centre).</summary>
    static float LeftSide(Mesh gun, float x, float y)
    {
        var side = 0f;
        for (var s = 0; s < gun.GetSurfaceCount(); s++)
            foreach (var v in gun.SurfaceGetArrays(s)[(int)Mesh.ArrayType.Vertex].AsVector3Array())
                if (Mathf.Abs(v.X - x) < 0.03f && Mathf.Abs(v.Y - y) < 0.03f) side = Mathf.Min(side, v.Z);
        return side;
    }

    /// <summary>Foregrip under the handguard, where the support hand closes (vertical post or angled wedge).</summary>
    static Look WithGrip(Look b, bool angled)
    {
        var sp = b.Support;
        var top = UnderSide(b.Mesh, sp.X);
        var k = new Kit().Box(Polymer, new Vector3(sp.X, top - 0.006f, 0), new Vector3(0.06f, 0.012f, 0.026f));   // rail clamp
        if (angled) k.Box(Polymer, new Vector3(sp.X - 0.01f, top - 0.026f, 0), new Vector3(0.085f, 0.03f, 0.024f), -28);
        else k.TubeY(Polymer, new Vector3(sp.X, top - 0.06f, 0), 0.0145f, 0.1f).TubeY(Steel, new Vector3(sp.X, top - 0.112f, 0), 0.016f, 0.008f);
        return b with { Mesh = Combine(b.Mesh, k.Done()) };
    }

    /// <summary>Side-rail kit: a laser module (with its red aperture) or a tactical flashlight.</summary>
    static Look WithRail(Look b, bool light, bool pistol)
    {
        var end = b.Mesh.GetAabb().End.X;
        var x = pistol ? end * 0.62f : Mathf.Min(0.36f, end * 0.5f);
        var y = pistol ? UnderSide(b.Mesh, x) - 0.012f : MuzzleY(b.Mesh, end) - 0.005f;
        var z = pistol ? 0 : LeftSide(b.Mesh, x, y) - 0.016f;
        var k = new Kit();
        if (light)
        {
            k.Tube(Polymer, new Vector3(x, y, z), 0.0135f, 0.11f).Tube(Steel, new Vector3(x + 0.05f, y, z), 0.016f, 0.03f)
             .Tube(LightLens, new Vector3(x + 0.0655f, y, z), 0.0135f, 0.002f);
        }
        else
        {
            k.Box(Polymer, new Vector3(x, y, z), new Vector3(0.07f, 0.024f, 0.028f))
             .Tube(LaserLens, new Vector3(x + 0.036f, y + 0.004f, z), 0.004f, 0.003f)
             .Tube(Lens, new Vector3(x + 0.036f, y - 0.005f, z), 0.005f, 0.003f);
        }
        return b with { Mesh = Combine(b.Mesh, k.Done()) };
    }

    /// <summary>Where the rail kit's beam leaves the gun (model units), for the laser dot and flashlight cone.</summary>
    public static Vector3 RailMuzzle(Look b, bool pistol)
    {
        var end = b.Mesh.GetAabb().End.X;
        var x = pistol ? end * 0.62f : Mathf.Min(0.36f, end * 0.5f);
        var y = pistol ? UnderSide(b.Mesh, x) - 0.012f : MuzzleY(b.Mesh, end) - 0.005f;
        var z = pistol ? 0 : LeftSide(b.Mesh, x, y) - 0.016f;
        return new Vector3(x + 0.07f, y, z);
    }

    /// <summary>An accessory on its own (ground model / icon), with its base on Y=0 and the barrel axis along +X.</summary>
    public static Mesh? AccessoryMesh(string def) => def switch
    {
        "att_suppressor" => new Kit().Tube(Suppressor, new Vector3(0, 0.016f, 0), 0.0155f, 0.13f, 18).Tube(Steel, new Vector3(-0.065f, 0.016f, 0), 0.0125f, 0.014f).Done(),
        "att_suppressor_556" => new Kit().Tube(Suppressor, new Vector3(0, 0.019f, 0), 0.019f, 0.17f, 18).Tube(Steel, new Vector3(-0.085f, 0.019f, 0), 0.015f, 0.014f).Done(),
        "att_suppressor_762" => new Kit().Tube(Suppressor, new Vector3(0, 0.021f, 0), 0.021f, 0.2f, 18).Tube(Steel, new Vector3(-0.1f, 0.021f, 0), 0.016f, 0.016f).Tube(Steel, new Vector3(0.1f, 0.021f, 0), 0.0215f, 0.008f, 18).Done(),
        "att_reddot" => RedDot(),
        "att_holo" => Holo(),
        "att_acog" => Acog(),
        "att_scope8" => Scope(),
        "att_vgrip" => new Kit().Box(Polymer, new Vector3(0, 0.006f, 0), new Vector3(0.06f, 0.012f, 0.026f)).TubeY(Polymer, new Vector3(0, -0.048f, 0), 0.0145f, 0.1f).Done(),
        "att_agrip" => new Kit().Box(Polymer, new Vector3(0, 0.006f, 0), new Vector3(0.06f, 0.012f, 0.026f)).Box(Polymer, new Vector3(-0.01f, -0.014f, 0), new Vector3(0.085f, 0.03f, 0.024f), -28).Done(),
        "att_laser" => new Kit().Box(Polymer, new Vector3(0, 0.012f, 0), new Vector3(0.07f, 0.024f, 0.028f)).Tube(LaserLens, new Vector3(0.036f, 0.016f, 0), 0.004f, 0.003f).Tube(Lens, new Vector3(0.036f, 0.007f, 0), 0.005f, 0.003f).Done(),
        "att_flashlight" => new Kit().Tube(Polymer, new Vector3(0, 0.0135f, 0), 0.0135f, 0.11f).Tube(Steel, new Vector3(0.05f, 0.016f, 0), 0.016f, 0.03f).Tube(LightLens, new Vector3(0.0655f, 0.016f, 0), 0.0135f, 0.002f).Done(),
        _ => null,
    };

    static Material? _laserLens, _lightLens;
    static Material LaserLens => _laserLens ??= new StandardMaterial3D { AlbedoColor = new Color(1, 0.1f, 0.05f), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded };
    static Material LightLens => _lightLens ??= new StandardMaterial3D { AlbedoColor = new Color(0.95f, 0.95f, 0.85f), EmissionEnabled = true, Emission = new Color(1, 1, 0.9f), EmissionEnergyMultiplier = 0.6f, Roughness = 0.05f };

    /// <summary>
    /// Adds a matte-black suppressor can on the muzzle: found from the model's own vertices (the front-most slice),
    /// so it fits both the scanned pistol and the built rifles.
    /// </summary>
    static Look WithSuppressor(Look b, string id)
    {
        var src = b.Mesh;
        var maxX = float.MinValue;
        var verts = new List<Vector3>();
        for (var s = 0; s < src.GetSurfaceCount(); s++)
            foreach (var v in (Vector3[])src.SurfaceGetArrays(s)[(int)Mesh.ArrayType.Vertex]) { verts.Add(v); maxX = Mathf.Max(maxX, v.X); }
        var front = verts.Where(v => v.X > maxX - 0.012f).ToList();
        var y = front.Count > 0 ? front.Average(v => v.Y) : 0;
        var z = front.Count > 0 ? front.Average(v => v.Z) : 0;
        var pistol = id.StartsWith("pistol");
        var len = pistol ? 0.13f : id.StartsWith("smg") ? 0.16f : 0.19f;
        var r = pistol ? 0.0155f : 0.019f;
        var can = new Kit()
            .Tube(Suppressor, new Vector3(maxX + len / 2 - 0.006f, y, z), r, len, 18)
            .Tube(Steel, new Vector3(maxX - 0.004f, y, z), r * 0.8f, 0.014f, 14)          // threaded collar
            .Tube(Steel, new Vector3(maxX + len - 0.004f, y, z), r * 1.02f, 0.008f, 18)   // end cap
            .Done();
        var mesh = new ArrayMesh();
        foreach (var m in new[] { src, can })
            for (var s = 0; s < m.GetSurfaceCount(); s++)
            {
                mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, m.SurfaceGetArrays(s));
                mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, m.SurfaceGetMaterial(s));
            }
        return b with { Mesh = mesh };   // grip and support hand stay where they were on the bare gun
    }

    static readonly Vector3 HipPistol = new(0.17f, -0.17f, -0.36f);
    static readonly Vector3 HipRifle = new(0.135f, -0.122f, -0.31f);   // stock in the shoulder pocket, the grip hand in view

    /// <summary>
    /// How a pack model becomes a held weapon. <paramref name="Src"/> is "ext:&lt;key&gt;" (tools/build-weapons.mjs) or
    /// "ph:&lt;id&gt;" (Poly Haven). Rot turns the file's axes to barrel +X / top +Y (degrees about X, then Y, then Z);
    /// Length is the real overall length in metres; Grip is where the hand closes, as fractions of the turned model's
    /// box (guns: top-front of the pistol grip / wrist of the stock; blades and tools: height up the handle, centred on it).
    /// </summary>
    public record Spec(string Src, Vector3 Rot, float Length, Vector3 Grip, string[]? Exclude = null, Color? Tint = null, string? Extra = null);

    static readonly Vector3 GunRot = new(0, -90, 0);
    static readonly Vector3 Up = Vector3.Zero;

    /// <summary>Every weapon in the game and the model it uses (several share a model with another finish or kit).</summary>
    public static readonly Dictionary<string, Spec> Specs = new()
    {
        // pistols
        ["pistol_vk9"] = new("ph:service_pistol", Up, 0.19f, new(0.22f, 0.39f, 0.5f)),
        ["pistol_marrow45"] = new("ph:service_pistol", Up, 0.21f, new(0.22f, 0.39f, 0.5f), Tint: new Color(0.78f, 0.66f, 0.48f)),
        ["pistol_makarov"] = new("ext:makarov", GunRot, 0.161f, new(0.22f, 0.39f, 0.5f), Exclude: ["Magazine"]),
        ["pistol_luger"] = new("ext:luger", new(0, 90, 0), 0.222f, new(0.25f, 0.42f, 0.5f), Exclude: ["Clip"]),
        ["pistol_m1911"] = new("w2:w2_pistol", Up, 0.216f, new(0.2f, 0.4f, 0.5f)),
        ["pistol_magnum"] = new("w2:w2_revolver", Up, 0.30f, new(0.18f, 0.45f, 0.5f)),
        ["pistol_nagant"] = new("w2:w2_oldrev", Up, 0.235f, new(0.2f, 0.45f, 0.5f)),
        // submachine guns
        ["smg_rook"] = new("ext:greasegun", GunRot, 0.757f, new(0.24f, 0.57f, 0.5f)),
        ["smg_suomi"] = new("ext:suomi", GunRot, 0.87f, new(0.38f, 0.5f, 0.5f)),
        // assault rifles and machine gun
        ["rifle_ranger"] = new("ext:m4a1", GunRot, 0.84f, new(0.31f, 0.52f, 0.5f)),
        ["rifle_m4dmr"] = new("ext:m4a1", GunRot, 0.84f, new(0.31f, 0.52f, 0.5f), Exclude: CarrySight, Tint: new Color(0.86f, 0.78f, 0.62f), Extra: "scope"),
        ["rifle_kestrel"] = new("ext:ak47", GunRot, 0.88f, new(0.33f, 0.58f, 0.5f)),
        ["rifle_akm"] = new("ext:ak47", GunRot, 0.88f, new(0.33f, 0.58f, 0.5f), Tint: new Color(0.42f, 0.4f, 0.38f), Extra: "reddot"),
        ["rifle_akwood"] = new("w2:w2_ak", new(0, 180, 0), 0.88f, new(0.33f, 0.58f, 0.5f), Tint: new Color(0.62f, 0.52f, 0.47f)),
        ["lmg_rpk"] = new("ext:ak47", GunRot, 1.04f, new(0.33f, 0.58f, 0.5f), Tint: new Color(0.8f, 0.72f, 0.62f), Extra: "bipod"),
        // bolt-action rifles
        ["rifle_mosin"] = new("ph:bolt_action_rifle_7_62", Up, 1.23f, new(0.3f, 0.5f, 0.5f), Exclude: ["_scope", "_wrap", "bullet", "bolt_b"]),
        ["rifle_mosin_pu"] = new("ph:bolt_action_rifle_7_62", Up, 1.23f, new(0.3f, 0.5f, 0.5f), Exclude: ["bullet", "bolt_b"], Extra: "pu"),
        ["rifle_enfield"] = new("w2:w2_enfield", Up, 1.13f, new(0.3f, 0.5f, 0.5f)),
        ["rifle_hunting"] = new("w2:w2_hunting", Up, 1.07f, new(0.3f, 0.5f, 0.5f)),
        // the game's own rifles (tools/build-rifles.py): authored at real size with the grip at the origin
        ["rifle_fal"] = new("own:fal", Up, 0, Up),
        ["rifle_sks"] = new("own:sks", Up, 0, Up),
        ["rifle_garand"] = new("own:garand", Up, 0, Up),
        ["rifle_bullpup"] = new("own:bullpup", Up, 0, Up),
        ["rifle_t17"] = new("own:t17", Up, 0, Up),
        ["rifle_lever"] = new("own:lever", Up, 0, Up),
        ["rifle_svd"] = new("own:svd", Up, 0, Up, Extra: "scope"),
        ["sniper_chassis"] = new("own:chassis", Up, 0, Up, Extra: "scope"),
        // shotguns
        ["shotgun_double"] = new("w2:w2_dbarrel", Up, 0.98f, new(0.3f, 0.5f, 0.5f)),
        ["shotgun_brakk"] = new("ext:shotgun", GunRot, 1.0f, new(0.34f, 0.55f, 0.5f)),
        ["shotgun_tactical"] = new("ext:shotgun", GunRot, 0.95f, new(0.34f, 0.55f, 0.5f), Tint: new Color(0.36f, 0.36f, 0.36f), Extra: "reddot"),
        // sniper rifles
        ["sniper_harrow"] = new("ext:sniper", new(0, -90, -7.5f), 1.09f, new(0.3f, 0.45f, 0.5f), Exclude: ["Magazine"]),
        ["sniper_longwatch"] = new("ext:sniper", new(0, -90, -7.5f), 1.3f, new(0.3f, 0.45f, 0.5f), Exclude: ["Magazine"], Tint: new Color(0.45f, 0.45f, 0.42f), Extra: "brake"),
        // blades, tools and clubs (standing along +Y)
        ["melee_knife"] = new("ext:combat_knife", Up, 0.30f, new(0.5f, 0.2f, 0.5f)),
        ["melee_dagger"] = new("ext:dagger", Up, 0.30f, new(0.5f, 0.2f, 0.5f)),
        ["melee_kitchen"] = new("ext:kitchen_knife", new(0, 0, 90), 0.33f, new(0.5f, 0.17f, 0.5f)),
        ["melee_kunai"] = new("ext:kunai", new(0, 0, -90), 0.26f, new(0.5f, 0.2f, 0.5f)),
        ["melee_machete"] = new("ext:machete", new(0, 0, 90), 0.60f, new(0.5f, 0.12f, 0.5f)),
        ["melee_katana"] = new("ext:katana", Up, 1.0f, new(0.5f, 0.12f, 0.5f)),
        ["melee_axe"] = new("ext:fireaxe", Up, 0.90f, new(0.5f, 0.14f, 0.5f)),
        ["melee_hatchet"] = new("ph:hatchet", new(0, 90, 0), 0.38f, new(0.5f, 0.2f, 0.5f)),
        ["melee_tomahawk"] = new("ext:tomahawk", Up, 0.45f, new(0.5f, 0.18f, 0.5f)),
        ["melee_tomahawk_tac"] = new("ext:tomahawk_modern", Up, 0.40f, new(0.5f, 0.18f, 0.5f)),
        ["melee_bigaxe"] = new("ext:twohanded_axe", Up, 0.95f, new(0.5f, 0.12f, 0.5f)),
        ["melee_hammer"] = new("ext:hammer", Up, 0.34f, new(0.5f, 0.2f, 0.5f)),
        ["melee_sledge"] = new("ext:sledgehammer", Up, 0.90f, new(0.5f, 0.12f, 0.5f)),
        ["melee_warhammer"] = new("ext:warhammer", Up, 0.80f, new(0.5f, 0.14f, 0.5f)),
        ["melee_mace"] = new("ext:mace", Up, 0.70f, new(0.5f, 0.14f, 0.5f)),
        ["melee_crowbar"] = new("ext:crowbar", new(0, -90, 90), 0.75f, new(0.5f, 0.3f, 0.5f)),
        ["melee_tireiron"] = new("ext:tireiron", Up, 0.45f, new(0.5f, 0.2f, 0.5f)),
        ["melee_pipe"] = new("ext:pipe", Up, 0.70f, new(0.5f, 0.14f, 0.5f)),
        ["melee_bat"] = new("ext:nailbat", Up, 0.85f, new(0.5f, 0.12f, 0.5f)),
        ["melee_baton"] = new("ext:baton", Up, 0.60f, new(0.5f, 0.14f, 0.5f)),
        ["melee_shovel"] = new("ext:spade", new(-90, 0, 0), 1.0f, new(0.5f, 0.12f, 0.5f)),
        ["melee_spear"] = new("ext:spear", Up, 1.6f, new(0.5f, 0.35f, 0.5f)),
    };

    /// <summary>Magazine surfaces of the finished spec meshes (see <see cref="Look.Mag"/>).</summary>
    static readonly Dictionary<Mesh, (int From, int Count)> MagRanges = new();
    static readonly Dictionary<Mesh, ArrayMesh?> MagMeshes = new();

    /// <summary>Just the magazine of a gun, in the gun's own coordinates (null when the model has none).</summary>
    public static ArrayMesh? MagMesh(Look look)
    {
        if (look.Mag.Count == 0) return null;
        if (MagMeshes.TryGetValue(look.Mesh, out var m)) return m;
        var mesh = new ArrayMesh();
        for (var i = look.Mag.From; i < look.Mag.From + look.Mag.Count && i < look.Mesh.GetSurfaceCount(); i++)
        {
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, look.Mesh.SurfaceGetArrays(i));
            mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, look.Mesh.SurfaceGetMaterial(i));
        }
        return MagMeshes[look.Mesh] = mesh.GetSurfaceCount() > 0 ? mesh : null;
    }

    /// <summary>The finished mesh of a spec (barrel +X, top +Y, grip at the origin), or null when its pack is missing.</summary>
    static ArrayMesh? SpecMesh(Spec s)
    {
        var mesh = SpecMeshInner(s, out var mag);
        if (mesh is not null && mag.Count > 0) MagRanges[mesh] = mag;
        return mesh;
    }

    static ArrayMesh? SpecMeshInner(Spec s, out (int From, int Count) mag)
    {
        mag = default;
        Mesh? raw;
        var melee = s.Src.StartsWith("ext:") && !IsGunModel(s.Src) || s.Src == "ph:hatchet";
        var own = s.Src.StartsWith("own:");
        if (own || s.Src.StartsWith("w2:"))
        {
            // OpenGameArt CC0 guns rebuilt as glTF (tools/build-weapons2.py): barrel +X, top +Y, own PBR materials,
            // the magazine (when there is one) as its own "Magazine" node, appended last so a reload can hide it.
            var path = own ? OwnDir + s.Src[4..] + ".glb" : W2Dir + s.Src[3..] + ".glb";
            var magPart = (s.Exclude ?? []).Contains("Magazine") ? null : AssetLib.ModelPart(path, "Magazine");
            if (AssetLib.Model(path, [.. s.Exclude ?? [], "Magazine"]) is not { } body) return null;
            var parts = magPart is null ? new[] { body } : new[] { body, magPart };
            var m = Combine(parts.Select(p => s.Tint is { } t ? (Mesh)Tinted(p, t) : p).ToArray());
            if (magPart is not null) mag = (body.GetSurfaceCount(), magPart.GetSurfaceCount());
            if (own) Dress(m);
            raw = m;
        }
        else if (s.Src.StartsWith("ext:"))
        {
            var key = s.Src[4..];
            var path = ExtDir + key + "/model.fbx";
            // Guns whose magazine is its own part: built without it, then the magazine appended as the last
            // surfaces, so a reload can hide it while the real one is in the hand.
            var magPart = IsGunModel(s.Src) && !(s.Exclude ?? []).Contains("Magazine") ? AssetLib.ModelPart(path, "Magazine") : null;
            if (AssetLib.Model(path, magPart is null ? s.Exclude ?? [] : [.. s.Exclude ?? [], "Magazine"]) is not { } src) return null;
            var mat = ExtMaterial(key, s.Tint);
            var m = new ArrayMesh();
            foreach (var part in magPart is null ? new[] { src } : new[] { src, magPart })
                for (var i = 0; i < part.GetSurfaceCount(); i++)
                {
                    m.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, part.SurfaceGetArrays(i));
                    m.SurfaceSetMaterial(m.GetSurfaceCount() - 1, mat);
                }
            if (magPart is not null) mag = (src.GetSurfaceCount(), magPart.GetSurfaceCount());
            raw = m;
        }
        else
        {
            var id = s.Src[3..];
            raw = AssetLib.Model($"{P}{id}/{id}.gltf", s.Exclude ?? (id == "service_pistol" ? ["_b", "magazine", "bullet"] : []));
            if (raw is null) return null;

            if (s.Tint is { } tint) raw = Tinted(raw, tint);
        }
        var mesh = Fit(raw, s.Rot, s.Length, s.Grip, centreOnHandle: melee);
        return s.Extra switch
        {
            "scope" => Mount(mesh, Scope(), 0.04f, 0.009f),
            "reddot" => Mount(mesh, RedDot(), 0.02f),
            "holo" => Mount(mesh, Holo(), 0.02f),
            "acog" => Mount(mesh, Acog(), 0.0f),
            "scope8" => Mount(mesh, Scope(), 0.04f, 0.009f),
            "bipod" => WithBipod(mesh),
            "brake" => WithBrake(mesh),
            _ => mesh,
        };
    }

    static readonly Dictionary<string, StandardMaterial3D> OwnMats = new();

    /// <summary>Puts the shared, painted textures on the game's own guns: their files only carry the material names.</summary>
    static void Dress(ArrayMesh mesh)
    {
        for (var i = 0; i < mesh.GetSurfaceCount(); i++)
        {
            var name = mesh.SurfaceGetMaterial(i)?.ResourceName ?? "";
            if (!OwnMats.TryGetValue(name, out var m))
            {
                var t = OwnDir + "tex/" + name;
                m = new StandardMaterial3D { ResourceName = name, Metallic = 1, Roughness = 1, TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic, AlbedoTexture = AssetLib.Texture(t + "_a.png") };
                if (AssetLib.Texture(t + "_n.png") is { } n) { m.NormalEnabled = true; m.NormalTexture = n; }
                if (AssetLib.Texture(t + "_m.png") is { } r)
                {
                    m.RoughnessTexture = r; m.RoughnessTextureChannel = BaseMaterial3D.TextureChannel.Green;
                    m.MetallicTexture = r; m.MetallicTextureChannel = BaseMaterial3D.TextureChannel.Blue;
                }
                else m.Metallic = 0;
                OwnMats[name] = m;
            }
            mesh.SurfaceSetMaterial(i, m);
        }
    }

    static bool IsGunModel(string src) => src is "ext:ak47" or "ext:m4a1" or "ext:luger" or "ext:makarov" or "ext:greasegun"
        or "ext:suomi" or "ext:shotgun" or "ext:sniper" or "ext:flaregun";

    /// <summary>Copy of a model with every material re-coloured (albedo multiplied), e.g. a tan-frame pistol.</summary>
    static ArrayMesh Tinted(Mesh src, Color tint)
    {
        var m = new ArrayMesh();
        for (var i = 0; i < src.GetSurfaceCount(); i++)
        {
            m.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, src.SurfaceGetArrays(i));
            var mat = src.SurfaceGetMaterial(i) is StandardMaterial3D sm ? (StandardMaterial3D)sm.Duplicate() : new StandardMaterial3D();
            mat.AlbedoColor *= tint;
            m.SurfaceSetMaterial(i, mat);
        }
        return m;
    }

    static ArrayMesh Combine(params Mesh[] parts)
    {
        var mesh = new ArrayMesh();
        foreach (var p in parts)
            for (var s = 0; s < p.GetSurfaceCount(); s++)
            {
                mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, p.SurfaceGetArrays(s));
                mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, p.SurfaceGetMaterial(s));
            }
        return mesh;
    }

    static ArrayMesh Moved(Mesh src, Vector3 by) => Fit(src, Vector3.Zero, 0, Vector3.Zero, offset: by);

    /// <summary>Highest point of the gun over the receiver (just ahead of the grip), where optics are mounted.</summary>
    static float ReceiverTop(Mesh gun, float from, float to)
    {
        var top = 0f;
        for (var s = 0; s < gun.GetSurfaceCount(); s++)
            foreach (var v in gun.SurfaceGetArrays(s)[(int)Mesh.ArrayType.Vertex].AsVector3Array())
                if (v.X > from && v.X < to && Mathf.Abs(v.Z) < 0.03f) top = Mathf.Max(top, v.Y);
        return top;
    }

    /// <summary>Puts an optic (built with its base at the origin, centred on its mount) on top of the receiver.</summary>
    /// <paramref name="sink"/>: how far the optic's lowest point sits below its ring feet (the scope's rings clamp
    /// round the rail, so their feet go down onto it).
    static ArrayMesh Mount(ArrayMesh gun, Mesh optic, float forward, float sink = 0) =>
        Combine(gun, Moved(optic, new Vector3(forward + 0.06f, ReceiverTop(gun, -0.02f, 0.16f) - 0.004f - sink, 0)));

    static Mesh? _scope;
    /// <summary>The rifle scope of the sniper model (real glass, turrets and rings), sized to a 32 cm 3-9x optic.</summary>
    static Mesh Scope()
    {
        if (_scope is not null) return _scope;
        var part = AssetLib.ModelPart(ExtDir + "sniper/model.fbx", "Scope");
        if (part is null)
            return _scope = new Kit().Tube(Polymer, new Vector3(0, 0.04f, 0), 0.02f, 0.3f).Tube(Lens, new Vector3(0.155f, 0.04f, 0), 0.022f, 0.006f).Done();
        var m = new ArrayMesh();
        for (var i = 0; i < part.GetSurfaceCount(); i++)
        {
            m.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, part.SurfaceGetArrays(i));
            m.SurfaceSetMaterial(i, ExtMaterial("sniper"));
        }
        return _scope = Fit(m, new Vector3(0, -90, -7.5f), 0.32f, new Vector3(0.5f, 0f, 0.5f));
    }

    /// <summary>Open reflex (red-dot) sight: low base, a hood frame around a clear window, and the glowing dot.</summary>
    static Mesh RedDot() => new Kit()
        .Box(Polymer, new Vector3(0, 0.007f, 0), new Vector3(0.05f, 0.014f, 0.026f))
        .Box(Polymer, new Vector3(0.012f, 0.029f, 0.0155f), new Vector3(0.02f, 0.032f, 0.004f))
        .Box(Polymer, new Vector3(0.012f, 0.029f, -0.0155f), new Vector3(0.02f, 0.032f, 0.004f))
        .Box(Polymer, new Vector3(0.012f, 0.045f, 0), new Vector3(0.02f, 0.004f, 0.035f))
        .Box(Polymer, new Vector3(-0.012f, 0.018f, 0.009f), new Vector3(0.016f, 0.01f, 0.006f))   // brightness knob
        .Box(DotGlass, new Vector3(0.02f, 0.029f, 0), new Vector3(0.0015f, 0.03f, 0.027f))
        .Box(DotLed, new Vector3(0.019f, 0.031f, 0), new Vector3(0.001f, 0.0016f, 0.0016f))
        .Done();

    /// <summary>Holographic sight: squared hood over a wide window, battery box behind, the reticle ring glowing.</summary>
    static Mesh Holo() => new Kit()
        .Box(Polymer, new Vector3(-0.005f, 0.008f, 0), new Vector3(0.09f, 0.016f, 0.032f))
        .Box(Polymer, new Vector3(-0.035f, 0.024f, 0), new Vector3(0.035f, 0.02f, 0.03f))             // battery housing
        .Box(Polymer, new Vector3(0.02f, 0.034f, 0.0175f), new Vector3(0.05f, 0.038f, 0.004f))
        .Box(Polymer, new Vector3(0.02f, 0.034f, -0.0175f), new Vector3(0.05f, 0.038f, 0.004f))
        .Box(Polymer, new Vector3(0.02f, 0.0545f, 0), new Vector3(0.05f, 0.004f, 0.039f))
        .Box(DotGlass, new Vector3(0.04f, 0.034f, 0), new Vector3(0.0015f, 0.036f, 0.032f))
        .Box(DotLed, new Vector3(0.039f, 0.035f, 0), new Vector3(0.001f, 0.0022f, 0.0022f))
        .Done();

    /// <summary>4x prism scope (ACOG-like): short fat body, objective bell, eyepiece and the top fibre strip.</summary>
    static Mesh Acog() => new Kit()
        .Box(Polymer, new Vector3(0.015f, 0.007f, 0), new Vector3(0.06f, 0.014f, 0.024f))
        .Box(Polymer, new Vector3(0.015f, 0.02f, 0), new Vector3(0.05f, 0.014f, 0.02f))
        .Tube(Polymer, new Vector3(0.015f, 0.034f, 0), 0.0155f, 0.085f, 18)
        .Tube(Polymer, new Vector3(0.07f, 0.034f, 0), 0.019f, 0.03f, 18)
        .Tube(Lens, new Vector3(0.0855f, 0.034f, 0), 0.017f, 0.002f, 18)
        .Tube(Polymer, new Vector3(-0.04f, 0.034f, 0), 0.0145f, 0.028f, 18)
        .Tube(Lens, new Vector3(-0.0545f, 0.034f, 0), 0.012f, 0.002f, 18)
        .Box(DotLed, new Vector3(0.02f, 0.0505f, 0), new Vector3(0.04f, 0.0015f, 0.0025f))
        .Done();

    static Material? _dotGlass, _dotLed;
    /// <summary>Red-dot window: almost clear, faintly tinted, so the target is seen through it.</summary>
    static Material DotGlass => _dotGlass ??= new StandardMaterial3D
    {
        AlbedoColor = new Color(0.55f, 0.75f, 0.8f, 0.12f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, Metallic = 0.2f, Roughness = 0.02f,
    };
    /// <summary>The projected dot, glowing red, unshaded so it reads in any light.</summary>
    static Material DotLed => _dotLed ??= new StandardMaterial3D
    {
        AlbedoColor = new Color(1f, 0.08f, 0.05f), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, EmissionEnabled = true, Emission = new Color(1f, 0.1f, 0.05f), EmissionEnergyMultiplier = 4f,
    };

    /// <summary>The RPK: the AK action on a longer, heavier barrel with a bipod folded under it (40-round magazine).</summary>
    /// <summary>Clamp ring round the barrel near the muzzle, the two legs folded back flat under it and their feet.</summary>
    static ArrayMesh WithBipod(ArrayMesh gun)
    {
        var end = gun.GetAabb().End.X;
        var bore = MuzzleY(gun, end);
        var x0 = end * 0.86f;
        var under = UnderSide(gun, x0);
        if (under == 0 || under > bore) under = bore - 0.012f;
        var r = Mathf.Clamp(bore - under, 0.008f, 0.02f) + 0.004f;
        var legY = bore - r - 0.006f;
        var k = new Kit()
            .Tube(Steel, new Vector3(x0, bore, 0), r, 0.028f, 16)                                // clamp ring
            .Box(Steel, new Vector3(x0, bore - r - 0.002f, 0), new Vector3(0.028f, 0.008f, 0.03f));  // hinge block
        foreach (var z in new[] { -0.011f, 0.011f })
            k.Box(Steel, new Vector3(x0 - 0.115f, legY, z), new Vector3(0.23f, 0.009f, 0.008f))
             .Box(Steel, new Vector3(x0 - 0.235f, legY - 0.003f, z), new Vector3(0.022f, 0.014f, 0.012f));   // feet
        return Combine(gun, k.Done());
    }

    /// <summary>The .50: same action, heavier finish, long fluted barrel with a big two-port muzzle brake.</summary>
    static ArrayMesh WithBrake(ArrayMesh gun)
    {
        var box = gun.GetAabb();
        var end = box.End.X;
        var y = MuzzleY(gun, end);
        return Combine(gun, new Kit()
            .Box(Steel, new Vector3(end + 0.045f, y, 0), new Vector3(0.09f, 0.042f, 0.05f))
            .Box(Suppressor, new Vector3(end + 0.03f, y, 0), new Vector3(0.014f, 0.046f, 0.054f))
            .Box(Suppressor, new Vector3(end + 0.065f, y, 0), new Vector3(0.014f, 0.046f, 0.054f))
            .Done());
    }

    /// <summary>Centre line of the bore (side to side) at the muzzle: a bolt handle or ejection port sticking out on
    /// one side moves the box centre off the sights.</summary>
    static float MuzzleZ(Mesh gun, float end)
    {
        float sum = 0; var n = 0;
        for (var s = 0; s < gun.GetSurfaceCount(); s++)
            foreach (var v in gun.SurfaceGetArrays(s)[(int)Mesh.ArrayType.Vertex].AsVector3Array())
                if (v.X > end - 0.02f) { sum += v.Z; n++; }
        return n > 0 ? sum / n : gun.GetAabb().GetCenter().Z;
    }

    static float MuzzleY(Mesh gun, float end)
    {
        float sum = 0; var n = 0;
        for (var s = 0; s < gun.GetSurfaceCount(); s++)
            foreach (var v in gun.SurfaceGetArrays(s)[(int)Mesh.ArrayType.Vertex].AsVector3Array())
                if (v.X > end - 0.01f) { sum += v.Y; n++; }
        return n > 0 ? sum / n : 0;
    }

    static Look? Build(string id, Spec? with = null)
    {
        var fpRot = new Vector3(0, 90, 0);
        var handRot = new Vector3(0, 0, 90);
        if ((with ?? (Specs.TryGetValue(id, out var sp0) ? sp0 : null)) is { } spec && SpecMesh(spec) is { } built)
        {
            var magR = MagRanges.GetValueOrDefault(built);
            var w2 = spec.Src.StartsWith("w2:") || spec.Src.StartsWith("own:");
            var size = built.GetAabb().Size.X;
            if (ItemRules.Weapons.TryGetValue(id, out var w) && w.Mode == FireMode.Melee)
            {
                // Standing along +Y with the hand at the origin: shown like the old knife, cocked forward.
                var height = built.GetAabb().End.Y;
                return new Look(built, new Vector3(0, 90, -20), 1f, handRot, new Vector3(0, 0.03f, 0.02f), 1f,
                    HipPistol + new Vector3(0, Mathf.Clamp(-height * 0.25f, -0.12f, 0), 0.02f), HipPistol, false, height)
                {
                    GripShift = new Vector3(0.02f, 0.02f, 0),
                };
            }
            if (id.StartsWith("pistol"))
                return new Look(built, fpRot, 1.15f, handRot, new Vector3(0, 0.07f, 0.03f), 1.1f, HipPistol, Ads(built, fpRot, 1.15f, 0.34f, barrelLine: w2), false, size) { Mag = magR };
            return new Look(built, fpRot, 1f, handRot, new Vector3(0, 0.02f, 0.02f), 1f, HipRifle, Ads(built, fpRot, 1f, 0.2f, spec.Extra, w2), true, size) { Mag = magR };
        }
        // Fallbacks when the art packs are not installed (tools/fetch-assets.mjs, tools/build-weapons.mjs).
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
        if (id.StartsWith("melee")) return new Look(Axe(), new Vector3(0, 90, -25), 1f, handRot, new Vector3(0, 0.03f, 0.02f), 1f, HipPistol + new Vector3(0, 0.02f, 0.05f), HipPistol, false, 0.8f);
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

    /// <summary>Kind of optic on a weapon: "scope" (magnified, shown as a scope picture when aimed), "reddot" or null (iron sights).</summary>
    public static string? Optic(string viewId)
    {
        var mods = Mods(viewId);
        if (mods.Contains("acog") || mods.Contains("scope8")) return "scope";
        if (mods.Contains("reddot") || mods.Contains("holo")) return "reddot";
        return BaseOptic(Base(viewId));
    }

    static string? BaseOptic(string id) => id switch
    {
        _ when id.StartsWith("sniper_") => "scope",
        "rifle_m4dmr" or "rifle_mosin_pu" or "rifle_svd" => "scope",
        _ => Specs.TryGetValue(id, out var s) && s.Extra == "reddot" ? "reddot" : null,
    };

    /// <summary>Field of view while looking through the scope (75° / magnification).</summary>
    public static float ScopeFov(string viewId) => Has(viewId, "scope8") ? 9.4f : Has(viewId, "acog") ? 18.7f : BaseScopeFov(Base(viewId));

    static float BaseScopeFov(string id) => id switch
    {
        "sniper_longwatch" => 5f,     // 15x (the wheel takes it to 60x)
        "sniper_harrow" => 9.4f,      // 8x
        "sniper_chassis" => 7.5f,     // 10x
        "rifle_mosin_pu" => 21f,      // 3.5x PU
        _ => 18.7f,                   // 4x
    };

    /// <summary>
    /// Aim-down-sights position. The line of sight is found on the model itself: the highest points of the thin strip
    /// along the top of the gun, at the front (front sight) and behind it (rear sight / receiver). The eye sits level
    /// with the taller of the two, so nothing blocks the view and the front sight lands on the screen centre.
    /// Red dot: the centre of the window. Scope: the centre of the tube (the scope picture takes over when aimed).
    /// </summary>
    static Vector3 Ads(Mesh mesh, Vector3 rotDeg, float scale, float distance, string? optic = null, bool barrelLine = false)
    {
        var box = mesh.GetAabb();
        var cz = barrelLine ? MuzzleZ(mesh, box.End.X) : box.GetCenter().Z;
        var split = box.Position.X + box.Size.X * 0.7f;
        float front = float.MinValue, rear = float.MinValue, top = float.MinValue;
        for (var s = 0; s < mesh.GetSurfaceCount(); s++)
            foreach (var v in mesh.SurfaceGetArrays(s)[(int)Mesh.ArrayType.Vertex].AsVector3Array())
            {
                if (Mathf.Abs(v.Z - cz) > 0.012f) continue;
                top = Mathf.Max(top, v.Y);
                if (v.X > split) front = Mathf.Max(front, v.Y);
                else if (v.X > -0.06f) rear = Mathf.Max(rear, v.Y);
            }
        if (top == float.MinValue) top = front = rear = box.End.Y;
        if (front == float.MinValue) front = top;
        if (rear == float.MinValue) rear = top;
        var eye = optic switch
        {
            "scope" or "pu" or "scope8" => ReceiverTop(mesh, -0.02f, 0.16f) - 0.024f,
            "acog" => ReceiverTop(mesh, -0.02f, 0.16f) - 0.017f,
            "reddot" => ReceiverTop(mesh, -0.02f, 0.16f) - 0.016f,
            "holo" => ReceiverTop(mesh, -0.02f, 0.16f) - 0.019f,
            _ => Mathf.Max(front, rear) + 0.0015f,
        };
        if (optic is "scope" or "pu" or "scope8" or "acog") distance += 0.06f;
        if (optic is "holo") distance += 0.05f;
        var sight = new Vector3(box.GetCenter().X * 0.35f, eye, cz);
        var basis = Basis.FromEuler(rotDeg * Mathf.Pi / 180f) * Basis.FromScale(Vector3.One * scale);
        var p = basis * sight;
        return new Vector3(-p.X, -p.Y, -p.Z - distance);
    }

    // ------------------------------------------------------------------ scanned/modelled packs (tools/build-weapons.mjs)

    public const string ExtDir = "res://assets/ext/weapons/";
    public const string OwnDir = "res://assets/guns/";
    public const string W2Dir = "res://assets/ext/weapons2/";
    static readonly Dictionary<string, StandardMaterial3D> ExtMats = new();

    /// <summary>PBR material of a pack model (albedo, normal, roughness, metallic), optionally re-finished with a tint.</summary>
    public static StandardMaterial3D ExtMaterial(string key, Color? tint = null, float roughnessBias = 0)
    {
        var id = $"{key}|{tint}|{roughnessBias}";
        if (ExtMats.TryGetValue(id, out var m)) return m;
        var dir = ExtDir + key + "/";
        m = new StandardMaterial3D
        {
            AlbedoColor = tint ?? Colors.White, Roughness = 1 + roughnessBias, Metallic = 0,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
            AlbedoTexture = AssetLib.Texture(dir + "albedo.png"),
        };
        if (AssetLib.Texture(dir + "normal.png") is { } n) { m.NormalEnabled = true; m.NormalTexture = n; }
        if (AssetLib.Texture(dir + "roughness.png") is { } r) { m.RoughnessTexture = r; m.RoughnessTextureChannel = BaseMaterial3D.TextureChannel.Red; }
        if (AssetLib.Texture(dir + "metallic.png") is { } mt) { m.Metallic = 1; m.MetallicTexture = mt; m.MetallicTextureChannel = BaseMaterial3D.TextureChannel.Red; }
        if (AssetLib.Texture(dir + "emission.png") is { } e) { m.EmissionEnabled = true; m.EmissionTexture = e; m.EmissionEnergyMultiplier = 0.6f; }
        return ExtMats[id] = m;
    }

    /// <summary>The pack model as authored (its own axes and units), all surfaces with the PBR material.</summary>
    public static ArrayMesh? ExtRaw(string key, Color? tint = null)
    {
        if (AssetLib.Model(ExtDir + key + "/model.fbx") is not { } src) return null;
        var mat = ExtMaterial(key, tint);
        var mesh = new ArrayMesh();
        for (var s = 0; s < src.GetSurfaceCount(); s++)
        {
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, src.SurfaceGetArrays(s));
            mesh.SurfaceSetMaterial(s, mat);
        }
        return mesh;
    }

    /// <summary>
    /// Re-bakes a mesh: rotate (degrees, applied X then Y then Z), scale so its longest side is <paramref name="length"/>
    /// metres, then move <paramref name="grip"/> (fractions of the rotated bounding box, 0..1 on each axis) to the origin.
    /// </summary>
    public static ArrayMesh Fit(Mesh src, Vector3 rotDeg, float length, Vector3 grip, bool centreOnHandle = false, Vector3? offset = null)
    {
        var r = rotDeg * Mathf.Pi / 180f;
        var basis = new Basis(Vector3.Back, r.Z) * new Basis(Vector3.Up, r.Y) * new Basis(Vector3.Right, r.X);
        var box = new Aabb();
        var first = true;
        for (var s = 0; s < src.GetSurfaceCount(); s++)
            foreach (var v in src.SurfaceGetArrays(s)[(int)Mesh.ArrayType.Vertex].AsVector3Array())
            {
                var p = basis * v;
                if (first) { box = new Aabb(p, Vector3.Zero); first = false; } else box = box.Expand(p);
            }
        var scale = length > 0 ? length / Mathf.Max(box.Size.X, Mathf.Max(box.Size.Y, box.Size.Z)) : 1;
        var origin = length > 0 ? (box.Position + box.Size * grip) * scale : -(offset ?? Vector3.Zero);
        if (centreOnHandle && length > 0)
        {
            // Blades and tools: centre on the handle itself (the head often sticks out to one side).
            // Handles are long low-poly tubes, so take the median of the vertices from just under the grip to a
            // quarter of the way up (the head is higher), which lands on the handle's axis.
            var y = box.Position.Y + box.Size.Y * grip.Y;
            var xs = new List<float>();
            var zs = new List<float>();
            for (var s = 0; s < src.GetSurfaceCount(); s++)
                foreach (var v in src.SurfaceGetArrays(s)[(int)Mesh.ArrayType.Vertex].AsVector3Array())
                {
                    var p = basis * v;
                    if (p.Y > y - box.Size.Y * 0.08f && p.Y < y + box.Size.Y * 0.25f) { xs.Add(p.X); zs.Add(p.Z); }
                }
            if (xs.Count > 0)
            {
                xs.Sort();
                zs.Sort();
                origin = new Vector3(xs[xs.Count / 2], y, zs[zs.Count / 2]) * scale;
            }
        }
        var t = new Transform3D(basis.Scaled(Vector3.One * scale), -origin);
        var mesh = new ArrayMesh();
        for (var s = 0; s < src.GetSurfaceCount(); s++)
        {
            var a = src.SurfaceGetArrays(s);
            var verts = a[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            for (var i = 0; i < verts.Length; i++) verts[i] = t * verts[i];
            a[(int)Mesh.ArrayType.Vertex] = verts;
            if (a[(int)Mesh.ArrayType.Normal].VariantType != Variant.Type.Nil)
            {
                var nr = a[(int)Mesh.ArrayType.Normal].AsVector3Array();
                for (var i = 0; i < nr.Length; i++) nr[i] = (basis * nr[i]).Normalized();
                a[(int)Mesh.ArrayType.Normal] = nr;
            }
            if (a[(int)Mesh.ArrayType.Tangent].VariantType != Variant.Type.Nil)
            {
                var tan = a[(int)Mesh.ArrayType.Tangent].AsFloat32Array();
                for (var i = 0; i + 3 < tan.Length; i += 4)
                {
                    var v = (basis * new Vector3(tan[i], tan[i + 1], tan[i + 2])).Normalized();
                    tan[i] = v.X; tan[i + 1] = v.Y; tan[i + 2] = v.Z;
                }
                a[(int)Mesh.ArrayType.Tangent] = tan;
            }
            // LODs were generated for the original vertex positions; rebuilding drops them (these meshes are small).
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, a);
            mesh.SurfaceSetMaterial(s, src.SurfaceGetMaterial(s));
        }
        return mesh;
    }

    // ------------------------------------------------------------------ built models

    static Material? _steel, _polymer, _wood, _olive, _glass, _can;
    static Material Suppressor => _can ??= new StandardMaterial3D { AlbedoColor = new Color(0.05f, 0.05f, 0.055f), Metallic = 0.4f, Roughness = 0.62f };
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

        /// <summary>Cylinder across the gun (along Z).</summary>
        public Kit TubeZ(Material mat, Vector3 center, float radius, float length, int sides = 14)
        {
            Add(new CylinderMesh { TopRadius = radius, BottomRadius = radius, Height = length, RadialSegments = sides, Rings = 1 },
                new Transform3D(new Basis(Vector3.Right, Mathf.Pi / 2), center), mat);
            return this;
        }

        /// <summary>Cylinder standing along Y.</summary>
        public Kit TubeY(Material mat, Vector3 center, float radius, float length, int sides = 14)
        {
            Add(new CylinderMesh { TopRadius = radius, BottomRadius = radius, Height = length, RadialSegments = sides, Rings = 1 }, new Transform3D(Basis.Identity, center), mat);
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
