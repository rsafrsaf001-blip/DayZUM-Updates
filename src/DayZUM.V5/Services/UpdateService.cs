using System.Net.Http;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DayZUM.V5.Services;

public sealed record UpdateManifest(string Version, string PackageUrl, string Sha256, string ReleaseNotes);
public sealed record UpdateCheckResult(bool Success, bool UpdateAvailable, string Message, UpdateManifest? Manifest);

/// <summary>HTTPS manifest checker, SHA-256 verified package downloader, and self-update handoff.</summary>
public sealed class UpdateService
{
    public const string DefaultFeedUrl = "https://raw.githubusercontent.com/rsafrsaf001-blip/DayZUM-Updates/main/update.json";
    public static string CurrentVersion => typeof(UpdateService).Assembly.GetName().Version?.ToString(4) ?? "5.1.1.0";
    public const string MainExecutableName = "DayZ Ultimate Manager V5.exe";
    private const long MaxManifestBytes = 256 * 1024;
    private const long MaxPackageBytes = 250L * 1024 * 1024;
    private static readonly Regex Sha256Pattern = new("^[A-Fa-f0-9]{64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly HttpClient ManifestClient = CreateClient(TimeSpan.FromSeconds(20), "application/json");
    private static readonly HttpClient PackageClient = CreateClient(TimeSpan.FromMinutes(15), "application/octet-stream");

    public static bool IsValidFeedUrl(string? value) => Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri)
        && uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

    public async Task<UpdateCheckResult> CheckAsync(string feedUrl, CancellationToken cancellationToken = default)
    {
        if (!IsValidFeedUrl(feedUrl))
            return new(false, false, "Enter a valid HTTPS update manifest URL. The update channel is not configured yet.", null);

        try
        {
            using var response = await ManifestClient.GetAsync(feedUrl.Trim(), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new(false, false, "The update manifest was not found. No files were changed.", null);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is > MaxManifestBytes)
                return new(false, false, "The update manifest exceeds the 256 KB safety limit.", null);
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxManifestBytes)
                return new(false, false, "The update manifest exceeds the 256 KB safety limit.", null);
            var manifest = JsonSerializer.Deserialize<UpdateManifest>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (manifest is null || !Version.TryParse(manifest.Version, out var latest) ||
                !Uri.TryCreate(manifest.PackageUrl, UriKind.Absolute, out var packageUri) || packageUri.Scheme != Uri.UriSchemeHttps ||
                !Sha256Pattern.IsMatch(manifest.Sha256 ?? string.Empty))
                return new(false, false, "The update manifest is incomplete or invalid. It must contain a version, HTTPS package URL, and 64-character SHA-256 hash.", null);

            var current = Version.Parse(CurrentVersion);
            var available = latest > current;
            var message = available
                ? $"Version {manifest.Version} is available. The package will be hash-verified before installation."
                : $"You are using the latest published version ({CurrentVersion}).";
            return new(true, available, message, manifest);
        }
        catch (OperationCanceledException) { throw; }
        catch (HttpRequestException) { return new(false, false, "The update server could not be reached. Check the HTTPS address and internet connection.", null); }
        catch (JsonException) { return new(false, false, "The update manifest could not be read. No files were changed.", null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or FormatException)
        { return new(false, false, "The update check could not be completed safely. No files were changed.", null); }
    }

