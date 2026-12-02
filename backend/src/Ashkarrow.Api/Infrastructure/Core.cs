using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Ashkarrow.Api.Data;
using Ashkarrow.Api.Domain;

namespace Ashkarrow.Api.Infrastructure;

/// <summary>Expected rule violation. Mapped to a JSON error response with the given HTTP status.</summary>
public class GameException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;

    public static GameException NotFound(string what) => new(404, "not_found", $"{what} not found.");
    public static GameException Forbidden(string code, string message) => new(403, code, message);
    public static GameException Invalid(string code, string message) => new(400, code, message);
    public static GameException Conflict(string code, string message) => new(409, code, message);
}

public record ErrorResponse(string Error, string Message);

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public static string Serialize(object? o) => JsonSerializer.Serialize(o, Options);
}

public readonly record struct Actor(Guid? AccountId, string Name)
{
    public static readonly Actor System = new(null, "system");
    public static Actor GameServer(string serverName) => new(null, $"server:{serverName}");
}

/// <summary>Writes the administrative/audit trail. Entries are added to the current unit of work so they are
/// committed atomically with the change they describe.</summary>
public class AuditService(GameDb db, TimeProvider clock)
{
    public void Log(Actor actor, string action, Guid? targetAccountId = null, string? targetType = null,
        string? targetId = null, object? details = null)
    {
        db.AuditLogs.Add(new AuditLog
        {
            At = clock.GetUtcNow().UtcDateTime,
            ActorAccountId = actor.AccountId,
            ActorName = actor.Name,
            Action = action,
            TargetAccountId = targetAccountId,
            TargetType = targetType,
            TargetId = targetId,
            Details = Json.Serialize(details ?? new { }),
        });
    }
}

/// <summary>
/// Exactly-once execution for game-server mutations. The dedicated server sends a unique operation id with
/// every state change; if the call is retried (timeout, reconnection, crash/restart) the stored result is
/// returned and nothing is applied twice. This is the core of the anti-duplication guarantee.
/// </summary>
public class Idempotency(GameDb db, TimeProvider clock)
{
    public async Task<T> RunAsync<T>(string operationId, string kind, Func<Task<T>> action, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(operationId) || operationId.Length is < 8 or > 80)
            throw GameException.Invalid("invalid_operation_id", "operationId must be 8-80 characters.");

        var previous = await db.ProcessedOperations.AsNoTracking().FirstOrDefaultAsync(o => o.OperationId == operationId, ct);
        if (previous is not null) return Replay<T>(previous, kind);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            var result = await action();
            db.ProcessedOperations.Add(new ProcessedOperation
            {
                OperationId = operationId, Kind = kind, ResultJson = Json.Serialize(result), At = clock.GetUtcNow().UtcDateTime,
            });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return result;
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            // Two concurrent calls with the same id: the loser replays the winner's result.
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var winner = await db.ProcessedOperations.AsNoTracking().FirstOrDefaultAsync(o => o.OperationId == operationId, ct);
            if (winner is not null) return Replay<T>(winner, kind);
            throw;
        }
        catch
        {
            db.ChangeTracker.Clear();
            throw;
        }
    }

    static T Replay<T>(ProcessedOperation op, string kind)
    {
        if (op.Kind != kind)
            throw GameException.Conflict("operation_id_reused", "This operationId was already used for a different action.");
        return JsonSerializer.Deserialize<T>(op.ResultJson, Json.Options)!;
    }
}

public static class Geometry
{
    public static double Distance(double x1, double y1, double z1, double x2, double y2, double z2)
    {
        double dx = x1 - x2, dy = y1 - y2, dz = z1 - z2;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}
