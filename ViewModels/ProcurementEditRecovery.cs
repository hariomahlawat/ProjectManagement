using System.Text.Json;

namespace ProjectManagement.ViewModels;

// What was typed in the procurement form when the save was refused. The form that opens next
// for the same project shows it again, on Project Overview and on the briefing desk alike.
public static class ProcurementEditRecovery
{
    public const string TempDataKey = "ProcurementEdit.Typed";

    // A form that never opens again must not surprise anyone with old entries later.
    private static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(10);

    private sealed record Payload(int ProjectId, Dictionary<string, string> Typed, DateTime KeptUtc);

    public static string Write(int projectId, Dictionary<string, string> typed)
        => JsonSerializer.Serialize(new Payload(projectId, typed, DateTime.UtcNow));

    /// <summary>The typed values by field name, or null when there are none for this project.</summary>
    public static IReadOnlyDictionary<string, string>? Read(string? stored, int projectId)
    {
        if (string.IsNullOrEmpty(stored))
        {
            return null;
        }

        try
        {
            var payload = JsonSerializer.Deserialize<Payload>(stored);
            return payload?.ProjectId == projectId && DateTime.UtcNow - payload.KeptUtc < KeepFor ? payload.Typed : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
