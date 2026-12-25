using DayZUM.V5.Services;

var fixtureDirectory = Path.Combine(AppContext.BaseDirectory, "Fixtures");
var playersText = await File.ReadAllTextAsync(Path.Combine(fixtureDirectory, "players.txt"));
var bansText = await File.ReadAllTextAsync(Path.Combine(fixtureDirectory, "bans.txt"));
var assertions = 0;

void Assert(bool condition, string description)
{
    assertions++;
    if (!condition) throw new InvalidOperationException($"Parser fixture failed: {description}");
}

var players = BattlEyeRconParser.ParsePlayers(playersText);
Assert(players.Count == 2, "two player rows are parsed");
Assert(players[0].Slot == 0 && players[0].Name == "Player One", "first player slot and name");
Assert(players[0].Guid == "0123456789ABCDEF0123456789ABCDEF", "first player GUID");
Assert(players[1].Slot == 1 && players[1].Name == "Player Two (Lobby)", "second player lobby name");
Assert(players[1].Ping == "67" && players[1].IpAddress == "127.0.0.1", "second player ping and endpoint");

var bans = BattlEyeRconParser.ParseBans(bansText);
Assert(bans.Count == 3, "three ban rows are parsed");
Assert(bans[0].Index == 0 && bans[0].Identity == "0123456789ABCDEF0123456789ABCDEF", "bare hex GUID is extracted as ban identity");
Assert(bans[0].Details.Contains("perm test fixture reason", StringComparison.Ordinal), "permanent ban details are preserved");
Assert(bans[1].Index == 1 && bans[1].Identity == "198.51.100.25", "IP ban identity is extracted");
Assert(bans[1].Details.Contains("45 test fixture IP reason", StringComparison.Ordinal), "IP ban duration and reason are preserved");
Assert(bans[2].Identity == "FEDCBA9876543210FEDCBA9876543210", "prefixed GUID format remains supported");

Assert(BattlEyeRconParser.IsExplicitlyEmptyPlayerList("No players on server."), "explicit no-players response");
Assert(BattlEyeRconParser.IsExplicitlyEmptyPlayerList("(0 players in total)"), "explicit zero-player summary");
Assert(BattlEyeRconParser.IsExplicitlyEmptyPlayerList("Players on server:\r\n[#] [IP Address]:[Port] [Ping] [GUID] [Name]\r\n---"), "heading with structural rows only");
Assert(!BattlEyeRconParser.IsExplicitlyEmptyPlayerList(string.Empty), "empty UDP response is not treated as an empty player list");
Assert(!BattlEyeRconParser.IsExplicitlyEmptyPlayerList("Players on server:\r\nmalformed but non-empty player row"), "unparsed player row is not treated as empty");
Assert(BattlEyeRconParser.HasUnrecognizedPlayerRows("Players on server:\r\n0 127.0.0.1:2304 42 0123456789ABCDEF0123456789ABCDEF(OK) Player One\r\nmalformed but non-empty player row"), "mixed parsed and unparsed rows are detected");
Assert(!BattlEyeRconParser.HasUnrecognizedPlayerRows(playersText), "valid player fixture rows are all recognized");
Assert(!BattlEyeRconParser.IsExplicitlyEmptyPlayerList("Players on server:\r\n(2 players in total)"), "non-zero player count is not treated as empty");

Console.WriteLine($"BattlEyeRconParser executable fixtures: {assertions}/{assertions} PASS");
return 0;
