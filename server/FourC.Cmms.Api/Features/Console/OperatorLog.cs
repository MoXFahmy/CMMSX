using System.Text.Json;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Platform;

namespace FourC.Cmms.Api.Features;

/// <summary>The operator console's activity log (0.29.4).</summary>
public static class OperatorLog
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Adds an entry for one thing an operator did; the caller saves it with the change itself.</summary>
    public static OperatorLogEntry Add(CmmsDbContext db, string operatorName, Guid? operatorId, string action, Guid? clientId, string? clientName,
        object? changes = null, string? reason = null)
    {
        var entry = new OperatorLogEntry
        {
            At = DateTimeOffset.UtcNow, OperatorId = operatorId, OperatorName = operatorName, Action = action, ClientId = clientId, ClientName = clientName,
            Changes = changes is null ? null : JsonSerializer.Serialize(changes, Json), Reason = reason,
        };
        db.OperatorLogEntries.Add(entry);
        return entry;
    }
}
