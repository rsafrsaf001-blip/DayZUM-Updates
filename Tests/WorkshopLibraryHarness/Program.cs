using System.IO;
using DayZUM.V5.Services;
using DayZUM.V5.Models;

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    Console.WriteLine("PASS | " + message);
}

var temporaryRoot = Path.Combine(Path.GetTempPath(), "DayZUM-WorkshopHarness-" + Guid.NewGuid().ToString("N"));
var steamApps = Path.Combine(temporaryRoot, "steamapps");
var workshopDirectory = Path.Combine(steamApps, "workshop");
var contentRoot = Path.Combine(workshopDirectory, "content", "221100");
var commonServer = Path.Combine(steamApps, "common", "DayZServer");
var installedId = "1234567890";
var staleId = "1234567891";

try
{
    Directory.CreateDirectory(Path.Combine(contentRoot, installedId, "Addons"));
    Directory.CreateDirectory(Path.Combine(contentRoot, staleId, "Addons"));
    Directory.CreateDirectory(commonServer);
    await File.WriteAllTextAsync(Path.Combine(contentRoot, installedId, "meta.cpp"),
        "name = \"Workshop Test Mod\";\npublishedid = \"1234567890\";\n");
    await File.WriteAllTextAsync(Path.Combine(contentRoot, installedId, "Addons", "test.pbo"), "fixture");
    await File.WriteAllTextAsync(Path.Combine(contentRoot, staleId, "meta.cpp"),
        "name = \"Local Stale Folder\";\npublishedid = \"1234567891\";\n");
    await File.WriteAllTextAsync(Path.Combine(workshopDirectory, "appworkshop_221100.acf"),
        "\"AppWorkshop\"\n{\n  \"WorkshopItemsInstalled\"\n  {\n    \"1234567890\"\n    {\n      \"manifest\" \"123\"\n    }\n  }\n}\n");
    var serverExecutable = Path.Combine(commonServer, "DayZServer_x64.exe");
    await File.WriteAllBytesAsync(serverExecutable, [0x4D, 0x5A]);

    var service = new WorkshopLibraryService();
    var resolved = service.ResolveWorkshopRoot(string.Empty, serverExecutable);
    Assert(string.Equals(Path.GetFullPath(contentRoot), resolved, StringComparison.OrdinalIgnoreCase),
        "Steam Workshop path is derived from the configured server installation");

    var items = await service.ScanLocalAsync(contentRoot,
        new HashSet<string>(StringComparer.Ordinal) { installedId },
        new HashSet<string>(StringComparer.Ordinal) { installedId });
    Assert(items.Count == 2, "All numeric DayZ Workshop folders are discovered");

    var installed = items.Single(x => x.WorkshopId == installedId);
    Assert(installed.Name == "Workshop Test Mod", "Local meta.cpp name is read when public metadata is unavailable");
    Assert(installed.PboCount == 1, "PBO files are counted recursively");
    Assert(installed.LocalStateKey == "S601", "Steam appworkshop manifest marks the installed item");
    Assert(installed.IsRegistered && installed.IsActive, "Active server registration is reflected in the library model");

    var stale = items.Single(x => x.WorkshopId == staleId);
    Assert(stale.LocalStateKey == "S602" && !stale.IsRegistered,
        "Local folders absent from the Steam installed manifest remain visible but are not mislabelled as installed");

    var subscriptions = new[]
    {
        new SteamSubscriptionItem(installedId, true, false, false, false, false),
        new SteamSubscriptionItem("1234567892", false, false, true, false, false)
    };
    var merged = service.MergeSubscribedItems(items, subscriptions,
        new HashSet<string>(StringComparer.Ordinal) { installedId },
        new HashSet<string>(StringComparer.Ordinal) { installedId });
    Assert(merged.Count == 3, "Steam subscriptions are merged with all locally downloaded Workshop folders");
    var subscribedAndDownloaded = merged.Single(x => x.WorkshopId == installedId);
    Assert(subscribedAndDownloaded.IsSubscribed && subscribedAndDownloaded.IsDownloaded && subscribedAndDownloaded.IsActive,
        "A subscribed local Workshop item shows its subscription, download and active-server states independently");
    var pending = merged.Single(x => x.WorkshopId == "1234567892");
    Assert(pending.IsSubscribed && !pending.IsDownloaded && pending.IsDownloading && pending.FolderPath.Length == 0,
        "Subscribed items with no local folder remain visible as downloading without inventing a path");
    var localOnly = merged.Single(x => x.WorkshopId == staleId);
    Assert(!localOnly.IsSubscribed && localOnly.IsDownloaded,
        "Local orphan folders remain visible without being falsely marked as Steam subscriptions");
}
finally
{
    try { if (Directory.Exists(temporaryRoot)) Directory.Delete(temporaryRoot, recursive: true); } catch { }
}

