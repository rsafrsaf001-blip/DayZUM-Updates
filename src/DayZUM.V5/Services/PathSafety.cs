namespace DayZUM.V5.Services;

public static class PathSafety
{
    private static readonly HashSet<string> ReservedDeviceNames = BuildReservedNames();

    public static bool IsSafeRelativeFolderName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var name = value.Trim();
        if (name is "." or ".." || Path.IsPathRooted(name)) return false;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        if (name.IndexOfAny(['<', '>', ':', '"', '/', '\\', '|', '?', '*']) >= 0) return false;
        if (name.EndsWith(' ') || name.EndsWith('.')) return false;
        var stem = name.Split('.')[0].TrimEnd(' ', '.');
        if (ReservedDeviceNames.Contains(stem)) return false;
        return true;
    }

    public static bool IsValidProfileName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var name = value.Trim();
        if (name.Length > 40 || name.EndsWith(' ') || name.EndsWith('.')) return false;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        return !ReservedDeviceNames.Contains(name.Split('.')[0].TrimEnd(' ', '.'));
    }

    private static HashSet<string> BuildReservedNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CON", "PRN", "AUX", "NUL" };
        for (var i = 1; i <= 9; i++) { names.Add($"COM{i}"); names.Add($"LPT{i}"); }
        return names;
    }
}
