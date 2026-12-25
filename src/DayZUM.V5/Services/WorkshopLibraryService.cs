using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

/// <summary>
/// Discovers downloaded DayZ Workshop content, merges read-only Steamworks subscription IDs,
/// and resolves public item metadata without changing Steam or server state.
/// </summary>
public sealed class WorkshopLibraryService
{
    private const int MaxItems = 1000;
    private const int MaxMetadataBytes = 2 * 1024 * 1024;
    private const int MaxApiResponseBytes = 4 * 1024 * 1024;
    private const string AppId = "221100";
    private static readonly Regex NumericFolder = new("^\\d{6,20}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex NameRegex = new("(?is)\\bname\\s*=\\s*\"([^\"]+)\"", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex InstalledItemRegex = new("(?m)^\\s*\"(?<id>\\d{6,20})\"\\s*\\{", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly HttpClient Client = CreateClient();
    private static readonly SemaphoreSlim ApiGate = new(2, 2);

    public string? ResolveWorkshopRoot(string? configuredPath, string? serverExecutablePath, string? clientExecutablePath = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            try
            {
                var configured = Path.GetFullPath(configuredPath.Trim());
                if (Directory.Exists(configured)) return configured;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
        }

        foreach (var executablePath in new[] { serverExecutablePath, clientExecutablePath })
        {
            if (string.IsNullOrWhiteSpace(executablePath)) continue;
            try
            {
                var executableDirectory = Path.GetDirectoryName(Path.GetFullPath(executablePath));
                var common = string.IsNullOrWhiteSpace(executableDirectory) ? null : Directory.GetParent(executableDirectory);
                var steamApps = common?.Parent;
                if (steamApps is null || !string.Equals(steamApps.Name, "steamapps", StringComparison.OrdinalIgnoreCase)) continue;
                // Return the expected path even before the first download; Steam subscriptions can exist without local content.
                return Path.GetFullPath(Path.Combine(steamApps.FullName, "workshop", "content", AppId));
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException) { }
        }
        return null;
    }

    public IReadOnlyList<WorkshopLibraryItem> MergeSubscribedItems(
        IReadOnlyList<WorkshopLibraryItem> localItems,
        IEnumerable<SteamSubscriptionItem> subscribedItems,
        IReadOnlySet<string> activeIds,
        IReadOnlySet<string> registeredIds)
    {
        ArgumentNullException.ThrowIfNull(localItems);
        ArgumentNullException.ThrowIfNull(subscribedItems);
        ArgumentNullException.ThrowIfNull(activeIds);
        ArgumentNullException.ThrowIfNull(registeredIds);

        var subscriptions = subscribedItems.Where(x => x is not null && IsValidWorkshopId(x.WorkshopId))
            .GroupBy(x => x.WorkshopId, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.First(), StringComparer.Ordinal);
        var merged = new Dictionary<string, WorkshopLibraryItem>(StringComparer.Ordinal);
        foreach (var item in localItems)
        {
            if (!IsValidWorkshopId(item.WorkshopId)) continue;
            subscriptions.TryGetValue(item.WorkshopId, out var subscription);
            var isRegistered = registeredIds.Contains(item.WorkshopId) || item.IsRegistered;
            var isActive = activeIds.Contains(item.WorkshopId) || item.IsActive;
            merged[item.WorkshopId] = item with
            {
                IsSubscribed = subscription is not null,
                IsDownloaded = true,
                IsRegistered = isRegistered,
                IsActive = isActive,
                IsDownloading = subscription?.IsDownloading ?? false,
                IsDownloadPending = subscription?.IsDownloadPending ?? false,
                NeedsUpdate = subscription?.NeedsUpdate ?? false,
                SteamStateUncertain = subscription?.StateUncertain ?? false
            };
        }

        foreach (var subscription in subscriptions.Values)
        {
            if (merged.ContainsKey(subscription.WorkshopId)) continue;
            var isActive = activeIds.Contains(subscription.WorkshopId);
            var isRegistered = registeredIds.Contains(subscription.WorkshopId);
            merged[subscription.WorkshopId] = new WorkshopLibraryItem(
                subscription.WorkshopId, subscription.WorkshopId, string.Empty, "S608",
                isRegistered, isActive, 0, string.Empty,
                IsSubscribed: true, IsDownloaded: false,
                IsDownloading: subscription.IsDownloading,
                IsDownloadPending: subscription.IsDownloadPending,
                NeedsUpdate: subscription.NeedsUpdate,
                SteamStateUncertain: subscription.StateUncertain);
        }

        return merged.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.WorkshopId, StringComparer.Ordinal).ToArray();
    }

    private static bool IsValidWorkshopId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length is >= 6 and <= 20 && id.All(char.IsAsciiDigit);

    public Task<IReadOnlyList<WorkshopLibraryItem>> ScanLocalAsync(
        string workshopRoot,
        IReadOnlySet<string> activeIds,
        IReadOnlySet<string> registeredIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workshopRoot);
        ArgumentNullException.ThrowIfNull(activeIds);
        ArgumentNullException.ThrowIfNull(registeredIds);
        return Task.Run<IReadOnlyList<WorkshopLibraryItem>>(() =>
        {
            var root = Path.GetFullPath(workshopRoot);
            if (!Directory.Exists(root)) return Array.Empty<WorkshopLibraryItem>();
            var steamManifest = ReadSteamInstalledIds(root);
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline
            };
            var items = new List<WorkshopLibraryItem>();
            foreach (var folder in Directory.EnumerateDirectories(root, "*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var id = Path.GetFileName(folder);
                if (string.IsNullOrWhiteSpace(id) || !NumericFolder.IsMatch(id)) continue;
                if (!WorkshopPathResolver.IsWithin(root, Path.GetFullPath(folder))) continue;
                var metadata = ReadLocalMetadata(folder, id);
                var isActive = activeIds.Contains(id);
                var isRegistered = registeredIds.Contains(id);
                var localStateKey = steamManifest is null
                    ? "S600"
                    : steamManifest.Contains(id) ? "S601" : "S602";
                items.Add(new WorkshopLibraryItem(id, metadata.Name, Path.GetFullPath(folder), localStateKey,
                    isRegistered, isActive, CountPboFiles(folder), string.Empty));
                if (items.Count >= MaxItems) break;
            }
            return items.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.WorkshopId, StringComparer.Ordinal).ToArray();
        }, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, WorkshopPublishedDetails>> GetPublishedDetailsAsync(
        IReadOnlyList<string> workshopIds,
        CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<string, WorkshopPublishedDetails>(StringComparer.Ordinal);
        var ids = workshopIds.Where(x => !string.IsNullOrWhiteSpace(x) && NumericFolder.IsMatch(x))
            .Distinct(StringComparer.Ordinal).Take(MaxItems).ToArray();
        for (var offset = 0; offset < ids.Length; offset += 50)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = ids.Skip(offset).Take(50).ToArray();
            await ApiGate.WaitAsync(cancellationToken);
            try
            {
                using var content = new FormUrlEncodedContent(BuildForm(batch));
                using var response = await Client.PostAsync(
                    "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/",
                    content, cancellationToken);
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength is > MaxApiResponseBytes) continue;
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var buffer = new MemoryStream();
                var chunk = new byte[16 * 1024];
                int read;
                while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
                {
                    if (buffer.Length + read > MaxApiResponseBytes) break;
                    buffer.Write(chunk, 0, read);
                }
                if (buffer.Length == 0 || buffer.Length > MaxApiResponseBytes) continue;
                using var document = JsonDocument.Parse(buffer.ToArray(), new JsonDocumentOptions { MaxDepth = 16 });
                if (!document.RootElement.TryGetProperty("response", out var root)
                    || !root.TryGetProperty("publishedfiledetails", out var details)
                    || details.ValueKind != JsonValueKind.Array) continue;
                foreach (var item in details.EnumerateArray())
                {
                    var id = ReadString(item, "publishedfileid");
                    if (string.IsNullOrWhiteSpace(id) || !batch.Contains(id, StringComparer.Ordinal)) continue;
                    var title = ReadString(item, "title");
                    var preview = ReadString(item, "preview_url");
                    result[id] = new WorkshopPublishedDetails(id,
                        string.IsNullOrWhiteSpace(title) ? id : SanitizeTitle(title),
                        IsAllowedPreviewUrl(preview) ? preview : string.Empty);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (OperationCanceledException) { /* A Steam request timeout must not hide local Workshop items. */ }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException)
            {
                // A Steam metadata failure must not remove locally discovered items from the library.
            }
            finally { ApiGate.Release(); }
        }
        return result;
    }