    public async Task<string> DownloadVerifiedPackageAsync(UpdateManifest manifest, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (!Uri.TryCreate(manifest.PackageUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !Sha256Pattern.IsMatch(manifest.Sha256))
            throw new InvalidDataException("The update manifest failed validation.");

        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Almutairi", "DayZ Ultimate Manager V5", "Updates");
        Directory.CreateDirectory(root);
        var safeVersion = string.Concat(manifest.Version.Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-'));
        if (safeVersion.Length == 0) throw new InvalidDataException("The update version is invalid.");
        var finalPath = Path.Combine(root, $"DayZUM-V5-{safeVersion}.zip");
        var tempPath = finalPath + ".download";

        using var response = await PackageClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > MaxPackageBytes)
            throw new InvalidDataException("The update package exceeds the 250 MB safety limit.");

        try
        {
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                var buffer = new byte[64 * 1024];
                long total = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    total += read;
                    if (total > MaxPackageBytes) throw new InvalidDataException("The update package exceeded the 250 MB safety limit.");
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
                await output.FlushAsync(cancellationToken);
                output.Flush(flushToDisk: true);
            }

            string actualHash;
            await using (var hashStream = File.OpenRead(tempPath))
                actualHash = Convert.ToHexString(await SHA256.HashDataAsync(hashStream, cancellationToken));
            if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(actualHash), Convert.FromHexString(manifest.Sha256)))
                throw new InvalidDataException("The downloaded update did not match the published SHA-256 hash. Installation was blocked.");
            File.Move(tempPath, finalPath, overwrite: true);
            return finalPath;
        }
        finally { TryDelete(tempPath); }
    }

    public bool StartInstall(string verifiedPackagePath, out string message)
    {
        message = string.Empty;
        var targetPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(targetPath) || !File.Exists(targetPath) ||
            !Path.GetFileName(targetPath).Equals(MainExecutableName, StringComparison.OrdinalIgnoreCase))
        {
            message = "Self-update is available only from the published single-file manager EXE. The current launch path could not be verified.";
            return false;
        }

        string? stagedExe = null;
        string? helperCopy = null;
        var helperStarted = false;
        try
        {
            using (var archive = ZipFile.OpenRead(verifiedPackagePath))
            {
                var executableEntries = archive.Entries.Where(x => string.Equals(x.FullName, MainExecutableName, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (executableEntries.Length != 1 || executableEntries[0].Length is < 1_000_000 or > MaxPackageBytes)
                    throw new InvalidDataException("The update archive must contain exactly one manager EXE at the ZIP root.");
                var entry = executableEntries[0];

                var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Almutairi", "DayZ Ultimate Manager V5", "Updates", "Staging");
                Directory.CreateDirectory(root);
                foreach (var oldHelper in Directory.EnumerateFiles(root, "Bootstrapper-*.exe").Take(20))
                {
                    try { if (File.GetLastWriteTimeUtc(oldHelper) < DateTime.UtcNow.AddDays(-2)) File.Delete(oldHelper); } catch { }
                }
                stagedExe = Path.Combine(root, $"{Guid.NewGuid():N}-{MainExecutableName}");
                using var input = entry.Open();
                using var output = new FileStream(stagedExe, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                input.CopyTo(output);
                output.Flush(flushToDisk: true);
                if (new FileInfo(stagedExe).Length != entry.Length)
                    throw new InvalidDataException("The staged manager executable size did not match the published archive entry.");
            }

            string exeHash;
            using (var stagedStream = File.OpenRead(stagedExe!))
                exeHash = Convert.ToHexString(SHA256.HashData(stagedStream));

            var helperSource = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(helperSource) || !File.Exists(helperSource))
                throw new IOException("The update helper could not locate the running executable.");
            var helperDirectory = Path.GetDirectoryName(stagedExe!)!;
            helperCopy = Path.Combine(helperDirectory, $"Bootstrapper-{Guid.NewGuid():N}.exe");
            File.Copy(helperSource, helperCopy, overwrite: false);

            var start = new ProcessStartInfo { FileName = helperCopy, UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--apply-update");
            start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add(Path.GetFullPath(targetPath));
            start.ArgumentList.Add(Path.GetFullPath(stagedExe!));
            start.ArgumentList.Add(exeHash);
            if (Process.Start(start) is null) throw new InvalidOperationException("Windows did not start the update helper.");
            helperStarted = true;
            TryDelete(verifiedPackagePath);
            message = "The verified update is ready. The manager will close, replace its EXE, and reopen.";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or System.Security.SecurityException)
        {
            if (!helperStarted)
            {
                if (stagedExe is not null) TryDelete(stagedExe);
                if (helperCopy is not null) TryDelete(helperCopy);
            }
            message = "The update could not be installed safely. The current application was not closed.";
            return false;
        }
    }

    private static HttpClient CreateClient(TimeSpan timeout, string acceptMediaType)
    {
        var client = new HttpClient { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("DayZUltimateManagerV5", CurrentVersion));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue(acceptMediaType));
        return client;
    }

    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
}

