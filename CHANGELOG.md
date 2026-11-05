# Changelog

All notable changes to FileSync. Versions follow [Semantic Versioning](https://semver.org/):
MAJOR for breaking changes (e.g. a settings format that old versions can't read), MINOR for new features, PATCH for fixes.

Each version pushed to `main` is tagged `vX.Y.Z` and published as a GitHub Release with `FileSync.exe` attached.

## [1.1.0] - 2026-11-05

### Added
- Preview / dry run before the first sync of a new pair, or after changing a pair's source or backup path. A read-only scan lists
  every file that would be copied, updated or moved to trash, with totals and size. Nothing is touched (and live watching is
  off) until you click **Review changes** -> **Approve and start syncing**. You can filter the list, export it to CSV, or re-scan.
- "Review needed" state with tray notification.

### Changed
- The "backup folder is not empty" warning when adding a pair is replaced by the preview.
- Approving a preview skips the 50% mass-delete safety stop for that one sync, because you have just reviewed the removals.
- Pairs created by 1.0.0 keep syncing without a preview.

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
