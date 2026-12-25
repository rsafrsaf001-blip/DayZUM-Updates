using System.Text.RegularExpressions;

namespace DayZUM.V5.Services;

public sealed record RconPlayer(int Slot, string Name, string Guid, string Ping, string IpAddress, string Details);
public sealed record RconBanEntry(int Index, string Identity, string Details);

public static partial class BattlEyeRconParser
{
    // Current BattlEye output: slot, IP:port, ping, GUID(OK), player name.
    [GeneratedRegex(@"^\s*(?<slot>\d+)\s+(?<ip>(?:\d{1,3}\.){3}\d{1,3}):(?<port>\d{1,5})\s+(?<ping>\d+)\s+(?<guid>[A-Fa-f0-9]{8,64})(?:\([^)]+\))?\s+(?<name>.+?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex PlayerRowRegex();

    // Compatibility with older/alternate RCon clients that emit "0. Name (BE GUID: ...)".
    [GeneratedRegex(@"^\s*(?<slot>\d+)\.\s*(?<details>.+?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex LegacyIndexedLineRegex();

    [GeneratedRegex(@"(?i)(?:BE\s*)?GUID\s*[:=]?\s*(?<value>[A-F0-9]{8,64})")]
    private static partial Regex GuidRegex();

    [GeneratedRegex(@"(?<![A-Fa-f0-9])(?<value>[A-Fa-f0-9]{32})(?![A-Fa-f0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex BareGuidRegex();

    [GeneratedRegex(@"^\s*Players on server:\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlayerListHeadingRegex();

    [GeneratedRegex(@"^\s*\[#\].*(?:IP|Ping|GUID|Name).*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlayerListColumnsRegex();

    [GeneratedRegex(@"^\s*[-=]{3,}\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex PlayerListSeparatorRegex();

    [GeneratedRegex(@"^\s*(?:no\s+players(?:\s+on\s+server)?|there\s+are\s+no\s+players(?:\s+on\s+server)?)\s*[.!]?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoPlayersLineRegex();

    [GeneratedRegex(@"\(\s*(?<count>\d+)\s+players?\s+in\s+total\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlayerCountSummaryRegex();

    [GeneratedRegex(@"(?i)Ping\s*[:=]\s*(?<value>\d+)")]
    private static partial Regex PingRegex();

    [GeneratedRegex(@"(?i)(?:IP\s*[:=]\s*)?(?<value>(?:\d{1,3}\.){3}\d{1,3}(?::\d{1,5})?)")]
    private static partial Regex IpRegex();

    [GeneratedRegex(@"(?i)\s+(?:\(?(?:BE\s*)?GUID\s*[:=]?|\(?IP\s*[:=]|Ping\s*[:=]|\[IP\s*[:=])")]
    private static partial Regex MetadataStartRegex();

    [GeneratedRegex(@"^\s*(?<index>\d+)(?:\.|\s+)\s*(?<details>.+?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex BanRowRegex();

    public static IReadOnlyList<RconPlayer> ParsePlayers(string response)
    {
        var players = new List<RconPlayer>();
        foreach (var line in SplitLines(response))
        {
            var row = PlayerRowRegex().Match(line);
            if (row.Success && int.TryParse(row.Groups["slot"].Value, out var slot))
            {
                players.Add(new RconPlayer(
                    slot,
                    row.Groups["name"].Value.Trim(),
                    row.Groups["guid"].Value,
                    row.Groups["ping"].Value,
                    row.Groups["ip"].Value,
                    line.Trim()));
                continue;
            }

            var legacy = LegacyIndexedLineRegex().Match(line);
            if (!legacy.Success || !int.TryParse(legacy.Groups["slot"].Value, out slot)) continue;
            var details = legacy.Groups["details"].Value.Trim();
            var metadata = MetadataStartRegex().Match(details);
            var name = (metadata.Success ? details[..metadata.Index] : details).Trim().TrimEnd('-', ':');
            if (string.IsNullOrWhiteSpace(name)) name = "Unknown player";
            players.Add(new RconPlayer(slot, name, GuidRegex().Match(details).Groups["value"].Value,
                PingRegex().Match(details).Groups["value"].Value, IpRegex().Match(details).Groups["value"].Value, details));
        }
        return players.GroupBy(x => x.Slot).Select(x => x.First()).OrderBy(x => x.Slot).ToArray();
    }

    public static IReadOnlyList<RconBanEntry> ParseBans(string response)
    {
        var bans = new List<RconBanEntry>();
        foreach (var line in SplitLines(response))
        {
            var match = BanRowRegex().Match(line);
            if (!match.Success || !int.TryParse(match.Groups["index"].Value, out var index)) continue;
            var details = match.Groups["details"].Value.Trim();
            var identity = GuidRegex().Match(details).Groups["value"].Value;
            if (identity.Length == 0) identity = BareGuidRegex().Match(details).Groups["value"].Value;
            if (identity.Length == 0) identity = IpRegex().Match(details).Groups["value"].Value;
            if (identity.Length == 0) identity = details;
            bans.Add(new RconBanEntry(index, identity, details));
        }
        return bans.GroupBy(x => x.Index).Select(x => x.First()).OrderBy(x => x.Index).ToArray();
    }

    /// <summary>
    /// Detects non-structural rows under the known player-list heading that neither player parser understands.
    /// </summary>
    public static bool HasUnrecognizedPlayerRows(string? response)
    {
        var lines = SplitLines(response).Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();
        var headingIndex = Array.FindIndex(lines, line => PlayerListHeadingRegex().IsMatch(line));
        if (headingIndex < 0) return false;

        foreach (var line in lines.Skip(headingIndex + 1))
        {
            if (NoPlayersLineRegex().IsMatch(line) || PlayerCountSummaryRegex().IsMatch(line)
                || PlayerListColumnsRegex().IsMatch(line) || PlayerListSeparatorRegex().IsMatch(line))
                continue;
            if (PlayerRowRegex().IsMatch(line) || LegacyIndexedLineRegex().IsMatch(line)) continue;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Returns true only when the response contains explicit evidence of an empty list.
    /// A heading followed by any unrecognized non-structural row is not considered empty.
    /// </summary>
    public static bool IsExplicitlyEmptyPlayerList(string? response)
    {
        var lines = SplitLines(response).Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();
        if (lines.Length == 0) return false;

        var headingIndex = Array.FindIndex(lines, line => PlayerListHeadingRegex().IsMatch(line));
        if (headingIndex >= 0)
        {
            foreach (var line in lines.Skip(headingIndex + 1))
            {
                if (NoPlayersLineRegex().IsMatch(line)) continue;
                if (PlayerCountSummaryRegex().IsMatch(line)) continue;
                if (PlayerListColumnsRegex().IsMatch(line) || PlayerListSeparatorRegex().IsMatch(line)) continue;

                // Preserve the last known player rows when the server sends an unfamiliar row.
                return false;
            }
        }
        else if (lines.Any(line => !NoPlayersLineRegex().IsMatch(line) && !PlayerCountSummaryRegex().IsMatch(line)))
        {
            return false;
        }

        if (lines.Any(line => NoPlayersLineRegex().IsMatch(line))) return true;

        var summary = lines.Select(line => PlayerCountSummaryRegex().Match(line)).FirstOrDefault(match => match.Success);
        if (summary is not null && summary.Success)
            return int.TryParse(summary.Groups["count"].Value, out var count) && count == 0;

        // A known heading with only column headings/separators and no data rows is explicit empty output.
        return headingIndex >= 0;
    }

    private static IEnumerable<string> SplitLines(string? response) =>
        (response ?? string.Empty).Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries);
}
