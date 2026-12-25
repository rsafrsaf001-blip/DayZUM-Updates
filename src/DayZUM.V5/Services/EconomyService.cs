using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

/// <summary>Conservative DayZ Central Economy editor for vanilla files and files registered by cfgeconomycore.xml.</summary>
public sealed class EconomyService
{
    private const int MaxXmlBytes = 16 * 1024 * 1024;
    private const int MaxRegisteredFiles = 80;
    private static readonly Regex TemplatePattern = new(@"(?im)\btemplate\s*=\s*""(?<value>[^""]+)""", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly string[] TypeFieldOrder = ["nominal", "min", "lifetime", "restock", "quantmin", "quantmax", "cost", "flags", "category", "usage", "value", "tag"];
    private static readonly string[] EventFieldOrder = ["nominal", "min", "max", "lifetime", "restock", "saferadius", "distanceradius", "cleanupradius", "flags", "position", "limit", "active", "children"];

    private readonly Func<bool>? _serverRunning;

    public EconomyService(Func<bool>? serverRunning = null) => _serverRunning = serverRunning;

    private sealed record SourceFile(string Path, string Kind, bool IsCustom);

    public string? FindDatabaseDirectory(string serverExecutablePath, string serverConfigPath)
    {
        if (string.IsNullOrWhiteSpace(serverExecutablePath) || !File.Exists(serverExecutablePath)) return null;
        var serverRoot = Path.GetDirectoryName(Path.GetFullPath(serverExecutablePath));
        if (string.IsNullOrWhiteSpace(serverRoot)) return null;
        var missionRoot = Path.Combine(serverRoot, "mpmissions");
        if (!Directory.Exists(missionRoot)) return null;

        var preferredMission = string.Empty;
        if (!string.IsNullOrWhiteSpace(serverConfigPath) && File.Exists(serverConfigPath))
        {
            try { preferredMission = TemplatePattern.Match(File.ReadAllText(serverConfigPath)).Groups["value"].Value.Trim(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        if (!string.IsNullOrWhiteSpace(preferredMission))
        {
            var candidate = Path.GetFullPath(Path.Combine(missionRoot, preferredMission, "db"));
            if (IsWithin(missionRoot, candidate) && File.Exists(Path.Combine(candidate, "types.xml"))) return candidate;
        }

        try
        {
            foreach (var mission in Directory.EnumerateDirectories(missionRoot, "*", new EnumerationOptions
            {
                RecurseSubdirectories = false, IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline
            }).Take(64))
            {
                var candidate = Path.Combine(mission, "db");
                if (File.Exists(Path.Combine(candidate, "types.xml"))) return candidate;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    public EconomyScanResult Scan(string databaseDirectory)
    {
        if (string.IsNullOrWhiteSpace(databaseDirectory)) throw new ArgumentException("Choose the DayZ mission db folder.", nameof(databaseDirectory));
        var dbRoot = Path.GetFullPath(databaseDirectory);
        if (!Directory.Exists(dbRoot)) throw new DirectoryNotFoundException("The selected economy database folder was not found.");
        var baseTypesPath = Path.Combine(dbRoot, "types.xml");
        if (!File.Exists(baseTypesPath)) throw new FileNotFoundException("The selected folder does not contain types.xml.", baseTypesPath);
        var missionRoot = Directory.GetParent(dbRoot)?.FullName ?? throw new InvalidDataException("The mission folder could not be resolved from the db folder.");

        var warnings = new List<string>();
        var sources = new List<SourceFile>();
        AddBaseSource("types", "types.xml", true);
        AddBaseSource("events", "events.xml", false);
        AddBaseSource("globals", "globals.xml", false);
        ReadCustomSources();
        if (sources.Count > MaxRegisteredFiles) throw new InvalidDataException("The mission registers more than 80 economy XML files. The scan was stopped for safety.");

        var effectiveTypes = new Dictionary<string, EconomyTypeEntry>(StringComparer.OrdinalIgnoreCase);
        var effectiveEvents = new Dictionary<string, EconomyEventEntry>(StringComparer.OrdinalIgnoreCase);
        var effectiveGlobals = new Dictionary<string, EconomyGlobalEntry>(StringComparer.OrdinalIgnoreCase);
        var loadedFiles = 0;

        foreach (var source in sources)
        {
            try
            {
                var info = new FileInfo(source.Path);
                if (info.Length > MaxXmlBytes) { warnings.Add($"Skipped {Path.GetFileName(source.Path)} because it exceeds 16 MB."); continue; }
                var document = LoadDocument(source.Path);
                loadedFiles++;
                if (source.Kind == "types")
                {
                    foreach (var element in document.Descendants().Where(x => x.Name.LocalName.Equals("type", StringComparison.OrdinalIgnoreCase)))
                    {
                        var name = (string?)element.Attribute("name");
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        effectiveTypes.TryGetValue(name, out var previous);
                        if (source.IsCustom && previous is null && TypeFieldOrder.Take(6).Any(field => element.Elements().All(x => !x.Name.LocalName.Equals(field, StringComparison.OrdinalIgnoreCase))))
                            warnings.Add($"A new custom item definition is incomplete: {name}. Missing values are shown as zero or -1 until you verify the file.");
                        effectiveTypes[name] = new EconomyTypeEntry(name, source.Path, SourceLabel(source), element,
                            ReadEffectiveInt(element, "nominal", previous?.Nominal ?? 0),
                            ReadEffectiveInt(element, "min", previous?.Minimum ?? 0),
                            ReadEffectiveInt(element, "lifetime", previous?.Lifetime ?? 0),
                            ReadEffectiveInt(element, "restock", previous?.Restock ?? 0),
                            ReadEffectiveInt(element, "quantmin", previous?.QuantityMinimum ?? -1),
                            ReadEffectiveInt(element, "quantmax", previous?.QuantityMaximum ?? -1),
                            ReadFirstName(element, "category") is { Length: > 0 } category ? category : previous?.Category ?? string.Empty,
                            ReadFirstName(element, "usage") is { Length: > 0 } usage ? usage : previous?.Usage ?? string.Empty);
                    }
                }
                else if (source.Kind == "events")
                {
                    foreach (var element in document.Descendants().Where(x => x.Name.LocalName.Equals("event", StringComparison.OrdinalIgnoreCase)))
                    {
                        var name = (string?)element.Attribute("name");
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        effectiveEvents.TryGetValue(name, out var previous);
                        if (source.IsCustom && previous is null && new[] { "nominal", "min", "max", "lifetime", "restock", "active" }.Any(field => element.Elements().All(x => !x.Name.LocalName.Equals(field, StringComparison.OrdinalIgnoreCase))))
                            warnings.Add($"A new custom event definition is incomplete: {name}. Review its missing fields before editing.");
                        effectiveEvents[name] = new EconomyEventEntry(name, source.Path, SourceLabel(source), element,
                            ReadEffectiveInt(element, "nominal", previous?.Nominal ?? 0),
                            ReadEffectiveInt(element, "min", previous?.Minimum ?? 0),
                            ReadEffectiveInt(element, "max", previous?.Maximum ?? 0),
                            ReadEffectiveInt(element, "lifetime", previous?.Lifetime ?? 0),
                            ReadEffectiveInt(element, "restock", previous?.Restock ?? 0),
                            ReadEffectiveInt(element, "active", previous?.Active == true ? 1 : 0) != 0);
                    }
                }
                else if (source.Kind == "globals")
                {
                    foreach (var element in document.Descendants().Where(x => x.Name.LocalName.Equals("var", StringComparison.OrdinalIgnoreCase)))
                    {
                        var name = (string?)element.Attribute("name");
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        var variableType = (string?)element.Attribute("type");
                        if (string.IsNullOrWhiteSpace(variableType)) { warnings.Add($"Skipped a global variable without a type attribute in {Path.GetFileName(source.Path)}."); continue; }
                        if (!decimal.TryParse((string?)element.Attribute("value"), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                        { warnings.Add($"Skipped a global variable with an invalid value in {Path.GetFileName(source.Path)}."); continue; }
                        effectiveGlobals[name] = new EconomyGlobalEntry(name, variableType, source.Path, SourceLabel(source), element, value);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or InvalidOperationException)
            {
                warnings.Add($"A registered economy file could not be inspected: {Path.GetFileName(source.Path)} ({ex.GetType().Name}).");
            }
        }

        return new EconomyScanResult(dbRoot,
            effectiveTypes.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
            effectiveEvents.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
            effectiveGlobals.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray(), warnings, loadedFiles);

        void AddBaseSource(string kind, string fileName, bool required)
        {
            var path = Path.Combine(dbRoot, fileName);
            if (File.Exists(path)) sources.Add(new SourceFile(path, kind, false));
            else if (required) throw new FileNotFoundException($"The base mission file {fileName} is missing.", path);
        }

        void ReadCustomSources()
        {
            var corePath = Path.Combine(missionRoot, "cfgeconomycore.xml");
            if (!File.Exists(corePath)) return;
            try
            {
                var core = LoadDocument(corePath);
                foreach (var ce in core.Descendants().Where(x => x.Name.LocalName.Equals("ce", StringComparison.OrdinalIgnoreCase)))
                {
                    var folder = (string?)ce.Attribute("folder");
                    if (string.IsNullOrWhiteSpace(folder)) { warnings.Add("A custom economy include has no folder value and was ignored."); continue; }
                    foreach (var file in ce.Elements().Where(x => x.Name.LocalName.Equals("file", StringComparison.OrdinalIgnoreCase)))
                    {
                        var kind = ((string?)file.Attribute("type") ?? string.Empty).Trim().ToLowerInvariant();
                        if (kind is not ("types" or "events" or "globals")) continue;
                        var name = (string?)file.Attribute("name");
                        if (string.IsNullOrWhiteSpace(name)) { warnings.Add("A custom economy include has no file name and was ignored."); continue; }
                        var customPath = Path.GetFullPath(Path.Combine(missionRoot, folder, name));
                        if (!IsWithin(missionRoot, customPath)) { warnings.Add("A custom economy include points outside the active mission and was blocked."); continue; }
                        if (HasReparsePointBetween(missionRoot, customPath) || (File.Exists(customPath) && (File.GetAttributes(customPath) & FileAttributes.ReparsePoint) != 0)) { warnings.Add("A custom economy include crosses a linked file or folder and was blocked."); continue; }
                        if (!File.Exists(customPath)) { warnings.Add($"Registered custom economy file was not found: {Path.GetFileName(name)}."); continue; }
                        if (!sources.Any(x => string.Equals(x.Path, customPath, StringComparison.OrdinalIgnoreCase)))
                            sources.Add(new SourceFile(customPath, kind, true));
                        if (sources.Count > MaxRegisteredFiles) { warnings.Add("The 80 registered economy file limit was reached."); return; }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or InvalidOperationException)
            {
                warnings.Add("The mission's custom economy registration file could not be read. Only base economy files were inspected.");
            }
        }
    }

    public void SaveChanges(IEnumerable<EconomyTypeEntry> typeEntries, IEnumerable<EconomyEventEntry> eventEntries,
        IEnumerable<EconomyGlobalEntry> globalEntries)
    {
        var changedTypes = typeEntries.Where(x => x.IsModified).ToArray();
        var changedEvents = eventEntries.Where(x => x.IsModified).ToArray();
        var changedGlobals = globalEntries.Where(x => x.IsModified).ToArray();
        if (changedTypes.Length + changedEvents.Length + changedGlobals.Length == 0) return;
        EnsureServerStopped();
        Validate(changedTypes, changedEvents, changedGlobals);

        var documents = new Dictionary<string, XDocument>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in changedTypes.Select(x => x.FilePath).Concat(changedEvents.Select(x => x.FilePath)).Concat(changedGlobals.Select(x => x.FilePath)).Distinct(StringComparer.OrdinalIgnoreCase))
            documents[path] = LoadDocument(path);

        foreach (var item in changedTypes)
        {
            var element = FindElement(documents[item.FilePath], "type", item.Name);
            SetChildValue(element, "nominal", item.Nominal, TypeFieldOrder);
            SetChildValue(element, "min", item.Minimum, TypeFieldOrder);
            SetChildValue(element, "lifetime", item.Lifetime, TypeFieldOrder);
            SetChildValue(element, "restock", item.Restock, TypeFieldOrder);
            SetChildValue(element, "quantmin", item.QuantityMinimum, TypeFieldOrder);
            SetChildValue(element, "quantmax", item.QuantityMaximum, TypeFieldOrder);
        }
        foreach (var item in changedEvents)
        {
            var element = FindElement(documents[item.FilePath], "event", item.Name);
            SetChildValue(element, "nominal", item.Nominal, EventFieldOrder);
            SetChildValue(element, "min", item.Minimum, EventFieldOrder);
            SetChildValue(element, "max", item.Maximum, EventFieldOrder);
            SetChildValue(element, "lifetime", item.Lifetime, EventFieldOrder);
            SetChildValue(element, "restock", item.Restock, EventFieldOrder);
            SetChildValue(element, "active", item.Active ? 1 : 0, EventFieldOrder);
        }
        foreach (var item in changedGlobals)
        {
            var element = FindElement(documents[item.FilePath], "var", item.Name, attributeName: "name");
            if (element.Attribute("value") is null) throw new InvalidDataException($"A required value attribute is missing for {item.Name}. The file was not changed.");
            element.SetAttributeValue("value", item.Value.ToString(CultureInfo.InvariantCulture));
        }

        AtomicWriteSet(documents, EnsureServerStopped);
    }

    private void EnsureServerStopped()
    {
        if (_serverRunning?.Invoke() == true)
            throw new InvalidOperationException("Economy changes are blocked while the DayZ server is running. Stop the server and scan again.");
    }

    private static void Validate(EconomyTypeEntry[] types, EconomyEventEntry[] events, EconomyGlobalEntry[] globals)
    {
        static void InRange(int value, int minimum, int maximum, string field, string name)
        {
            if (value < minimum || value > maximum)
                throw new InvalidDataException($"{field} is outside the supported range for {name}.");
        }
        foreach (var item in types)
        {
            InRange(item.Nominal, 0, 1_000_000, "Nominal", item.Name);
            InRange(item.Minimum, 0, 1_000_000, "Minimum", item.Name);
            InRange(item.Lifetime, 0, 1_000_000, "Lifetime", item.Name);
            InRange(item.Restock, 0, 1_000_000, "Restock", item.Name);
            InRange(item.QuantityMinimum, -1, 100, "Quantity minimum", item.Name);
            InRange(item.QuantityMaximum, -1, 100, "Quantity maximum", item.Name);
            if (item.Minimum > item.Nominal && item.Nominal != 0) throw new InvalidDataException($"Minimum count cannot exceed nominal for {item.Name}.");
            if (item.QuantityMinimum > item.QuantityMaximum && item.QuantityMaximum >= 0) throw new InvalidDataException($"Quantity minimum cannot exceed maximum for {item.Name}.");
        }
        foreach (var item in events)
        {
            InRange(item.Nominal, 0, 1_000_000, "Event nominal", item.Name);
            InRange(item.Minimum, 0, 1_000_000, "Event minimum", item.Name);
            InRange(item.Maximum, 0, 1_000_000, "Event maximum", item.Name);
            InRange(item.Lifetime, 0, 1_000_000, "Event lifetime", item.Name);
            InRange(item.Restock, 0, 1_000_000, "Event restock", item.Name);
            if (item.Minimum > item.Maximum) throw new InvalidDataException($"Event minimum cannot exceed maximum for {item.Name}.");
            if (item.Nominal > item.Maximum) throw new InvalidDataException($"Event nominal cannot exceed maximum for {item.Name}.");
        }
        foreach (var item in globals)
            if (item.Value < 0 || item.Value > 1_000_000) throw new InvalidDataException($"Global value is outside the supported range for {item.Name}.");
    }

    private static XDocument LoadDocument(string path)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxXmlBytes };
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = XmlReader.Create(stream, settings);
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
    }

    private static void AtomicWriteSet(IReadOnlyDictionary<string, XDocument> documents, Action ensureServerStopped)
    {
        var originals = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var staged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var stagedPrevious = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var replaced = new List<string>();
        try
        {
            // Stage every new XML document and its single retained pre-change version before
            // replacing any live file. The .previous file is overwritten on the next edit;
            // no accumulating backup folders are created.
            foreach (var pair in documents)
            {
                originals[pair.Key] = File.ReadAllBytes(pair.Key);
                var directory = Path.GetDirectoryName(pair.Key) ?? throw new IOException("Economy file directory is unavailable.");
                var token = Guid.NewGuid().ToString("N");
                var temp = Path.Combine(directory, "." + Path.GetFileName(pair.Key) + "." + token + ".staging");
                var previousTemp = Path.Combine(directory, "." + Path.GetFileName(pair.Key) + "." + token + ".previous-staging");
                var previousPath = pair.Key + ".previous";
                if (File.Exists(previousPath) && (File.GetAttributes(previousPath) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("An economy previous-version path is a reparse point; no files were changed.");
                using (var writer = XmlWriter.Create(temp, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true, NewLineHandling = NewLineHandling.Entitize }))
                    pair.Value.Save(writer);
                File.WriteAllBytes(previousTemp, originals[pair.Key]);
                staged[pair.Key] = temp;
                stagedPrevious[pair.Key] = previousTemp;
            }

            // Commit the one-per-file previous versions first. If this phase fails, live XML is untouched.
            foreach (var pair in stagedPrevious)
            {
                ensureServerStopped();
                File.Move(pair.Value, pair.Key + ".previous", overwrite: true);
            }

            foreach (var pair in staged)
            {
                ensureServerStopped();
                File.Move(pair.Value, pair.Key, overwrite: true);
                replaced.Add(pair.Key);
            }
        }
        catch
        {
            foreach (var path in replaced.AsEnumerable().Reverse())
            {
                try
                {
                    var rollback = Path.Combine(Path.GetDirectoryName(path)!, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".rollback");
                    File.WriteAllBytes(rollback, originals[path]);
                    File.Move(rollback, path, overwrite: true);
                }
                catch { /* Preserve the first error; the UI reports that rollback could not be proven. */ }
            }
            throw;
        }
        finally
        {
            foreach (var temp in staged.Values) TryDelete(temp);
            foreach (var temp in stagedPrevious.Values) TryDelete(temp);
        }
    }

    private static XElement FindElement(XDocument document, string elementName, string name, string attributeName = "name") =>
        document.Descendants().FirstOrDefault(x => x.Name.LocalName.Equals(elementName, StringComparison.OrdinalIgnoreCase)
            && string.Equals((string?)x.Attribute(attributeName), name, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidDataException($"The economy entry {name} changed since it was scanned. Scan again before saving.");

    private static void SetChildValue(XElement parent, string childName, int value, IReadOnlyList<string> order)
    {
        var element = parent.Elements().FirstOrDefault(x => x.Name.LocalName.Equals(childName, StringComparison.OrdinalIgnoreCase));
        if (element is not null) { element.Value = value.ToString(CultureInfo.InvariantCulture); return; }
        var newElement = new XElement(parent.Name.Namespace + childName, value.ToString(CultureInfo.InvariantCulture));
        var targetIndex = IndexOf(order, childName);
        var next = parent.Elements().FirstOrDefault(x => IndexOf(order, x.Name.LocalName) > targetIndex && IndexOf(order, x.Name.LocalName) >= 0);
        if (next is null) parent.Add(newElement); else next.AddBeforeSelf(newElement);
    }

    private static int IndexOf(IReadOnlyList<string> values, string value)
    {
        for (var i = 0; i < values.Count; i++) if (values[i].Equals(value, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    private static int ReadInt(XElement parent, string name, int fallback = 0) =>
        int.TryParse(parent.Elements().FirstOrDefault(x => x.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value,
            NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    private static int ReadEffectiveInt(XElement parent, string name, int inherited) =>
        int.TryParse(parent.Elements().FirstOrDefault(x => x.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value,
            NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : inherited;

    private static string ReadFirstName(XElement parent, string elementName) =>
        parent.Elements().FirstOrDefault(x => x.Name.LocalName.Equals(elementName, StringComparison.OrdinalIgnoreCase))?.Attribute("name")?.Value ?? string.Empty;

    private static string SourceLabel(SourceFile source) => source.IsCustom ? "Custom · " + Path.GetFileName(source.Path) : "Vanilla";

    private static bool IsWithin(string root, string candidate)
    {
        var rootPath = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var candidatePath = Path.GetFullPath(candidate);
        return candidatePath.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase);
    }


    private static bool HasReparsePointBetween(string root, string candidate)
    {
        var rootPath = Path.GetFullPath(root);
        var current = Path.GetFullPath(candidate);
        var parent = Path.GetDirectoryName(current);
        while (!string.IsNullOrWhiteSpace(parent) && IsWithin(rootPath, parent))
        {
            if (Directory.Exists(parent) && (File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0) return true;
            if (string.Equals(parent, rootPath, StringComparison.OrdinalIgnoreCase)) break;
            var next = Path.GetDirectoryName(parent);
            if (string.Equals(next, parent, StringComparison.OrdinalIgnoreCase)) break;
            parent = next;
        }
        return Directory.Exists(rootPath) && (File.GetAttributes(rootPath) & FileAttributes.ReparsePoint) != 0;
    }

    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
}
