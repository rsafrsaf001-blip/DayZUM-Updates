# Phase 1 Batch 1 — Manual Windows Test Plan

Run these tests on a development server only. Do not share the RCon password, `beserver_x64.cfg`, raw `serverDZ.cfg`, or any screenshot/log containing credentials. RCon is unencrypted UDP and this build accepts only local loopback connections.

## A. Preflight

1. Keep the original BUILD 16 HOTFIX 01 archive unchanged and extract BUILD 17 into a separate directory.
2. Run `dotnet build src\DayZUM.V5\DayZUM.V5.csproj -c Release`. Required: 0 Warning / 0 Error.
3. Run `Scripts\Check-Source.ps1`. Required: Exit 0.
4. Run `python Tests\verify_source.py`. Required: all checks PASS.
5. Confirm BattlEye RCon is enabled in the DayZ server's BattlEye configuration, that its UDP port differs from the game server port, and that the manager has a saved DPAPI-protected RCon password. Do not paste the password into the console.

## B. RCon connection and live players

1. Start the configured DayZ server normally.
2. Open Server Control → Live Command Center.
3. Confirm the RCon status changes to Connected, or that a useful disconnected reason appears without revealing a password.
4. Confirm the player list refreshes on the configured interval (default 10 seconds). If BattlEye has not supplied a GUID for a joining player, confirm Kick/Ban remain disabled for that row.
5. Change the interval to 10, 15, 30, and 60 seconds, save, and confirm it persists after closing/reopening the manager.
6. Test manual Refresh Players.
7. Test with no connected players and confirm the list becomes empty only when the server response indicates an empty list.
8. Navigate away and back; confirm the old page stops polling and the new page starts one timer only.
9. Close the application while connected; confirm there is no continuing polling or UI exception.

## C. Reconnect and credential safety

1. Test a wrong RCon password only through the Settings password field; do not type it into the RCon console.
2. Confirm connection failure appears as a generic authentication error and no password appears in output/history.
3. Make the local RCon port unavailable on a test server and confirm the session changes to Disconnected, then reconnects on the next scheduled player refresh after service is restored.
4. Verify the console blocks `login`, `RConPassword`, `passwordAdmin`, and any command/message containing the saved RCon credential. Confirm blocked content is not sent or added to history/output.
5. Verify command output is capped at 250 lines and each displayed line at 4,000 characters.

## D. Player actions — use a consenting test client only

1. Join the test server with a second client account.
2. Select that player and try Kick with no reason, then with a short reason. Confirm the dialog defaults to No and that no action occurs on Cancel.
3. Confirm Kick re-queries the current player list before sending the slot number.
4. Test a short timed ban (for example 5 minutes) on a consenting test account. Confirm the ban row appears in the refreshed ban list.
5. Test a permanent ban only on a disposable test account and only after explicit confirmation; use 0 minutes.
6. Refresh the ban list and test Unban. The app must re-query and match the selected ban index/details before sending `removeBan`.
7. Confirm each action shows the BattlEye response or an explicit acknowledgement without claiming an unverified in-game effect.
8. Test global broadcast `say -1` with a harmless message; confirm Cancel sends nothing and Yes sends once.

## E. Console

1. Run read-only commands: `version`, `commands`, `admins`, `players`, and `bans`.
2. Confirm suggestions appear for common commands and the console keeps a bounded history.
3. Try a harmless non-dangerous command, then confirm that `kick`, `ban`, `addBan`, `removeBan`, `loadBans`, `writeBans`, `#lock`, `#unlock`, `#shutdown`, and `say -1` require confirmation; `#restart` is blocked locally.
4. Cancel each confirmation once and verify no command is sent.
5. Verify tabs/control characters and multiline text are rejected.
6. Check the actual `bans` output. If its format is not recognized, the raw sanitized response should remain visible and no guessed row should be offered for unban.

## F. Restart removal and safe start/stop controls

1. Confirm Server Control has only the explicit Start Server and Stop Server controls; there is no restart button or countdown scheduler.
2. In the RCon console, enter `#restart` on a test server. Confirm the manager blocks it locally, shows a plain-language explanation, and sends nothing to BattlEye.
3. Verify the explicit Stop Server action remains graceful and uses configured BattlEye RCon when available. If graceful stop is unavailable, the manager must not force-kill the process.
4. After the process is confirmed stopped, use Start Server explicitly. Confirm the manager does not automatically relaunch the server.

## G. Evidence to report back

Send only:
- Build summary (warnings/errors counts, no password or raw config).
- `Check-Source.ps1` exit code.
- `verify_source.py` final PASS count.
- Whether player list and `bans` format parsed on the live server.
- Whether each safe test outcome matched the expected result.
- Sanitized error messages only. Do not send RCon credentials, `settings.json`, `beserver_x64.cfg`, or raw logs.
