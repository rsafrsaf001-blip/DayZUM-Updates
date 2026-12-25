using System.Security.Cryptography;
using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

/// <summary>Read-only SHA-256 comparison between a server mod folder and a Workshop folder.</summary>
public sealed class WorkshopParityService
{
    public Task<ParityResult> CompareAsync(string workshopFolder, string serverFolder, CancellationToken cancellationToken = default) =>
        Task.Run(() => CompareCore(workshopFolder, serverFolder, cancellationToken), cancellationToken);

    private static ParityResult CompareCore(string workshopFolder, string serverFolder, CancellationToken cancellationToken)
    {
        var workshopExists = Directory.Exists(workshopFolder);
        var serverExists = Directory.Exists(serverFolder);
        if (!workshopExists || !serverExists)
        {
            var missingFolders = (workshopExists ? 0 : 1) + (serverExists ? 0 : 1);
            return new(false, 0, 0, missingFolders, 0, [new("", "The Workshop or server folder does not exist; content comparison was not started.")]);
        }

        var workshopFiles = EnumerateSafe(workshopFolder);
        var serverFiles = EnumerateSafe(serverFolder);
        var differences = new List<ParityDifference>();
        var matching = 0; var different = 0; var missing = 0; var extra = 0;
        var workshopMap = workshopFiles.ToDictionary(x => Normalize(Path.GetRelativePath(workshopFolder, x)), StringComparer.OrdinalIgnoreCase);
        var serverMap = serverFiles.ToDictionary(x => Normalize(Path.GetRelativePath(serverFolder, x)), StringComparer.OrdinalIgnoreCase);

        foreach (var item in workshopMap)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!serverMap.TryGetValue(item.Key, out var serverPath))
            {
                missing++;
                AddDifference(differences, item.Key, "Missing on server");
                continue;
            }
            var workshopInfo = new FileInfo(item.Value);
            var serverInfo = new FileInfo(serverPath);
            if (workshopInfo.Length != serverInfo.Length)
            {
                different++;
                AddDifference(differences, item.Key, $"Size differs: Workshop={workshopInfo.Length}, Server={serverInfo.Length}");
                continue;
            }
            var leftHash = HashFile(item.Value, cancellationToken);
            var rightHash = HashFile(serverPath, cancellationToken);
            if (CryptographicOperations.FixedTimeEquals(leftHash, rightHash)) matching++;
            else
            {
                different++;
                AddDifference(differences, item.Key, "SHA-256 differs");
            }
        }
        foreach (var extraFile in serverMap.Keys.Except(workshopMap.Keys, StringComparer.OrdinalIgnoreCase))
        {
            extra++;
            AddDifference(differences, extraFile, "Extra on server");
        }
        return new(differences.Count == 0, matching, different, missing, extra, differences);
    }

    private static IReadOnlyList<string> EnumerateSafe(string root) => Directory.EnumerateFiles(root, "*", new EnumerationOptions
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline
    }).ToArray();

    private static byte[] HashFile(string path, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1024 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            sha.AppendData(buffer, 0, read);
        }
        return sha.GetHashAndReset();
    }

    private static string Normalize(string relativePath) => relativePath.Replace('\\', '/');
    private static void AddDifference(List<ParityDifference> list, string path, string difference)
    {
        if (list.Count < 1000) list.Add(new(path, difference));
    }
}
