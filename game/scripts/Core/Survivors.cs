using System.Linq;

namespace Ashkarrow.Core;

/// <summary>Playable survivor models (ids match the backend's allowed list and the files in assets/characters/mixamo/characters).</summary>
public static class Survivors
{
    public record Entry(string Id, string Name, bool Female, string Description);

    public static readonly Entry[] All =
    [
        new("m_remy", "Rafael", false, "Camiseta e jeans"),
        new("m_brian", "Bruno", false, "Camisa clara"),
        new("m_josh", "Júlio", false, "Jaqueta escura"),
        new("m_leonard", "Leonardo", false, "Roupa de trabalho"),
        new("m_drake", "Diego", false, "Moletom"),
        new("f_kate", "Karina", true, "Jaqueta e jeans"),
        new("f_megan", "Marina", true, "Casual"),
        new("f_sophie", "Sofia", true, "Esportiva"),
    ];

    public const string Default = "m_remy";

    public static bool IsValid(string? id) => id is not null && All.Any(e => e.Id == id);
    public static string Normalize(string? id) => IsValid(id) ? id! : Default;
}
