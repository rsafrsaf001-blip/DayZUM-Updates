using System.Text.Json;
using System.Text.RegularExpressions;
using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

public sealed record ModProfileEntry(string Id, string Name, string Folder, bool Enabled);
public sealed record ModProfileDocument(int SchemaVersion, string Name, DateTimeOffset CreatedAt, List<ModProfileEntry> Mods);

/// <summary>Stores named loadout snapshots locally. It never copies, installs, deletes, or moves mod files.</summary>
public sealed class ModProfileService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly string _profilesDirectory;

    public ModProfileService(string? profilesDirectory = null)
    {
        _profilesDirectory = profilesDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DayZ Ultimate Manager V5", "ModProfiles");
        Directory.CreateDirectory(_profilesDirectory);
    }

    public IReadOnlyList<string> GetProfileNames()
    {
        Directory.CreateDirectory(_profilesDirectory);
        var names = new List<string>();
        foreach (var file in Directory.EnumerateFiles(_profilesDirectory, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var document = JsonSerializer.Deserialize<ModProfileDocument>(File.ReadAllText(file), JsonOptions);
                if (document is not null && IsValidName(document.Name)) names.Add(document.Name);
            }
            catch (JsonException) { /* An unreadable profile is skipped and never applied. */ }
            catch (IOException) { /* A transiently locked profile is skipped. */ }
        }
        return names.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public bool Exists(string name) => File.Exists(GetProfilePath(name));

    public string Save(string name, AppSettings settings)
    {
        ValidateName(name);
        ArgumentNullException.ThrowIfNull(settings);
        var entries = new List<ModProfileEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Add(settings.ActiveMods, true);
        Add(settings.DisabledMods, false);
        if (entries.Count == 0) throw new InvalidOperationException("There are no registered mods to save in a profile.");

        var document = new ModProfileDocument(1, name.Trim(), DateTimeOffset.Now, entries);
        var path = GetProfilePath(name);
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(document, JsonOptions), new System.Text.UTF8Encoding(false));
            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
        return $"Profile '{document.Name}' saved locally with {entries.Count} registered mod(s). No mod files were changed.";

        void Add(IEnumerable<ModRegistration> mods, bool enabled)
        {
            foreach (var mod in mods)
            {
                if (mod is null) throw new InvalidOperationException("The registration list contains an empty mod entry.");
                var id = (mod.Id ?? string.Empty).Trim();
                var folder = (mod.Folder ?? string.Empty).Trim();
                if (!IsWorkshopId(id)) throw new InvalidOperationException($"Cannot save '{mod.Name}': Workshop ID is invalid.");
                if (!IsSafeFolder(folder)) throw new InvalidOperationException($"Cannot save '{mod.Name}': its registered folder name is unsafe.");
                if (!seen.Add(id)) throw new InvalidOperationException($"Duplicate Workshop ID '{id}' exists across active/paused registrations.");
                entries.Add(new(id, (mod.Name ?? string.Empty).Trim(), folder, enabled));
            }
        }
    }

    public ModProfileDocument Load(string name)
    {
        ValidateName(name);
        var path = GetProfilePath(name);
        if (!File.Exists(path)) throw new FileNotFoundException("The selected mod profile was not found.", path);
        var info = new FileInfo(path);
        if (info.Length > 1024 * 1024) throw new InvalidDataException("The selected mod profile exceeds the 1 MB safety limit.");
        var document = JsonSerializer.Deserialize<ModProfileDocument>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidDataException("The selected mod profile is empty or invalid.");
        if (document.SchemaVersion != 1 || !string.Equals(document.Name, name, StringComparison.OrdinalIgnoreCase) || document.Mods is null || document.Mods.Count is 0 or > 500)
            throw new InvalidDataException("The selected mod profile has an unsupported schema or invalid contents.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in document.Mods)
        {
            if (entry is null || !IsWorkshopId(entry.Id) || !IsSafeFolder(entry.Folder) || !seen.Add(entry.Id))
                throw new InvalidDataException("The selected profile contains an invalid, unsafe, or duplicate mod registration.");
        }
        return document;
    }

    public void Delete(string name)
    {
        ValidateName(name);
        var path = GetProfilePath(name);
        if (!File.Exists(path)) throw new FileNotFoundException("The selected profile no longer exists.", path);
        File.Delete(path);
    }

    private string GetProfilePath(string name)
    {
        ValidateName(name);
        var path = Path.GetFullPath(Path.Combine(_profilesDirectory, name.Trim() + ".json"));
        var expectedRoot = Path.GetFullPath(_profilesDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(expectedRoot, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Profile path validation failed.");
        return path;
    }

    private static void ValidateName(string name)
    {
        if (!IsValidName(name)) throw new ArgumentException("Profile name must be 1–40 letters/numbers/spaces/underscores/hyphens and cannot contain path characters.", nameof(name));
    }

    private static bool IsValidName(string? name) => PathSafety.IsValidProfileName(name)
        && Regex.IsMatch(name!.Trim(), @"^[\p{L}\p{N} _-]+$", RegexOptions.CultureInvariant);

    private static bool IsWorkshopId(string? id) => !string.IsNullOrWhiteSpace(id) && id.Length >= 6 && id.All(char.IsAsciiDigit);
    private static bool IsSafeFolder(string? folder) => PathSafety.IsSafeRelativeFolderName(folder);
}
