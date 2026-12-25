namespace DayZUM.V5.Models;

public sealed record ModInspection(
    string Path,
    string Folder,
    string RegisteredId,
    string PublishedId,
    string Name,
    bool IsActive,
    bool FolderExists,
    bool MetadataAvailable,
    IReadOnlyList<string> Dependencies,
    IReadOnlyList<string> PboNames,
    int PboCount,
    IReadOnlyList<string> ZeroBytePbos,
    int KeyCount,
    int SignatureCount,
    string Status)
{
    public string PreviewImagePath { get; init; } = string.Empty;
}

public sealed record ModFinding(
    string RuleId,
    string Severity,
    string Title,
    string Cause,
    string Impact,
    string Recommendation,
    double Confidence,
    string Evidence,
    string FilePath = "",
    string WorkshopId = "");

public sealed record ModAnalysisResult(
    IReadOnlyList<string> RecommendedActiveOrder,
    IReadOnlyList<ModFinding> Findings,
    bool CanProduceOrder);

public sealed record ParityDifference(string RelativePath, string Difference);
public sealed record ParityResult(bool Success, int MatchingFiles, int DifferentFiles, int MissingFiles, int ExtraFiles, IReadOnlyList<ParityDifference> Differences);

public sealed record XmlValidationResult(bool IsValid, string Message, int? Line = null, int? Column = null);

public sealed record LogFinding(
    string RuleId,
    string Severity,
    double Confidence,
    string Title,
    string Cause,
    string Impact,
    string Recommendation,
    string FilePath,
    int LineNumber,
    int LastLineNumber,
    int Occurrences,
    string Evidence);

public sealed record LocalLogAnalysisResult(
    IReadOnlyList<LogFinding> Findings,
    IReadOnlyList<string> FilesScanned,
    IReadOnlyList<string> SkippedFiles,
    bool IsComplete,
    string ConfidenceNote);
