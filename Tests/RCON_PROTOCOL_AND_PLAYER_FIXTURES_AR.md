# BattlEye RCon Protocol and Parser Fixtures

This file documents the local source-level fixtures used by `Tests/verify_source.py`. It is not a live BattlEye capture and must not be treated as proof of a successful connection to a running DayZ server.

## Protocol v2 assumptions implemented

- Datagram header: `BE` (`0x42 0x45`), little-endian CRC32 over `0xFF` plus packet type and payload, then `0xFF` and packet type.
- Login payload: `0x00` followed by ASCII password bytes without a null terminator.
- Command payload: `0x01`, one-byte sequence, ASCII command.
- Multipart command responses carry the sequence, `0x00`, total part count, zero-based part index, and that part's data.
- Server console messages carry type `0x02` and a sequence number; the client acknowledges them with type `0x02` and the same sequence.
- Empty command packets are sent periodically (25 seconds). A missing acknowledgement for one empty keep-alive probe does not immediately disconnect the session: the client tolerates the four-second probe timeout while valid BattlEye packets have been received within the 45-second receive-silence window. Foreground command timeouts retain their four-second failure policy.
- Every foreground command and keep-alive shares one `SemaphoreSlim` gate. Multipart assembly is capped at 512 KiB before accepting more response bytes, and response part buffers are zeroed after assembly. Mutating commands are not retried automatically because retrying could duplicate an action.

Reference: BattlEye RCon Protocol Specification v2, reproduced in the `berconpy` protocol documentation: https://github.com/thegamecracks/berconpy/blob/main/docs/source/BERConProtocol.txt

## Player parser fixture

Representative player-list text matching the BattlEye documented row fields (slot, IP and port, ping, GUID, player name):

```text
Players on server:
[#] [IP Address]:[Port] [Ping] [GUID] [Name]
---------------------------------------------------------------
0 127.0.0.1:2304 42 0123456789ABCDEF0123456789ABCDEF(OK) Player One
1 127.0.0.1:2305 67 FEDCBA9876543210FEDCBA9876543210 Player Two (Lobby)
(2 players in total)
```

Expected parser result: slot 0 / `Player One` / ping 42 / GUID `0123456789ABCDEF0123456789ABCDEF`, and slot 1 / `Player Two (Lobby)` / ping 67 / GUID `FEDCBA9876543210FEDCBA9876543210`.

The parser deliberately ignores header/separator/summary lines. It only treats an empty response as an empty list when the server response explicitly indicates that no players are present or supplies the known `Players on server` heading with no player rows.

## Ban-list parser fixture

The official BattlEye command reference documents that `bans` returns a numbered ban list and `removeBan` consumes the current ban number, but it does not specify one universal text layout. The parser therefore accepts indexed rows with either `.` or whitespace after the number, extracts a bare 32-character hexadecimal GUID as the identity when present, falls back to an IP identity for IP-ban rows, and preserves the complete details string (including permanence/duration/reason) for display. This representative fixture exercises both GUID and IP identities:

```text
GUID Bans:
0 0123456789ABCDEF0123456789ABCDEF perm test fixture reason
2 BE GUID: FEDCBA9876543210FEDCBA9876543210 60 legacy prefixed guid reason
IP Bans:
1 198.51.100.25 45 test fixture IP reason
```

`Tests/BattlEyeRconParserHarness` is a dependency-free .NET console harness that links the production parser and executes real player/ban fixture assertions, including bare GUID identity extraction, IP identity, preserved duration/reason details, explicit empty-list evidence, and malformed non-empty player rows, including mixed responses with valid rows plus an unrecognized row. `python Tests/verify_source.py` invokes it automatically when `dotnet` is available; otherwise it reports the executable harness as not run rather than counting it as a pass.

The live server's actual output must still be checked on Windows. If a server version formats the ban list differently, the console keeps the sanitized raw response visible and the app does not invent an indexed entry or send an unban command based on an unparsed row.

## Command syntax

The manager uses these documented BattlEye commands:

- `players`
- `kick <player #> [reason]`
- `ban <player #> <minutes> [reason]` (`0` means permanent)
- `bans`
- `removeBan <ban #>`
- `say -1 <message>` (global broadcast)
- `loadBans`, `writeBans`, `admins`, `version`, `commands`

Player slot numbers and ban numbers are current list indexes, not permanent identities. The interface disables Kick/Ban until a BattlEye GUID is present, then refreshes and rechecks slot + name + GUID immediately before kick/ban. Unban re-fetches the current ban list and rechecks the current index and identity.

Reference: official BattlEye documentation: https://www.battleye.com/support/documentation/
