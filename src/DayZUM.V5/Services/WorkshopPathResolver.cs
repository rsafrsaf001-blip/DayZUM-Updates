namespace DayZUM.V5.Services;

public static class WorkshopPathResolver
{
    public static string? ResolveModDirectory(string? workshopRoot, string? workshopId)
    {
        if (string.IsNullOrWhiteSpace(workshopRoot) || string.IsNullOrWhiteSpace(workshopId)
            || workshopId.Length < 6 || !workshopId.All(char.IsAsciiDigit)) return null;
        string root;
        try { root = Path.GetFullPath(workshopRoot); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }

        var candidates = new[]
        {
            Path.Combine(root, workshopId),
            Path.Combine(root, "221100", workshopId),
            Path.Combine(root, "content", "221100", workshopId)
        };
        foreach (var candidate in candidates)
        {
            try
            {
                var full = Path.GetFullPath(candidate);
                if (IsWithin(root, full) && Directory.Exists(full)) return full;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
        }
        return null;
    }

    public static bool IsWithin(string root, string candidate)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var fullCandidate = Path.GetFullPath(candidate);
        return fullCandidate.StartsWith(fullRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }
}
