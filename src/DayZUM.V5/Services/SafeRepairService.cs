using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

/// <summary>Applies only low-risk path normalization and missing Profiles-folder creation.</summary>
public sealed class SafeRepairService
{
    public async Task<SafeRepairResult> RepairSafeIssuesAsync(AppSettings current, ConfigurationService configuration,
        ServerProcessService server, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(server);
        if (server.GetServerSnapshot().Running)
            return new(false, 0, [], ["Stop the DayZ server before applying safe configuration repairs."], "No changes were made because the server is running.");

        var candidate = current.Clone();
        var repairs = new List<string>();
        var review = new List<string>();
        var serverExecutable = candidate.ServerExecutablePath;
        if (string.IsNullOrWhiteSpace(serverExecutable) || !File.Exists(serverExecutable))
            return new(true, 0, [], ["The server executable path is not configured or cannot be verified."], "No automatic repair was safe. Check the server path in Settings.");

        var serverRoot = Path.GetDirectoryName(Path.GetFullPath(serverExecutable));
        if (string.IsNullOrWhiteSpace(serverRoot) || !Directory.Exists(serverRoot))
            return new(true, 0, [], ["The server installation folder could not be verified."], "No automatic repair was safe.");
        if ((File.GetAttributes(serverRoot) & FileAttributes.ReparsePoint) != 0)
            return new(true, 0, [], ["The server folder is a linked or redirected directory. Automatic path repair was blocked."], "No automatic repair was safe.");

        if (!string.IsNullOrWhiteSpace(candidate.ServerConfigFile) && !Path.IsPathRooted(candidate.ServerConfigFile))
        {
            var resolvedConfig = Path.GetFullPath(Path.Combine(serverRoot, candidate.ServerConfigFile));
            if (IsWithin(serverRoot, resolvedConfig) && File.Exists(resolvedConfig) && !HasReparsePointInExistingParents(serverRoot, resolvedConfig))
            {
                candidate.ServerConfigFile = resolvedConfig;
                repairs.Add("Normalized the server configuration path to its verified file.");
            }
            else review.Add("The configured server configuration file could not be resolved safely; it was left unchanged.");
        }

        if (!string.IsNullOrWhiteSpace(candidate.ProfilesDirectory))
        {
            try
            {
                var wasRelative = !Path.IsPathRooted(candidate.ProfilesDirectory);
                var profilePath = wasRelative
                    ? Path.GetFullPath(Path.Combine(serverRoot, candidate.ProfilesDirectory))
                    : Path.GetFullPath(candidate.ProfilesDirectory);
                var insideServer = IsWithin(serverRoot, profilePath);
                if (wasRelative && insideServer && !HasReparsePointInExistingParents(serverRoot, profilePath))
                {
                    candidate.ProfilesDirectory = profilePath;
                    repairs.Add("Normalized the Profiles folder path.");
                }
                if (!Directory.Exists(profilePath))
                {
                    if (!insideServer)
                        review.Add("The configured Profiles folder is outside the server installation. It was not created automatically.");
                    else if (HasReparsePointInExistingParents(serverRoot, profilePath))
                        review.Add("A linked or redirected folder exists in the Profiles path. Automatic creation was blocked.");
                    else
                    {
                        Directory.CreateDirectory(profilePath);
                        if (Directory.Exists(profilePath)) repairs.Add("Created the missing Profiles folder inside the server installation.");
                        else review.Add("The Profiles folder could not be verified after creation.");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                review.Add("The Profiles folder could not be checked safely. No other server files were changed.");
            }
        }
        else review.Add("No Profiles folder is configured; the manager did not guess a path.");

        if (!string.Equals(candidate.ServerConfigFile, current.ServerConfigFile, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(candidate.ProfilesDirectory, current.ProfilesDirectory, StringComparison.OrdinalIgnoreCase))
        {
            await configuration.SaveAsync(candidate, cancellationToken);
            current.CopyFrom(candidate);
            server.UpdateSettings(current);
        }

        var message = repairs.Count > 0
            ? $"Applied {repairs.Count} safe repair(s). Only verified manager paths and the missing Profiles folder were changed."
            : "No eligible safe repair was found. No server settings or mod files were changed.";
        return new SafeRepairResult(true, repairs.Count, repairs, review, message);
    }

    private static bool IsWithin(string root, string candidate)
    {
        var rootPath = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var candidatePath = Path.GetFullPath(candidate);
        return candidatePath.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasReparsePointInExistingParents(string root, string candidate)
    {
        var rootPath = Path.GetFullPath(root);
        var current = Path.GetFullPath(candidate);
        while (IsWithin(rootPath, current))
        {
            if (Directory.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return true;
            var parent = Directory.GetParent(current)?.FullName;
            if (string.IsNullOrWhiteSpace(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase)) break;
            current = parent;
        }
        return Directory.Exists(rootPath) && (File.GetAttributes(rootPath) & FileAttributes.ReparsePoint) != 0;
    }
}
