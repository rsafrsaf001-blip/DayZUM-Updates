using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

/// <summary>Read-only dependency/conflict analysis. It never changes a mod loadout.</summary>
public sealed class ModDependencyEngine
{
    public ModAnalysisResult Analyze(IReadOnlyList<ModInspection> mods)
    {
        ArgumentNullException.ThrowIfNull(mods);
        var findings = new List<ModFinding>();
        var validMods = mods.Where(m => m is not null).ToArray();
        if (validMods.Length != mods.Count)
            findings.Add(new("NULL_MOD_INSPECTION", "WARNING", "Empty mod inspection result", "An empty inspection entry was ignored.",
                "The supplied result set was incomplete.", "Repeat the local scan and review any malformed registration.", 0.99, "Null inspection entry"));
        var active = validMods.Where(m => m.IsActive).ToArray();
        var byId = validMods.Where(m => IsWorkshopId(m.RegisteredId))
            .GroupBy(m => m.RegisteredId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);

        foreach (var duplicate in byId.Where(pair => pair.Value.Count(m => m.IsActive) > 1))
        {
            var names = string.Join(", ", duplicate.Value.Where(m => m.IsActive).Select(m => m.Name));
            findings.Add(new("DUPLICATE_ACTIVE_WORKSHOP_ID", "BLOCKER", "Duplicate active Workshop registration",
                "More than one active registration uses the same Workshop ID.", "The load order may become ambiguous.",
                "Stop the server and review folders and registrations before any removal. No changes were made.", 0.99,
                $"ID={duplicate.Key}; entries={names}", WorkshopId: duplicate.Key));
        }

        foreach (var mod in validMods)
        {
            var severity = mod.IsActive ? "BLOCKER" : "WARNING";
            if (!mod.FolderExists)
            {
                findings.Add(new("MOD_FOLDER_MISSING", severity, "Mod folder is missing",
                    "The registration points to a folder that does not exist.", "The server cannot load the mod from this path.",
                    "Verify the server path and mod identity before restoring or re-registering it.", 0.99, mod.Path, mod.Path, mod.RegisteredId));
                continue;
            }
            if (!mod.MetadataAvailable)
                findings.Add(new("MOD_METADATA_UNREADABLE", severity, "Could not validate meta.cpp",
                    "The metadata file is missing or unreadable.", "The Workshop identity or declared dependencies cannot be confirmed.",
                    "Verify the Workshop download and compare the folder with the official source. Do not replace metadata automatically.", 0.98, mod.Path, mod.Path, mod.RegisteredId));
            else if (!string.Equals(mod.PublishedId, mod.RegisteredId, StringComparison.Ordinal))
                findings.Add(new("MOD_IDENTITY_MISMATCH", severity, "Workshop identity mismatch",
                    $"Registered ID {mod.RegisteredId} does not match publishedid={mod.PublishedId}.", "The folder may belong to a different mod or an older version.",
                    "Verify the folder and Workshop item before re-registering or replacing anything.", 0.99,
                    $"registered={mod.RegisteredId}; publishedid={mod.PublishedId}", mod.Path, mod.RegisteredId));
            if (mod.PboCount == 0)
                findings.Add(new("MOD_PBO_MISSING", severity, "No PBO files found",
                    "No PBO file was found in the mod folder.", "The mod may contain no loadable content, or its download may be incomplete.",
                    "Verify the Workshop download and mod folder structure.", 0.98, mod.Path, mod.Path, mod.RegisteredId));
            foreach (var empty in mod.ZeroBytePbos)
                findings.Add(new("MOD_PBO_ZERO_BYTE", severity, "Empty PBO file",
                    $"The file {empty} is zero bytes.", "The content is incomplete and cannot be considered valid.",
                    "Verify the Workshop download again. Do not replace an individual PBO from an unknown source.", 0.99, empty, mod.Path, mod.RegisteredId));

            if (mod.IsActive && mod.MetadataAvailable)
            {
                foreach (var dependency in mod.Dependencies)
                {
                    if (active.Any(x => string.Equals(x.RegisteredId, dependency, StringComparison.OrdinalIgnoreCase))) continue;
                    var matching = validMods.FirstOrDefault(x => string.Equals(x.RegisteredId, dependency, StringComparison.OrdinalIgnoreCase));
                    var state = matching is null ? "Unregistered" : matching.IsActive ? "Active" : "Paused";
                    findings.Add(new("ACTIVE_MOD_DEPENDENCY_NOT_ACTIVE", "BLOCKER", "Mod dependency is not active",
                        $"{mod.Name} requires {dependency}. Dependency state: {state}.",
                        "The dependent mod may fail to initialize or load its addons.",
                        "Verify the dependency identity and folder, then enable it manually after stopping the server and reviewing the impact.", 0.96,
                        $"{mod.RegisteredId} requires {dependency}", mod.Path, mod.RegisteredId));
                }
            }
        }

        var activeById = active.Where(m => IsWorkshopId(m.RegisteredId))
            .GroupBy(m => m.RegisteredId, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single(), StringComparer.OrdinalIgnoreCase);
        var stateMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        var hasCycle = false;
        foreach (var id in activeById.Keys.OrderBy(x => x, StringComparer.Ordinal)) Visit(id);

        // Similar PBO basenames are evidence for review, not proof of runtime conflict.
        foreach (var group in active.SelectMany(m => m.PboNames.Select(p => (Mod: m, Pbo: p)))
                     .GroupBy(x => x.Pbo, StringComparer.OrdinalIgnoreCase).Where(g => g.Select(x => x.Mod.RegisteredId).Distinct().Count() > 1))
        {
            var owners = group.Select(x => $"{x.Mod.Name} [{x.Mod.RegisteredId}]").Distinct().ToArray();
            findings.Add(new("SHARED_PBO_BASENAME", "WARNING", "Duplicate PBO name across active mods",
                "The same PBO name appears in more than one active mod.", "This may be legitimate duplication or a sign of overlap; the name alone does not prove a conflict.",
                "Review file paths, RPT messages, and documentation before changing the load order.", 0.70, $"{group.Key}: {string.Join("; ", owners)}"));
        }

        return new(order, findings, !hasCycle && findings.All(f => f.Severity != "BLOCKER"));

        void Visit(string id)
        {
            if (!activeById.TryGetValue(id, out var mod)) return;
            if (stateMap.TryGetValue(id, out var state))
            {
                if (state == 1)
                {
                    hasCycle = true;
                    findings.Add(new("DEPENDENCY_CYCLE", "BLOCKER", "Mod dependency cycle",
                        "A dependency cycle was found, preventing a deterministic order.", "A reliable load order cannot be generated from this data.",
                        "Review dependency declarations in the affected mods. The load order was not changed.", 0.98, id, mod.Path, id));
                }
                return;
            }
            stateMap[id] = 1;
            foreach (var dependency in mod.Dependencies.OrderBy(x => x, StringComparer.Ordinal))
            {
                if (!activeById.ContainsKey(dependency)) continue;
                Visit(dependency);
            }
            stateMap[id] = 2;
            if (!order.Contains(id, StringComparer.OrdinalIgnoreCase)) order.Add(id);
        }
    }

    private static bool IsWorkshopId(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length >= 6 && value.All(char.IsAsciiDigit);
}
