using System.IO;
using System.Security.Cryptography;
using System.Text;
using DayZUM.V5.Models;
using DayZUM.V5.Services;

// Isolated Windows-only configuration persistence tests. All fixtures are created under %TEMP%.
var testRoot = Path.Combine(Path.GetTempPath(), "DayZUM-Configuration-Tests", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(testRoot);
try
{
    await VerifyReadFailureBlocksWritesAndSuccessfulReloadClearsBlockAsync(testRoot);
    await VerifyNewerSchemaCurrentFileIsPreservedAsync(testRoot);
    await VerifyInvalidJsonIsPreservedAndWritesAreBlockedAsync(testRoot);
    await VerifyAtomicSaveCreatesNoRecoveryCopyAsync(testRoot);
    Console.WriteLine("PASS: ConfigurationService atomic persistence scenarios (4/4).");
}
finally
{
    try { Directory.Delete(testRoot, recursive: true); }
    catch (IOException) { /* Best-effort cleanup of isolated temporary test files. */ }
    catch (UnauthorizedAccessException) { /* Best-effort cleanup of isolated temporary test files. */ }
}

static async Task VerifyReadFailureBlocksWritesAndSuccessfulReloadClearsBlockAsync(string root)
{
    var settingsPath = Path.Combine(root, "io-retry", "settings.json");
    var service = new ConfigurationService(settingsPath);
    await service.SaveAsync(new AppSettings { ServerExecutablePath = "test-server.exe" });

    using (var exclusiveLock = new FileStream(settingsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        var fallback = await service.LoadAsync();
        try
        {
            await service.SaveAsync(fallback);
            throw new InvalidOperationException("Save unexpectedly succeeded while the settings file was locked.");
        }
        catch (IOException ex) when (ex.Message.Contains("Saving is blocked", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("PASS: Settings writes are blocked after a read I/O failure.");
        }
    }

    var reloaded = await service.LoadAsync();
    await service.SaveAsync(reloaded);
    if (!File.Exists(settingsPath)) throw new InvalidOperationException("Settings file disappeared after a successful reload and save.");
    Console.WriteLine("PASS: A later successful current-file load clears the write block.");
}

static async Task VerifyNewerSchemaCurrentFileIsPreservedAsync(string root)
{
    var settingsPath = Path.Combine(root, "newer-schema", "settings.json");
    Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
    const string newerSchemaJson = "{\"SchemaVersion\":2,\"RconHost\":\"192.0.2.50\"}";
    await File.WriteAllTextAsync(settingsPath, newerSchemaJson, new UTF8Encoding(false));
    var before = SHA256.HashData(await File.ReadAllBytesAsync(settingsPath));

    var service = new ConfigurationService(settingsPath);
    try
    {
        _ = await service.LoadAsync();
        throw new InvalidOperationException("A newer settings schema was accepted by an older manager.");
    }
    catch (NotSupportedException) { /* Expected: don't downgrade or overwrite an unknown schema. */ }

    try
    {
        await service.SaveAsync(new AppSettings());
        throw new InvalidOperationException("Save unexpectedly succeeded after a newer schema was detected.");
    }
    catch (IOException ex) when (ex.Message.Contains("Saving is blocked", StringComparison.OrdinalIgnoreCase)) { }

    var after = SHA256.HashData(await File.ReadAllBytesAsync(settingsPath));
    if (!CryptographicOperations.FixedTimeEquals(before, after))
        throw new InvalidOperationException("The newer-schema current settings file was modified.");
    Console.WriteLine("PASS: Newer-schema current settings remain byte-for-byte unchanged.");
}

static async Task VerifyInvalidJsonIsPreservedAndWritesAreBlockedAsync(string root)
{
    var settingsPath = Path.Combine(root, "invalid-json", "settings.json");
    Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
    const string invalidJson = "{ this is not valid JSON";
    await File.WriteAllTextAsync(settingsPath, invalidJson, new UTF8Encoding(false));
    var service = new ConfigurationService(settingsPath);
    var fallback = await service.LoadAsync();
    if (service.LastLoadWarning is null || !service.LastLoadWarning.Contains("not valid JSON", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Invalid settings JSON did not produce a clear user-facing warning.");
    try
    {
        await service.SaveAsync(fallback);
        throw new InvalidOperationException("Save unexpectedly overwrote unreadable settings JSON.");
    }
    catch (IOException ex) when (ex.Message.Contains("Saving is blocked", StringComparison.OrdinalIgnoreCase)) { }
    if (await File.ReadAllTextAsync(settingsPath) != invalidJson)
        throw new InvalidOperationException("Invalid settings JSON was changed by the fallback load.");
    Console.WriteLine("PASS: Invalid JSON remains intact and default settings cannot overwrite it.");
}

static async Task VerifyAtomicSaveCreatesNoRecoveryCopyAsync(string root)
{
    var settingsPath = Path.Combine(root, "atomic", "settings.json");
    var service = new ConfigurationService(settingsPath);
    await service.SaveAsync(new AppSettings { Language = "ar-SA" });
    await service.SaveAsync(new AppSettings { Language = "en-US" });
    var saved = await service.LoadAsync();
    if (saved.Language != "en-US") throw new InvalidOperationException("Atomic settings save did not retain the latest value.");
    if (File.Exists(settingsPath + ".previous")) throw new InvalidOperationException("A persistent previous-version settings copy was created.");
    if (Directory.EnumerateFiles(Path.GetDirectoryName(settingsPath)!, "*.staging").Any())
        throw new InvalidOperationException("A temporary settings staging file was left behind.");
    Console.WriteLine("PASS: Settings are atomically replaced without a persistent previous-version copy.");
}
