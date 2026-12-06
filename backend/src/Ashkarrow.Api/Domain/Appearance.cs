using System.Text.Json;

namespace Ashkarrow.Api.Domain;

/// <summary>
/// Playable survivor models a player can pick in the game menu (5 men, 3 women). The id is stored in
/// <see cref="Character.AppearanceJson"/> as <c>{"model":"..."}</c> and replicated to other players by the game server.
/// </summary>
public static class Appearance
{
    public static readonly string[] Models = ["m_remy", "m_brian", "m_josh", "m_leonard", "m_drake", "f_kate", "f_megan", "f_sophie", "f_lara"];
    public const string DefaultModel = "m_remy";

    public static bool IsValid(string? model) => model is not null && Models.Contains(model);

    public static string ModelOf(Character c)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(c.AppearanceJson) ? "{}" : c.AppearanceJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("model", out var m)
                && m.ValueKind == JsonValueKind.String && IsValid(m.GetString()))
                return m.GetString()!;
        }
        catch (JsonException) { }
        return DefaultModel;
    }

    public static void SetModel(Character c, string model)
    {
        if (!IsValid(model)) throw new ArgumentException("Unknown model.", nameof(model));
        c.AppearanceJson = JsonSerializer.Serialize(new { model });
    }
}
