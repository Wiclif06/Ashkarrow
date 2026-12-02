namespace Ashkarrow.Api.Domain;

public static class RoleNames
{
    public const string Owner = "Owner";
    public const string Admin = "Admin";
    public const string Moderator = "Moderator";
    public const string Support = "Support";
    public const string Player = "Player";
}

/// <summary>Permission keys. Each role holds a configurable set of these; Owner implicitly holds all.</summary>
public static class Permissions
{
    public const string PlayersView = "players.view";
    public const string PlayersInventoryView = "players.inventory.view";
    public const string PlayersInventoryEdit = "players.inventory.edit";
    public const string PlayersMoney = "players.money";
    public const string PlayersKick = "players.kick";
    public const string PlayersBan = "players.ban";
    /// <summary>Teleport, revive, heal, spectate.</summary>
    public const string PlayersCommands = "players.commands";
    /// <summary>Admin invisibility / invincibility.</summary>
    public const string AdminModes = "players.admin_modes";
    public const string PunishmentsView = "punishments.view";
    public const string VehiclesManage = "vehicles.manage";
    public const string BasesManage = "bases.manage";
    public const string BasesPassword = "bases.password";
    public const string ConfigEdit = "config.edit";
    public const string RolesManage = "roles.manage";
    public const string LogsView = "logs.view";

    public static readonly string[] All =
    [
        PlayersView, PlayersInventoryView, PlayersInventoryEdit, PlayersMoney, PlayersKick, PlayersBan,
        PlayersCommands, AdminModes, PunishmentsView, VehiclesManage, BasesManage, BasesPassword,
        ConfigEdit, RolesManage, LogsView,
    ];

    public static IEnumerable<Role> DefaultRoles() =>
    [
        new() { Name = RoleNames.Owner, Rank = 100, PermissionsCsv = string.Join(',', All) },
        new() { Name = RoleNames.Admin, Rank = 80, PermissionsCsv = string.Join(',', All.Where(p => p != RolesManage)) },
        new()
        {
            Name = RoleNames.Moderator, Rank = 60,
            PermissionsCsv = string.Join(',', PlayersView, PlayersInventoryView, PlayersKick, PlayersBan,
                PlayersCommands, PunishmentsView, LogsView),
        },
        new()
        {
            Name = RoleNames.Support, Rank = 40,
            PermissionsCsv = string.Join(',', PlayersView, PlayersInventoryView, PlayersCommands, PunishmentsView),
        },
        new() { Name = RoleNames.Player, Rank = 0, PermissionsCsv = "" },
    ];
}
