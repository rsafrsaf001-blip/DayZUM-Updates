using System.Text.Json;
using System.Text.Json.Serialization;
using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

public sealed class ConfigurationService
{
    private const int CurrentSchemaVersion = 1;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly string _settingsPath;
    public string? LastLoadWarning { get; private set; }
    private bool _writesBlockedAfterReadFailure;

    public ConfigurationService(string? settingsPath = null)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Almutairi", "DayZ Ultimate Manager V5");
        _settingsPath = settingsPath ?? Path.Combine(root, "settings.json");
    }

    public string SettingsPath => _settingsPath;

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        LastLoadWarning = null;
        if (!File.Exists(_settingsPath)) return new AppSettings();

        try
        {
            var loaded = await ReadAndValidateAsync(_settingsPath, cancellationToken);
            _writesBlockedAfterReadFailure = false;
            return loaded;
        }
        catch (NotSupportedException ex)
        {
            _writesBlockedAfterReadFailure = true;
            LastLoadWarning = "The settings file was created by a newer application version. This manager cannot safely read or overwrite it.";
            NavigationDiagnostics.Write(ex, "Settings load: newer schema");
            throw;
        }
        catch (JsonException ex)
        {
            _writesBlockedAfterReadFailure = true;
            LastLoadWarning = "The settings file is not valid JSON. Defaults were loaded for this session, and saving is blocked to avoid overwriting the unreadable file.";
            NavigationDiagnostics.Write(ex, "Settings load: invalid JSON");
            return new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _writesBlockedAfterReadFailure = true;
            LastLoadWarning = "The settings file could not be read. Defaults were loaded for this session, and saving is blocked until the file can be read safely.";
            NavigationDiagnostics.Write(ex, "Settings load: file access failure");
            return new AppSettings();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (_writesBlockedAfterReadFailure)
            throw new IOException("Settings were not readable when this session started. Saving is blocked to protect the existing settings file. Resolve the file access or format issue, then reopen the manager.");
        var candidate = settings.Clone();
        candidate.NormalizeAfterLoad();
        if (candidate.SchemaVersion > CurrentSchemaVersion)
            throw new NotSupportedException($"Settings schema {candidate.SchemaVersion} is newer than this application supports ({CurrentSchemaVersion}). Saving was blocked to prevent data loss.");
        candidate.SchemaVersion = CurrentSchemaVersion;
        var json = JsonSerializer.Serialize(candidate, JsonOptions);
        await WriteAtomicAsync(_settingsPath, json, cancellationToken);
    }

    private static async Task WriteAtomicAsync(string path, string content, CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath) ?? throw new IOException("Settings directory is unavailable.");
        Directory.CreateDirectory(directory);
        var tempPath = Path.Combine(directory, "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".staging");
        try
        {
            var bytes = new System.Text.UTF8Encoding(false).GetBytes(content);
            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            File.Move(tempPath, fullPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }

    private static async Task<AppSettings> ReadAndValidateAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var settings = await JsonSerializer.DeserializeAsync<AppSettings>(stream, JsonOptions, cancellationToken) ?? new AppSettings();
        if (settings.SchemaVersion > CurrentSchemaVersion)
            throw new NotSupportedException($"Settings schema {settings.SchemaVersion} is newer than this application supports ({CurrentSchemaVersion}). Open the settings with the newer application version.");
        settings.NormalizeAfterLoad();
        settings.SchemaVersion = CurrentSchemaVersion;
        return settings;
    }

}
