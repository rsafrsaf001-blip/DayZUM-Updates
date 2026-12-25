using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

public sealed record SnapshotFileInfo(string Category, string RelativePath, string StoredPath, long SizeBytes, string Sha256);
public sealed record SnapshotSummary(string FolderName, DateTimeOffset CreatedAt, string Reason, int FileCount, long TotalBytes, int SkippedCount, string Status);
public sealed record SnapshotOperationResult(bool Success, string Message, string? SnapshotPath = null, bool IsPartial = false);
public sealed record SnapshotComparisonRow(string Category, string RelativePath, string State, long SnapshotBytes, string Sha256Prefix);
public sealed record SnapshotComparisonResult(bool Success, string Message, int TotalFiles, int Changed, int Missing, int Unavailable, IReadOnlyList<SnapshotComparisonRow> Rows);

public sealed class TimeMachineService
{
    private const int ManifestSchema = 1;
    private const int MaxFilesPerSnapshot = 50_000;
    private const long MaxSingleFileBytes = 4L * 1024 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly string _settingsPath;
    private readonly string _snapshotRoot;
    private readonly Func<bool>? _serverRunning;
    private readonly SemaphoreSlim _operationGate = new(1, 1);

    public TimeMachineService(string settingsPath, string? snapshotRoot = null, Func<bool>? serverRunning = null)
    {
        _settingsPath = Path.GetFullPath(settingsPath);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _snapshotRoot = Path.GetFullPath(snapshotRoot ?? Path.Combine(local, "Almutairi", "DayZ Ultimate Manager V5", "Snapshots"));
        _serverRunning = serverRunning;
    }

    private bool IsServerRunningOrUnknown()
    {
        try { return _serverRunning?.Invoke() == true; }
        catch { return true; } // Fail closed if server state cannot be verified.
    }

    public string SnapshotRoot => _snapshotRoot;

    public async Task<SnapshotOperationResult> CreateSnapshotAsync(AppSettings settings, string reason, IEnumerable<string>? incidentEvidence = null, CancellationToken cancellationToken = default, string? preserveSnapshotPath = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await _operationGate.WaitAsync(cancellationToken);
        string? staging = null;
        try
        {
            if (HasReparsePointInPath(_snapshotRoot))
                return new(false, "The configured Snapshots path crosses a reparse point. Choose a normal local Snapshots folder; no files were copied.");
            Directory.CreateDirectory(_snapshotRoot);
            if (HasReparsePointInPath(_snapshotRoot))
                return new(false, "The configured Snapshots directory became a reparse point; no files were copied.");
            var safeReason = SanitizeReason(reason);
            var created = DateTimeOffset.Now;
            var folderName = $"{created:yyyyMMdd_HHmmss_fff}_{safeReason}";
            var finalPath = Path.Combine(_snapshotRoot, folderName);
            staging = Path.Combine(_snapshotRoot, $".staging-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path.Combine(staging, "files"));

            var manifest = new SnapshotManifest
            {
                CreatedAt = created,
                Reason = safeReason,
                ProductVersion = typeof(TimeMachineService).Assembly.GetName().Version?.ToString(4) ?? "5.1.1.2",
                Files = new List<SnapshotFileInfo>(),
                Skipped = new List<SnapshotSkippedFile>()
            };

            var sources = ResolveSources(settings, manifest);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in sources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (manifest.Files.Count >= MaxFilesPerSnapshot)
                {
                    manifest.Skipped.Add(new(source.Category, "[remaining files]", "The per-snapshot file-count safety limit was reached."));
                    break;
                }
                var targetKey = source.Category + "|" + source.RelativePath;
                if (!seen.Add(targetKey)) continue;
                var storedRelative = Path.Combine("files", source.Category, source.RelativePath);
                var storedFull = Path.GetFullPath(Path.Combine(staging, storedRelative));
                if (!IsWithin(staging, storedFull))
                {
                    manifest.Skipped.Add(new(source.Category, source.RelativePath, "The computed storage path was outside the staging directory."));
                    continue;
                }
                try
                {
                    var info = new FileInfo(source.FullPath);
                    if (!info.Exists) { manifest.Skipped.Add(new(source.Category, source.RelativePath, "Source file no longer exists.")); continue; }
                    if (info.Length > MaxSingleFileBytes) { manifest.Skipped.Add(new(source.Category, source.RelativePath, "File exceeds the 4 GiB per-file safety limit.")); continue; }
                    var sourceLength = info.Length;
                    var sourceWriteTime = info.LastWriteTimeUtc;
                    Directory.CreateDirectory(Path.GetDirectoryName(storedFull)!);
                    var copied = await CopyAndHashAsync(source.FullPath, storedFull, sourceLength, cancellationToken);
                    var after = new FileInfo(source.FullPath);
                    if (copied.BytesCopied != sourceLength || !after.Exists || after.Length != sourceLength || after.LastWriteTimeUtc != sourceWriteTime)
                    {
                        TryDeleteFile(storedFull);
                        manifest.Skipped.Add(new(source.Category, source.RelativePath, "Source changed while the snapshot copy was being read; this file was skipped to avoid an inconsistent copy."));
                        continue;
                    }
                    manifest.Files.Add(new(source.Category, source.RelativePath, storedRelative.Replace('\\', '/'), copied.BytesCopied, copied.Sha256));
                    manifest.TotalBytes += copied.BytesCopied;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    manifest.Skipped.Add(new(source.Category, source.RelativePath, SafeFailure(ex)));
                }
            }

            // Even an all-skipped snapshot is finalized as a partial manifest, so inaccessible
            // or oversized files are visible to the user instead of disappearing silently.

            if (incidentEvidence is not null)
            {
                var evidenceText = BuildSanitizedEvidence(incidentEvidence);
                if (!string.IsNullOrWhiteSpace(evidenceText))
                {
                    var evidencePath = Path.Combine(staging, "incident-evidence.txt");
                    var evidenceBytes = new System.Text.UTF8Encoding(false).GetBytes(evidenceText);
                    try
                    {
                        await File.WriteAllBytesAsync(evidencePath, evidenceBytes, cancellationToken);
                        manifest.IncidentEvidenceFile = "incident-evidence.txt";
                        manifest.IncidentEvidenceSizeBytes = evidenceBytes.Length;
                        manifest.IncidentEvidenceSha256 = Convert.ToHexString(SHA256.HashData(evidenceBytes));
                    }
                    finally { CryptographicOperations.ZeroMemory(evidenceBytes); }
                }
            }

            manifest.FileCount = manifest.Files.Count;
            manifest.SkippedCount = manifest.Skipped.Count;
            var manifestPath = Path.Combine(staging, "manifest.json");
            await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifest, JsonOptions), new System.Text.UTF8Encoding(false), cancellationToken);
            if (Directory.Exists(finalPath)) finalPath = finalPath + "_" + Guid.NewGuid().ToString("N")[..6];
            Directory.Move(staging, finalPath);
            staging = null;

