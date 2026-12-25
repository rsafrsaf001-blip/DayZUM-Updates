using System.IO;
using System.Reflection;
using System.Text.Json;
using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

public sealed record LegacyImportResult(bool Success, string Message, int ActiveMods, int PausedMods);

public static class LegacyV4Importer
{
    public static async Task<LegacyImportResult> ImportEmbeddedAsync(AppSettings target, CancellationToken cancellationToken = default)
    {
        await using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DayZUM.V5.Legacy.manager.config.json");
        if (stream is null) return new(false, "The bundled V4 reference settings were not found in the package.", 0, 0);
        return await ImportFromStreamAsync(stream, target, cancellationToken);
    }

    public static async Task<LegacyImportResult> ImportAsync(string legacyConfigPath, AppSettings target, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(legacyConfigPath)) return new(false, "The V4 manager.config.json file was not found.", 0, 0);
        await using var stream = File.OpenRead(legacyConfigPath);
        return await ImportFromStreamAsync(stream, target, cancellationToken);
    }

    private static async Task<LegacyImportResult> ImportFromStreamAsync(Stream stream, AppSettings target, CancellationToken cancellationToken)
    {
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;

        target.ServerExecutablePath = Get(root, "ServerPath") is { Length: > 0 } serverDir
            ? Path.Combine(serverDir, "DayZServer_x64.exe") : target.ServerExecutablePath;
        target.WorkshopDirectory = Get(root, "WorkshopPath") ?? target.WorkshopDirectory;
        target.ServerConfigFile = Get(root, "ServerConfig") ?? target.ServerConfigFile;
        var profiles = Get(root, "ProfilesPath");
        if (!string.IsNullOrWhiteSpace(profiles) && !Path.IsPathRooted(profiles) && Get(root, "ServerPath") is { } basePath)
            profiles = Path.Combine(basePath, profiles);
        target.ProfilesDirectory = profiles ?? target.ProfilesDirectory;
        target.ClientExecutablePath = Get(root, "DayZClientPath") is { Length: > 0 } clientDir
            ? Path.Combine(clientDir, "DayZ_x64.exe") : target.ClientExecutablePath;
        if (root.TryGetProperty("Port", out var port) && port.TryGetInt32(out var parsedPort)) target.ServerPort = parsedPort;

        target.ActiveMods.Clear();
        target.DisabledMods.Clear();
        AddMods(root, "ActiveMods", target.ActiveMods);
        AddMods(root, "DisabledMods", target.DisabledMods);
        return new(true, "V4 paths and mod lists were imported. Review all paths before the first launch.", target.ActiveMods.Count, target.DisabledMods.Count);
    }

    private static string? Get(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static void AddMods(JsonElement root, string name, ICollection<ModRegistration> destination)
    {
        if (!root.TryGetProperty(name, out var list) || list.ValueKind != JsonValueKind.Array) return;
        foreach (var item in list.EnumerateArray())
        {
            destination.Add(new ModRegistration
            {
                Id = Get(item, "Id") ?? "",
                Name = Get(item, "Name") ?? "",
                Folder = Get(item, "Folder") ?? ""
            });
        }
    }
}
