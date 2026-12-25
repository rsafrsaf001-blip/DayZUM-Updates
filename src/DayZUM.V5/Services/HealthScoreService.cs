using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

public sealed record HealthFactor(string Name, string Status, int Weight, int? Score, string Explanation);
public sealed record HealthScoreResult(int? Score, IReadOnlyList<HealthFactor> Factors, string Summary);

/// <summary>Transparent weighted operational signal; unknown inputs are excluded from the denominator.</summary>
public static class HealthScoreService
{
    public static HealthScoreResult Calculate(ProcessSnapshot? server, bool serverPathConfigured, bool rconConfigured, bool rconConnected,
        bool monitoringEnabled, bool monitorHealthy, int errorsLast15Minutes, bool hasSnapshot, bool logSourcesAvailable = true)
    {
        var factors = new List<HealthFactor>();
        if (!serverPathConfigured || server is null)
            factors.Add(new("Server process", "Unknown", 40, null, "Server executable path or process state is unavailable; not scored."));
        else if (server.Running)
            factors.Add(new("Server process", "Running", 40, 100, "Configured DayZ server process is running."));
        else
            factors.Add(new("Server process", "Stopped", 40, 70, "Server is stopped. This is an availability signal, not proof of a fault."));

        if (!rconConfigured) factors.Add(new("BattlEye RCon", "Unknown", 20, null, "RCon is disabled or not configured; not scored."));
        else factors.Add(rconConnected
            ? new("BattlEye RCon", "Connected", 20, 100, "The local BattlEye RCon session is connected.")
            : new("BattlEye RCon", "Disconnected", 20, 40, "RCon is configured but no live session is available."));

        if (!monitoringEnabled || !monitorHealthy || !logSourcesAvailable)
            factors.Add(new("Log error rate", "Unknown", 25, null, "Live log files are unavailable or monitoring is disabled; not scored."));
        else
        {
            var score = errorsLast15Minutes switch { 0 => 100, <= 2 => 85, <= 5 => 65, <= 10 => 45, _ => 20 };
            factors.Add(new("Log error rate", errorsLast15Minutes == 0 ? "No classified errors" : $"{errorsLast15Minutes} recent error(s)", 25, score,
                "Count of classified evidence lines in the rolling 15-minute window; classification is heuristic."));
        }

        factors.Add(monitoringEnabled
            ? new("Investigator monitor", monitorHealthy ? "Monitoring" : "Degraded", 10, monitorHealthy ? 100 : 35, "File tail and process monitor status.")
            : new("Investigator monitor", "Unknown", 10, null, "Monitoring is disabled; not scored."));
        factors.Add(hasSnapshot
            ? new("Time Machine", "Snapshot available", 5, 100, "At least one readable snapshot manifest is available; payload integrity is checked separately before restore.")
            : new("Time Machine", "Unknown", 5, null, "No snapshot is available; not treated as a runtime defect."));

        var known = factors.Where(x => x.Score.HasValue).ToArray();
        var totalWeight = known.Sum(x => x.Weight);
        var overall = totalWeight == 0 ? (int?)null : (int)Math.Round(known.Sum(x => x.Score!.Value * x.Weight) / (double)totalWeight, MidpointRounding.AwayFromZero);
        return new(overall, factors, overall is null ? "Health score unavailable: no scoreable signals." : $"Operational health score: {overall}/100 using {known.Length} known factor(s). Unknown factors are excluded, not penalized.");
    }
}
