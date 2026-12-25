using System.Text.RegularExpressions;

namespace DayZUM.V5.Services;

public sealed record ClassifiedLogLine(string Category, string Signature, string SafeLine, string LikelyArea);

/// <summary>Evidence-only classifiers. These labels describe observed text and are not root-cause diagnoses.</summary>
public static partial class InvestigatorRules
{
    [GeneratedRegex(@"(?i)\b(script error|compile error|cannot compile|can't compile|exception|access violation|nullreferenceexception|fatal error|crash|failed to load|cannot load|could not load|missing file|file not found|unable to open|segmentation fault)\b", RegexOptions.CultureInvariant)]
    private static partial Regex ErrorPattern();
    [GeneratedRegex(@"(?i)\b(battleye|beserver|rcon)\b", RegexOptions.CultureInvariant)]
    private static partial Regex BattlEyePattern();
    [GeneratedRegex("""(?i)["']?\b(rcon[\s_-]*password|password[\s_-]*admin|password|token|api[\s_-]?key|secret|access[_-]?token|client[_-]?secret|steam[_-]?api[_-]?key)\b["']?\s*[:=]\s*(?:"[^"]*"|'[^']*'|[^\s,;]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex SecretPattern();
    [GeneratedRegex(@"(?i)\bBearer\s+[A-Za-z0-9._~+/-]+=*", RegexOptions.CultureInvariant)]
    private static partial Regex BearerPattern();

    public static ClassifiedLogLine? Classify(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var match = ErrorPattern().Match(line);
        if (!match.Success) return null;
        var token = match.Groups[1].Value.ToLowerInvariant();
        var category = BattlEyePattern().IsMatch(line) ? "BattlEye" :
            token.Contains("compile", StringComparison.Ordinal) ? "Compile" :
            token.Contains("script", StringComparison.Ordinal) || token.Contains("nullreference", StringComparison.Ordinal) ? "Script" :
            token.Contains("crash", StringComparison.Ordinal) || token.Contains("access violation", StringComparison.Ordinal) || token.Contains("segmentation", StringComparison.Ordinal) ? "Process" : "Runtime";
        var signature = token.Replace(' ', '-');
        var likelyArea = category switch
        {
            "BattlEye" => "BattlEye/RCon-related log text; inspect adjacent BattlEye entries.",
            "Compile" => "Script or configuration compilation path; inspect the file/line named in the source log.",
            "Script" => "Script execution path; inspect the reported stack or source reference.",
            "Process" => "Process/runtime failure text; correlate with the server process exit and adjacent logs.",
            _ => "Runtime or file-loading path; inspect the referenced resource and adjacent log lines."
        };
        return new(category, signature, Sanitize(line), likelyArea);
    }

    public static string Sanitize(string line)
    {
        var value = SecretPattern().Replace(line ?? string.Empty, "$1=[REDACTED]");
        value = BearerPattern().Replace(value, "Bearer [REDACTED]");
        return value.Length > 1200 ? value[..1200] + " …[truncated]" : value;
    }
}
