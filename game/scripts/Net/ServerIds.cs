using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.Net;

/// <summary>
/// Player IDs: a short number for every account that ever joined this server, kept in local/player-ids.json. The
/// Owner is always ID 1 (full permission); everybody else gets the next free number (2, 3, …) on their first join.
/// Staff use the ID to ban, kick, teleport and give bases (/ban 7, /darbase 7 pequena_1, …), online or not.
/// </summary>
public partial class ServerGame
{
    sealed class IdBook
    {
        public int Next { get; set; } = 2;
        public Dictionary<string, int> Ids { get; set; } = new();       // account id → player id
        public Dictionary<string, string> Names { get; set; } = new();  // account id → last known name
    }

    IdBook? _idBook;
    static string IdFile => LocalFile("player-ids.json");

    IdBook Ids
    {
        get
        {
            if (_idBook is not null) return _idBook;
            try { _idBook = File.Exists(IdFile) ? JsonSerializer.Deserialize<IdBook>(File.ReadAllText(IdFile)) : null; }
            catch (Exception e) { GD.PushWarning("[ids] " + e.Message); }
            return _idBook ??= new IdBook();
        }
    }

    void SaveIds()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(IdFile)!);
            File.WriteAllText(IdFile, JsonSerializer.Serialize(Ids, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) { GD.PushWarning("[ids] " + e.Message); }
    }

    /// <summary>The player's ID, given on the first join (the Owner always holds 1).</summary>
    int AssignId(ServerPlayer p)
    {
        var key = p.AccountId.ToString();
        var book = Ids;
        if (p.Role == "Owner")
        {
            // Whoever held 1 before (should not happen) moves to a new number.
            foreach (var other in book.Ids.Where(kv => kv.Value == 1 && kv.Key != key).Select(kv => kv.Key).ToList()) book.Ids[other] = book.Next++;
            book.Ids[key] = 1;
        }
        else if (!book.Ids.TryGetValue(key, out var have) || have == 1) book.Ids[key] = book.Next++;
        book.Names[key] = p.Name;
        SaveIds();
        return book.Ids[key];
    }

    /// <summary>Test hook: give the player their ID again (after a role change).</summary>
    public int DebugReassignId(int peer) => _players.TryGetValue(peer, out var p) ? p.GameId = AssignId(p) : 0;

    ServerPlayer? OnlineById(int id) => _players.Values.FirstOrDefault(p => p.GameId == id);

    Guid? AccountById(int id) => Ids.Ids.FirstOrDefault(kv => kv.Value == id).Key is { } k && Guid.TryParse(k, out var g) ? g : null;

    string NameById(int id) => OnlineById(id)?.Name ?? (Ids.Ids.FirstOrDefault(kv => kv.Value == id).Key is { } k ? Ids.Names.GetValueOrDefault(k, $"ID {id}") : $"ID {id}");

    static bool TryId(string text, out int id) => int.TryParse(text.TrimStart('#'), out id) && id > 0;

    /// <summary>Player commands everybody has: /id. Returns true when handled.</summary>
    bool TryPlayerCommand(ServerPlayer p, string cmd, string arg)
    {
        switch (cmd)
        {
            case "id":
                Notice(p, $"Seu ID: {p.GameId}");
                return true;
            case "base":
                BaseCommand(p, arg);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Staff commands by ID (Owner/Admin). Returns true when handled.</summary>
    async System.Threading.Tasks.Task<bool> TryIdCommand(ServerPlayer p, string cmd, string arg)
    {
        var a = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        switch (cmd)
        {
            case "ids":
                Notice(p, "Online: " + string.Join("  ·  ", _players.Values.OrderBy(o => o.GameId).Select(o => $"#{o.GameId} {o.Name}")));
                return true;
            case "kick" or "expulsar":
            {
                if (a.Length < 1 || !TryId(a[0], out var id)) { Notice(p, "Use: /kick ID [motivo]"); return true; }
                if (OnlineById(id) is not { } t) { Notice(p, $"ID {id} não está online."); return true; }
                if (t.GameId == 1) { Notice(p, "O dono não pode ser expulso."); return true; }
                KickPeer(t, "Expulso pela staff: " + (a.Length > 1 ? string.Join(' ', a[1..]) : "sem motivo"));
                Notice(p, $"{t.Name} (#{id}) foi expulso.");
                return true;
            }
            case "ban" or "banir":
            {
                if (a.Length < 1 || !TryId(a[0], out var id)) { Notice(p, "Use: /ban ID [horas] [motivo]  (sem horas = permanente)"); return true; }
                if (id == 1) { Notice(p, "O dono não pode ser banido."); return true; }
                if (AccountById(id) is not { } acc) { Notice(p, $"Nenhum jogador com ID {id}."); return true; }
                double? hours = a.Length > 1 && double.TryParse(a[1].Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var h) && h > 0 ? h : null;
                var reason = string.Join(' ', a.Skip(hours is null ? 1 : 2));
                if (reason == "") reason = "banido pela staff";
                try { await _api.StaffBan(p.AccountId, acc, reason, hours); }
                catch (BackendException e) { Notice(p, "Falhou: " + e.Message); return true; }
                if (OnlineById(id) is { } t) KickPeer(t, "Banido: " + reason);
                Notice(p, $"{NameById(id)} (#{id}) banido{(hours is { } hh ? $" por {hh:0} h" : " permanentemente")}.");
                return true;
            }
            case "unban" or "desbanir":
            {
                if (a.Length < 1 || !TryId(a[0], out var id)) { Notice(p, "Use: /unban ID"); return true; }
                if (AccountById(id) is null) { Notice(p, $"Nenhum jogador com ID {id}."); return true; }
                try { await _api.StaffUnban(p.AccountId, NameById(id)); Notice(p, $"#{id} desbanido."); }
                catch (BackendException e) { Notice(p, "Falhou: " + e.Message); }
                return true;
            }
            case "ir" or "goto":
            {
                if (a.Length < 1 || !TryId(a[0], out var id) || OnlineById(id) is not { } t) { Notice(p, "Use: /ir ID (jogador online)"); return true; }
                StaffTeleport(p, t.Pos + new Vector3(1.5f, 0.2f, 0));
                return true;
            }
            case "puxar" or "bring":
            {
                if (a.Length < 1 || !TryId(a[0], out var id) || OnlineById(id) is not { } t) { Notice(p, "Use: /puxar ID (jogador online)"); return true; }
                StaffTeleport(t, p.Pos + new Vector3(1.5f, 0.2f, 0));
                return true;
            }
            case "darbase":
            {
                if (a.Length < 2 || !TryId(a[0], out var id)) { Notice(p, $"Use: /darbase ID tipo   (tipos: {string.Join(", ", Ashkarrow.World.BasePrefabs.All.Keys)})"); return true; }
                if (AccountById(id) is null) { Notice(p, $"Nenhum jogador com ID {id}."); return true; }
                PlaceBase(p, a[1].ToLowerInvariant(), id);
                return true;
            }
            default:
                return false;
        }
    }
}
