using System.Linq;

namespace Ashkarrow.Core;

/// <summary>
/// Playable survivor models (ids match the backend's allowed list). <see cref="Entry.Rocketbox"/> names the realistic
/// Microsoft Rocketbox avatar (assets/ext/rocketbox, MIT) used when it is installed; otherwise the Mixamo file with the
/// id's name in assets/characters/mixamo/characters.
/// </summary>
public static class Survivors
{
    public record Entry(string Id, string Name, bool Female, string Description, string? Rocketbox = null);

    public static readonly Entry[] All =
    [
        new("m_remy", "Rafael", false, "Camisa polo e jeans", "Male_Adult_01"),
        new("m_brian", "Bruno", false, "Camisa social", "Male_Adult_04"),
        new("m_josh", "Júlio", false, "Jaqueta e jeans", "Male_Adult_08"),
        new("m_leonard", "Leonardo", false, "Casual", "Male_Adult_12"),
        new("m_drake", "Diego", false, "Moletom"),
        new("f_kate", "Karina", true, "Blusa e jeans", "Female_Adult_01"),
        new("f_megan", "Marina", true, "Casual", "Female_Adult_03"),
        new("f_sophie", "Sofia", true, "Social", "Female_Adult_07"),
        new("f_lara", "Larissa", true, "Traje longo", "Female_Adult_10"),
    ];

    public const string Default = "m_remy";

    public static bool IsValid(string? id) => id is not null && All.Any(e => e.Id == id);
    public static string Normalize(string? id) => IsValid(id) ? id! : Default;
}
