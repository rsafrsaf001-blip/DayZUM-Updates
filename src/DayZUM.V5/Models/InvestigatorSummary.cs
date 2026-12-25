namespace DayZUM.V5.Models;

public sealed record InvestigatorSummary(DateTimeOffset Time, string Category, string Title, string Message);
public sealed record SafeRepairResult(bool Success, int RepairsApplied, IReadOnlyList<string> Repairs, IReadOnlyList<string> ReviewItems, string Message);
