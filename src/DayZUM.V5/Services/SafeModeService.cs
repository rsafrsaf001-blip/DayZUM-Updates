using System.Text.Json;
using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

/// <summary>Stores one user-confirmed known-good manager configuration and builds a safe vanilla baseline.</summary>
public sealed class SafeModeService
{
    private readonly string _knownGoodPath;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public SafeModeService(string? root = null)
    {
        var baseRoot = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Almutairi", "DayZ Ultimate Manager V5", "SafeMode");
        _knownGoodPath = Path.Combine(Path.GetFullPath(baseRoot), "last-known-good.json");
    }

    public string LastKnownGoodPath => _knownGoodPath;
    public bool HasLastKnownGood => File.Exists(_knownGoodPath);

    public async Task MarkLastKnownGoodAsync(AppSettings settings, bool serverConfirmedRunning, CancellationToken cancellationToken = default)
    {
        if (!serverConfirmedRunning)
            throw new InvalidOperationException("The server must be running before the current settings can be marked as Last Known Good.");
        ArgumentNullException.ThrowIfNull(settings);
        var candidate = settings.Clone();
        candidate.NormalizeAfterLoad();
        var directory = Path.GetDirectoryName(_knownGoodPath)!;
        Directory.CreateDirectory(directory);
        var temp = _knownGoodPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(candidate, JsonOptions), new System.Text.UTF8Encoding(false), cancellationToken);
            // Exactly one Last Known Good file is retained; the temporary file is removed on all outcomes.
            File.Move(temp, _knownGoodPath, overwrite: true);
        }
        finally { TryDelete(temp); }
    }

    public async Task<AppSettings?> LoadLastKnownGoodAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_knownGoodPath)) return null;
        await using var stream = new FileStream(_knownGoodPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var loaded = await JsonSerializer.DeserializeAsync<AppSettings>(stream, JsonOptions, cancellationToken);
        if (loaded is null || loaded.SchemaVersion > 1) throw new InvalidDataException("The Last Known Good settings file is empty or uses a newer schema.");
        loaded.NormalizeAfterLoad();
        return loaded;
    }

    public AppSettings BuildSafeBaseline(AppSettings current)
    {
        var safe = current.Clone();
        safe.ActiveMods.Clear();
        safe.RconEnabled = false;
        safe.AutoMaintenanceEnabled = false;
        safe.UpdateFeedUrl = current.UpdateFeedUrl;
        safe.NormalizeAfterLoad();
        return safe;
    }

    public static string BuildPreview(AppSettings current, AppSettings target, string title)
    {
        var changes = new List<string>();
        Add("Server executable", current.ServerExecutablePath, target.ServerExecutablePath);
        Add("Server config", current.ServerConfigFile, target.ServerConfigFile);
        Add("Profiles directory", current.ProfilesDirectory, target.ProfilesDirectory);
        Add("Workshop directory", current.WorkshopDirectory, target.WorkshopDirectory);
        Add("Game port", current.ServerPort.ToString(), target.ServerPort.ToString());
        Add("RCon enabled", current.RconEnabled.ToString(), target.RconEnabled.ToString());
        Add("Active mod registrations", current.ActiveMods.Count.ToString(), target.ActiveMods.Count.ToString());
        Add("Daily maintenance", current.AutoMaintenanceEnabled.ToString(), target.AutoMaintenanceEnabled.ToString());
        Add("Live investigator monitoring", current.InvestigatorMonitoringEnabled.ToString(), target.InvestigatorMonitoringEnabled.ToString());
        Add("Snapshot retention", current.SnapshotRetentionCount.ToString(), target.SnapshotRetentionCount.ToString());
        Add("Minimize to tray", current.MinimizeToTrayEnabled.ToString(), target.MinimizeToTrayEnabled.ToString());
        Add("Desktop notification balloons", current.ToastNotificationsEnabled.ToString(), target.ToastNotificationsEnabled.ToString());
        var currentMods = current.ActiveMods.Select(x => x.Folder).Where(x => !string.IsNullOrWhiteSpace(x)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targetMods = target.ActiveMods.Select(x => x.Folder).Where(x => !string.IsNullOrWhiteSpace(x)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removedMods = currentMods.Except(targetMods, StringComparer.OrdinalIgnoreCase).Take(20).ToArray();
        var addedMods = targetMods.Except(currentMods, StringComparer.OrdinalIgnoreCase).Take(20).ToArray();
        if (removedMods.Length > 0) changes.Add("Active mod folders to disable: " + string.Join(", ", removedMods));
        if (addedMods.Length > 0) changes.Add("Active mod folders to enable: " + string.Join(", ", addedMods));
        if (changes.Count == 0) changes.Add("No user-visible settings differences were detected.");
        return title + Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, changes)
            + Environment.NewLine + Environment.NewLine + "RCon password material is intentionally excluded from this preview.";

        void Add(string label, string before, string after)
        {
            if (!string.Equals(before ?? string.Empty, after ?? string.Empty, StringComparison.Ordinal))
                changes.Add($"{label}: {before}  →  {after}");
        }
    }

    public async Task ApplyAsync(AppSettings current, AppSettings candidate, ConfigurationService configuration, ServerProcessService server, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var normalized = candidate.Clone();
        normalized.NormalizeAfterLoad();
        await configuration.SaveAsync(normalized, cancellationToken);
        current.CopyFrom(normalized);
        server.UpdateSettings(current);
    }

    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
}
