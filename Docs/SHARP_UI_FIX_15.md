# BUILD 15 — Sharp UI and Clean Navigation

## Changes
- Removed all WPF `DropShadowEffect`, `BlurEffect`, and `BlurRadius` usage from the application XAML.
- Replaced soft hover/glow with crisp border and solid offset-depth layers.
- Removed selected-menu cyan glow, outer selection frame, left active rail, and top/bottom bevel overlays. Selected menu remains subtly differentiated by a matte surface fill only.
- Hid the bright default sidebar scrollbar while retaining mouse-wheel and vertical panning support.
- Increased background image opacity to 100% and reduced the global dark veil for a clearer background.
- Increased main content-stage opacity to reduce visual haze/bleed-through.
- Kept page navigation, grouped V4 menu destinations, and Operations Studio functions unchanged.

## Verification
- Static source/XAML checks are included in `Tests/verify_source.py` and `Scripts/Check-Source.ps1`.
- This package has not been built or run on Windows in the preparation environment. Run `RUN_V5.bat` on Windows and confirm the menu selection and hover appearance.
