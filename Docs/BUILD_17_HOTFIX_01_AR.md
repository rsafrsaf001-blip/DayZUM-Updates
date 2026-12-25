# BUILD 17 HOTFIX 01 — RCon parser and compile correction

## Changes

1. Added the missing `using DayZUM.V5.Localization;` in `ServerControlPageViewModel.cs`. A source check scans all C# files that reference `LocalizationManager` for a valid namespace import or qualification.
2. `BattlEyeRconParser.ParseBans` now recognizes an unlabelled 32-character hexadecimal GUID in a numbered bans row and uses that GUID as `Identity`. It continues to support labelled GUIDs and IP bans, preserving the full original `Details` string so `perm`, duration, and reason remain available.
3. Empty-player detection is conservative. It accepts explicit `no players`, `(0 players in total)`, or the known player heading followed only by structural header/separator lines. A blank response, a nonzero count, or any unparsed non-empty row (even within a partly parsed response) is not accepted as a complete list. The caller therefore retains prior rows and emits a warning with the raw response.
4. Keep-alive probes remain at 25 seconds. A four-second missing ACK for an empty probe no longer disconnects immediately; the session tolerates it while valid BattlEye packets have arrived within the 45-second receive-silence window. Foreground command timeouts remain four seconds.
5. Added a dependency-free .NET parser harness that links the exact production `BattlEyeRconParser.cs` file and executes player and ban fixtures. It tests bare GUIDs, prefixed GUIDs, IP identities, preserved `perm`/duration/reason details, explicit empty-list responses, and malformed non-empty player rows, including mixed parsed/unparsed responses.

## Validation

- `python Tests/verify_source.py`: 270/270 source/static checks (when run without a .NET SDK, the executable parser harness is reported separately as not run; it is never counted as a static PASS).
- When `dotnet` is available, the Python verification script also runs `Tests/BattlEyeRconParserHarness` and fails if its executable assertions fail.
- `Scripts/Check-Source.ps1` runs the same executable harness using `dotnet run`.
- A Windows WPF build, PowerShell source script execution, and live BattlEye/DayZ RCon integration still require the Windows machine and are not inferred from the parser harness.
