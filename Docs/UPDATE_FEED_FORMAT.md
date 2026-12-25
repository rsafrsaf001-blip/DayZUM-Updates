# DayZ Ultimate Manager V5 update feed

The application is preconfigured to read the public manifest from:

`https://raw.githubusercontent.com/rsafrsaf001-blip/DayZUM-Updates/main/update.json`

The `.github/workflows/publish-update.yml` workflow runs on a `v*` tag or manual dispatch. It builds the self-contained Windows x64 EXE on a GitHub-hosted Windows runner, packages only the manager EXE, computes SHA-256, creates a GitHub Release, and commits the matching `update.json` to `main`. The repository must allow GitHub Actions to write repository contents.

## Manifest format

```json
{
  "version": "5.1.1.0",
  "packageUrl": "https://github.com/rsafrsaf001-blip/DayZUM-Updates/releases/download/v5.1.1.0/DayZUM-V5-5.1.1.0-win-x64.zip",
  "sha256": "64_HEX_SHA256_CHARACTERS",
  "releaseNotes": "Windows x64 self-contained manager update."
}
```

The ZIP must contain exactly one root-level `DayZ Ultimate Manager V5.exe`. The updater verifies the HTTPS manifest, downloads the package with a 250 MB limit, checks SHA-256, and only replaces the manager EXE. It does not patch DayZ server files, world storage, or Workshop mods.

## First publication

After uploading the source tree to this repository, run the `Publish DayZ Ultimate Manager update` workflow from Actions or push a version tag such as `v5.1.1.0`. The first manifest appears only after a successful Windows build and release publication.

A GitHub-hosted SHA-256 value protects against accidental or in-transit package corruption; it is not a substitute for a publisher signing key if the GitHub account or repository is compromised.
