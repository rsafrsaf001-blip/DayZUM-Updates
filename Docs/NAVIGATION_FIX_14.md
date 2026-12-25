# BUILD 14 — Navigation Stability and Crisp Hover

## Navigation behavior
- Main menu buttons pass a stable page key rather than a replaceable record object.
- `NavigationItem` is now an observable reference type. Selecting an entry updates `IsSelected` in place and does not replace entries in the grouped `ListCollectionView`.
- Page construction is attempted before changing the selected navigation entry or current page. Synchronous failures are rendered in a safe error screen.
- The WPF dispatcher and post-navigation layout validation catch lazy template/layout exceptions, write full diagnostics under `%LOCALAPPDATA%\DayZUltimateManagerV5\Logs`, and display a fallback page with a Return to Overview action.

## Input and rendering
- Removed the drag handler from the full sidebar border so clicks on navigation controls cannot bubble into the native window drag handler. Drag remains available from explicit title/header areas.
- Removed scale/skew/translation transforms from main navigation and Operations Studio text-bearing button surfaces. Hover uses crisp background/border changes only.
- 3D selection depth remains through separate shadow/bevel layers, not by scaling the text subtree.

## Verification status
- `python Tests/verify_source.py`: 175/175 passed.
- All XAML files parsed as XML; both embedded V4 source ZIP files passed integrity checks.
- The local build environment does not include the Windows .NET SDK/WPF runtime. A Windows `dotnet publish` and click-through test of every menu is still required before production use.
