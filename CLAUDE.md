# Mirrorline

Real-time one-way drive/folder mirror for Windows. WinForms tray app on .NET 10 (LTS).

## Git

- Always commit and push directly to `main`. Do not create feature branches or pull requests unless asked.

## Versioning (required on every push to main that changes the app)

1. Bump `<Version>` in `Directory.Build.props` (the single source of truth) using SemVer:
   PATCH for fixes, MINOR for new features, MAJOR for breaking changes (e.g. settings.json that older versions can't read).
2. Add a `## [X.Y.Z] - YYYY-MM-DD` section at the top of `CHANGELOG.md` (Added / Changed / Fixed / Removed).
   CI fails the release if that section is missing.
3. Push to `main`. CI tests, builds the exe (verifying its embedded version), tags `vX.Y.Z` and creates a GitHub Release with `Mirrorline-X.Y.Z.exe`
   attached and the changelog section as notes. If the tag already exists, no release is made, so docs/CI-only pushes may skip the bump.
4. After pushing, check the Actions run succeeded and the release exists.

## Layout

- `src/Mirrorline.Core`: sync engine with no UI dependencies (net10.0, testable on Linux)
  - `MirrorEngine`: full sync, applying watcher event batches, rename/move detection, trash, safety stops
  - `PairSyncer`: FileSystemWatcher, debounced queue, periodic full scans, retries, state machine
  - `SyncManager`, `SettingsStore`, `SyncPairValidator`, `PathFilter`
- `src/Mirrorline.App`: WinForms tray app (net10.0-windows): `TrayContext`, `MainForm`, `PairEditForm`, `PreviewForm`,
  `Installer` (per-user self-install/upgrade/uninstall, HKCU only), `Theme` (dark mode via `Application.SetColorMode`, applied at startup).
  Use `Theme.Good/Busy/Warning` for status colours, not hard-coded colours. `Theme.Source` (blue) and `Theme.Backup` (red) are the
  brand colours for source and backup paths; never use them for status. `Brand` loads the embedded logo (`Resources/logo-*.png`, `Mirrorline.ico`).
- Command-line flags: `--minimized` (sign-in start), `--uninstall`, `--restart` (wait for the previous instance), `--portable` (skip install offer).
- `tests/Mirrorline.Core.Tests`: xUnit tests, including live FileSystemWatcher tests

## Build and test

```bash
dotnet build Mirrorline.sln
dotnet test tests/Mirrorline.Core.Tests
```

- The app project builds on Linux via `EnableWindowsTargeting`, but the GUI can only run on Windows.
- `.github/workflows/build.yml` runs the tests on `windows-latest` and publishes `Mirrorline.exe` as an artifact. Check that run after pushing: Windows behaviour differs from Linux (path separators, FileSystemWatcher reporting moves as Deleted + Created).
- Warnings are errors (`Directory.Build.props`).

## Rules for the sync engine

- The app was called FileSync before 2.0.0. Names written to backup drives (`.filesync-trash`, `.filesync-tmp`, `.filesync-pair`)
  keep that spelling on purpose: renaming them would make existing backups look foreign. `LegacyFileSync` and
  `SettingsStore.LegacyDirectories` hold the old install's names for the upgrade.
- Never delete from the backup when the source is unavailable or unreadable. Removals go to `.filesync-trash\yyyy-MM-dd\` unless retention is 0.
- Every operation re-checks the disk (idempotent). Don't trust event order.
- Both source and backup are watched. Backup events go through `MirrorEngine.IsInSync` (a disk-state comparison) so Mirrorline's own
  writes are ignored. Don't replace this with time windows: a user deleting a file right after it was copied must still be repaired.
- `FileSystemName.MatchesSimpleExpression` treats `\` as an escape character, so match path patterns using `/`.
- Default `EnumerationOptions` skips Hidden/System files, so always set `AttributesToSkip = 0`.
- Add or update tests for engine changes.