            var retention = Math.Clamp(settings.SnapshotRetentionCount, 1, 50);
            var retentionNote = manifest.Skipped.Count == 0
                ? PruneOldSnapshots(retention, finalPath, preserveSnapshotPath)
                : "Retention cleanup was skipped because this snapshot is partial; existing snapshots were preserved.";
            var skippedNote = manifest.Skipped.Count == 0 ? "No files were skipped." : $"{manifest.Skipped.Count} file(s) were skipped and recorded in manifest.json; the snapshot is partial and cannot be restored until recreated completely.";
            var message = $"Snapshot created: {Path.GetFileName(finalPath)}. {manifest.Files.Count} file(s), {FormatBytes(manifest.TotalBytes)}. {skippedNote} {retentionNote}";
            return new(true, message, finalPath, manifest.Skipped.Count > 0);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return new(false, "Snapshot creation failed: " + SafeFailure(ex));
        }
        finally
        {
            if (staging is not null) TryDeleteDirectory(staging);
            _operationGate.Release();
        }
    }

    public IReadOnlyList<SnapshotSummary> GetSnapshots()
    {
        if (!Directory.Exists(_snapshotRoot) || HasReparsePointInPath(_snapshotRoot)) return Array.Empty<SnapshotSummary>();
        var results = new List<SnapshotSummary>();
        string[] directories;
        try { directories = Directory.EnumerateDirectories(_snapshotRoot).ToArray(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return results; }
        foreach (var directory in directories.Where(x => !Path.GetFileName(x).StartsWith(".", StringComparison.Ordinal)))
        {
            try
            {
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
                var path = Path.Combine(directory, "manifest.json");
                if (!File.Exists(path) || HasReparsePointBetween(directory, path)) continue;
                var manifest = JsonSerializer.Deserialize<SnapshotManifest>(File.ReadAllText(path), JsonOptions);
                if (manifest is null || manifest.SchemaVersion != ManifestSchema || manifest.Files is null || manifest.Skipped is null) continue;
                results.Add(new(Path.GetFileName(directory), manifest.CreatedAt, manifest.Reason, manifest.FileCount, manifest.TotalBytes, manifest.Skipped.Count,
                    manifest.Skipped.Count == 0 ? "Complete" : "Partial — review skipped files"));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException) { }
        }
        return results.OrderByDescending(x => x.CreatedAt).ToArray();
    }

    public async Task<SnapshotOperationResult> RestoreSnapshotAsync(AppSettings settings, string snapshotFolderName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (IsServerRunningOrUnknown())
            return new(false, "Snapshot restore is blocked while the DayZ server is running or its state cannot be verified. Stop the server and retry.");
        if (string.IsNullOrWhiteSpace(snapshotFolderName) || snapshotFolderName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || snapshotFolderName.Contains("..", StringComparison.Ordinal))
            return new(false, "The selected snapshot name is invalid.");
        var gateEntered = false;
        var rollbackRoot = Path.Combine(_snapshotRoot, ".rollback-" + Guid.NewGuid().ToString("N"));
        var changed = new List<RestoreChange>();
        var keepRollbackDirectory = false;
        try
        {
            var snapshotPath = Path.GetFullPath(Path.Combine(_snapshotRoot, snapshotFolderName));
            if (!IsWithin(_snapshotRoot, snapshotPath) || HasReparsePointBetween(_snapshotRoot, snapshotPath) || !Directory.Exists(snapshotPath)) return new(false, "The selected snapshot is outside the approved Snapshots folder, crosses a reparse point, or does not exist.");
            var manifestPath = Path.Combine(snapshotPath, "manifest.json");
            if (!File.Exists(manifestPath) || HasReparsePointBetween(snapshotPath, manifestPath)) return new(false, "The selected snapshot manifest is missing or uses an unsafe reparse-point path.");
            var manifest = JsonSerializer.Deserialize<SnapshotManifest>(await File.ReadAllTextAsync(manifestPath, cancellationToken), JsonOptions);
            if (manifest is null || !IsManifestSafe(manifest)) return new(false, "The snapshot manifest is invalid, unsafe, or uses an unsupported schema.");
            if (manifest.Files.Count == 0) return new(false, "The snapshot contains no restorable files.");
            if (manifest.Skipped.Count > 0) return new(false, "The selected snapshot is partial and cannot be restored safely. Create a complete snapshot with all required sources available first.", snapshotPath, true);
            var managerSettingsItem = manifest.Files.FirstOrDefault(x => x.Category == "manager-settings");
            if (managerSettingsItem is not null)
            {
                var settingsPayload = Path.GetFullPath(Path.Combine(snapshotPath, managerSettingsItem.StoredPath.Replace('/', Path.DirectorySeparatorChar)));
                if (!IsWithin(Path.Combine(snapshotPath, "files"), settingsPayload) || !File.Exists(settingsPayload))
                    return new(false, "The manager-settings payload is missing or outside the snapshot. No files were changed.");
                var snapshotSettings = JsonSerializer.Deserialize<AppSettings>(await File.ReadAllTextAsync(settingsPayload, cancellationToken), JsonOptions);
                if (snapshotSettings is null || snapshotSettings.SchemaVersion > 1)
                    return new(false, "The snapshot manager settings are invalid or use a newer schema. No files were changed.");
                snapshotSettings.NormalizeAfterLoad();
                if (!PathsMatchForRestore(settings, snapshotSettings))
                    return new(false, "The snapshot's configured server, config, Profiles or BattlEye paths differ from the current settings. Align the current paths with the snapshot's server locations before restoring; no files were changed.");
            }

            // Validate every source and destination before taking the pre-restore snapshot or changing a file.
            var restoreItems = new List<(SnapshotFileInfo File, string Source, string Destination)>();
            foreach (var item in manifest.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryResolveTarget(settings, item.Category, item.RelativePath, out var destination))
                    return new(false, $"Snapshot contains an unsafe or unavailable target path in category '{item.Category}'. No files were changed.");
                var source = Path.GetFullPath(Path.Combine(snapshotPath, item.StoredPath.Replace('/', Path.DirectorySeparatorChar)));
                var snapshotFilesRoot = Path.Combine(snapshotPath, "files");
                if (!IsWithin(snapshotFilesRoot, source) || HasReparsePointBetween(snapshotFilesRoot, source) || !File.Exists(source))
                    return new(false, "A snapshot payload file is missing, uses a reparse-point path, or is outside the snapshot files directory. No files were changed.");
                var hash = await ComputeSha256Async(source, cancellationToken);
                if (!string.Equals(hash, item.Sha256, StringComparison.OrdinalIgnoreCase))
                    return new(false, $"Snapshot integrity verification failed for '{Path.GetFileName(item.RelativePath)}'. No files were changed.");
                restoreItems.Add((item, source, destination));
            }

            var preRestore = await CreateSnapshotAsync(settings, "pre-restore", null, cancellationToken, snapshotPath);
            if (!preRestore.Success) return new(false, "Restore was cancelled because the automatic pre-restore snapshot failed: " + preRestore.Message);
            if (preRestore.IsPartial)
                return new(false, "Restore was cancelled because the automatic pre-restore snapshot is partial. Review its manifest and make the missing files available before retrying.", preRestore.SnapshotPath, true);
            if (IsServerRunningOrUnknown())
                return new(false, "Restore was cancelled because the DayZ server started or its state became unavailable. No restore files were changed.", preRestore.SnapshotPath);

            await _operationGate.WaitAsync(cancellationToken);
            gateEntered = true;
            Directory.CreateDirectory(rollbackRoot);
            try
            {
                var index = 0;
                // Restore server files first and settings last so path resolution remains based on the pre-restore settings.
                foreach (var item in restoreItems.OrderBy(x => x.File.Category == "manager-settings" ? 1 : 0))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (IsServerRunningOrUnknown())
                        throw new InvalidOperationException("Restore stopped because the DayZ server started or its state could not be verified.");
                    var destination = item.Destination;
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    var existed = File.Exists(destination);
                    var rollback = Path.Combine(rollbackRoot, index.ToString("D6") + ".rollback");
                    if (existed) await CopyFileAsync(destination, rollback, cancellationToken);
                    changed.Add(new(destination, rollback, existed));
                    var temp = destination + ".restore-" + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        await CopyFileAsync(item.Source, temp, cancellationToken);
                        File.Move(temp, destination, overwrite: true);
                    }
                    finally { TryDeleteFile(temp); }
                    index++;
                }
            }
            catch
            {
                var rollbackFailures = await RollBackChangesAsync(changed);
                keepRollbackDirectory = rollbackFailures.Count > 0;
                if (keepRollbackDirectory) throw new IOException("Restore failed and one or more files could not be rolled back. The temporary rollback data was preserved for manual recovery.");
                throw;
            }

            return new(true, $"Restored {changed.Count} file(s) from '{snapshotFolderName}'. A complete pre-restore snapshot was created first. Newly created files not present in the snapshot were not deleted.", preRestore.SnapshotPath);
        }
        catch (OperationCanceledException)
        {
            var rollbackFailures = await RollBackChangesAsync(changed);
            keepRollbackDirectory = rollbackFailures.Count > 0;
            if (keepRollbackDirectory) return new(false, "Restore was cancelled, but rollback could not restore every changed file. Temporary rollback data was preserved for manual recovery.");
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or CryptographicException or ArgumentException)
        {
            var rollbackFailures = await RollBackChangesAsync(changed);
            keepRollbackDirectory = rollbackFailures.Count > 0;
            var recovery = keepRollbackDirectory ? $" Temporary rollback files were preserved at '{rollbackRoot}'." : string.Empty;
            return new(false, "Restore failed; rollback was attempted. " + (keepRollbackDirectory ? "Some files could not be restored;" : "All changed files were rolled back;") + " review before continuing: " + SafeFailure(ex) + recovery);
        }
        finally
        {
            if (!keepRollbackDirectory) TryDeleteDirectory(rollbackRoot);
            if (gateEntered) _operationGate.Release();
        }
    }

    public async Task<SnapshotComparisonResult> CompareSnapshotAsync(AppSettings settings, string snapshotFolderName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(snapshotFolderName) || snapshotFolderName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || snapshotFolderName.Contains("..", StringComparison.Ordinal))
            return new(false, "The selected snapshot name is invalid.", 0, 0, 0, 0, Array.Empty<SnapshotComparisonRow>());
        try
        {
            var snapshotPath = Path.GetFullPath(Path.Combine(_snapshotRoot, snapshotFolderName));
            if (!IsWithin(_snapshotRoot, snapshotPath) || HasReparsePointBetween(_snapshotRoot, snapshotPath) || !Directory.Exists(snapshotPath)) return new(false, "Snapshot path is outside the approved Snapshots folder or does not exist.", 0, 0, 0, 0, Array.Empty<SnapshotComparisonRow>());
            var manifestPath = Path.Combine(snapshotPath, "manifest.json");
            if (!File.Exists(manifestPath) || HasReparsePointBetween(snapshotPath, manifestPath)) return new(false, "Snapshot manifest is missing or uses an unsafe reparse-point path.", 0, 0, 0, 0, Array.Empty<SnapshotComparisonRow>());
            var manifest = JsonSerializer.Deserialize<SnapshotManifest>(await File.ReadAllTextAsync(manifestPath, cancellationToken), JsonOptions);
            if (manifest is null || !IsManifestSafe(manifest)) return new(false, "Snapshot manifest is invalid, unsafe, or unsupported.", 0, 0, 0, 0, Array.Empty<SnapshotComparisonRow>());
            var settingsItem = manifest.Files.FirstOrDefault(x => x.Category == "manager-settings");
            if (settingsItem is not null)
            {
                var payload = Path.GetFullPath(Path.Combine(snapshotPath, settingsItem.StoredPath.Replace('/', Path.DirectorySeparatorChar)));
                var snapshotFilesRoot = Path.Combine(snapshotPath, "files");
                if (!IsWithin(snapshotFilesRoot, payload) || HasReparsePointBetween(snapshotFilesRoot, payload) || !File.Exists(payload))
                    return new(false, "Snapshot manager-settings payload is missing or unsafe.", manifest.Files.Count, 0, 0, manifest.Files.Count, Array.Empty<SnapshotComparisonRow>());
                var snapshotSettings = JsonSerializer.Deserialize<AppSettings>(await File.ReadAllTextAsync(payload, cancellationToken), JsonOptions);
                if (snapshotSettings is null || snapshotSettings.SchemaVersion > 1) return new(false, "Snapshot manager settings are invalid or newer than this build.", manifest.Files.Count, 0, 0, manifest.Files.Count, Array.Empty<SnapshotComparisonRow>());
                snapshotSettings.NormalizeAfterLoad();
                if (!PathsMatchForRestore(settings, snapshotSettings)) return new(false, "Snapshot paths differ from current server paths. Align paths before comparing/restoring.", manifest.Files.Count, 0, 0, manifest.Files.Count, Array.Empty<SnapshotComparisonRow>());
            }

            var rows = new List<SnapshotComparisonRow>(Math.Min(manifest.Files.Count, 1000));
            var changed = 0; var missing = 0; var unavailable = 0;
            foreach (var item in manifest.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryResolveTarget(settings, item.Category, item.RelativePath, out var destination))
                {
                    unavailable++;
                    if (rows.Count < 1000) rows.Add(new(item.Category, item.RelativePath, "Unavailable target", item.SizeBytes, item.Sha256[..Math.Min(8, item.Sha256.Length)]));
                    continue;
                }
                try
                {
                    if (!File.Exists(destination)) { missing++; if (rows.Count < 1000) rows.Add(new(item.Category, item.RelativePath, "Missing now", item.SizeBytes, item.Sha256[..Math.Min(8, item.Sha256.Length)])); continue; }
                    var hash = await ComputeSha256Async(destination, cancellationToken);
                    var same = string.Equals(hash, item.Sha256, StringComparison.OrdinalIgnoreCase);
                    if (!same) changed++;
                    if (rows.Count < 1000) rows.Add(new(item.Category, item.RelativePath, same ? "Unchanged" : "Changed", item.SizeBytes, item.Sha256[..Math.Min(8, item.Sha256.Length)]));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
                {
                    unavailable++;
                    if (rows.Count < 1000) rows.Add(new(item.Category, item.RelativePath, "Unavailable to compare", item.SizeBytes, item.Sha256[..Math.Min(8, item.Sha256.Length)]));
                }
            }
            var shown = Math.Min(manifest.Files.Count, 1000);
            var message = $"Compared {manifest.Files.Count} snapshot file(s): {changed} changed, {missing} missing, {unavailable} unavailable. {shown} row(s) are shown; SHA-256 values are displayed as prefixes only. File contents and secret values are never shown.";
            if (manifest.Skipped.Count > 0) message += $" The snapshot was partial and contains {manifest.Skipped.Count} skipped item(s); review manifest.json.";
            return new(true, message, manifest.Files.Count, changed, missing, unavailable, rows);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or CryptographicException or ArgumentException)
        { return new(false, "Snapshot comparison failed: " + SafeFailure(ex), 0, 0, 0, 0, Array.Empty<SnapshotComparisonRow>()); }
    }

    private List<SnapshotSource> ResolveSources(AppSettings settings, SnapshotManifest manifest)
    {
        var result = new List<SnapshotSource>();
        var sourceLimitRecorded = false;
        if (File.Exists(_settingsPath)) AddFile("manager-settings", string.Empty, _settingsPath, _settingsPath);
        else manifest.Skipped.Add(new("manager-settings", "settings.json", "The manager settings file does not exist; no manager settings were copied."));
        var serverRoot = TryGetServerRoot(settings.ServerExecutablePath);
        if (serverRoot is not null && HasReparsePointInPath(serverRoot))
        {
            manifest.Skipped.Add(new("server-root", "ServerExecutablePath", "The configured server root crosses a reparse point and was excluded."));
            return result;
        }
        if (serverRoot is null)
        {
            manifest.Skipped.Add(new("server-root", "ServerExecutablePath", "A valid server executable path is not configured; server files could not be discovered."));
            return result;
        }

        var configPath = ResolveConfiguredFile(serverRoot, settings.ServerConfigFile);
        if (configPath is not null && File.Exists(configPath)) AddFile("server-config", Path.GetFileName(configPath), configPath, serverRoot);
        else manifest.Skipped.Add(new("server-config", Path.GetFileName(settings.ServerConfigFile), "The configured serverDZ.cfg file was not found within the server root."));

        if (!string.IsNullOrWhiteSpace(settings.ProfilesDirectory) && Directory.Exists(settings.ProfilesDirectory))
        {
            var profiles = Path.GetFullPath(settings.ProfilesDirectory);
            if (HasReparsePointInPath(profiles)) manifest.Skipped.Add(new("profiles", profiles, "The Profiles path crosses a reparse point and was excluded."));
            else foreach (var file in EnumerateFilesBounded(profiles, "*", 10_000, (path, reason) => manifest.Skipped.Add(new("profiles", path, reason)))) AddFile("profiles", Path.GetRelativePath(profiles, file), file, profiles);
        }
        else manifest.Skipped.Add(new("profiles", settings.ProfilesDirectory, "The Profiles directory is not configured or is unavailable; profile files were not copied."));

        var workshopRoot = NormalizeOptionalDirectory(settings.WorkshopDirectory);
        var modFolderSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var registration in settings.ActiveMods.Concat(settings.DisabledMods))
        {
            var registeredFolder = registration?.Folder?.Trim();
            if (PathSafety.IsSafeRelativeFolderName(registeredFolder)) modFolderSet.Add(registeredFolder!);
            else if (!string.IsNullOrWhiteSpace(registeredFolder))
                manifest.Skipped.Add(new("server-mods", "[registered folder]", "A registered mod folder name failed path-safety validation and was excluded."));
        }
        // Capture actual server-side @ folders even when they have not yet been registered in the manager.
        // The shared Steam Workshop library is never enumerated or copied here.
        try
        {
            var rootOptions = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.Offline };
            var serverModDirectories = Directory.EnumerateDirectories(serverRoot, "@*", rootOptions).Take(501).ToArray();
            if (serverModDirectories.Length > 500)
                manifest.Skipped.Add(new("server-mods", "@*", "More than 500 server-side @ folders were found; the remaining folders were not scanned."));
            foreach (var directory in serverModDirectories.Take(500))
            {
                var folder = Path.GetFileName(directory);
                if (!PathSafety.IsSafeRelativeFolderName(folder))
                {
                    manifest.Skipped.Add(new("server-mods", folder, "A server-side @ folder name failed path-safety validation and was excluded."));
                    continue;
                }
                try
                {
                    if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    {
                        manifest.Skipped.Add(new("server-mods", folder, "Reparse-point mod folders are intentionally excluded from snapshots."));
                        continue;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    manifest.Skipped.Add(new("server-mods", folder, SafeFailure(ex)));
                    continue;
                }
                modFolderSet.Add(folder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            manifest.Skipped.Add(new("server-mods", "@*", "Server-side mod folders could not be fully enumerated: " + SafeFailure(ex)));
        }

        var excludedRootFolders = new HashSet<string>(new[] { "steamapps", "workshop", "Snapshots", "profiles", "battleye" }, StringComparer.OrdinalIgnoreCase);
        foreach (var folder in modFolderSet) excludedRootFolders.Add(folder);
        foreach (var file in EnumerateFilesBounded(serverRoot, "*", 10_000, (path, reason) => manifest.Skipped.Add(new("server-files", path, reason)), skipDirectories: excludedRootFolders.ToArray()))
        {
            var name = Path.GetFileName(file);
            if (name.Equals("types.xml", StringComparison.OrdinalIgnoreCase)
                || name.Equals("globals.xml", StringComparison.OrdinalIgnoreCase)
                || name.Equals("events.xml", StringComparison.OrdinalIgnoreCase))
                AddFile("server-xml", Path.GetRelativePath(serverRoot, file), file, serverRoot);
            else if (Path.GetExtension(file).Equals(".rpt", StringComparison.OrdinalIgnoreCase)
                || (Path.GetExtension(file).Equals(".log", StringComparison.OrdinalIgnoreCase) && IsUnderServerRoot(file, serverRoot)))
                AddFile("server-logs", Path.GetRelativePath(serverRoot, file), file, serverRoot);
        }

        foreach (var folder in modFolderSet.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var modRoot = Path.GetFullPath(Path.Combine(serverRoot, folder));
            if (!IsWithin(serverRoot, modRoot) || HasReparsePointBetween(serverRoot, modRoot))
            {
                manifest.Skipped.Add(new("server-mods", folder, "Mod folder is outside the server root or crosses a reparse point; it was excluded."));
                continue;
            }
            if (workshopRoot is not null && IsWithin(workshopRoot, modRoot))
            {
                manifest.Skipped.Add(new("server-mods", folder, "Folder resolves inside the shared Steam Workshop library and was intentionally excluded."));
                continue;
            }
            if (!Directory.Exists(modRoot)) { manifest.Skipped.Add(new("server-mods", folder, "Registered server mod folder was not found.")); continue; }
            foreach (var file in EnumerateFilesBounded(modRoot, "*", 10_000, (path, reason) => manifest.Skipped.Add(new("server-mods", path, reason))))
                AddFile("server-mods", Path.GetRelativePath(serverRoot, file), file, serverRoot);
        }

        var battleEyeRoot = NormalizeOptionalDirectory(settings.BattleEyeDirectory);
        if (battleEyeRoot is not null && Directory.Exists(battleEyeRoot) && IsWithin(serverRoot, battleEyeRoot) && !HasReparsePointInPath(battleEyeRoot))
        {
            foreach (var file in EnumerateFilesBounded(battleEyeRoot, "*", 2_000, (path, reason) => manifest.Skipped.Add(new("battleye-logs", path, reason))))
                if (Path.GetExtension(file).Equals(".log", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(file).StartsWith("beserver", StringComparison.OrdinalIgnoreCase))
                    AddFile("battleye-logs", Path.GetRelativePath(battleEyeRoot, file), file, battleEyeRoot);
        }
        else manifest.Skipped.Add(new("battleye-logs", settings.BattleEyeDirectory, "BattlEye folder is not configured, is outside the server root, or is unavailable; no BattlEye logs were copied."));
        return result;

        void AddFile(string category, string relativePath, string fullPath, string baseRoot)
        {
            try
            {
                var full = Path.GetFullPath(fullPath);
                var relative = category == "manager-settings" ? Path.GetFileName(full) : Path.GetRelativePath(baseRoot, full);
                if (category != "manager-settings" && !IsWithin(baseRoot, full))
                {
                    manifest.Skipped.Add(new(category, Path.GetFileName(full), "The resolved file is outside its approved source root and was excluded."));
                    return;
                }
                if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
                {
                    manifest.Skipped.Add(new(category, Path.GetFileName(full), "The relative file path was unsafe and was excluded."));
                    return;
                }
                if (HasReparsePointBetween(baseRoot, full))
                {
                    manifest.Skipped.Add(new(category, Path.GetFileName(full), "The source path crosses a reparse point and was excluded."));
                    return;
                }
                if (result.Count >= MaxFilesPerSnapshot)
                {
                    if (!sourceLimitRecorded)
                    {
                        manifest.Skipped.Add(new(category, "[remaining files]", "The maximum safe source-file count was reached; additional files were not queued for copying."));
                        sourceLimitRecorded = true;
                    }
                    return;
                }
                result.Add(new(category, relative, full));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                manifest.Skipped.Add(new(category, Path.GetFileName(fullPath), SafeFailure(ex)));
            }
        }
    }

    private static bool PathsMatchForRestore(AppSettings current, AppSettings snapshot)
    {
        static string Normalize(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
            catch { return "<invalid>"; }
        }
        return string.Equals(Normalize(current.ServerExecutablePath), Normalize(snapshot.ServerExecutablePath), StringComparison.OrdinalIgnoreCase)
            && string.Equals(Normalize(current.ProfilesDirectory), Normalize(snapshot.ProfilesDirectory), StringComparison.OrdinalIgnoreCase)
            && string.Equals(Normalize(current.BattleEyeDirectory), Normalize(snapshot.BattleEyeDirectory), StringComparison.OrdinalIgnoreCase)
            && string.Equals(NormalizeConfig(current), NormalizeConfig(snapshot), StringComparison.OrdinalIgnoreCase);

        static string NormalizeConfig(AppSettings settings)
        {
            var root = Path.GetDirectoryName(Normalize(settings.ServerExecutablePath));
            var config = settings.ServerConfigFile ?? string.Empty;
            if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(config)) return string.Empty;
            try { return Path.GetFullPath(Path.IsPathRooted(config) ? config : Path.Combine(root, config)); }
            catch { return "<invalid>"; }
        }
    }

    private bool TryResolveTarget(AppSettings settings, string category, string relativePath, out string destination)
    {
        destination = string.Empty;
        if (Path.IsPathRooted(relativePath) || relativePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Any(x => x is "." or "..")) return false;
        var serverRoot = TryGetServerRoot(settings.ServerExecutablePath);
        string? root = category switch
        {
            "manager-settings" => Path.GetDirectoryName(_settingsPath),
            "server-config" or "server-xml" or "server-logs" or "server-mods" => serverRoot,
            "profiles" => NormalizeOptionalDirectory(settings.ProfilesDirectory),
            "battleye-logs" => NormalizeOptionalDirectory(settings.BattleEyeDirectory),
            _ => null
        };
        if (category == "manager-settings")
        {
            destination = _settingsPath;
            var settingsRoot = Path.GetDirectoryName(_settingsPath)!;
            return (string.IsNullOrEmpty(relativePath) || string.Equals(relativePath, Path.GetFileName(_settingsPath), StringComparison.OrdinalIgnoreCase))
                && !HasReparsePointBetween(settingsRoot, destination);
        }
        if (root is null) return false;
        if (category == "server-config")
        {
            var config = ResolveConfiguredFile(root, settings.ServerConfigFile);
            if (config is null) return false;
            destination = config;
            return string.Equals(Path.GetFileName(relativePath), Path.GetFileName(config), StringComparison.OrdinalIgnoreCase);
        }
        destination = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!IsWithin(root, destination) || HasReparsePointBetween(root, destination)) return false;
        if (category == "server-mods")
        {
            var first = relativePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            return first is not null && PathSafety.IsSafeRelativeFolderName(first);
        }
        return true;
    }

    private static async Task<(string Sha256, long BytesCopied)> CopyAndHashAsync(string sourcePath, string destinationPath, long expectedLength, CancellationToken cancellationToken)
    {
        await using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var target = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        long copied = 0;
        try
        {
            while (copied < expectedLength)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var requested = (int)Math.Min(buffer.Length, expectedLength - copied);
                var read = await source.ReadAsync(buffer.AsMemory(0, requested), cancellationToken);
                if (read == 0) break;
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                hash.AppendData(buffer, 0, read);
                copied += read;
            }
            await target.FlushAsync(cancellationToken);
            return (Convert.ToHexString(hash.GetHashAndReset()), copied);
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }

    private static async Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken)
    {
        await using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var target = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await source.CopyToAsync(target, 128 * 1024, cancellationToken);
        await target.FlushAsync(cancellationToken);
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var sha = SHA256.Create();
        return Convert.ToHexString(await sha.ComputeHashAsync(stream, cancellationToken));
    }

    private static async Task<List<string>> RollBackChangesAsync(List<RestoreChange> changed)
    {
        var failures = new List<string>();
        foreach (var item in changed.AsEnumerable().Reverse())
        {
            try
            {
                if (item.Existed && File.Exists(item.RollbackPath))
                {
                    var temp = item.Destination + ".rollback-" + Guid.NewGuid().ToString("N") + ".tmp";
                    try { await CopyFileAsync(item.RollbackPath, temp, CancellationToken.None); File.Move(temp, item.Destination, overwrite: true); }
                    finally { TryDeleteFile(temp); }
                }
                else TryDeleteFile(item.Destination);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                failures.Add(Path.GetFileName(item.Destination));
            }
        }
        return failures;
    }

    private string PruneOldSnapshots(int keepCount, string newestPath, string? preserveSnapshotPath)
    {
        try
        {
            var directories = GetSnapshots().Select(x => Path.Combine(_snapshotRoot, x.FolderName)).Where(Directory.Exists).OrderByDescending(Directory.GetCreationTimeUtc).ToList();
            var failedDeletes = new List<string>();
            foreach (var old in directories.Skip(keepCount))
            {
                if (string.Equals(Path.GetFullPath(old), Path.GetFullPath(newestPath), StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.IsNullOrWhiteSpace(preserveSnapshotPath) && string.Equals(Path.GetFullPath(old), Path.GetFullPath(preserveSnapshotPath), StringComparison.OrdinalIgnoreCase)) continue;
                if (!TryDeleteDirectory(old)) failedDeletes.Add(Path.GetFileName(old));
            }
            return failedDeletes.Count == 0
                ? $"Retention is set to {keepCount} snapshot(s); old snapshots are deleted only after a new complete snapshot has finalized."
                : $"Retention cleanup could not remove {failedDeletes.Count} older snapshot(s): {string.Join(", ", failedDeletes.Take(5))}. No paths outside Snapshots were touched.";
        }
        catch (Exception ex) { return "Retention cleanup could not complete: " + SafeFailure(ex); }
    }

    private static IEnumerable<string> EnumerateFilesBounded(string root, string pattern, int limit, Action<string, string>? onSkip = null, string[]? skipDirectories = null)
    {
        if (!Directory.Exists(root))
        {
            onSkip?.Invoke(root, "The directory does not exist or is inaccessible.");
            yield break;
        }
        var rootIsReparsePoint = false;
        try { rootIsReparsePoint = (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            onSkip?.Invoke(root, SafeFailure(ex));
            rootIsReparsePoint = true;
        }
        if (rootIsReparsePoint)
        {
            onSkip?.Invoke(root, "The source root is a reparse point and was intentionally excluded.");
            yield break;
        }
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.Offline,
            ReturnSpecialDirectories = false
        };
        var skipped = new HashSet<string>(skipDirectories ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var count = 0;
        var visitedDirectories = 0;
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0 && count < limit)
        {
            if (visitedDirectories++ >= MaxFilesPerSnapshot)
            {
                onSkip?.Invoke(Path.GetRelativePath(root, stack.Peek()), "The maximum safe directory traversal count was reached; remaining directories were not scanned.");
                yield break;
            }
            var current = stack.Pop();
            string[] directories;
            try { directories = Directory.EnumerateDirectories(current, "*", options).Take(MaxFilesPerSnapshot + 1).ToArray(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                onSkip?.Invoke(Path.GetRelativePath(root, current), SafeFailure(ex));
                continue;
            }
            if (directories.Length > MaxFilesPerSnapshot)
                onSkip?.Invoke(Path.GetRelativePath(root, current), "The directory contains more than the maximum safe child-directory count; additional directories were not scanned.");
            foreach (var directory in directories.Take(MaxFilesPerSnapshot))
            {
                if (skipped.Contains(Path.GetFileName(directory))) continue;
                try
                {
                    if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    {
                        onSkip?.Invoke(Path.GetRelativePath(root, directory), "Reparse-point directories are intentionally excluded from snapshots.");
                        continue;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                { onSkip?.Invoke(Path.GetRelativePath(root, directory), SafeFailure(ex)); continue; }
                stack.Push(directory);
            }
            string[] files;
            try { files = Directory.EnumerateFiles(current, pattern, new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.Offline }).Take(Math.Max(1, limit - count + 1)).ToArray(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                onSkip?.Invoke(Path.GetRelativePath(root, current), SafeFailure(ex));
                continue;
            }
            foreach (var file in files)
            {
                try
                {
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    {
                        onSkip?.Invoke(Path.GetRelativePath(root, file), "Reparse-point files are intentionally excluded from snapshots.");
                        continue;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                { onSkip?.Invoke(Path.GetRelativePath(root, file), SafeFailure(ex)); continue; }
                count++;
                if (count > limit)
                {
                    onSkip?.Invoke(Path.GetRelativePath(root, file), $"The {limit} file per-category safety limit was reached; additional files were not scanned.");
                    yield break;
                }
                yield return file;
            }
        }
        if (stack.Count > 0) onSkip?.Invoke(Path.GetRelativePath(root, stack.Peek()), $"The {limit} file per-category safety limit was reached; remaining folders were not scanned.");
    }

    private static string? TryGetServerRoot(string? executable)
    {
        if (string.IsNullOrWhiteSpace(executable)) return null;
        try
        {
            var full = Path.GetFullPath(executable);
            return Path.GetDirectoryName(full);
        }
        catch { return null; }
    }

    private static string? ResolveConfiguredFile(string serverRoot, string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured)) return null;
        try
        {
            var path = Path.GetFullPath(Path.IsPathRooted(configured) ? configured : Path.Combine(serverRoot, configured));
            return IsWithin(serverRoot, path) ? path : null;
        }
        catch { return null; }
    }

    private static string? NormalizeOptionalDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.GetFullPath(path); } catch { return null; }
    }

    private static bool HasReparsePointBetween(string root, string candidate)
    {
        try
        {
            var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullCandidate = Path.GetFullPath(candidate);
            return !IsWithin(fullRoot, fullCandidate) || HasReparsePointInPath(fullCandidate);
        }
        catch { return true; }
    }

    private static bool HasReparsePointInPath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root)) return true;
            var current = root;
            if ((Directory.Exists(current) || File.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return true;
            var remainder = full[root.Length..];
            foreach (var part in remainder.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                if ((Directory.Exists(current) || File.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return true;
            }
            return false;
        }
        catch { return true; }
    }

    private static bool IsManifestSafe(SnapshotManifest? manifest)
    {
        if (manifest is null || manifest.SchemaVersion != ManifestSchema || manifest.Files is null || manifest.Skipped is null
            || manifest.Files.Count > MaxFilesPerSnapshot || manifest.Skipped.Count > MaxFilesPerSnapshot || manifest.TotalBytes < 0) return false;
        var categories = new HashSet<string>(new[] { "manager-settings", "server-config", "server-xml", "server-logs", "server-mods", "profiles", "battleye-logs" }, StringComparer.Ordinal);
        foreach (var file in manifest.Files)
        {
            if (file is null || !categories.Contains(file.Category) || string.IsNullOrWhiteSpace(file.StoredPath)
                || (file.RelativePath is null) || file.SizeBytes < 0 || file.Sha256 is null || file.Sha256.Length != 64
                || file.Sha256.Any(c => !Uri.IsHexDigit(c)) || !IsSafeManifestRelativePath(file.StoredPath)
                || !file.StoredPath.StartsWith("files/", StringComparison.Ordinal)) return false;
            if (file.Category != "manager-settings" && !IsSafeManifestRelativePath(file.RelativePath)) return false;
        }
        return true;
    }

    private static bool IsSafeManifestRelativePath(string? path)
    {
        if (path is null || string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path)) return false;
        return !path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Any(x => x is "." or "..")
            && !path.Contains(':') && !path.Contains('\0');
    }

    private static bool IsWithin(string root, string candidate)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullCandidate = Path.GetFullPath(candidate);
        return fullCandidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) || string.Equals(fullCandidate, fullRoot.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUnderServerRoot(string path, string root) => IsWithin(root, path);

    private static string SanitizeReason(string? reason)
    {
        var value = new string((reason ?? "manual").Trim().Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').Take(48).ToArray());
        return string.IsNullOrWhiteSpace(value) ? "manual" : value;
    }

    private static string BuildSanitizedEvidence(IEnumerable<string> evidence)
    {
        var lines = evidence.Take(100).Select(SanitizeEvidenceLine).Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
        return lines.Length == 0 ? string.Empty : "Sanitized incident evidence (captured locally; not a proof of root cause)" + Environment.NewLine + string.Join(Environment.NewLine, lines);
    }

    private static string SanitizeEvidenceLine(string line)
    {
        var value = line ?? string.Empty;
        value = InvestigatorRules.Sanitize(value);
        return value.Length > 1200 ? value[..1200] : value;
    }

    private static string SafeFailure(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "Access was denied to one or more files.",
        FileNotFoundException or DirectoryNotFoundException => "A source or destination file was no longer available.",
        PathTooLongException => "A path exceeded the Windows path-length limit.",
        NotSupportedException => "The filesystem does not support the requested operation.",
        JsonException => "The snapshot manifest could not be parsed.",
        _ => "An I/O or integrity operation failed. See the snapshot manifest for files that were skipped."
    };

    private static string FormatBytes(long bytes) => bytes >= 1024L * 1024 * 1024 ? $"{bytes / 1024d / 1024d / 1024d:N1} GiB" : bytes >= 1024L * 1024 ? $"{bytes / 1024d / 1024d:N1} MiB" : $"{bytes / 1024d:N0} KiB";
    private static void TryDeleteFile(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
    private bool TryDeleteDirectory(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return true;
            var fullRoot = Path.GetFullPath(_snapshotRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(fullRoot, fullPath, StringComparison.OrdinalIgnoreCase) || !IsWithin(fullRoot, fullPath)) return false;
            if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0) Directory.Delete(fullPath, recursive: false);
            else Directory.Delete(fullPath, recursive: true);
            return true;
        }
        catch { return false; }
    }

    private sealed record SnapshotSource(string Category, string RelativePath, string FullPath);
    private sealed record RestoreChange(string Destination, string RollbackPath, bool Existed);
    private sealed class SnapshotManifest
    {
        public SnapshotManifest() { }
        public int SchemaVersion { get; set; } = ManifestSchema;
        public DateTimeOffset CreatedAt { get; set; }
        public string Reason { get; set; } = "manual";
        public string ProductVersion { get; set; } = string.Empty;
        public int FileCount { get; set; }
        public long TotalBytes { get; set; }
        public int SkippedCount { get; set; }
        public List<SnapshotFileInfo> Files { get; set; } = new();
        public List<SnapshotSkippedFile> Skipped { get; set; } = new();
        public string? IncidentEvidenceFile { get; set; }
        public long IncidentEvidenceSizeBytes { get; set; }
        public string? IncidentEvidenceSha256 { get; set; }
    }
    private sealed record SnapshotSkippedFile(string Category, string RelativePath, string Reason);
}
