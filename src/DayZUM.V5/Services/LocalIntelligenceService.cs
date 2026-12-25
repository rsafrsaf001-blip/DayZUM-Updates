using System.IO.Compression;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

public sealed record KnowledgeEntry(DateTimeOffset CreatedAt, string Category, string Title, string Details, string EvidencePath);

/// <summary>Local, read-only evidence collection for diagnostics, simulator previews, digital-twin snapshots and persistent notes.</summary>
public sealed class LocalIntelligenceService
{
    private readonly AppSettings _settings;
    private readonly ServerProcessService _server;
    private readonly LocalRptAnalyzer _rpt;
    private readonly XmlValidationService _xml;
    private readonly string _knowledgePath;
    private readonly SinglePreviousVersionFileStore _knowledgeStore = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public LocalIntelligenceService(AppSettings settings, ServerProcessService server)
    {
        _settings = settings;
        _server = server;
        _rpt = new LocalRptAnalyzer();
        _xml = new XmlValidationService();
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DayZ Ultimate Manager V5", "Knowledge");
        // Defer directory creation until a write is requested so diagnostics cannot block app startup.
        _knowledgePath = Path.Combine(root, "knowledge.json");
    }

    public string GetDigitalTwinSnapshot()
    {
        var server = _server.GetServerSnapshot();
        var game = _server.GetGameSnapshot();
        var now = DateTimeOffset.Now;
        return $"Digital twin snapshot · {now:yyyy-MM-dd HH:mm:ss}\n" +
               $"Server: {(server.Running ? "Running" : "Stopped")} | PID: {server.ProcessId?.ToString() ?? "—"} | RAM: {(server.Running ? $"{server.WorkingSetBytes / 1048576d:N0} MB" : "—")}\n" +
               $"Game: {(game.Running ? "Running" : "Stopped")} | PID: {game.ProcessId?.ToString() ?? "—"}\n" +
               $"Server path: {(_settings.ServerExecutablePath.Length > 0 ? _settings.ServerExecutablePath : "Not set")}\n" +
               $"Profiles: {(_settings.ProfilesDirectory.Length > 0 ? _settings.ProfilesDirectory : "Not set")}\n" +
               "Data freshness: this snapshot reflects its creation time only; continuous background monitoring is not enabled.\n" +
               "Relationships: launch settings → server process → Profiles and log files. In-game connectivity cannot be inferred from the process being alive.";
    }

