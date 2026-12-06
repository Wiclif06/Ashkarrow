using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Ashkarrow.Core;

/// <summary>How a storage container opens: a lid hinged at the back, or a front door hinged on the left.</summary>
public enum StorageOpening { Lid, Door }

/// <summary>
/// One of the fifteen storage containers a player can place: size (metres; W across the front, D deep, H to the top
/// of the body), capacity, whether it is a safe (only whoever placed it — and the owner of the base it stands in —
/// can open it) and the black-market price (safe-zone merchants charge 50 % more).
/// </summary>
public sealed record StorageKind(string Id, string Name, string Style, float W, float D, float H, int Slots, double MaxKg,
    bool Safe, StorageOpening Opening, int Price)
{
    /// <summary>Lid thickness for lidded containers (part of the total height).</summary>
    public float LidH => Opening == StorageOpening.Lid ? Mathf.Clamp(H * 0.22f, 0.05f, 0.14f) : 0;
    public float TotalH => H + LidH;
}

public static class StorageKinds
{
    public static readonly StorageKind[] All =
    [
        new("stor_caixote", "Caixote de feira", "crate", 0.6f, 0.4f, 0.32f, 8, 25, false, StorageOpening.Lid, 60),
        new("stor_caixa_plastica", "Caixa organizadora", "tote", 0.66f, 0.44f, 0.34f, 10, 30, false, StorageOpening.Lid, 90),
        new("stor_caixa_termica", "Caixa térmica", "cooler", 0.7f, 0.42f, 0.36f, 10, 30, false, StorageOpening.Lid, 110),
        new("stor_caixa_ferramentas", "Caixa de ferramentas grande", "toolbox", 0.72f, 0.36f, 0.34f, 12, 45, false, StorageOpening.Lid, 160),
        new("stor_caixa_municao", "Caixa de munição militar", "ammocan", 0.5f, 0.3f, 0.32f, 8, 40, false, StorageOpening.Lid, 180),
        new("base_chest", "Baú de madeira", "woodchest", 0.95f, 0.55f, 0.5f, 30, 120, false, StorageOpening.Lid, 250),
        new("stor_bau_militar", "Baú militar", "footlocker", 0.85f, 0.45f, 0.38f, 24, 100, false, StorageOpening.Lid, 320),
        new("stor_caixa_metalica", "Caixa metálica reforçada", "metalcrate", 1.0f, 0.6f, 0.5f, 36, 160, false, StorageOpening.Lid, 480),
        new("stor_caixote_armas", "Caixote militar de armas", "weaponcrate", 1.45f, 0.5f, 0.42f, 40, 200, false, StorageOpening.Lid, 620),
        new("stor_armario_aco", "Armário de aço", "locker", 0.6f, 0.5f, 1.85f, 40, 180, false, StorageOpening.Door, 700),
        new("stor_armario_armas", "Armário de armas", "gunlocker", 0.7f, 0.45f, 1.7f, 30, 200, false, StorageOpening.Door, 900),
        new("stor_cofre_pequeno", "Cofre pequeno", "safe_small", 0.45f, 0.42f, 0.5f, 12, 60, true, StorageOpening.Door, 1_200),
        new("stor_cofre_medio", "Cofre médio", "safe_medium", 0.62f, 0.56f, 0.9f, 24, 120, true, StorageOpening.Door, 2_200),
        new("stor_cofre_armas", "Cofre de armas", "gunsafe", 0.75f, 0.6f, 1.55f, 30, 220, true, StorageOpening.Door, 3_500),
        new("stor_cofre_forte", "Cofre-forte", "vault", 1.05f, 0.8f, 1.6f, 60, 400, true, StorageOpening.Door, 6_000),
    ];

    static readonly Dictionary<string, StorageKind> ById = All.ToDictionary(k => k.Id);

    public static StorageKind? Find(string id) => ById.GetValueOrDefault(id);
    public static StorageKind Get(string? id) => id is not null && ById.TryGetValue(id, out var k) ? k : ById["base_chest"];
    public static bool IsStorage(string id) => ById.ContainsKey(id);
}
