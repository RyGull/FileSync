# Changelog

All notable changes to FileSync. Versions follow [Semantic Versioning](https://semver.org/):
MAJOR for breaking changes (e.g. a settings format that old versions can't read), MINOR for new features, PATCH for fixes.

Each version pushed to `main` is tagged `vX.Y.Z` and published as a GitHub Release with `FileSync.exe` attached.

## [1.0.0] - 2026-11-05

### Added
- Real-time one-way mirror of drives/folders to local backup locations, with multiple source → backup pairs.
- Live change watching with debouncing. Renames and moves are replayed on the backup without re-copying.
- Full comparison scans at startup, on a configurable interval (default 60 min) and after watcher overflows.
- Deleted and overwritten files kept in `.filesync-trash\<date>\` on the backup drive (default 30 days; 0 = delete permanently).
- Safety stops: missing source, empty source, or a scan that would remove more than 50% of the backup.
- Exclusion patterns (names or paths, with wildcards).
- System tray app with status-coloured icon, start at Windows sign-in, single instance, activity log.
- Version number shown in the window title, tray tooltip and log.
- CI on Windows: tests, self-contained `FileSync.exe`, automatic GitHub Release per version.

### Fixed
- Path-pattern exclusions (e.g. `Projects\*\bin`) never matched on Windows.
