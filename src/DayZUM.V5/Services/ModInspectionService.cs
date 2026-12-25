using System.Text.RegularExpressions;
using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

public sealed class ModInspectionService
{
    private static readonly Regex NameRegex = new("(?is)\\bname\\s*=\\s*\"([^\"]+)\"", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex PublishedIdRegex = new("(?is)\\bpublishedid\\s*=\\s*\"?(\\d{6,})", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex DependenciesBlockRegex = new("(?is)\\bdependencies\\s*\\[\\s*\\]\\s*=\\s*\\{(?<body>.*?)\\};", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex NumericIdRegex = new(@"\b\d{6,}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<ModInspection> InspectAsync(string modPath, string registeredId, bool isActive, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(modPath);
        var folder = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (!Directory.Exists(fullPath))
            return new(fullPath, folder, registeredId, "", folder, isActive, false, false, [], [], 0, [], 0, 0, "Folder missing");

        var metaPath = Path.Combine(fullPath, "meta.cpp");
        var meta = "";
        var metadataAvailable = File.Exists(metaPath);
        if (metadataAvailable)
        {
            var info = new FileInfo(metaPath);
            if (info.Length > 2 * 1024 * 1024) metadataAvailable = false;
            else
            {
                try { meta = await File.ReadAllTextAsync(metaPath, cancellationToken); }
                catch { metadataAvailable = false; }
            }
        }

        var nameMatch = NameRegex.Match(meta);
        var idMatch = PublishedIdRegex.Match(meta);
        var name = nameMatch.Success ? nameMatch.Groups[1].Value.Trim() : folder;
        var publishedId = idMatch.Success ? idMatch.Groups[1].Value : "";
        var dependencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dependencyBlock = DependenciesBlockRegex.Match(meta);
        if (dependencyBlock.Success)
            foreach (Match match in NumericIdRegex.Matches(dependencyBlock.Groups["body"].Value))
                if (match.Value != registeredId) dependencies.Add(match.Value);
        foreach (var known in GetKnownDependencies(registeredId)) dependencies.Add(known);

        var addonsPath = Path.Combine(fullPath, "Addons");
        var pboRoot = Directory.Exists(addonsPath) ? addonsPath : fullPath;
        var pboFiles = await Task.Run(() => Enumerate(pboRoot, "*.pbo"), cancellationToken);
        var zeroPbos = pboFiles.Where(path => new FileInfo(path).Length == 0).Select(path => Path.GetFileName(path) ?? string.Empty).ToArray();
        var keys = await Task.Run(() => Enumerate(fullPath, "*.bikey"), cancellationToken);
        var signatures = await Task.Run(() => Enumerate(fullPath, "*.bisign"), cancellationToken);

        var status = !metadataAvailable ? "Metadata not verified"
            : !string.Equals(publishedId, registeredId, StringComparison.Ordinal) ? "Identity mismatch"
            : pboFiles.Count == 0 || zeroPbos.Length > 0 ? "Needs review"
            : isActive ? "Basic check passed" : "Temporarily disabled";

        return new(fullPath, folder, registeredId, publishedId, name, isActive, true, metadataAvailable,
            dependencies.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
            pboFiles.Select(path => Path.GetFileName(path) ?? string.Empty).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray(),
            pboFiles.Count, zeroPbos, keys.Count, signatures.Count, status);
    }

    private static IReadOnlyList<string> Enumerate(string root, string pattern)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline
        };
        return Directory.EnumerateFiles(root, pattern, options).ToArray();
    }

    private static IEnumerable<string> GetKnownDependencies(string id) => id switch
    {
        "1564026768" => ["1559212036"], // COT -> CF
        "2507204412" => ["2614334381"], // sGunplay -> sFramework
        "2863308792" => ["2507204412", "2443122116"], // sGunplay_SNAFU -> sGunplay + SNAFU Weapons
        _ => []
    };
}
