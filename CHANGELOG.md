# Changelog

All notable changes to Mirrorline (called FileSync up to 1.10.0). Versions follow [Semantic Versioning](https://semver.org/):
MAJOR for breaking changes (e.g. a settings format that old versions can't read), MINOR for new features, PATCH for fixes.

Each version pushed to `main` is tagged `vX.Y.Z` and published as a GitHub Release with the exe attached as `FileSync-X.Y.Z.exe`
(from 1.3.0 on; earlier releases attach `FileSync.exe`). From 2.0.0 the file is `Mirrorline-X.Y.Z.exe`. The exe's file properties carry the same version.

## [2.1.0] - 2026-12-09

### Added
- New Mirrorline logo: used for the exe, the window and taskbar icons, and the README.
- Help > About now opens a window with the logo, version and file locations, replacing the plain message box.

### Changed
- Red and blue theme from the logo: source paths are shown in blue and backup paths in red, in the pair list,
  the pair editor and the first-sync review. A thin blue-to-red band runs across the top of the main window.
  Status colours (green in sync, blue syncing, orange needs attention, grey paused) are unchanged.
- The tray icon is now the logo with a coloured status dot in the corner, in place of the plain coloured circle.

## [2.0.0] - 2026-12-09

### Changed
- **Renamed from FileSync to Mirrorline.** The exe, window titles, install folder (`%LOCALAPPDATA%\Programs\Mirrorline`),
  settings and logs folder (`%LOCALAPPDATA%\Mirrorline`), Start menu shortcut, Installed apps entry, sign-in entry and the
  release file (`Mirrorline-X.Y.Z.exe`) all use the new name, as do the code's projects and namespaces.
- Names on the backup drives are unchanged (`.filesync-trash`, `.filesync-tmp`, `.filesync-pair`), so existing backups,
  their trash and their pair markers carry on as they are.

### Added
- Upgrading from FileSync: the install prompt says it replaces FileSync. Mirrorline stops a running FileSync, moves its
  settings (from `%LOCALAPPDATA%\FileSync` or the older `%APPDATA%\FileSync`) and its logs, and removes its program
  folder, Start menu shortcut, Installed apps entry and sign-in entry. Pairs keep their IDs, so no new review is needed.
- Uninstalling with "delete settings" also removes any leftover FileSync settings folders.

### Notes
- Major version because the install, settings and single-instance names all change: FileSync 1.x and Mirrorline don't
  recognise each other's install, so going back to FileSync means reinstalling it and copying `settings.json` back by hand.

## [1.10.0] - 2026-12-09

### Fixed
- (security) The overlap check compared path names only, so a backup could end up inside its own source (copying itself
  over and over) through another name for the same folder: a junction or symlink, a `subst` drive, a mapped drive or a
  `\\localhost\c$` share. Links are now resolved, and on Windows folders are compared by volume and file ID. Applies to
  the pair editor (source vs backup, and backups shared between pairs) and again before every sync, so an alias created
  later stops the pair as *Unavailable* before anything is written.

### Changed
- CI: GitHub Actions are pinned to full commit SHAs instead of version tags, which can be moved to other code. Checkouts
  no longer keep the workflow token in the git config. Dependabot proposes action updates monthly as pull requests.

## [1.9.0] - 2026-12-09

### Changed
- **Settings moved to `%LOCALAPPDATA%\FileSync\settings.json`** (from `%APPDATA%`, which roams). With roaming profiles or folder
  redirection, the pair list used to follow you to other PCs, where the same drive letters can be different drives.
  Existing settings are moved on first start and the roaming copy is removed. If you go back to an older version, it won't find
  them; copy the file back to `%APPDATA%\FileSync\` by hand.
- Uninstalling with "delete settings" also removes the old `%APPDATA%\FileSync` folder.

### Fixed
- Files and folders whose names start with two dots (e.g. `..notes.txt`) were ignored by the live watchers on both drives
  and only synced at the next full scan. They now sync straight away.
- (security) The uninstaller's clean-up runs `cmd.exe` and `ping` from System32 by full path instead of by name (a copy of either
  in the install folder or working directory could have run instead), skips cmd AutoRun commands, and passes the folder in
  a way cmd can't misread, whatever characters the path contains (`%`, `&`, `!`...).
- (security) Opening a folder from the app runs `explorer.exe` from the Windows folder by full path.

### Added
- The log records when FileSync exits, and says so when another program asked it to exit. Any program running as you can
  signal that, so a sync that stopped unexpectedly now leaves a trace.

## [1.8.0] - 2026-12-09

### Fixed (security)
- **Links inside the backup are no longer followed.** Before this, a junction or symbolic link inside the backup folder (for
  example on a prepared USB drive, or a shared backup folder) made FileSync copy into, and move or delete files from, wherever the link pointed.
  Now a link in the backup is replaced by a real folder and only the link itself goes to trash. Deleting, trashing, purging,
  renaming and copying all check that no folder on the way is a link, and a leftover temp file that is a link is removed before copying.
  OneDrive placeholders, deduplicated files and other non-link reparse points are treated as ordinary files.
- **A pair only syncs into its own backup folder.** Before this, if the backup folder was missing but its drive letter
  existed (e.g. another USB drive got that letter), FileSync created the folder and copied the whole source onto that drive.

### Added
- Backup marker: the first sync writes a hidden `.filesync-pair` file with the pair's ID to the backup folder.
  After that the pair stops with **Unavailable: backup not recognised** if the marker is missing, belongs to another pair, or the
  folder is gone, and resumes by itself when the right drive is back. **Use this backup...** confirms a different drive.
- Pairs set up with earlier versions are marked on their first sync after the upgrade, with no action needed.

### Changed
- The first-sync preview is now completely read-only: it no longer creates a missing backup folder.

## [1.7.0] - 2026-11-05

### Added
- **Choose...** button next to a pair's exclusion list. It opens a tick-box tree of the source: untick a file or folder to
  exclude it (a folder takes everything inside it), tick it again to include it. Folders load as you expand them.
  Items excluded by a typed pattern, the size limit or a built-in rule show greyed out, with the reason on hover.
- Exclusions starting with `\` are anchored to the source root: `\123` excludes only the top-level `123` folder, not every
  `123` folder anywhere. The tree writes these for you.

### Notes
- Exclusions apply to **both** drives: an excluded path is never copied from the source, and anything at that path on the backup
  is never trashed, overwritten or "repaired". Two different folders with the same path on each drive are both left as they are.



### Added
- **The backup is now watched too**, so changes made directly on the backup drive are repaired within seconds instead of at
  the next full scan:
  - a file or folder deleted on the backup is copied back from the source;
  - a file edited on the backup is restored from the source (the edited copy goes to trash);
  - a file added only to the backup is moved to trash;
  - a file moved or renamed on the backup is moved back without re-copying.

  FileSync's own copies don't trigger repairs. Every backup change is checked against the source, and FileSync's own writes
  always leave the two matching. Excluded and over-size files are still ignored on the backup.



### Added
- Per-pair option to run the scheduled full scan **once a day at a set time** (e.g. 03:00) instead of on an interval.
  If the PC is asleep at that time, the scan runs when it wakes. If the PC is off, the startup scan covers it.
- The status column shows when the next full scan is due.

### Changed
- New pairs default to a **daily** full scan instead of hourly. Each scan wakes both drives, and hard drives that spin down
  when idle have rated start/stop limits. Live watching (no disk activity) handles day-to-day changes, and FileSync still scans
  at startup and whenever Windows reports dropped change events. Existing pairs keep their current interval; change it in
  **Edit...**.
- The scan interval can now be set up to a week (10,080 minutes).



### Added
- Per-pair **Skip files larger than ___ GB** setting (0 = no limit, the default). Meant for things like VeraCrypt containers that
  are too big to mirror. Over-limit files are left alone on both drives:
  - never copied from the source;
  - never moved to trash or overwritten on the backup, even if the source copy is deleted;
  - if a file grows past the limit, the older, smaller copy already on the backup is kept.

  The preview and the scan summary in the activity log show how many files were skipped.



### Added
- Live progress while syncing: files done of total, GB copied of total, percentage, speed and time left, plus the file being copied.
  It shows in the main window's Status column, a new progress bar along the bottom of the window, and the tray tooltip.
- Byte-level progress for large files: a big file shows its own percentage while it copies.
- The tray icon blinks blue while copying and stays blue for a few seconds after any change, so even quick live syncs are visible.
- "Sync finished" notification after large jobs only (the first sync of a pair, 1 GB or more, 1,000 or more files, or over a
  minute of copying), with a summary. Routine live changes and hourly scans that find nothing stay silent.

### Changed
- Full scans now check first, then copy. A read-only pass works out exactly what needs to happen, so progress has real totals,
  and the 50% safety check runs before anything is copied (previously copying happened first). When nothing has changed
  (the usual hourly scan), only the check pass runs, so routine scans cost the same as before.
- On Windows, files are copied with the same system copy routine Explorer uses. It keeps NTFS alternate data streams and can be
  stopped mid-file.
- **Pause** and **Exit** now stop a copy in progress straight away instead of waiting for a large file to finish. The partial
  copy is discarded, and the backup's existing version is untouched.



### Added
- Built-in per-user install. Running a downloaded `FileSync.exe` offers to install it to `%LOCALAPPDATA%\Programs\FileSync`
  (no admin rights), with a Start menu shortcut and an entry in **Settings > Apps > Installed apps** for uninstalling.
  Running a newer download offers to upgrade in place and restarts FileSync. Settings are kept.
- Uninstall from **Help > Uninstall FileSync...** or from Windows Settings. Backup drives are never touched; you choose whether
  to keep FileSync's settings and logs.
- Dark mode: **Theme** setting (Follow Windows / Light / Dark) at the bottom of the main window. It takes effect after a restart,
  which FileSync offers to do for you.
- **Help > About** shows the version and where FileSync is installed, along with its settings and logs.

### Fixed
- Renaming a file and then quickly renaming or moving its folder could move the file to trash and copy it again. The result was
  correct, but the work was wasted. Paths whose parent folder has also gone are now left to the folder's own event.

### Upgrading from 1.0.x / 1.1.0
- Exit the running FileSync from its tray icon first (older versions can't be closed by the installer), then run the new exe and
  choose **Yes** to install. The startup entry then points at the installed copy, so you can delete the download.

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
