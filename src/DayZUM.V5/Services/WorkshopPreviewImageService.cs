using System.Net.Http;
using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace DayZUM.V5.Services;

/// <summary>Fetches public Steam Workshop preview thumbnails and caches them locally. No API key or credentials are used.</summary>
public sealed class WorkshopPreviewImageService
{
    private const long MaxPageBytes = 4L * 1024 * 1024;
    private const long MaxImageBytes = 8L * 1024 * 1024;
    private static readonly Regex MetaImageRegex = new(
        "<meta[^>]+(?:property|name)=[\\\"']og:image[\\\"'][^>]+content=[\\\"'](?<url>[^\\\"']+)[\\\"']|<meta[^>]+content=[\\\"'](?<url2>[^\\\"']+)[\\\"'][^>]+(?:property|name)=[\\\"']og:image[\\\"']",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly HttpClient Client = CreateClient();
    private static readonly SemaphoreSlim Gate = new(4, 4);
    private readonly string _cacheDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Almutairi", "DayZ Ultimate Manager V5", "ModPreviewCache");

    public async Task<string?> ResolvePreviewUrlAsync(string workshopId, string previewUrl, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workshopId) || workshopId.Length is < 6 or > 20 || !workshopId.All(char.IsAsciiDigit)) return null;
        if (!Uri.TryCreate(previewUrl, UriKind.Absolute, out var imageUri) || imageUri.Scheme != Uri.UriSchemeHttps || !IsSteamImageHost(imageUri.Host) || !string.IsNullOrEmpty(imageUri.UserInfo)) return null;
        Directory.CreateDirectory(_cacheDirectory);
        var cached = Directory.EnumerateFiles(_cacheDirectory, workshopId + ".*")
            .FirstOrDefault(x => new[] { ".jpg", ".jpeg", ".png", ".webp" }.Contains(Path.GetExtension(x), StringComparer.OrdinalIgnoreCase));
        if (cached is not null && new FileInfo(cached).Length is > 0 and <= MaxImageBytes) return cached;

        await Gate.WaitAsync(cancellationToken);
        try
        {
            using var response = await Client.GetAsync(imageUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength is > MaxImageBytes) return null;
            return await SaveImageAsync(response, workshopId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidOperationException)
        { return null; }
        finally { Gate.Release(); }
    }

    public async Task<string?> ResolveAsync(string workshopId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workshopId) || workshopId.Length is < 6 or > 20 || !workshopId.All(char.IsAsciiDigit)) return null;
        Directory.CreateDirectory(_cacheDirectory);
        var cached = Directory.EnumerateFiles(_cacheDirectory, workshopId + ".*")
            .FirstOrDefault(x => new[] { ".jpg", ".jpeg", ".png", ".webp" }.Contains(Path.GetExtension(x), StringComparer.OrdinalIgnoreCase));
        if (cached is not null && new FileInfo(cached).Length is > 0 and <= MaxImageBytes) return cached;

        await Gate.WaitAsync(cancellationToken);
        try
        {
            using var pageResponse = await Client.GetAsync(
                $"https://steamcommunity.com/sharedfiles/filedetails/?id={workshopId}&appid=221100",
                HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!pageResponse.IsSuccessStatusCode || pageResponse.Content.Headers.ContentLength is > MaxPageBytes) return null;
            var html = await ReadBoundedTextAsync(pageResponse, MaxPageBytes, cancellationToken);
            var match = MetaImageRegex.Match(html);
            if (!match.Success) return null;
            var imageValue = WebUtility.HtmlDecode(match.Groups["url"].Success ? match.Groups["url"].Value : match.Groups["url2"].Value);
            if (!Uri.TryCreate(imageValue, UriKind.Absolute, out var imageUri) || imageUri.Scheme != Uri.UriSchemeHttps || !IsSteamImageHost(imageUri.Host)) return null;

            using var imageResponse = await Client.GetAsync(imageUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!imageResponse.IsSuccessStatusCode || imageResponse.Content.Headers.ContentLength is > MaxImageBytes) return null;
            return await SaveImageAsync(imageResponse, workshopId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidOperationException)
        { return null; }
        finally { Gate.Release(); }
    }

    private async Task<string?> SaveImageAsync(HttpResponseMessage response, string workshopId, CancellationToken cancellationToken)
    {
        var mediaType = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
        var extension = mediaType switch { "image/jpeg" => ".jpg", "image/png" => ".png", "image/webp" => ".webp", _ => string.Empty };
        if (extension.Length == 0) return null;
        var temp = Path.Combine(_cacheDirectory, workshopId + "." + Guid.NewGuid().ToString("N") + ".download");
        var destination = Path.Combine(_cacheDirectory, workshopId + extension);
        try
        {
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 32 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough);
            var buffer = new byte[32 * 1024];
            long total = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
            {
                total += read;
                if (total > MaxImageBytes) return null;
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }
            await output.FlushAsync(cancellationToken);
            output.Flush(flushToDisk: true);
            if (total == 0) return null;
            if (File.Exists(destination)) File.Delete(destination);
            File.Move(temp, destination);
            return destination;
        }
        finally { TryDelete(temp); }
    }

    private static async Task<string> ReadBoundedTextAsync(HttpResponseMessage response, long maxBytes, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[16 * 1024];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;
            if (total > maxBytes) throw new InvalidDataException("The Workshop page exceeded the content limit.");
            output.Write(buffer, 0, read);
        }
        return System.Text.Encoding.UTF8.GetString(output.ToArray());
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("DayZUltimateManagerV5", UpdateService.CurrentVersion));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
        return client;
    }

    private static bool IsSteamImageHost(string host) =>
        host.Equals("steamcommunity.com", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".steamstatic.com", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".steamusercontent.com", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".akamaihd.net", StringComparison.OrdinalIgnoreCase);

    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
}