internal static class UpdateBootstrapper
{
    public static async Task RunAsync(string[] args)
    {
        if (args.Length != 5 || !string.Equals(args[0], "--apply-update", StringComparison.Ordinal))
            throw new InvalidDataException("Update helper arguments are invalid.");
        if (!int.TryParse(args[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parentId))
            throw new InvalidDataException("The original process identifier is invalid.");

        var target = Path.GetFullPath(args[2]);
        var staged = Path.GetFullPath(args[3]);
        var expectedHash = args[4];
        if (!Path.GetFileName(target).Equals(UpdateService.MainExecutableName, StringComparison.OrdinalIgnoreCase) ||
            !Regex.IsMatch(expectedHash, "^[A-Fa-f0-9]{64}$", RegexOptions.CultureInvariant))
            throw new InvalidDataException("The update target or package hash is invalid.");

        var stagingRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Almutairi", "DayZ Ultimate Manager V5", "Updates", "Staging");
        if (!IsWithin(stagingRoot, staged)) throw new InvalidDataException("The staged update is outside the approved update folder.");

        string? installTemp = null;
        string? rollback = null;
        var originalExited = false;
        try
        {
            try
            {
                using var parent = Process.GetProcessById(parentId);
                originalExited = await Task.Run(() => parent.WaitForExit(90_000));
                if (!originalExited) throw new TimeoutException("The manager did not close within 90 seconds.");
            }
            catch (ArgumentException) { originalExited = true; }

            if (!File.Exists(target) || !File.Exists(staged)) throw new FileNotFoundException("The current or staged manager executable is missing.");
            string actualHash;
            using (var stream = File.OpenRead(staged)) actualHash = Convert.ToHexString(SHA256.HashData(stream));
            if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(actualHash), Convert.FromHexString(expectedHash)))
                throw new InvalidDataException("The staged manager executable failed its SHA-256 verification.");

            var directory = Path.GetDirectoryName(target) ?? throw new IOException("The application directory is unavailable.");
            installTemp = Path.Combine(directory, ".DayZUM-update-staging.exe");
            rollback = Path.Combine(directory, ".DayZUM-update-rollback.exe");
            TryDelete(installTemp);
            TryDelete(rollback);
            File.Copy(staged, installTemp, overwrite: false);
            File.Replace(installTemp, target, rollback, ignoreMetadataErrors: true);

            try
            {
                using var launched = Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
                if (launched is null) throw new InvalidOperationException("Windows did not start the updated manager.");
                await Task.Delay(TimeSpan.FromSeconds(8));
                if (launched.HasExited) throw new InvalidOperationException("The updated manager exited immediately after launch.");
                TryDelete(rollback);
            }
            catch
            {
                TryDelete(target);
                if (File.Exists(rollback)) File.Move(rollback, target, overwrite: true);
                throw;
            }
        }
        catch
        {
            if (originalExited && File.Exists(target))
            {
                try { Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true }); }
                catch { /* Preserve the verified original executable for manual launch. */ }
            }
            throw;
        }
        finally
        {
            TryDelete(staged);
            if (installTemp is not null) TryDelete(installTemp);
        }
    }

    private static bool IsWithin(string root, string candidate)
    {
        var rootPath = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(candidate).StartsWith(rootPath, StringComparison.OrdinalIgnoreCase);
    }

    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
}
