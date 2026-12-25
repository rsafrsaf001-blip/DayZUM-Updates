using System.Collections.Concurrent;

namespace DayZUM.V5.Services;

/// <summary>Transactional file writes with exactly one rolling previous version per protected file.</summary>
public sealed class SinglePreviousVersionFileStore
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> PathLocks = new(StringComparer.OrdinalIgnoreCase);

    public async Task WriteTextAsync(string path, string content, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var gate = PathLocks.GetOrAdd(fullPath, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var directory = Path.GetDirectoryName(fullPath) ?? throw new InvalidOperationException("Target directory is unavailable.");
            Directory.CreateDirectory(directory);
            var tempPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.staging");
            var previousPath = fullPath + ".previous";
            var previousTemp = previousPath + $".{Guid.NewGuid():N}.staging";
            var originalExisted = File.Exists(fullPath);
            var previousCreated = false;
            try
            {
                await File.WriteAllTextAsync(tempPath, content, new System.Text.UTF8Encoding(false), cancellationToken);
                if (originalExisted)
                {
                    File.Copy(fullPath, previousTemp, overwrite: true);
                    File.Move(previousTemp, previousPath, overwrite: true);
                    previousCreated = true;
                }
                File.Move(tempPath, fullPath, overwrite: true);
            }
            catch
            {
                if (originalExisted && previousCreated && File.Exists(previousPath))
                {
                    var restoreTemp = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.restore");
                    try
                    {
                        File.Copy(previousPath, restoreTemp, overwrite: true);
                        File.Move(restoreTemp, fullPath, overwrite: true);
                    }
                    catch { /* Preserve the original write exception; restoration is best effort. */ }
                    finally { TryDelete(restoreTemp); }
                }
                throw;
            }
            finally
            {
                TryDelete(tempPath);
                TryDelete(previousTemp);
            }
        }
        finally { gate.Release(); }
    }

    public async Task RestorePreviousAsync(string path, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(path);
        var gate = PathLocks.GetOrAdd(fullPath, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var previousPath = GetPreviousVersionPath(fullPath);
            if (!File.Exists(previousPath)) throw new FileNotFoundException("No previous version is available.", previousPath);
            var directory = Path.GetDirectoryName(fullPath) ?? throw new InvalidOperationException("Target directory is unavailable.");
            Directory.CreateDirectory(directory);
            var restoreTemp = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.restore");
            var currentTemp = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.current");
            var preserveCurrentTemp = false;
            try
            {
                // Prepare both copies before changing either canonical file. If the replacement
                // fails, settings.json and settings.json.previous remain untouched.
                await using (var source = File.OpenRead(previousPath))
                await using (var target = File.Create(restoreTemp))
                    await source.CopyToAsync(target, cancellationToken);

                var currentExisted = File.Exists(fullPath);
                if (currentExisted) File.Copy(fullPath, currentTemp, overwrite: true);

                File.Move(restoreTemp, fullPath, overwrite: true);

                if (currentExisted)
                {
                    try
                    {
                        File.Move(currentTemp, previousPath, overwrite: true);
                    }
                    catch (Exception rotateException) when (rotateException is IOException or UnauthorizedAccessException)
                    {
                        // The restore itself is already successful. Try a copy-based rotation;
                        // if that also fails, retain the former current file at currentTemp rather
                        // than deleting the only recoverable copy.
                        try
                        {
                            File.Copy(currentTemp, previousPath, overwrite: true);
                            TryDelete(currentTemp);
                        }
                        catch (Exception copyException) when (copyException is IOException or UnauthorizedAccessException)
                        {
                            preserveCurrentTemp = true;
                            throw new IOException(
                                $"The previous settings file was restored, but the single previous-version slot could not be rotated. The former current settings were preserved at: {currentTemp}",
                                new AggregateException(rotateException, copyException));
                        }
                    }
                }
            }
            finally
            {
                TryDelete(restoreTemp);
                if (!preserveCurrentTemp) TryDelete(currentTemp);
            }
        }
        finally { gate.Release(); }
    }

    public static string GetPreviousVersionPath(string path) => Path.GetFullPath(path) + ".previous";

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* Cleanup is best effort and never masks the primary error. */ }
    }
}
