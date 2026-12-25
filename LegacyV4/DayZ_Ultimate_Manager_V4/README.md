# DayZ Ultimate Manager V4 — DEV.16.1.8 Comprehensive Repair

This is a safe in-place repair package for an existing installation. It is not a standalone launch folder.

## Use
1. Stop DayZ Server and close DayZ Ultimate Manager. Keep Steam open and signed in.
2. Extract the complete ZIP to a temporary folder.
3. Run `APPLY_REPAIR.bat`.
4. Select the existing manager root containing `DayZ_Ultimate_Manager.ps1`, `Data`, and `Core`. Do not select the extracted package folder.
5. Review the read-only audit report. Type `YES` only when you are ready to apply the repair.
6. The installer runs PowerShell parser, C# bridge compile, WPF/XAML load, and required-control checks on Windows before replacing the application files.
7. Launch the manager from the original installation folder. Run Workshop Scan.

## Repairs
- A single Steam `GetItemState` mismatch no longer discards the whole subscribed-items snapshot. The row is retained as uncertain.
- ADD can proceed only for a listed subscription whose local `meta.cpp` published ID matches, whose PBO inventory is non-empty and has no zero-byte PBOs, and where Steam reports no active download/update. An explicit warning/confirmation is required when Steam state is uncertain.
- UPDATE remains blocked while Steam item state is uncertain.
- Failed Add rolls back newly created server folder/key copies and the configuration change; it does not remove existing mod folders.
- Launcher generation now preserves valid pre-existing BAT mod entries not registered in `ActiveMods`, after checking their exact server folder, `meta.cpp` ID and PBO inventory. It stops instead of overwriting the BAT when an unregistered entry cannot be verified. Explicit, confirmed Uninstall can remove only the IDs selected for that operation. When COT is active, the dependency graph enforces CF before COT so the `JM_COT_Scripts` provider loads before Expansion add-ons that require it.
- Missing-required-addon diagnostics use the class names actually present in the RPT; they no longer guess a Workshop ID/provider.
- Background maintenance skips temporary-file cleanup while any task lock exists.

## Data protection
- Upgrade does not overlay the package's blank `Data` template onto an existing installation.
- Existing `Data` (including `manager.config.json`, ActiveMods, DisabledMods, ModProfiles, history and operation state), `Reports`, `Backups`, custom files, and the existing `Start_DayZ_Managed_Server.bat` are retained.
- Installer SHA-256 checks the full existing Data tree and existing server BAT before/after the in-place upgrade. A mismatch triggers rollback.
- The installer does not add/remove mods, copy server mod folders, alter server keys, change Steam subscriptions, or regenerate the server BAT.
- COT (Workshop ID `1564026768`) is not added automatically. Add it from Workshop after the repair and only if its local verification passes.

## Audit report
`Audit-CurrentInstall.ps1` is read-only. It checks current configuration and registered mod IDs/folders, duplicate registrations, server/Workshop paths, server mod folder presence, `meta.cpp` identity, PBO inventory, declared numeric dependencies, the BAT vs ActiveMods difference, and COT cache details. It does not modify any data.

## Validation limits
The package itself was checked statically for file presence, JSON/XML structure, control references, and ZIP integrity. On the target PC, `Install.ps1` performs Windows PowerShell syntax parsing, compiles `SteamWorkshopBridge.cs`, loads the actual WPF XAML, and verifies required controls before deployment. This build environment cannot execute Windows PowerShell 5.1/WPF or contact the user's Steam/DayZ processes, so live runtime verification still must happen on the target PC.


DEV.16.1.8 hotfix: removed a typographic apostrophe from a single-quoted PowerShell string. Windows PowerShell 5.1 treats the typographic apostrophe as a quote delimiter in this context, resulting in cascading parse errors. This is a syntax-only change; no mod data or runtime logic was intentionally changed.


DEV.16.1.8 installer hotfix: installer-generated rollback archives are now written to a sibling UpgradeSnapshots directory, outside the user's preserved Backups folder. This prevents the post-install hash check from failing due to the installer's own snapshot file.


DEV.16.1.8 adds **UNINSTALL ALL MODS** to the Mod Library. It selects all active and paused mods registered with the manager and routes them through the existing dependency review, verified Recovery Vault backup, and explicit confirmation workflow. It does not unsubscribe Steam Workshop items, delete Workshop cache, or touch the shared server `Keys` folder. The server must be stopped.


DEV 16.1.8: safe transactional restore, full SHA-256 Workshop/server parity scan, launcher argument preservation, dependency ordering, Recovery Vault state fidelity, legacy config defaults, and persistence-corruption diagnostics.
