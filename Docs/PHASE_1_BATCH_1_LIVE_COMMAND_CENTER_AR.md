> ملاحظة إصدار V5.1: هذا المستند يسجل ميزات BUILD 17 التاريخية. أزيلت جدولة Restart وأي زر Restart من الإصدار المتكامل V5.1؛ Start وStop فقط متاحان، وأمر `#restart` محظور من كونسول المدير.

# Phase 1 — Batch 1: Live Command Center

## Included

- A persistent BattlEye RCon Protocol v2 session using IPv4 loopback only (`127.0.0.1` / `localhost`). The BattlEye password remains protected at rest with the existing DPAPI service. The client does not write credentials to logs, console history, or reports.
- Serialized RCon commands, protocol keep-alives every 25 seconds, bounded multipart responses, four-second login/foreground-command timeouts, and a separate 45-second valid-packet receive-silence limit for keep-alive health. A missed four-second empty-probe acknowledgement alone does not disconnect the session. Mutating commands are not automatically retried.
- Live player list with slot, name, GUID, IP address, and ping; configurable refresh interval (5, 10, 15, 30, or 60 seconds; default 10 seconds); manual refresh; asynchronous polling; timer and session cleanup when the page or application closes.
- Kick, ban, and unban actions use the current BattlEye row number only after re-querying the list and rechecking identity. Every destructive action requires explicit confirmation. Ban duration is in minutes; zero means permanent.
- Global broadcast uses `say -1 <message>` and requires confirmation.
- Interactive command console with known-command suggestions, bounded in-memory timestamped output (250 lines / 4,000 characters per displayed line), bounded in-memory history (40 commands), filtering of authentication/password commands, and confirmations for commands that can affect players or server state.
- Scheduled graceful restart with a 1–1,440 minute countdown, cancellation before execution, one active schedule only, PID binding to the server process captured at scheduling time, and application-wide timer lifetime. Manual graceful stop cancels a pending schedule. At expiry the manager requests `#shutdown` over loopback RCon, waits for the configured process to exit, and starts the server only through the existing start path after the process is confirmed stopped. RCon failure, timeout, cancellation, or process-not-exited state never leads to force termination or relaunch.
- Server, game, RCon, player, busy, and scheduled-restart status indicators.
- The recovery harness project now has `SelfContained=true` and `RuntimeIdentifier=win-x64` to avoid the reported `NETSDK1151` invocation mismatch.

## Protocol and safety notes

- BattlEye RCon uses unencrypted UDP. This implementation rejects non-loopback hosts, so it does not offer remote RCon. This reduces network exposure but does not protect against a malicious process already running under the same Windows account or local machine-level packet inspection.
- BattlEye's player number is a temporary session slot. The manager re-queries `players` immediately before kick/ban and verifies slot + name + GUID before sending the command.
- An RCon acknowledgement is shown as an acknowledgement only. When the server returns no textual response, the UI explicitly does not claim the game effect was verified. The RCon port is validated to differ from the configured DayZ game port.
- The `#restart` command in the console is treated as dangerous and requires confirmation. Scheduled restart uses the distinct graceful shutdown + process exit + existing launch path, not a blind `#restart` command.
- No `Process.Kill`, `taskkill`, remote host support, Steam Workshop sync, server cloning, mobile/web panel, Discord integration, Time Machine snapshot, or automatic restart-on-crash feature is added in this batch.

## Known limits requiring live validation

- BattlEye's official command reference describes the commands and their arguments, but does not guarantee one universal text layout for the `bans` response. The app parses indexed rows and keeps the sanitized raw output visible if it cannot recognize a ban row. A live server response must be checked before relying on the ban table.
- The RCon session protocol implementation has static/source verification only here. UDP packet loss, real BattlEye authentication, async console messages, player parsing, ban parsing, and the in-game effect of Kick/Ban/Broadcast require a live local DayZ/BattlEye test.
- WPF visual behavior, timer disposal during a real application close, and the 0-warning .NET build require validation on Windows.

## Official command references

- BattlEye documentation: https://www.battleye.com/support/documentation/
- BattlEye RCon Protocol v2 reproduction: https://github.com/thegamecracks/berconpy/blob/main/docs/source/BERConProtocol.txt


## BUILD 17 HOTFIX 01 — parser and keep-alive correction

- Added the explicit `DayZUM.V5.Localization` import required by `ServerControlPageViewModel` to remove the reported CS0103 compiler failures; added source coverage to scan all C# files that reference `LocalizationManager`.
- `ParseBans` now extracts an unlabelled 32-hex GUID as `Identity`, then falls back to an IP identity, while preserving the original ban details string (including `perm`, duration, and reason).
- Empty player lists now require explicit evidence: a no-players line, a zero-player summary, or the known heading with structural column/separator lines only. Empty/unknown responses and any unparsed row (even when other player rows in the same response parsed successfully) are not accepted as a complete list, so the view model retains its previous rows, shows a warning, and reports the raw response.
- Keep-alive probes still run every 25 seconds. A four-second timeout of an empty probe is tolerated; the session becomes disconnected only after 45 seconds without a valid BattlEye packet. Foreground command timeouts remain four seconds.
- Added `Tests/BattlEyeRconParserHarness`, a no-third-party-dependency .NET console harness that compiles the production parser source and executes real player/ban fixture assertions. `verify_source.py` runs this harness when the .NET SDK is available; otherwise it clearly reports that runtime parser fixtures were not executed.
