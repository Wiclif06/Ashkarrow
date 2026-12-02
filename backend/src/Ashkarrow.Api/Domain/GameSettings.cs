using System.ComponentModel.DataAnnotations;

namespace Ashkarrow.Api.Domain;

public enum PerspectiveMode { FirstAndThird, FirstPersonOnly, ThirdPersonOnly }
public enum WeatherMode { Dynamic, Clear, Rain, Fog, Storm }

public class RaidWindow
{
    /// <summary>Day of week; null = every day.</summary>
    public DayOfWeek? Day { get; set; }
    /// <summary>Start hour (0-23) in the server time zone.</summary>
    public int StartHour { get; set; }
    /// <summary>End hour (1-24), exclusive. Windows may wrap midnight (e.g. 20 → 2).</summary>
    public int EndHour { get; set; }
}

/// <summary>Single-row table with every server rule an administrator can change at runtime.</summary>
public class GameSettings
{
    [Key] public int Id { get; set; } = 1;

    // World
    [MaxLength(64)] public string ServerName { get; set; } = "Ashkarrow";
    public int MaxPlayers { get; set; } = 100;
    public PerspectiveMode Perspective { get; set; } = PerspectiveMode.FirstAndThird;
    public WeatherMode Weather { get; set; } = WeatherMode.Dynamic;
    /// <summary>In-game minutes per real minute.</summary>
    public double WorldTimeScale { get; set; } = 6;
    /// <summary>Fixed world hour (0-24) or null for normal cycle.</summary>
    public double? FixedWorldHour { get; set; }
    [MaxLength(64)] public string TimeZoneId { get; set; } = "UTC";

    // Multipliers
    public double LootMultiplier { get; set; } = 1;
    public double XpMultiplier { get; set; } = 1;
    public double PvpDamageMultiplier { get; set; } = 1;
    public double PveDamageMultiplier { get; set; } = 1;
    public double C4DamageMultiplier { get; set; } = 1;
    public double BaseHpMultiplier { get; set; } = 1;
    public double InfectedDensity { get; set; } = 1;
    public double EventFrequency { get; set; } = 1;

    // Loot
    public int LootRespawnMinutes { get; set; } = 360;
    public int CorpseDespawnMinutes { get; set; } = 60;

    // Raid rules
    public bool RaidingEnabled { get; set; } = true;
    /// <summary>JSON array of <see cref="RaidWindow"/>; empty = raids allowed at any time.</summary>
    public List<RaidWindow> RaidWindows { get; set; } = [];
    public int NewPlayerProtectionHours { get; set; } = 24;
    public bool OfflineProtectionEnabled { get; set; }
    /// <summary>Damage multiplier applied when every member of the base is offline (0 = immune).</summary>
    public double OfflineDamageMultiplier { get; set; } = 0.5;
    /// <summary>Structures cannot be repaired for this many seconds after taking damage.</summary>
    public int RepairBlockedAfterDamageSeconds { get; set; } = 30;

    // Bases & upkeep
    public int MaxBasesPerPlayer { get; set; } = 2;
    public int InitialUpkeepHours { get; set; } = 72;
    /// <summary>Percentage of max HP lost per hour once upkeep has expired.</summary>
    public double DecayPercentPerHour { get; set; } = 2;
    /// <summary>Bases unpaid for this long are deleted.</summary>
    public int AbandonedDeleteHours { get; set; } = 168;

    // Anti-cheat
    /// <summary>Maximum plausible speed in m/s (fastest vehicle + margin).</summary>
    public double MaxPlausibleSpeed { get; set; } = 60;

    // Economy
    public long StartingWallet { get; set; } = 250;
}
