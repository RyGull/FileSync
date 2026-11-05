# FileSync

Real-time one-way drive/folder mirror for Windows. WinForms tray app on .NET 10 (LTS).

## Git

- Always commit and push directly to `main`. Do not create feature branches or pull requests unless asked.

## Layout

- `src/FileSync.Core`: sync engine with no UI dependencies (net10.0, testable on Linux)
  - `MirrorEngine`: full sync, applying watcher event batches, rename/move detection, trash, safety stops
  - `PairSyncer`: FileSystemWatcher, debounced queue, periodic full scans, retries, state machine
  - `SyncManager`, `SettingsStore`, `SyncPairValidator`, `PathFilter`
- `src/FileSync.App`: WinForms tray app (net10.0-windows): `TrayContext`, `MainForm`, `PairEditForm`
- `tests/FileSync.Core.Tests`: xUnit tests, including live FileSystemWatcher tests

## Build and test

```bash
dotnet build FileSync.sln
dotnet test tests/FileSync.Core.Tests
```

- The app project builds on Linux via `EnableWindowsTargeting`, but the GUI can only run on Windows.
- `.github/workflows/build.yml` runs the tests on `windows-latest` and publishes `FileSync.exe` as an artifact. Check that run after pushing: Windows behaviour differs from Linux (path separators, FileSystemWatcher reporting moves as Deleted + Created).
- Warnings are errors (`Directory.Build.props`).

## Rules for the sync engine

- Never delete from the backup when the source is unavailable or unreadable. Removals go to `.filesync-trash\yyyy-MM-dd\` unless retention is 0.
- Every operation re-checks the disk (idempotent). Don't trust event order.
- `FileSystemName.MatchesSimpleExpression` treats `\` as an escape character, so match path patterns using `/`.
- Default `EnumerationOptions` skips Hidden/System files, so always set `AttributesToSkip = 0`.
- Add or update tests for engine changes.
