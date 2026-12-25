using System.IO;
using DayZUM.V5.Services;

var root = Path.Combine(Path.GetTempPath(), "DayZUM-Economy-Harness", Guid.NewGuid().ToString("N"));
var mission = Path.Combine(root, "mpmissions", "dayzOffline.test");
var db = Path.Combine(mission, "db");
var custom = Path.Combine(mission, "custom_ce");
Directory.CreateDirectory(db);
Directory.CreateDirectory(custom);
try
{
    await File.WriteAllTextAsync(Path.Combine(db, "types.xml"), """
        <types>
          <type name="Apple"><nominal>50</nominal><min>10</min><lifetime>3600</lifetime><restock>0</restock><quantmin>10</quantmin><quantmax>50</quantmax><category name="food"/></type>
          <type name="VanillaOnly"><nominal>25</nominal><min>5</min><lifetime>1800</lifetime><restock>0</restock><quantmin>-1</quantmin><quantmax>-1</quantmax></type>
        </types>
        """);
    await File.WriteAllTextAsync(Path.Combine(db, "events.xml"), """
        <events><event name="StaticHeli"><nominal>1</nominal><min>1</min><max>3</max><lifetime>3600</lifetime><restock>0</restock><active>1</active></event></events>
        """);
    await File.WriteAllTextAsync(Path.Combine(db, "globals.xml"), """
        <variables><var name="AnimalMaxCount" type="0" value="200" /></variables>
        """);
    await File.WriteAllTextAsync(Path.Combine(mission, "cfgeconomycore.xml"), """
        <economycore>
          <ce folder="custom_ce">
            <file name="types_mod.xml" type="types" />
            <file name="events_mod.xml" type="events" />
            <file name="globals_mod.xml" type="globals" />
          </ce>
        </economycore>
        """);
    await File.WriteAllTextAsync(Path.Combine(custom, "types_mod.xml"), """
        <types>
          <type name="Apple"><nominal>12</nominal></type>
          <type name="ModGun"><nominal>3</nominal><min>0</min><lifetime>7200</lifetime><restock>0</restock><quantmin>-1</quantmin><quantmax>-1</quantmax></type>
        </types>
        """);
    await File.WriteAllTextAsync(Path.Combine(custom, "events_mod.xml"), """
        <events><event name="ModConvoy"><nominal>2</nominal><min>1</min><max>4</max><lifetime>1800</lifetime><restock>600</restock><active>1</active></event></events>
        """);
    await File.WriteAllTextAsync(Path.Combine(custom, "globals_mod.xml"), """
        <variables><var name="AnimalMaxCount" type="0" value="300" /></variables>
        """);
    await File.WriteAllTextAsync(Path.Combine(custom, "types_unused.xml"), "<types><type name=\"NotRegistered\"><nominal>999</nominal></type></types>");

    var service = new EconomyService();
    var scan = service.Scan(db);
    var apple = scan.Types.Single(x => x.Name == "Apple");
    if (apple.Nominal != 12 || apple.Minimum != 10 || !apple.SourceLabel.StartsWith("Custom", StringComparison.Ordinal))
        throw new InvalidOperationException("Partial custom type override was not merged over the vanilla values.");
    if (scan.Types.Any(x => x.Name == "NotRegistered"))
        throw new InvalidOperationException("Unregistered custom type file was incorrectly included.");
    if (!scan.Types.Any(x => x.Name == "VanillaOnly" && x.SourceLabel == "Vanilla"))
        throw new InvalidOperationException("Vanilla type source was not retained.");
    if (!scan.Events.Any(x => x.Name == "ModConvoy" && x.SourceLabel.StartsWith("Custom", StringComparison.Ordinal)))
        throw new InvalidOperationException("Registered custom event was not scanned.");
    var global = scan.Globals.Single(x => x.Name == "AnimalMaxCount");
    if (global.Value != 300m || !global.SourceLabel.StartsWith("Custom", StringComparison.Ordinal))
        throw new InvalidOperationException("Registered custom global value did not override the base value.");

    var originalTypesXml = await File.ReadAllTextAsync(Path.Combine(custom, "types_mod.xml"));
    apple.Minimum = 8; // The field was absent from the partial custom override and must be inserted safely.
    global.Value = 350m;
    var convoy = scan.Events.Single(x => x.Name == "ModConvoy");
    convoy.Nominal = 3;
    service.SaveChanges(scan.Types, scan.Events, scan.Globals);

    var savedTypes = await File.ReadAllTextAsync(Path.Combine(custom, "types_mod.xml"));
    var savedGlobals = await File.ReadAllTextAsync(Path.Combine(custom, "globals_mod.xml"));
    var savedEvents = await File.ReadAllTextAsync(Path.Combine(custom, "events_mod.xml"));
    if (!savedTypes.Contains("<min>8</min>", StringComparison.Ordinal) || !savedGlobals.Contains("value=\"350\"", StringComparison.Ordinal) || !savedEvents.Contains("<nominal>3</nominal>", StringComparison.Ordinal))
        throw new InvalidOperationException("Economy changes were not written to their registered custom files.");
    var previousTypes = await File.ReadAllTextAsync(Path.Combine(custom, "types_mod.xml.previous"));
    if (!string.Equals(previousTypes, originalTypesXml, StringComparison.Ordinal))
        throw new InvalidOperationException("Economy did not retain the exact pre-change XML in its single .previous file.");
    if (Directory.EnumerateFiles(mission, "*.previous", SearchOption.AllDirectories).Count() != 3)
        throw new InvalidOperationException("Economy should retain exactly one previous version per changed XML file.");
    if (Directory.EnumerateFiles(mission, "*.rollback", SearchOption.AllDirectories).Any() || Directory.EnumerateFiles(mission, "*.staging", SearchOption.AllDirectories).Any() || Directory.EnumerateFiles(mission, "*.previous-staging", SearchOption.AllDirectories).Any())
        throw new InvalidOperationException("Temporary economy transaction files were left behind after success.");

    if (!UpdateService.IsValidFeedUrl("https://updates.example.invalid/manifest.json") || UpdateService.IsValidFeedUrl("http://updates.example.invalid/manifest.json"))
        throw new InvalidOperationException("Update feed HTTPS validation is incorrect.");
    Console.WriteLine("PASS: Economy CE integration and Update Center validation (8/8).");
}
finally
{
    try { Directory.Delete(root, recursive: true); }
    catch (IOException) { }
    catch (UnauthorizedAccessException) { }
}
