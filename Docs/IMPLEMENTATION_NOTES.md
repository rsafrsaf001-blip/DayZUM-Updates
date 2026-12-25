# V5.1 Integrated Edition — Implementation Notes

## Included in this source package

- Central Economy Control Center with mission `types`, `events`, and `globals` scanning, registered custom-file merging, percentage preview, validation, and transactional write-back.
- Update Center with HTTPS-only feed validation, package-size limits, SHA-256 verification, a single-file executable package contract, and a self-update helper that retains a temporary rollback only while the executable is being replaced.
- Compact navigation and removal of the scheduled restart workspace and Recovery Vault.
- One-click safe repair limited to verified server-config path normalization and a missing Profiles-folder creation inside the server directory.
- Plain-language diagnostic summaries with raw technical details hidden under an advanced expander.
- Static 3D economic skyline background, server process-availability ring, mod Workshop preview cards with a bounded local cache, and English/Arabic language selection with RTL flow.
- `RUN_V5.bat` as the one-click source verification, Windows test, Release build, single-file publish, and launch path; `OPEN_V5.bat` for everyday startup.

## Important operational limits

1. **Automatic update hosting is not configured in this package.** Enter the publisher's HTTPS manifest URL in Update Center. The feed's manifest must point to a ZIP containing `DayZ Ultimate Manager V5.exe` at the archive root and include the SHA-256 of that ZIP. The feed is the trust root; SHA-256 verifies that the downloaded package matches the published manifest.
2. **Economy preview is an XML target-value simulation, not a live-world spawn simulator.** It does not claim to predict actual spawn probabilities or guarantee an item spawn. It reads only base files and custom files registered by the active mission's `cfgeconomycore.xml`.
3. **Safe repair is intentionally narrow.** It does not delete, disable, or replace mods; does not change `storage_1`; and does not guess fixes for arbitrary script errors. Unknown problems remain findings for investigation.
4. **No actual DayZ server data was changed while preparing this source package.** Economy saves are available only from the program and are blocked while the server process is running.

## Verification boundary

This package includes source-level verification and Windows-targeted configuration/economy harnesses. The Windows release build, WPF interaction, Steam Workshop image access, BattlEye login, and real DayZ gameplay must be confirmed on the target Windows 11 machine by running `RUN_V5.bat` and then testing the game. A source-only or XML check is not evidence that those runtime tests passed.