Console.WriteLine("WORKSHOP LIBRARY HARNESS: PASS");

// Explicit server-loadout workflow: discovery alone must not register a mod.
var managementRoot = Path.Combine(Path.GetTempPath(), "DayZUM-ModManagementHarness-" + Guid.NewGuid().ToString("N"));
var managementSteamApps = Path.Combine(managementRoot, "steamapps");
var managementWorkshopRoot = Path.Combine(managementSteamApps, "workshop", "content", "221100");
var managementServerRoot = Path.Combine(managementSteamApps, "common", "DayZServer");
var managementWorkshopId = "2233445566";
var managementWorkshopFolder = Path.Combine(managementWorkshopRoot, managementWorkshopId);
var managementServerExe = Path.Combine(managementServerRoot, "DayZServer_x64.exe");
var managementSettingsFile = Path.Combine(managementRoot, "settings.json");

try
{
    Directory.CreateDirectory(Path.Combine(managementWorkshopFolder, "Addons"));
    Directory.CreateDirectory(managementServerRoot);
    await File.WriteAllTextAsync(Path.Combine(managementWorkshopFolder, "meta.cpp"),
        "name = \"Manual Control Test Mod\";\npublishedid = \"2233445566\";\ndependencies[] = {};\n");
    await File.WriteAllTextAsync(Path.Combine(managementWorkshopFolder, "Addons", "manual_test.pbo"), "valid-pbo-fixture");
    await File.WriteAllTextAsync(Path.Combine(managementWorkshopFolder, "test.bikey"), "test-key");
    await File.WriteAllTextAsync(managementServerExe, "fixture executable; no server process is running");

    var managementSettings = new AppSettings
    {
        ServerExecutablePath = managementServerExe,
        WorkshopDirectory = managementWorkshopRoot
    };
    var configuration = new ConfigurationService(managementSettingsFile);
    var server = new ServerProcessService(managementSettings);
    var manager = new WorkshopModManagementService();
    var discoveryService = new WorkshopLibraryService();
    var discoveredRows = await discoveryService.ScanLocalAsync(managementWorkshopRoot,
        new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
    var refreshedRow = discoveredRows.Single(x => x.WorkshopId == managementWorkshopId);
    Assert(!refreshedRow.IsRegistered && !refreshedRow.IsActive && managementSettings.ActiveMods.Count == 0,
        "Discovery/refresh does not auto-register or activate a Workshop item");
    var discoveredItem = new WorkshopLibraryItem(
        managementWorkshopId, "Manual Control Test Mod", managementWorkshopFolder, "S607",
        IsRegistered: false, IsActive: false, PboCount: 1, PreviewImagePath: string.Empty,
        IsSubscribed: true, IsDownloaded: true);

    Assert(managementSettings.ActiveMods.Count == 0 && managementSettings.DisabledMods.Count == 0,
        "A discovered Workshop item does not enter the server loadout automatically");

    var added = await manager.AddToServerAsync(discoveredItem, managementSettings, configuration, server, managementWorkshopRoot);
    var expectedServerFolder = Path.Combine(managementServerRoot, "@Manual_Control_Test_Mod_2233445566");
    Assert(added.Success && managementSettings.ActiveMods.Count == 1 && managementSettings.ActiveMods[0].Id == managementWorkshopId,
        "Explicit Add registers exactly the selected Workshop item as active");
    Assert(Directory.Exists(expectedServerFolder) && File.Exists(Path.Combine(expectedServerFolder, "Addons", "manual_test.pbo")),
        "Explicit Add copies and verifies the selected Workshop content inside the server folder");
    Assert(File.Exists(Path.Combine(managementServerRoot, "keys", "test.bikey")),
        "Explicit Add installs the mod's non-conflicting BIKEY without replacing existing server keys");

    var paused = await manager.PauseAsync(managementWorkshopId, managementSettings, configuration, server);
    Assert(paused.Success && managementSettings.ActiveMods.Count == 0 && managementSettings.DisabledMods.Count == 1,
        "Pause moves the selected registration from active to disabled");
    Assert(Directory.Exists(expectedServerFolder) && Directory.Exists(managementWorkshopFolder),
        "Pause preserves server files and Steam Workshop source files");
    var pausedRow = (await discoveryService.ScanLocalAsync(managementWorkshopRoot,
        new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal) { managementWorkshopId }))
        .Single(x => x.WorkshopId == managementWorkshopId);
    Assert(pausedRow.IsRegistered && !pausedRow.IsActive,
        "The library clearly reflects a paused registration without deleting its files");

    var resumed = await manager.ResumeAsync(managementWorkshopId, managementSettings, configuration, server);
    Assert(resumed.Success && managementSettings.ActiveMods.Count == 1 && managementSettings.DisabledMods.Count == 0,
        "Resume returns the selected paused registration to the active server loadout");
    var resumedRow = (await discoveryService.ScanLocalAsync(managementWorkshopRoot,
        new HashSet<string>(StringComparer.Ordinal) { managementWorkshopId }, new HashSet<string>(StringComparer.Ordinal) { managementWorkshopId }))
        .Single(x => x.WorkshopId == managementWorkshopId);
    Assert(resumedRow.IsRegistered && resumedRow.IsActive,
        "The library reflects the resumed mod as active on the server");

    // A dependent active mod must prevent pausing/removing its required mod.
    const string dependentId = "2233445577";
    var dependentFolder = Path.Combine(managementServerRoot, "@Dependent_Mod_2233445577");
    Directory.CreateDirectory(Path.Combine(dependentFolder, "Addons"));
    await File.WriteAllTextAsync(Path.Combine(dependentFolder, "meta.cpp"),
        "name = \"Dependent Mod\";\npublishedid = \"2233445577\";\ndependencies[] = { \"2233445566\" };\n");
    await File.WriteAllTextAsync(Path.Combine(dependentFolder, "Addons", "dependent.pbo"), "dependent-pbo");
    managementSettings.ActiveMods.Add(new ModRegistration { Id = dependentId, Name = "Dependent Mod", Folder = "@Dependent_Mod_2233445577" });
    var dependencyBlocked = false;
    try { await manager.PauseAsync(managementWorkshopId, managementSettings, configuration, server); }
    catch (InvalidOperationException) { dependencyBlocked = true; }
    Assert(dependencyBlocked && managementSettings.ActiveMods.Any(x => x.Id == managementWorkshopId),
        "Pause is blocked when another active mod declares the selected mod as a dependency");
    for (var index = managementSettings.ActiveMods.Count - 1; index >= 0; index--)
        if (managementSettings.ActiveMods[index].Id == dependentId) managementSettings.ActiveMods.RemoveAt(index);
    Directory.Delete(dependentFolder, recursive: true);

    var removed = await manager.RemoveFromServerAsync(managementWorkshopId, managementSettings, configuration, server);
    Assert(removed.Success && managementSettings.ActiveMods.Count == 0 && managementSettings.DisabledMods.Count == 0,
        "Explicit Remove clears the selected active/paused server registration");
    Assert(!Directory.Exists(expectedServerFolder) && Directory.Exists(managementWorkshopFolder),
        "Remove deletes only the verified server copy and preserves Steam Workshop source files");
    Assert(File.Exists(Path.Combine(managementServerRoot, "keys", "test.bikey")),
        "Remove leaves shared server signing keys untouched");
}
finally
{
    try { if (Directory.Exists(managementRoot)) Directory.Delete(managementRoot, recursive: true); } catch { }
}

Console.WriteLine("WORKSHOP MOD MANAGEMENT HARNESS: PASS");