    private static IEnumerable<KeyValuePair<string, string>> BuildForm(IReadOnlyList<string> ids)
    {
        yield return new KeyValuePair<string, string>("itemcount", ids.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        for (var i = 0; i < ids.Count; i++)
            yield return new KeyValuePair<string, string>($"publishedfileids[{i}]", ids[i]);
    }

    private static string ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty : string.Empty;

    private static string SanitizeTitle(string value)
    {
        var normalized = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return normalized.Length > 160 ? normalized[..160] : normalized;
    }

    private static bool IsAllowedPreviewUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo)) return false;
        var host = uri.Host;
        return host.Equals("steamcommunity.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".steamstatic.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".steamusercontent.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".akamaihd.net", StringComparison.OrdinalIgnoreCase);
    }

    private static (string Name, string PublishedId) ReadLocalMetadata(string folder, string fallbackId)
    {
        var metaPath = Path.Combine(folder, "meta.cpp");
        if (!File.Exists(metaPath)) return (Path.GetFileName(folder) ?? fallbackId, fallbackId);
        try
        {
            var info = new FileInfo(metaPath);
            if (info.Length > MaxMetadataBytes) return (Path.GetFileName(folder) ?? fallbackId, fallbackId);
            var content = File.ReadAllText(metaPath, Encoding.UTF8);
            var name = NameRegex.Match(content);
            var id = Regex.Match(content, "(?is)\\bpublishedid\\s*=\\s*\"?(?<id>\\d{6,20})");
            return (name.Success ? SanitizeTitle(name.Groups[1].Value) : Path.GetFileName(folder) ?? fallbackId,
                id.Success ? id.Groups["id"].Value : fallbackId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (Path.GetFileName(folder) ?? fallbackId, fallbackId);
        }
    }

    private static int CountPboFiles(string folder)
    {
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline
            };
            var count = 0;
            foreach (var _ in Directory.EnumerateFiles(folder, "*.pbo", options))
            {
                count++;
                if (count >= 2000) break;
            }
            return count;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return 0; }
    }

    private static HashSet<string>? ReadSteamInstalledIds(string workshopRoot)
    {
        try
        {
            var workshopDirectory = Directory.GetParent(workshopRoot)?.Parent;
            if (workshopDirectory is null) return null;
            var acf = Path.Combine(workshopDirectory.FullName, "appworkshop_" + AppId + ".acf");
            if (!File.Exists(acf)) return null;
            var info = new FileInfo(acf);
            if (info.Length is <= 0 or > 8 * 1024 * 1024) return null;
            var text = File.ReadAllText(acf, Encoding.UTF8);
            var keyIndex = text.IndexOf("\"WorkshopItemsInstalled\"", StringComparison.OrdinalIgnoreCase);
            if (keyIndex < 0) return null;
            var open = text.IndexOf('{', keyIndex);
            if (open < 0) return null;
            var depth = 0;
            var quoted = false;
            var escaped = false;
            var close = -1;
            for (var i = open; i < text.Length; i++)
            {
                var ch = text[i];
                if (quoted)
                {
                    if (escaped) escaped = false;
                    else if (ch == '\\') escaped = true;
                    else if (ch == '"') quoted = false;
                    continue;
                }
                if (ch == '"') { quoted = true; continue; }
                if (ch == '{') depth++;
                else if (ch == '}' && --depth == 0) { close = i; break; }
            }
            if (close <= open) return null;
            var section = text.Substring(open + 1, close - open - 1);
            return InstalledItemRegex.Matches(section).Cast<Match>().Select(x => x.Groups["id"].Value)
                .ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or RegexMatchTimeoutException) { return null; }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("DayZUltimateManagerV5", "5.1"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }
}
