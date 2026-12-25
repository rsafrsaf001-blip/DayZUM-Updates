using System.Text.RegularExpressions;
using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

/// <summary>Local, read-only signal scanner based on V4's documented diagnostic signatures.</summary>
public sealed class LocalRptAnalyzer
{
    private sealed record Rule(string Id, Regex Pattern, string Severity, double Confidence, string Title, string Cause, string Impact, string Recommendation);

    private static readonly Rule[] Rules =
    [
        new("MISSION_SCRIPTED_VARIABLE_PERSISTENCE_CORRUPTION", Rx("Scripted variables corrupted upon"), "BLOCKER", 0.93,
            "Mission entity saved-variable restoration failed", "There may be a compatibility issue in serialization or restoration of saved entity data; this line does not identify a corrupt storage file.",
            "Entity loading may fail during mission initialization and the server may stop.", "Stop the server and create an external full copy of the mission storage folder before testing. Test a separate copy with a new storage folder. Do not delete storage_1 automatically."),
        new("MEMORY_ALLOCATION_FAILURE", Rx("\\bOut of memory\\b|\\bCannot allocate memory\\b|VirtualAlloc.*failed"), "BLOCKER", 0.97,
            "Memory allocation failure", "DayZ or Windows could not allocate the requested memory.", "The server or client may stop or become unstable.", "Check RAM, the page file, and preceding log lines. Do not change memory settings automatically."),
        new("NATIVE_CRASH_FAULT", Rx("Fault address:[ ]*[0-9A-F]{6,}|Exception code:[ ]*0xC0000005|Access violation"), "BLOCKER", 0.92,
            "DayZ native crash signal", "The log contains a fault or access violation. Review the nearby stack trace to identify the path.", "The DayZ process may terminate immediately.", "Open the log, inspect the stack trace, and retain the MDMP file. This text scanner does not analyze binary MDMP files."),
        new("CLIENT_DATA_VERIFICATION_KICK", Rx("Warning\\s*\\(0x00040073\\)|Data verification error|Client is missing a mod which is on the server"), "WARNING", 0.99,
            "Client kicked during mod data verification", "The client reports that a mod or PBO required by the server is missing from the loaded mod set.", "A player may reach the loading screen and then be kicked before entering the world.", "Compare the mod version and PBO files, allow Steam to finish downloading, and use the Launcher mod selection before joining."),
        new("MISSING_PBO", Rx("Missing PBO[^\\r\\n]*\\((?<path>[^)]+\\.pbo)\\)"), "WARNING", 0.99,
            "Required PBO is missing", "The log identifies a PBO file that the client could not verify.", "The client may be kicked during data verification.", "Verify that the same Workshop version is installed and loaded on both sides. Do not copy an individual PBO from an untrusted source."),
        new("MISSING_REQUIRED_ADDON", Rx("Addon\\s+['\"](?<addon>[^'\"]+)['\"]\\s+requires addon\\s+['\"](?<required>[^'\"]+)['\"]"), "WARNING", 0.99,
            "Required addon dependency is missing", "The log names the required and dependent addons, but does not identify the provider Workshop ID.",
            "The addon may fail to load, or the client or server may fail to start.", "Use the addon name to review metadata and load order. Do not guess a Workshop ID or stop/delete a mod based on this line alone."),
        new("SCRIPT_ERROR", Rx("\\bScript Error\\b|\\bError in (?:expression|script)\\b"), "WARNING", 0.86,
            "Script execution error", "An error was logged during script execution.", "A feature, task, or mod script may fail. Repeated errors may affect stability.", "Inspect the source and surrounding stack trace. Do not attribute the error to a mod unless the path and evidence support it."),
        new("MISSING_CONFIG_ENTRY", Rx("\\bNo entry\\s+['\"]|\\bMissing configuration entry\\b"), "WARNING", 0.79,
            "Missing configuration entries", "The engine tried to read configuration properties that do not exist.", "Repeated messages may result from a configuration or version difference.", "Review the entry name and context. Do not create values or replace XML automatically."),
        new("FILE_OPEN_FAILURE", Rx("\\bCannot open file\\b|\\bFailed to open file\\b"), "WARNING", 0.82,
            "Could not open a required file", "A file could not be accessed, its path is incorrect, or it does not exist.", "The resource or dependent feature may not load.", "Check the path, permissions, and file existence. If the file is from Workshop, verify the original download."),
        new("RESOURCE_LOAD_FAILURE", Rx("\\bFailed to load\\b|\\bCannot load\\b"), "WARNING", 0.76,
            "Resource load failure", "The engine logged a resource loading failure.", "The resource or dependent component may not work.", "Review the resource and nearby lines. This signal alone does not identify the responsible mod."),
        new("ADDON_CONFLICT_SIGNAL", Rx("\\bConflicting addon\\b|\\bAddon\\b.*\\balready exists\\b"), "WARNING", 0.74,
            "Possible addon conflict signal", "The log contains an explicit phrase indicating a conflicting or duplicate addon declaration.", "Addon declarations may overlap or be duplicated.", "Compare the addon, load order, and logs. Do not stop or delete a mod based on this phrase alone."),
        new("BATTLEYE_SIGNAL", Rx("\\bBattlEye\\b.*\\b(kick|blocked|failed|timeout)\\b"), "INFO", 0.72,
            "BattlEye connection or restriction event", "The log contains a BattlEye-related event.", "A client connection may be affected; this does not prove a server crash.", "Compare the BattlEye log and timestamps before changing server or client settings.")
    ];

    private const long MaxFileBytes = 100L * 1024 * 1024;

    public async Task<LocalLogAnalysisResult> AnalyzeAsync(IEnumerable<string> filePaths, CancellationToken cancellationToken = default)
    {
        var scanned = new List<string>();
        var skipped = new List<string>();
        var groups = new Dictionary<string, LogFinding>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in filePaths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(path)) { skipped.Add($"{path}: not found"); continue; }
            var info = new FileInfo(path);
            if (info.Length > MaxFileBytes) { skipped.Add($"{path}: larger than 100 MB"); continue; }
            try
            {
                using var reader = new StreamReader(path);
                var lineNumber = 0;
                while (await reader.ReadLineAsync(cancellationToken) is { } line)
                {
                    lineNumber++;
                    foreach (var rule in Rules)
                    {
                        var match = rule.Pattern.Match(line);
                        if (!match.Success) continue;
                        var normalized = Regex.Replace(line.Trim(), @"\s+", " ").ToLowerInvariant();
                        var key = rule.Id + "|" + path + "|" + (rule.Id == "MISSING_CONFIG_ENTRY" ? "grouped" : normalized);
                        if (groups.TryGetValue(key, out var old))
                            groups[key] = old with { Occurrences = old.Occurrences + 1, LastLineNumber = lineNumber };
                        else
                            groups[key] = new(rule.Id, rule.Severity, rule.Confidence, rule.Title, rule.Cause, rule.Impact,
                                rule.Recommendation, path, lineNumber, lineNumber, 1, line);
                    }
                }
                scanned.Add(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped.Add($"{path}: {ex.Message}");
            }
        }

        var findings = groups.Values.OrderBy(f => f.Severity == "BLOCKER" ? 0 : f.Severity == "WARNING" ? 1 : 2)
            .ThenBy(f => f.FilePath, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.LineNumber).ToArray();
        return new(findings, scanned, skipped, scanned.Count > 0 && skipped.Count == 0,
            "Confidence scores are rule-based estimates, not calibrated statistical probabilities. No findings do not prove that the server is error-free.");
    }

    private static Regex Rx(string pattern) => new(pattern, RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