    public async Task<string> RunSimulatorAsync(CancellationToken ct = default)
    {
        var lines = new List<string> { $"Static simulator preview · {DateTimeOffset.Now:HH:mm:ss}", "DayZ is not launched and no files are modified." };
        var root = _settings.ProfilesDirectory;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            lines.Add("Warning: the Profiles path is not set or does not exist; its configuration could not be inspected.");
        else
        {
            var enumeration = await Task.Run(() => EnumerateFilesBounded(root, ["*.xml"], 250, 250, ct), ct);
            var files = enumeration.Files;
            if (!enumeration.IsComplete) lines.Add("XML enumeration note: " + enumeration.Warning);
            var valid = 0; var invalid = 0;
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                var result = await _xml.ValidateFileAsync(file, ct);
                if (result.IsValid) valid++; else invalid++;
                if (!result.IsValid) lines.Add($"Invalid XML: {file} — {result.Message}");
            }
            lines.Add($"XML scan: {files.Length} files | Valid: {valid} | Invalid: {invalid}" + (files.Length == 250 ? " | 250-file limit reached" : ""));
        }
        var server = _server.GetServerSnapshot();
        lines.Add($"Server process state at preview time: {(server.Running ? "Running" : "Stopped")}");
        lines.Add("Simulation limits: file inspection alone cannot establish runtime safety or guarantee crash prevention.");
        return string.Join(Environment.NewLine, lines);
    }

    public async Task<string> RunInvestigationAsync(CancellationToken ct = default)
    {
        var profile = _settings.ProfilesDirectory;
        if (string.IsNullOrWhiteSpace(profile) || !Directory.Exists(profile))
            return "Investigation could not start: set a valid Profiles path in Settings first.";
        var logEnumeration = await Task.Run(() => EnumerateRecentFiles(profile, 12, 5000, ct), ct);
        var files = logEnumeration.Files;
        if (files.Length == 0) return "No RPT or LOG files were found in the selected Profiles path.";
        var result = await _rpt.AnalyzeAsync(files, ct);
        var output = new List<string> { $"Local investigation · Files scanned: {result.FilesScanned.Count} · Findings: {result.Findings.Count}", result.ConfidenceNote };
        foreach (var finding in result.Findings.Take(30))
            output.Add($"[{finding.Severity}] {finding.Title} | {finding.FilePath}:{finding.LineNumber} | Occurrences: {finding.Occurrences}\nCause: {finding.Cause}\nRecommendation: {finding.Recommendation}");
        foreach (var skipped in result.SkippedFiles) output.Add("Skipped: " + skipped);
        if (result.Findings.Count == 0) output.Add("No known signatures were found in the inspected files. This does not prove that the server is error-free.");
        return string.Join(Environment.NewLine + Environment.NewLine, output);
    }

    public async Task<string> GetPerformanceSnapshotAsync()
    {
        var server = _server.GetServerSnapshot();
        var game = _server.GetGameSnapshot();
        using var manager = Process.GetCurrentProcess();
        var totalMemory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var lines = new List<string>
        {
            $"Deep performance snapshot · {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}",
            totalMemory > 0 ? $"Host memory visible to .NET: {totalMemory / 1073741824d:N1} GB" : "Host memory capacity: unavailable",
            $"V5 Manager: working set {manager.WorkingSet64 / 1048576d:N0} MB · cumulative CPU {manager.TotalProcessorTime.TotalSeconds:N1}s · threads {manager.Threads.Count} · handles {SafeHandleCount(manager)}",
            server.Running ? $"DayZ Server: PID {server.ProcessId} · working set {server.WorkingSetBytes / 1048576d:N0} MB" : "DayZ Server: stopped",
            game.Running ? $"DayZ Client: PID {game.ProcessId} · working set {game.WorkingSetBytes / 1048576d:N0} MB" : "DayZ Client: stopped"
        };

        foreach (var (name, pid) in new[] { (Name: "DayZ Server", Pid: server.ProcessId), (Name: "DayZ Client", Pid: game.ProcessId) })
        {
            if (pid is not int processId) continue;
            try
            {
                using var process = Process.GetProcessById(processId);
                lines.Add($"{name} counters: cumulative CPU {process.TotalProcessorTime.TotalSeconds:N1}s · threads {process.Threads.Count} · handles {SafeHandleCount(process)}");
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                lines.Add($"{name} counters: process exited or counters unavailable during snapshot.");
            }
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(_settings.ServerExecutablePath))
            {
                var driveRoot = Path.GetPathRoot(Path.GetFullPath(_settings.ServerExecutablePath));
                if (!string.IsNullOrWhiteSpace(driveRoot))
                {
                    var drive = new DriveInfo(driveRoot);
                    if (drive.IsReady) lines.Add($"Server drive {drive.Name}: {drive.AvailableFreeSpace / 1073741824d:N1} GB free / {drive.TotalSize / 1073741824d:N1} GB total");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            lines.Add("Server drive capacity: unavailable.");
        }

        await Task.Yield();
        lines.Add("Metric limits: CPU is cumulative process time, not current CPU %. No reliable per-mod CPU/RAM attribution, FPS average, player latency, or network throughput is inferred from this snapshot.");
        return string.Join(Environment.NewLine, lines);
    }

    private static int SafeHandleCount(Process process)
    {
        try { return process.HandleCount; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return 0; }
    }

    public async Task<string> SaveKnowledgeAsync(string title, string details, string category = "Note")
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(details)) return "Enter a title and details before saving.";
        var entries = await ReadKnowledgeAsync();
        entries.Add(new(DateTimeOffset.Now, category, title.Trim(), details.Trim(), ""));
        var json = JsonSerializer.Serialize(entries, JsonOptions);
        await _knowledgeStore.WriteTextAsync(_knowledgePath, json);
        return $"Note saved locally. Total entries: {entries.Count}.";
    }

    public async Task<string> ReadKnowledgeSummaryAsync()
    {
        var entries = await ReadKnowledgeAsync();
        if (entries.Count == 0) return "The local knowledge base is empty. You can save a verified diagnosis or fix; guesses are never recorded as facts automatically.";
        return "Local knowledge · " + entries.Count + " entries\n" + string.Join(Environment.NewLine, entries.OrderByDescending(x => x.CreatedAt).Take(40).Select(x => $"[{x.CreatedAt:yyyy-MM-dd HH:mm}] {x.Category}: {x.Title}\n{x.Details}"));
    }

    private async Task<List<KnowledgeEntry>> ReadKnowledgeAsync()
    {
        if (!File.Exists(_knowledgePath)) return new();
        try
        {
            var info = new FileInfo(_knowledgePath);
            if (info.Length > 5 * 1024 * 1024)
                throw new InvalidDataException("The local knowledge file exceeds the 5 MB safety limit. No data was changed.");
            await using var stream = File.OpenRead(_knowledgePath);
            var loaded = await JsonSerializer.DeserializeAsync<List<KnowledgeEntry>>(stream) ?? new();
            return loaded.Where(entry => entry is not null).ToList();
        }
        catch (JsonException ex)
        {
            try { File.Move(_knowledgePath, _knowledgePath + ".corrupt", overwrite: true); }
            catch (Exception moveException) when (moveException is IOException or UnauthorizedAccessException)
            { throw new InvalidDataException("The local knowledge file is corrupt and could not be quarantined. No replacement was written.", new AggregateException(ex, moveException)); }
            throw new InvalidDataException("The local knowledge file was corrupt and has been preserved as knowledge.json.corrupt. No data was overwritten; review the preserved file before saving new notes.", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new InvalidOperationException("The local knowledge file could not be read. No replacement was written and existing data was preserved.", ex);
        }
    }

    public async Task<string> RunPreLaunchCheckAsync(CancellationToken ct = default)
    {
        var checks = new List<(string Name, bool Ok, string Detail)>();
        checks.Add(("Server executable", !string.IsNullOrWhiteSpace(_settings.ServerExecutablePath) && File.Exists(_settings.ServerExecutablePath),
            string.IsNullOrWhiteSpace(_settings.ServerExecutablePath) ? "Path not set" : _settings.ServerExecutablePath));
        checks.Add(("Server configuration", !string.IsNullOrWhiteSpace(_settings.ServerConfigFile) &&
            (Path.IsPathRooted(_settings.ServerConfigFile) ? File.Exists(_settings.ServerConfigFile) :
             (!string.IsNullOrWhiteSpace(_settings.ServerExecutablePath) && File.Exists(Path.Combine(Path.GetDirectoryName(_settings.ServerExecutablePath)!, _settings.ServerConfigFile)))), _settings.ServerConfigFile));
        checks.Add(("Profiles folder", !string.IsNullOrWhiteSpace(_settings.ProfilesDirectory) && Directory.Exists(_settings.ProfilesDirectory), _settings.ProfilesDirectory));
        checks.Add(("Workshop folder", !string.IsNullOrWhiteSpace(_settings.WorkshopDirectory) && Directory.Exists(_settings.WorkshopDirectory), _settings.WorkshopDirectory));
        checks.Add(("BattlEye folder", string.IsNullOrWhiteSpace(_settings.BattleEyeDirectory) || Directory.Exists(_settings.BattleEyeDirectory), string.IsNullOrWhiteSpace(_settings.BattleEyeDirectory) ? "Not set (optional)" : _settings.BattleEyeDirectory));
        var active = _settings.ActiveMods.ToArray();
        var serverRoot = !string.IsNullOrWhiteSpace(_settings.ServerExecutablePath) && File.Exists(_settings.ServerExecutablePath)
            ? Path.GetDirectoryName(Path.GetFullPath(_settings.ServerExecutablePath)) : null;
        var missing = active.Where(m => m is null || !PathSafety.IsSafeRelativeFolderName(m.Folder) ||
            serverRoot is null || !Directory.Exists(Path.Combine(serverRoot, m.Folder))).ToArray();
        checks.Add(("Active mods", missing.Length == 0, $"Registered: {active.Length} · Missing or unsafe folders: {missing.Length}"));
        if (Directory.Exists(_settings.ProfilesDirectory))
        {
            var enumeration = await Task.Run(() => EnumerateFilesBounded(_settings.ProfilesDirectory, ["*.xml"], 100, 100, ct), ct);
            var xmls = enumeration.Files;
            var invalid = 0;
            foreach (var file in xmls) { ct.ThrowIfCancellationRequested(); if (!(await _xml.ValidateFileAsync(file, ct)).IsValid) invalid++; }
            checks.Add(("XML health", invalid == 0 && enumeration.IsComplete, $"Inspected: {xmls.Length} · Invalid: {invalid}" + (enumeration.IsComplete ? string.Empty : " · " + enumeration.Warning)));
        }
        var lines = new List<string> { $"Pre-launch check · {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}", "This checks file and path readiness; it is not a connectivity test or a guarantee that startup will succeed." };
        lines.AddRange(checks.Select(c => $"[{(c.Ok ? "OK" : "WARNING")}] {c.Name}: {c.Detail}"));
        var blockers = checks.Count(c => !c.Ok);
        lines.Add($"Result: {checks.Count - blockers}/{checks.Count} checks passed. {(blockers == 0 ? "No blockers were found within the selected checks." : $"{blockers} items need review before launch.")}");
        return string.Join(Environment.NewLine, lines);
    }

    public async Task<string> RunConfigurationAuditAsync(CancellationToken ct = default)
    {
        var lines = new List<string> { $"Configuration audit · {DateTimeOffset.Now:HH:mm:ss}" };
        string? configPath;
        try { configPath = ResolveServerConfigPath(); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            lines.Add("[WARNING] The configured server configuration path is invalid: " + ex.Message);
            return string.Join(Environment.NewLine, lines);
        }
        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath)) lines.Add("[WARNING] serverDZ.cfg was not found or its path was not configured.");
        else
        {
            var info = new FileInfo(configPath);
            lines.Add($"Configuration file: {configPath} · {info.Length:N0} bytes · Modified {info.LastWriteTime:yyyy-MM-dd HH:mm:ss}");
            if (info.Length > 2 * 1024 * 1024)
            {
                lines.Add("[WARNING] serverDZ.cfg exceeds the 2 MB safety limit; content was not loaded.");
                return string.Join(Environment.NewLine, lines);
            }
            var content = await File.ReadAllTextAsync(configPath, ct);
            foreach (var key in new[] { "hostname", "maxPlayers", "verifySignatures", "disableVoN", "steamQueryPort", "password", "passwordAdmin" })
            {
                var present = System.Text.RegularExpressions.Regex.IsMatch(content, $@"(?im)^\s*{System.Text.RegularExpressions.Regex.Escape(key)}\s*=");
                lines.Add($"[{(present ? "PRESENT" : "MISSING")}] {key}");
            }
            // Never echo password values into UI or reports.
        }
        lines.Add($"Manager-configured server port: {_settings.ServerPort}");
        lines.Add("Note: this audit does not enforce standard values. Some keys are optional and may vary by server configuration.");
        return string.Join(Environment.NewLine, lines);
    }

    public async Task<string> GetSessionTimelineAsync(CancellationToken ct = default)
    {
        var lines = new List<string> { $"Local timeline · {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}" };
        var profile = _settings.ProfilesDirectory;
        if (string.IsNullOrWhiteSpace(profile) || !Directory.Exists(profile))
            return "Set the Profiles folder to read logs and build the timeline.";
        var enumeration = await Task.Run(() => EnumerateRecentFiles(profile, 30, 5000, ct), ct);
        var files = enumeration.Files;
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var info = new FileInfo(file);
            lines.Add($"{info.LastWriteTime:yyyy-MM-dd HH:mm:ss} · {info.Name} · {info.Length / 1024d:N1} KB");
        }
        var server = _server.GetServerSnapshot(); var game = _server.GetGameSnapshot();
        lines.Add($"Current state: server {(server.Running ? "Running" : "Stopped")}, game {(game.Running ? "Running" : "Stopped")}");
        if (!enumeration.IsComplete) lines.Add("Enumeration note: " + enumeration.Warning);
        lines.Add("This timeline is based on log-file modification times and the current process state. It is not a live session archive and does not establish when players joined.");
        return string.Join(Environment.NewLine, lines);
    }

    public async Task<string> RunAutomationSafetyAuditAsync(CancellationToken ct = default)
    {
        var lines = new List<string> { "Automation Center safety review", "No automated actions are enabled in this build: no automatic restart and no mod deletion or disabling." };
        var server = _server.GetServerSnapshot();
        lines.Add($"On-demand process monitoring: {(server.Running ? $"Server running (PID {server.ProcessId})" : "Server stopped")}");
        if (server.Running && server.ProcessId is int pid)
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                var age = DateTime.Now - proc.StartTime;
                lines.Add($"Approximate process age: {(long)age.TotalHours:00}:{age.Minutes:00}:{age.Seconds:00}");
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { lines.Add("Could not read process age; the process may have exited during the check."); }
        }
        lines.Add("Restart-loop prevention: the server is never restarted automatically. User intervention and log review are required after a crash.");
        lines.Add("Scheduled tasks and persistent background alerts require a separate lifecycle and configuration approval; they are not enabled here.");
        await Task.Yield();
        return string.Join(Environment.NewLine, lines);
    }


    public async Task<string> RunModDependencyAuditAsync(CancellationToken ct = default)
    {
        var executable = _settings.ServerExecutablePath;
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
            return "Dependency audit could not start: configure a valid DayZServer_x64.exe path first.";
        var serverRoot = Path.GetDirectoryName(Path.GetFullPath(executable));
        if (string.IsNullOrWhiteSpace(serverRoot) || !Directory.Exists(serverRoot))
            return "Dependency audit could not start: the server directory was not found.";

        var registrations = _settings.ActiveMods.Select(x => (Mod: x, IsActive: true))
            .Concat(_settings.DisabledMods.Select(x => (Mod: x, IsActive: false))).ToArray();
        if (registrations.Length == 0) return "No mod registrations are available to inspect.";

        var inspectionService = new ModInspectionService();
        var inspected = new List<ModInspection>();
        var skippedNullRegistrations = 0;
        foreach (var entry in registrations)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Mod is null)
            {
                skippedNullRegistrations++;
                continue;
            }
            var id = (entry.Mod.Id ?? string.Empty).Trim();
            var folder = (entry.Mod.Folder ?? string.Empty).Trim();
            if (id.Length < 6 || !id.All(char.IsAsciiDigit) || !PathSafety.IsSafeRelativeFolderName(folder))
                return $"Audit stopped safely: registration '{entry.Mod.Name}' has an invalid ID or unsafe folder name. No files were changed.";
            var fullPath = Path.GetFullPath(Path.Combine(serverRoot, folder));
            if (!WorkshopPathResolver.IsWithin(serverRoot, fullPath))
                return $"Audit stopped safely: registration '{entry.Mod.Name}' resolves outside the server folder. No files were changed.";
            inspected.Add(await inspectionService.InspectAsync(fullPath, id, entry.IsActive, ct));
        }

        var analysis = new ModDependencyEngine().Analyze(inspected);
        var lines = new List<string>
        {
            $"Mod conflict & dependency audit · {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}",
            $"Inspected: {inspected.Count} · Active: {inspected.Count(x => x.IsActive)} · Paused: {inspected.Count(x => !x.IsActive)}",
            $"Blockers: {analysis.Findings.Count(x => x.Severity == "BLOCKER")} · Warnings: {analysis.Findings.Count(x => x.Severity == "WARNING")}",
            analysis.CanProduceOrder ? "A deterministic active load order was derived from the inspected metadata." : "A reliable active load order could not be established.",
            "This is a read-only inspection. No load order, registration, folder, or server file was changed."
        };
        if (skippedNullRegistrations > 0) lines.Add($"[WARNING] Skipped {skippedNullRegistrations} null registration(s) from settings.");
        if (analysis.RecommendedActiveOrder.Count > 0) lines.Add("Recommended order: " + string.Join(" → ", analysis.RecommendedActiveOrder));
        foreach (var finding in analysis.Findings.Take(100))
            lines.Add($"[{finding.Severity}] {finding.Title}\nCause: {finding.Cause}\nRecommendation: {finding.Recommendation}\nEvidence: {finding.Evidence}");
        if (analysis.Findings.Count == 0) lines.Add("No known dependency/conflict rule was triggered. This does not prove runtime compatibility.");
        return string.Join(Environment.NewLine + Environment.NewLine, lines);
    }

    public async Task<string> RunWorkshopUpdatePreviewAsync(CancellationToken ct = default)
    {
        var executable = _settings.ServerExecutablePath;
        var workshopRoot = _settings.WorkshopDirectory;
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
            return "Workshop preview requires a valid DayZServer_x64.exe path in Settings.";
        if (string.IsNullOrWhiteSpace(workshopRoot) || !Directory.Exists(workshopRoot))
            return "Workshop preview requires the local Steam Workshop content directory in Settings.";
        var serverRoot = Path.GetDirectoryName(Path.GetFullPath(executable));
        if (string.IsNullOrWhiteSpace(serverRoot) || !Directory.Exists(serverRoot))
            return "The configured server directory was not found.";

        var registrations = _settings.ActiveMods.Select(x => (Mod: x, IsActive: true))
            .Concat(_settings.DisabledMods.Select(x => (Mod: x, IsActive: false))).ToArray();
        if (registrations.Length == 0) return "No registered mods are available for comparison.";
        var comparer = new WorkshopParityService();
        var lines = new List<string>
        {
            $"Workshop update preview · {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}",
            "Read-only local comparison. This does not download updates, install files, or change the server loadout."
        };
        var checkedCount = 0; var missingCount = 0; var differentCount = 0;
        foreach (var entry in registrations.Take(100))
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Mod is null)
            {
                lines.Add("[SKIPPED] A null mod registration was found in settings.");
                continue;
            }
            var id = (entry.Mod.Id ?? string.Empty).Trim();
            var folder = (entry.Mod.Folder ?? string.Empty).Trim();
            if (id.Length < 6 || !id.All(char.IsAsciiDigit) || string.IsNullOrWhiteSpace(folder)
                || folder is "." or ".." || Path.IsPathRooted(folder) || folder.Contains('/') || folder.Contains('\\') || folder.Contains(':'))
            {
                lines.Add($"[SKIPPED] {entry.Mod.Name}: invalid registration ID or unsafe folder name.");
                continue;
            }
            if (!PathSafety.IsSafeRelativeFolderName(folder))
            {
                lines.Add($"[SKIPPED] {entry.Mod.Name} [{id}]: unsafe server folder name.");
                continue;
            }
            var serverFolder = Path.GetFullPath(Path.Combine(serverRoot, folder));
            if (!WorkshopPathResolver.IsWithin(serverRoot, serverFolder))
            {
                lines.Add($"[SKIPPED] {entry.Mod.Name} [{id}]: server folder escaped the configured root.");
                continue;
            }
            var workshopFolder = WorkshopPathResolver.ResolveModDirectory(workshopRoot, id);
            if (workshopFolder is null || !Directory.Exists(serverFolder))
            {
                missingCount++;
                lines.Add($"[MISSING] {entry.Mod.Name} [{id}]: {(workshopFolder is null ? "Workshop folder not found" : "server folder not found")}. No copy was attempted.");
                continue;
            }
            try
            {
                var parity = await comparer.CompareAsync(workshopFolder, serverFolder, ct);
                checkedCount++;
                differentCount += parity.DifferentFiles + parity.MissingFiles + parity.ExtraFiles;
                var state = parity.Success ? "MATCH" : "DIFFERENT";
                lines.Add($"[{state}] {entry.Mod.Name} [{id}] ({(entry.IsActive ? "Active" : "Paused")}) · Same: {parity.MatchingFiles}, Different: {parity.DifferentFiles}, Missing on server: {parity.MissingFiles}, Extra on server: {parity.ExtraFiles}");
                foreach (var difference in parity.Differences.Take(5)) lines.Add("  • " + difference.RelativePath + " — " + difference.Difference);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                missingCount++;
                lines.Add($"[ERROR] {entry.Mod.Name} [{id}]: comparison failed for this item only: {ex.Message}");
            }
        }
        lines.Add($"Summary: Compared {checkedCount} mod(s), missing folder pairs {missingCount}, file differences {differentCount}.");
        if (registrations.Length > 100) lines.Add("Safety limit: only the first 100 registrations were inspected.");
        lines.Add("To install/update, use a separately verified workflow. This preview intentionally makes no changes.");
        return string.Join(Environment.NewLine, lines);
    }

    public async Task<string> RunHealthPredictorAsync(CancellationToken ct = default)
    {
        // This is a transparent evidence score, not a machine-learning prediction or a crash probability.
        var findings = new List<(string Name, bool Ok, int Penalty, string Evidence)>();
        var serverExe = _settings.ServerExecutablePath;
        var executableOk = !string.IsNullOrWhiteSpace(serverExe) && File.Exists(serverExe);
        findings.Add(("Server executable", executableOk, 30, executableOk ? serverExe : "The configured DayZServer_x64.exe path is missing."));

        var serverRoot = executableOk ? Path.GetDirectoryName(Path.GetFullPath(serverExe)) : null;
        var configPath = string.IsNullOrWhiteSpace(_settings.ServerConfigFile) ? null :
            (Path.IsPathRooted(_settings.ServerConfigFile) ? _settings.ServerConfigFile :
             (serverRoot is null ? null : Path.Combine(serverRoot, _settings.ServerConfigFile)));
        var configOk = !string.IsNullOrWhiteSpace(configPath) && File.Exists(configPath);
        findings.Add(("serverDZ.cfg", configOk, 15, configOk ? configPath! : "Configured serverDZ.cfg was not found."));

        var profilesOk = !string.IsNullOrWhiteSpace(_settings.ProfilesDirectory) && Directory.Exists(_settings.ProfilesDirectory);
        findings.Add(("Profiles directory", profilesOk, 10, profilesOk ? _settings.ProfilesDirectory : "Profiles directory is not configured or does not exist."));
        var workshopOk = !string.IsNullOrWhiteSpace(_settings.WorkshopDirectory) && Directory.Exists(_settings.WorkshopDirectory);
        findings.Add(("Workshop directory", workshopOk, 8, workshopOk ? _settings.WorkshopDirectory : "Workshop directory is not configured or does not exist."));

        var activeMods = _settings.ActiveMods.ToArray();
        var missingMods = 0;
        foreach (var mod in activeMods)
        {
            ct.ThrowIfCancellationRequested();
            if (mod is null || serverRoot is null || !PathSafety.IsSafeRelativeFolderName(mod.Folder) ||
                !Directory.Exists(Path.Combine(serverRoot, mod.Folder))) missingMods++;
        }
        var modsOk = missingMods == 0;
        findings.Add(("Active mod folders", modsOk, Math.Min(20, missingMods * 5),
            $"Registered active mods: {activeMods.Length}; missing or unsafe folders: {missingMods}."));

        var logFiles = Array.Empty<string>();
        if (profilesOk)
        {
            try
            {
                logFiles = EnumerateRecentFiles(_settings.ProfilesDirectory, 12, 5000, ct).Files;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                findings.Add(("Recent logs", false, 5, "Could not enumerate recent log files: " + ex.Message));
            }
        }
        if (logFiles.Length > 0)
        {
            var analysis = await _rpt.AnalyzeAsync(logFiles, ct);
            var blockers = analysis.Findings.Count(x => x.Severity == "BLOCKER");
            var warnings = analysis.Findings.Count(x => x.Severity == "WARNING");
            findings.Add(("Recent RPT/LOG signals", blockers == 0 && warnings == 0,
                Math.Min(30, blockers * 10) + Math.Min(12, warnings * 2),
                $"Scanned {analysis.FilesScanned.Count} file(s): {blockers} blocker signal(s), {warnings} warning signal(s). {analysis.ConfidenceNote}"));
        }
        else
        {
            findings.Add(("Recent RPT/LOG signals", true, 0, "No recent RPT/LOG evidence was available; no log penalty was applied."));
        }

        var score = Math.Clamp(100 - findings.Where(x => !x.Ok).Sum(x => x.Penalty), 0, 100);
        // Include warning log findings even when the overall log check is marked false.
        var level = score >= 85 ? "GOOD" : score >= 65 ? "REVIEW" : "ATTENTION REQUIRED";
        var server = _server.GetServerSnapshot();
        var game = _server.GetGameSnapshot();
        var lines = new List<string>
        {
            $"Evidence-based server health assessment · {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}",
            $"Readiness index: {score}/100 · {level}",
            $"Process state: server {(server.Running ? $"Running (PID {server.ProcessId})" : "Stopped")}; game {(game.Running ? $"Running (PID {game.ProcessId})" : "Stopped")}.",
            "Scoring: fixed penalties for missing configured paths, missing active mod folders, and known recent log signals. This is not an AI forecast, probability, or guarantee of uptime."
        };
        foreach (var item in findings)
            lines.Add($"[{(item.Ok ? "OK" : "REVIEW")}] {item.Name}: {item.Evidence}");
        lines.Add("No files, mod registrations, Workshop subscriptions, or server processes were changed.");
        return string.Join(Environment.NewLine, lines);
    }

    public async Task<string> RunDailyMaintenanceCheckAsync(CancellationToken ct = default)
    {
        var sections = new List<string>
        {
            $"On-demand safe maintenance review · {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}",
            "This performs read-only checks now. When enabled, the in-app schedule can also run once per day at the configured local time while the manager remains open.",
            await RunPreLaunchCheckAsync(ct),
            await RunConfigurationAuditAsync(ct),
            await RunAutomationSafetyAuditAsync(ct)
        };
        if (_settings.ActiveMods.Count + _settings.DisabledMods.Count > 0)
            sections.Add(await RunModDependencyAuditAsync(ct));
        sections.Add("Safety boundary: no server restart, mod removal/disable, Workshop download, installation, or file repair was performed.");
        return string.Join(Environment.NewLine + Environment.NewLine + "==============================" + Environment.NewLine + Environment.NewLine, sections);
    }

    public async Task<string> UpdateModIntelligenceDatabaseAsync(CancellationToken ct = default)
    {
        var executable = _settings.ServerExecutablePath;
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
            return "Mod intelligence database update requires a valid DayZServer_x64.exe path.";
        var serverRoot = Path.GetDirectoryName(Path.GetFullPath(executable));
        if (string.IsNullOrWhiteSpace(serverRoot) || !Directory.Exists(serverRoot))
            return "The configured server directory was not found; no database was written.";

        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DayZ Ultimate Manager V5", "ModIntelligence");
        Directory.CreateDirectory(root);
        var databasePath = Path.Combine(root, "mod-intelligence.json");
        var previous = new Dictionary<string, (string Fingerprint, string FirstSeen)>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(databasePath))
        {
            try
            {
                var databaseInfo = new FileInfo(databasePath);
                if (databaseInfo.Length > 20 * 1024 * 1024)
                    return "The local Mod Intelligence database exceeds the 20 MB safety limit. No data was changed.";
                using var document = JsonDocument.Parse(await File.ReadAllTextAsync(databasePath, ct));
                if (document.RootElement.TryGetProperty("Mods", out var modsElement) && modsElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in modsElement.EnumerateArray())
                    {
                        var id = item.TryGetProperty("Id", out var idValue) ? idValue.GetString() : null;
                        var fingerprint = item.TryGetProperty("Fingerprint", out var fpValue) ? fpValue.GetString() : null;
                        var firstSeen = item.TryGetProperty("FirstSeen", out var firstValue) ? firstValue.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(fingerprint))
                            previous[id] = (fingerprint, string.IsNullOrWhiteSpace(firstSeen) ? DateTimeOffset.Now.ToString("O") : firstSeen);
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                return "The existing local mod intelligence database could not be read safely: " + ex.Message + ". No replacement was written.";
            }
        }

        var registrations = _settings.ActiveMods.Select(x => (Mod: x, IsActive: true))
            .Concat(_settings.DisabledMods.Select(x => (Mod: x, IsActive: false))).ToArray();
        if (registrations.Length == 0) return "No registered mods are available to fingerprint.";
        var records = new List<object>();
        var skipped = 0;
        var changed = 0;
        var errors = new List<string>();
        var now = DateTimeOffset.Now.ToString("O");
        var inspector = new ModInspectionService();
        foreach (var entry in registrations.Take(100))
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Mod is null) { skipped++; continue; }
            var id = (entry.Mod.Id ?? string.Empty).Trim();
            var folder = (entry.Mod.Folder ?? string.Empty).Trim();
            if (id.Length < 6 || !id.All(char.IsAsciiDigit) || !PathSafety.IsSafeRelativeFolderName(folder) ||
                Path.IsPathRooted(folder) || folder.Contains('/') || folder.Contains('\\') || folder.Contains(':'))
            { skipped++; continue; }
            var modPath = Path.Combine(serverRoot, folder);
            if (!Directory.Exists(modPath)) { skipped++; continue; }

            try
            {
                var inspection = await inspector.InspectAsync(modPath, id, entry.IsActive, ct);
                var pboManifest = Directory.EnumerateFiles(modPath, "*.pbo", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline
                }).Take(10000).Select(path =>
                {
                    var info = new FileInfo(path);
                    return new { Path = Path.GetRelativePath(modPath, path).Replace('\\', '/'), Bytes = info.Length };
                }).OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToArray();
                var fingerprintSource = string.Join("\n", pboManifest.Select(x => x.Path + "|" + x.Bytes)) + "\n" +
                    string.Join(",", inspection.Dependencies.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) + "\n" + inspection.PboCount;
                var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprintSource)));
                var firstSeen = previous.TryGetValue(id, out var old) ? old.FirstSeen : now;
                var previousFingerprint = previous.TryGetValue(id, out old) ? old.Fingerprint : string.Empty;
                var isChanged = previous.TryGetValue(id, out old) && !string.Equals(old.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase);
                if (isChanged) changed++;
                records.Add(new
                {
                    Id = id, Name = inspection.Name, Folder = folder, IsActive = entry.IsActive,
                    Dependencies = inspection.Dependencies, PboCount = inspection.PboCount, PboManifest = pboManifest,
                    Fingerprint = fingerprint, FirstSeen = firstSeen, LastSeen = now,
                    PreviousFingerprint = previousFingerprint, ChangedSinceLastScan = isChanged
                });
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
            {
                skipped++;
                if (errors.Count < 20) errors.Add($"{entry.Mod.Name} [{id}]: {ex.Message}");
            }
        }

        var payload = new { SchemaVersion = 1, Updated = now, Scope = "Registered server mods only; relative PBO names/sizes and declared dependencies. Not runtime compatibility or file-content certification.", Mods = records };
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
        var tempPath = databasePath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(tempPath, json, new UTF8Encoding(false), ct);
            File.Move(tempPath, databasePath, true);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
        var errorText = errors.Count == 0 ? string.Empty : "\nRead/inspection issues (first 20):\n" + string.Join("\n", errors);
        return $"Local Mod Intelligence Database updated. Records: {records.Count}; changed fingerprints: {changed}; skipped/unsafe/missing: {skipped}.\nDatabase: {databasePath}\nFingerprints represent PBO relative paths/sizes and declared dependencies, not runtime stability. No mod or server files were changed.{errorText}";
    }

    public async Task<string> BuildOneClickReportAsync(CancellationToken ct = default)
    {
        var path = await WriteOneClickReportFileAsync(ct);
        return $"The report was created locally. Secret values were excluded: {path}";
    }

    public async Task<string> BuildOneClickSupportPackageAsync(CancellationToken ct = default)
    {
        var reportPath = await WriteOneClickReportFileAsync(ct);
        var folder = Path.GetDirectoryName(reportPath)!;
        var packagePath = Path.Combine(folder, $"DayZUM_Support_{DateTime.Now:yyyyMMdd_HHmmss_fff}.zip");
        var configPath = ResolveServerConfigPath();

        try
        {
            await using (var file = new FileStream(packagePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: false))
            {
            var reportEntry = archive.CreateEntry("support-report.txt", CompressionLevel.Optimal);
            await using (var entryStream = reportEntry.Open())
            await using (var reportStream = File.OpenRead(reportPath))
                await reportStream.CopyToAsync(entryStream, ct);

            if (!string.IsNullOrWhiteSpace(configPath) && File.Exists(configPath))
            {
                var configInfo = new FileInfo(configPath);
                if (configInfo.Length > 2 * 1024 * 1024)
                    throw new InvalidDataException("serverDZ.cfg exceeds the 2 MB support-package limit. The file was excluded.");
                var raw = await File.ReadAllTextAsync(configPath, ct);
                var sanitized = SanitizeServerConfig(raw);
                var configEntry = archive.CreateEntry("serverDZ.sanitized.cfg.txt", CompressionLevel.Optimal);
                await using var configStream = configEntry.Open();
                await using var writer = new StreamWriter(configStream, new UTF8Encoding(false));
                await writer.WriteAsync(sanitized);
            }

            var notes = "DayZ Ultimate Manager V5 support package\r\n" +
                "Included: a local diagnostic report" + (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath) ? ".\r\n" : " and a redacted serverDZ.cfg copy.\r\n") +
                "Secrets/password assignments are redacted. Player logs, RPT files, server executable, mod files, keys, and raw manager settings are intentionally excluded.\r\n" +
                "The package is local only. No data is transmitted by this operation.";
            var notesEntry = archive.CreateEntry("README-PRIVACY.txt", CompressionLevel.Optimal);
            await using var notesStream = notesEntry.Open();
            await using var notesWriter = new StreamWriter(notesStream, new UTF8Encoding(false));
            await notesWriter.WriteAsync(notes);
            }
        }
        catch
        {
            try { if (File.Exists(packagePath)) File.Delete(packagePath); } catch { }
            throw;
        }
        return $"Sanitized support package created locally: {packagePath}\nIncluded a diagnostic report and, when available, a redacted serverDZ.cfg. RPT/player logs and raw settings were excluded. Nothing was uploaded or transmitted.";
    }

    private async Task<string> WriteOneClickReportFileAsync(CancellationToken ct)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DayZ Ultimate Manager V5", "Reports");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"DayZUM_Report_{DateTime.Now:yyyyMMdd_HHmmss_fff}.txt");
        var lines = new List<string>
        {
            "DayZ Ultimate Manager V5 — One-Click Report", $"Created: {DateTimeOffset.Now:O}",
            "Owner: Al-Mutairi", "Privacy: local report; secrets and password values are excluded.", "",
            "[Settings]", $"ServerExecutablePath={SafePath(_settings.ServerExecutablePath)}", $"ClientExecutablePath={SafePath(_settings.ClientExecutablePath)}",
            $"ProfilesDirectory={SafePath(_settings.ProfilesDirectory)}", $"WorkshopDirectory={SafePath(_settings.WorkshopDirectory)}",
            $"ServerPort={_settings.ServerPort}", $"RconEnabled={_settings.RconEnabled}", "RconPassword=[REDACTED]", "",
            "[Digital Twin]", GetDigitalTwinSnapshot(), "", "[Pre-Launch Check]", await RunPreLaunchCheckAsync(ct),
            "", "[Configuration Audit]", await RunConfigurationAuditAsync(ct), "", "[Session Timeline]", await GetSessionTimelineAsync(ct)
        };
        var reportText = string.Join(Environment.NewLine, lines);
        var pathsToRedact = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var configuredPath in new[] { _settings.ServerExecutablePath, _settings.ClientExecutablePath, _settings.ProfilesDirectory, _settings.WorkshopDirectory, _settings.BattleEyeDirectory })
        {
            if (string.IsNullOrWhiteSpace(configuredPath)) continue;
            try
            {
                var full = Path.GetFullPath(configuredPath);
                pathsToRedact.Add(full);
                var parent = Path.GetDirectoryName(full);
                if (!string.IsNullOrWhiteSpace(parent)) pathsToRedact.Add(parent);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
        }
        if (!string.IsNullOrWhiteSpace(_settings.ServerExecutablePath) && !string.IsNullOrWhiteSpace(_settings.ServerConfigFile))
        {
            try
            {
                var serverRoot = Path.GetDirectoryName(Path.GetFullPath(_settings.ServerExecutablePath));
                var config = Path.GetFullPath(Path.IsPathRooted(_settings.ServerConfigFile) ? _settings.ServerConfigFile : Path.Combine(serverRoot ?? string.Empty, _settings.ServerConfigFile));
                pathsToRedact.Add(config);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
        }
        foreach (var pathToRedact in pathsToRedact.OrderByDescending(x => x.Length))
            reportText = reportText.Replace(pathToRedact, "[PATH REDACTED]", StringComparison.OrdinalIgnoreCase);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile)) reportText = reportText.Replace(userProfile, "[USER PROFILE]", StringComparison.OrdinalIgnoreCase);
        await File.WriteAllTextAsync(path, reportText, new UTF8Encoding(false), ct);
        return path;
    }

    private sealed record FileEnumerationResult(string[] Files, bool IsComplete, string Warning);

    private static EnumerationOptions CreateSafeRecursiveEnumerationOptions() => new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline,
        MaxRecursionDepth = 16,
        ReturnSpecialDirectories = false
    };

    private static FileEnumerationResult EnumerateFilesBounded(string root, IReadOnlyList<string> patterns, int resultLimit, int scanLimit, CancellationToken ct)
    {
        var files = new List<string>(Math.Min(resultLimit, scanLimit));
        var scanned = 0;
        try
        {
            foreach (var pattern in patterns)
            {
                foreach (var path in Directory.EnumerateFiles(root, pattern, CreateSafeRecursiveEnumerationOptions()))
                {
                    ct.ThrowIfCancellationRequested();
                    if (++scanned > scanLimit)
                        return new(files.ToArray(), false, $"Scan limit reached ({scanLimit} files); remaining files were not inspected.");
                    if (files.Count >= resultLimit)
                        return new(files.ToArray(), false, $"Result limit reached ({resultLimit} files); additional matching files were not inspected.");
                    files.Add(path);
                }
            }
            return new(files.ToArray(), true, string.Empty);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new(files.ToArray(), false, "Some folders could not be enumerated: " + ex.Message);
        }
    }

    private static FileEnumerationResult EnumerateRecentFiles(string root, int resultLimit, int scanLimit, CancellationToken ct)
    {
        var files = new List<(string Path, DateTime LastWriteUtc)>(resultLimit);
        var scanned = 0;
        try
        {
            foreach (var pattern in new[] { "*.RPT", "*.log" })
            {
                foreach (var path in Directory.EnumerateFiles(root, pattern, CreateSafeRecursiveEnumerationOptions()))
                {
                    ct.ThrowIfCancellationRequested();
                    if (++scanned > scanLimit)
                        return new(files.OrderByDescending(x => x.LastWriteUtc).Take(resultLimit).Select(x => x.Path).ToArray(), false,
                            $"Recent-log scan limit reached ({scanLimit} files); newest files are selected from the inspected subset.");
                    try { files.Add((path, File.GetLastWriteTimeUtc(path))); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
            return new(files.OrderByDescending(x => x.LastWriteUtc).Take(resultLimit).Select(x => x.Path).ToArray(), true, string.Empty);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new(files.OrderByDescending(x => x.LastWriteUtc).Take(resultLimit).Select(x => x.Path).ToArray(), false,
                "Some folders could not be enumerated: " + ex.Message);
        }
    }

    private string? ResolveServerConfigPath()
    {
        if (string.IsNullOrWhiteSpace(_settings.ServerExecutablePath) || !File.Exists(_settings.ServerExecutablePath) ||
            string.IsNullOrWhiteSpace(_settings.ServerConfigFile)) return null;
        var root = Path.GetDirectoryName(Path.GetFullPath(_settings.ServerExecutablePath));
        if (string.IsNullOrWhiteSpace(root)) return null;
        var candidate = Path.GetFullPath(Path.IsPathRooted(_settings.ServerConfigFile)
            ? _settings.ServerConfigFile : Path.Combine(root, _settings.ServerConfigFile));
        var rootPrefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) ? candidate : null;
    }

    private static string SanitizeServerConfig(string source)
    {
        var secretKey = new System.Text.RegularExpressions.Regex(
            @"^(\s*(?:password|passwordAdmin|passwordSuperAdmin|RConPassword|rconPassword|adminPassword|steamPassword|hostname|ip|bindAddress)\s*=).*$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        return string.Join(Environment.NewLine, source.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
            .Select(line => secretKey.IsMatch(line) ? secretKey.Replace(line, "$1 \"[REDACTED]\";") : line));
    }

    private static string SafePath(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "[NOT SET]";
        var name = Path.GetFileName(value.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var exists = File.Exists(value) || Directory.Exists(value);
        return $"{name} · {(exists ? "EXISTS" : "MISSING")}";
    }
}
