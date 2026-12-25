# Central Economy Control Center (V5.1)

## Scope

The Economy Center reads the selected mission's `db` files and the active mission's `cfgeconomycore.xml`. It loads the base `types.xml`, `events.xml`, and `globals.xml`, then follows only custom `ce` file registrations whose `type` is `types`, `events`, or `globals`. It does not recursively edit arbitrary XML files in Workshop folders.

Custom values are merged over the previous effective definition in registration order. A partial custom item entry inherits values from the previous definition for display. When a changed inherited field is saved, that field is inserted into the custom entry in the expected XML order. New custom entries with missing numeric fields are called out in scan warnings rather than silently treated as complete.

## Controls

- Loot nominal percentage adjusts the nominal target counts.
- Loot minimum percentage adjusts the minimum target counts.
- Event nominal percentage adjusts event nominal targets.
- Global values percentage adjusts each configured global variable value.
- Lifetime, restock, maximum, active state, and quantity bounds remain directly editable in their tables.

The preview shows configured XML targets only. It is not a live-world count, spawn probability, or guarantee that a particular item will spawn. Lower nominal values generally make an item less common, subject to the rest of Central Economy rules.

## Safety

The manager refuses to save while the server process is running. Before writing, it validates basic ranges and relationships, stages all affected XML files, and applies replacements as a single transaction. If a replacement fails, it attempts to restore the original bytes held in memory for this transaction. Temporary staging files are removed after success or failure. No persistent per-edit backup is created.

The scanner rejects registered custom paths that escape the active mission or traverse linked folders/files. It limits XML file size and the number of registered files, and disables DTD/external XML resolution.
