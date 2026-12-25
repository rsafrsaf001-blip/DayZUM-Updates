using System.Text.Json;
using System.Text.Json.Nodes;
using DayZUM.V5.Models;
using DayZUM.V5.Services;

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException("ASSERTION FAILED: " + message);
    Console.WriteLine("PASS | " + message);
}

var root = Path.Combine(Path.GetTempPath(), "DayZUM-Phase1RemainingHarness-" + Guid.NewGuid().ToString("N"));
var serverRoot = Path.Combine(root, "DayZServer");
var profiles = Path.Combine(serverRoot, "profiles");
var battleye = Path.Combine(serverRoot, "battleye");
var modRoot = Path.Combine(serverRoot, "@HarnessMod");
var workshop = Path.Combine(root, "SteamLibrary", "steamapps", "workshop", "content", "221100");
var appData = Path.Combine(root, "AppData", "Almutairi", "DayZ Ultimate Manager V5");
var settingsPath = Path.Combine(appData, "settings.json");
Directory.CreateDirectory(profiles);
Directory.CreateDirectory(battleye);
Directory.CreateDirectory(modRoot);
Directory.CreateDirectory(workshop);
Directory.CreateDirectory(appData);

try
{
    var serverExe = Path.Combine(serverRoot, "DayZServer_x64.exe");
    var config = Path.Combine(serverRoot, "serverDZ.cfg");
    var types = Path.Combine(serverRoot, "mpmissions", "dayzOffline.chernarusplus", "db", "types.xml");
    var globals = Path.Combine(serverRoot, "mpmissions", "dayzOffline.chernarusplus", "db", "globals.xml");
    var events = Path.Combine(serverRoot, "mpmissions", "dayzOffline.chernarusplus", "db", "events.xml");
    var rpt = Path.Combine(profiles, "server.RPT");
    var beLog = Path.Combine(battleye, "beserver_x64.log");
    var modFile = Path.Combine(modRoot, "harness.pbo");
    var unregisteredModRoot = Path.Combine(serverRoot, "@UnregisteredHarnessMod");
    var unregisteredModFile = Path.Combine(unregisteredModRoot, "unregistered.pbo");
    Directory.CreateDirectory(unregisteredModRoot);
    var sharedWorkshopFile = Path.Combine(workshop, "999999", "shared-workshop-file.pbo");
    Directory.CreateDirectory(Path.GetDirectoryName(types)!);
    Directory.CreateDirectory(Path.GetDirectoryName(sharedWorkshopFile)!);
    // Synthetic TEST_ONLY sentinels exercise redaction; they are not valid server credentials.
    File.WriteAllText(serverExe, "fixture executable marker");
    File.WriteAllText(config, "hostname = \"Harness Server\";\npassword = \"TEST_ONLY_SERVER_SECRET_SENTINEL\";\n");
    File.WriteAllText(types, "<types><type name=\"harness\" /></types>");
    File.WriteAllText(globals, "<globals><var name=\"harness\" /></globals>");
    File.WriteAllText(events, "<events><event name=\"harness\" /></events>");
    File.WriteAllText(rpt, "@HarnessMod SCRIPT ERROR: fixture line password=\"TEST_ONLY_LOG_SECRET_SENTINEL\"\n");
    File.WriteAllText(beLog, "BattlEye fixture log\n");
    File.WriteAllText(modFile, "mod-fixture-v1");
    File.WriteAllText(unregisteredModFile, "unregistered-mod-fixture-v1");
    File.WriteAllText(sharedWorkshopFile, "shared-workshop-fixture");

    var settings = new AppSettings
    {
        ServerExecutablePath = serverExe,
        ServerConfigFile = "serverDZ.cfg",
        ProfilesDirectory = profiles,
        BattleEyeDirectory = battleye,
        WorkshopDirectory = workshop,
        ServerPort = 2302,
        RconPort = 2305,
        RconEnabled = false,
        RconPasswordProtected = "opaque-dpapi-test-placeholder",
        SnapshotRetentionCount = 10,
        InvestigatorMonitoringEnabled = false,
    };
    settings.ActiveMods.Add(new ModRegistration { Id = "999999", Name = "Harness Mod", Folder = "@HarnessMod" });
    await File.WriteAllTextAsync(settingsPath, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));

    // Time Machine: production snapshot creation, expected server categories, SHA comparison and restore.
    var snapshots = Path.Combine(appData, "Snapshots");
    var timeMachine = new TimeMachineService(settingsPath, snapshots);
    var created = await timeMachine.CreateSnapshotAsync(settings, "harness", ["RConPassword=TEST_ONLY_LOG_SECRET_SENTINEL", "normal diagnostic line"]);
    Require(created.Success && !created.IsPartial, "Time Machine creates a complete server-scoped snapshot when every configured source is available");
    var createdSnapshotFolderName = Path.GetFileName(created.SnapshotPath ?? throw new InvalidOperationException("Successful snapshot did not return a snapshot path."));
    var manifestPath = Path.Combine(created.SnapshotPath!, "manifest.json");
    var manifestText = await File.ReadAllTextAsync(manifestPath);
    using (var manifestDoc = JsonDocument.Parse(manifestText))
    {
        var categories = manifestDoc.RootElement.GetProperty("Files").EnumerateArray().Select(x => x.GetProperty("Category").GetString()).ToHashSet();
        foreach (var category in new[] { "manager-settings", "server-config", "server-xml", "profiles", "server-mods", "battleye-logs" })
            Require(categories.Contains(category), "Snapshot manifest includes category " + category);
        var relativePaths = manifestDoc.RootElement.GetProperty("Files").EnumerateArray().Select(x => x.GetProperty("RelativePath").GetString() ?? string.Empty).ToArray();
        Require(relativePaths.Any(x => x.StartsWith("@UnregisteredHarnessMod\\", StringComparison.OrdinalIgnoreCase) || x.StartsWith("@UnregisteredHarnessMod/", StringComparison.OrdinalIgnoreCase)), "Time Machine also captures actual server-side @ mod folders that are not registered in the manager");
        Require(!manifestText.Contains("TEST_ONLY_SERVER_SECRET_SENTINEL", StringComparison.Ordinal) && !manifestText.Contains("TEST_ONLY_LOG_SECRET_SENTINEL", StringComparison.Ordinal), "Snapshot manifest does not disclose server or evidence secret values");
    }
    var evidencePath = Path.Combine(created.SnapshotPath!, "incident-evidence.txt");
    Require(File.Exists(evidencePath) && !(await File.ReadAllTextAsync(evidencePath)).Contains("TEST_ONLY_LOG_SECRET_SENTINEL", StringComparison.Ordinal), "Crash evidence is redacted before it is stored in a snapshot");
    Require(!Directory.EnumerateFiles(created.SnapshotPath!, "*", SearchOption.AllDirectories).Any(x => Path.GetFileName(x).Equals("shared-workshop-file.pbo", StringComparison.OrdinalIgnoreCase)), "Time Machine excludes the shared Workshop library");

    File.WriteAllText(config, "hostname = \"Changed\";\n");
    File.WriteAllText(types, "<types><type name=\"changed\" /></types>");
    File.WriteAllText(rpt, "modified profile log\n");
    File.WriteAllText(modFile, "mod-fixture-v2");
    File.WriteAllText(unregisteredModFile, "unregistered-mod-fixture-v2");
    var comparison = await timeMachine.CompareSnapshotAsync(settings, createdSnapshotFolderName);
    Require(comparison.Success && comparison.Changed >= 3 && comparison.Unavailable == 0, "Time Machine SHA-256 comparison detects changed server, profile and mod files without reading values into the UI");
    var unsafeComparison = await timeMachine.CompareSnapshotAsync(settings, "..");
    Require(!unsafeComparison.Success, "Time Machine rejects snapshot traversal names before reading manifests");

    var tamperedSnapshotName = "tampered-manifest-fixture";
    var tamperedSnapshotPath = Path.Combine(snapshots, tamperedSnapshotName);
    Directory.CreateDirectory(tamperedSnapshotPath);
    var tamperedManifest = JsonNode.Parse(manifestText)!;
    tamperedManifest["Files"]![0]!["StoredPath"] = "files/../../escape.json";
    await File.WriteAllTextAsync(Path.Combine(tamperedSnapshotPath, "manifest.json"), tamperedManifest.ToJsonString());
    var tamperedComparison = await timeMachine.CompareSnapshotAsync(settings, tamperedSnapshotName);
    Require(!tamperedComparison.Success, "Time Machine rejects tampered manifest storage paths before reading or restoring payloads");

    var blockedTimeMachine = new TimeMachineService(settingsPath, snapshots, serverRunning: () => true);
    var configBeforeBlockedRestore = await File.ReadAllTextAsync(config);
    var blockedRestore = await blockedTimeMachine.RestoreSnapshotAsync(settings, createdSnapshotFolderName);
    Require(!blockedRestore.Success && (await File.ReadAllTextAsync(config)) == configBeforeBlockedRestore,
        "Time Machine service itself blocks restore while the server is running before changing any files");

    var restored = await timeMachine.RestoreSnapshotAsync(settings, createdSnapshotFolderName);
    Require(restored.Success, "Time Machine restore creates a complete pre-restore snapshot and restores validated payloads");
    Require((await File.ReadAllTextAsync(config)).Contains("TEST_ONLY_SERVER_SECRET_SENTINEL", StringComparison.Ordinal), "Time Machine restores serverDZ.cfg contents from the selected snapshot");
    Require((await File.ReadAllTextAsync(modFile)) == "mod-fixture-v1", "Time Machine restores registered server mod data");
    Require((await File.ReadAllTextAsync(unregisteredModFile)) == "unregistered-mod-fixture-v1", "Time Machine restores discovered unregistered server-side @ mod data");
    Require((await File.ReadAllTextAsync(rpt)).Contains("TEST_ONLY_LOG_SECRET_SENTINEL", StringComparison.Ordinal), "Time Machine restores profile log files as requested");

    var partialSettings = settings.Clone();
    partialSettings.SnapshotRetentionCount = 1;
    partialSettings.ProfilesDirectory = Path.Combine(serverRoot, "missing-profiles-fixture");
    var partialSnapshot = await timeMachine.CreateSnapshotAsync(partialSettings, "partial-fixture");
    Require(partialSnapshot.Success && partialSnapshot.IsPartial, "Time Machine finalizes an explicit partial manifest when a configured server source is missing");
    Require(timeMachine.GetSnapshots().Any(x => x.FolderName == Path.GetFileName(created.SnapshotPath)), "A partial snapshot never prunes an existing complete snapshot, even when retention is one");
    var partialSummary = timeMachine.GetSnapshots().Single(x => x.FolderName == Path.GetFileName(partialSnapshot.SnapshotPath));
    Require(partialSummary.Status.StartsWith("Partial", StringComparison.Ordinal), "Partial snapshots are visibly classified and are not presented as complete restore points");

    var retentionSettings = settings.Clone();
    retentionSettings.SnapshotRetentionCount = 1;
    var retentionResult = await timeMachine.CreateSnapshotAsync(retentionSettings, "retention-fixture");
    Require(retentionResult.Success && !retentionResult.IsPartial, "A new complete snapshot is finalized before retention cleanup begins");
    Require(timeMachine.GetSnapshots().Count == 1, "Retention prunes older readable snapshots only after a new complete snapshot succeeds");

    // Safe Mode: user-confirmed LKG, masked preview, safe baseline, and transactional settings application.
    var safeMode = new SafeModeService(Path.Combine(appData, "SafeMode"));
    await safeMode.MarkLastKnownGoodAsync(settings, serverConfirmedRunning: true);
    var lastKnownGood = await safeMode.LoadLastKnownGoodAsync();
    Require(lastKnownGood is not null && lastKnownGood.ServerExecutablePath == settings.ServerExecutablePath, "Safe Mode stores and reloads one Last Known Good checkpoint");
    var baseline = safeMode.BuildSafeBaseline(settings);
    Require(baseline.ActiveMods.Count == 0 && !baseline.RconEnabled && !baseline.AutoMaintenanceEnabled,
        "Safe baseline disables active mods, RCon and automatic maintenance");
    var preview = SafeModeService.BuildPreview(settings, baseline, "HARNESS PREVIEW");
    Require(!preview.Contains("opaque-dpapi-test-placeholder", StringComparison.Ordinal), "Safe Mode change preview never includes protected credential material");
    var configService = new ConfigurationService(settingsPath);
    var serverService = new ServerProcessService(settings);
    await safeMode.ApplyAsync(settings, baseline, configService, serverService);
    Require(!settings.RconEnabled && settings.ActiveMods.Count == 0, "Safe Mode applies settings only after transactional ConfigurationService save");

    // Investigator and Health Score: evidence-only classification, redaction, bounded live tail and unknown scoring.
    var classification = InvestigatorRules.Classify("SCRIPT ERROR: fixture password=\"TEST_ONLY_LOG_SECRET_SENTINEL\"");
    Require(classification is not null && !classification.SafeLine.Contains("TEST_ONLY_LOG_SECRET_SENTINEL", StringComparison.Ordinal)
        && classification.Category == "Script" && !string.IsNullOrWhiteSpace(classification.LikelyArea),
        "Investigator classifies evidence and redacts quoted secrets before exposure");
    var jsonSecretLine = InvestigatorRules.Sanitize("SCRIPT ERROR: {\"RConPassword\": \"TEST_ONLY_LOG_SECRET_SENTINEL\"}");
    Require(!jsonSecretLine.Contains("TEST_ONLY_LOG_SECRET_SENTINEL", StringComparison.Ordinal), "Investigator redacts JSON-quoted credential keys as well as plain key=value log fields");
    var emptyHealth = HealthScoreService.Calculate(null, false, false, false, false, false, 0, false);
    Require(emptyHealth.Score is null && emptyHealth.Factors.All(x => x.Score is null), "Health Score treats unavailable inputs as Unknown and excludes them from scoring");
    var noLogData = HealthScoreService.Calculate(new ProcessSnapshot(true, 1234, serverExe, 1024), true, false, false, true, true, 0, false, logSourcesAvailable: false);
    Require(noLogData.Factors.Single(x => x.Name == "Log error rate").Score is null, "Health Score treats missing readable log files as Unknown instead of a clean zero-error rate");
    var runningHealth = HealthScoreService.Calculate(new ProcessSnapshot(true, 1234, serverExe, 1024), true, false, false, false, false, 0, false);
    Require(runningHealth.Score == 100, "Health Score uses the weighted known factors only");

    var investigatorSettings = settings.Clone();
    investigatorSettings.ActiveMods.Add(new ModRegistration { Id = "999999", Name = "Harness Mod", Folder = "@HarnessMod" });
    investigatorSettings.RconPasswordProtected = string.Empty;
    investigatorSettings.InvestigatorMonitoringEnabled = true;
    var investigator = new AutomatedInvestigatorService(new ServerProcessService(investigatorSettings), timeMachine, investigatorSettings);
    try
    {
        await Task.Delay(TimeSpan.FromSeconds(3.5));
        var observations = investigator.GetRecentEvidence(50);
        Require(observations.Any(x => x.Category == "Script" && !x.Evidence.Contains("TEST_ONLY_LOG_SECRET_SENTINEL", StringComparison.Ordinal)), "Automated Investigator tails live RPT data and stores sanitized evidence");
        Require(observations.Any(x => x.SuspectedMod.Contains("@HarnessMod", StringComparison.Ordinal) && x.SuspectedMod.Contains("candidate only", StringComparison.Ordinal)), "Automated Investigator names a suspected mod only when its exact registered folder is present in evidence");
        Require(investigator.GetSignatureSummaries().Any(x => x.Signature == "script-error" && x.Count >= 1), "Automated Investigator aggregates recurring signatures with evidence-based likely areas");
    }
    finally { investigator.Dispose(); }

    // The integrated AppSettings contract does not expose a restart automation option.
    Require(typeof(AppSettings).GetProperties().All(x => !x.Name.Contains("Restart", StringComparison.OrdinalIgnoreCase)),
        "Restart automation is not exposed in the integrated settings model");
    Console.WriteLine("RESULT: PHASE 1 REMAINING HARNESS PASS");
}
finally
{
    try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
}
