<p align="center"><img src="assets/banner.png" alt="Mirrorline: file, drive and directory sync" width="720"></p>

# Mirrorline

<sub>Formerly **FileSync** (up to 1.10.0). Upgrading replaces the old install and keeps your pairs; see [Install](#install).</sub>

Real-time, one-way mirror of a drive or folder to another local drive, for Windows. Pick a **source** (e.g. `D:\`) and a **backup** (e.g. `E:\`). Mirrorline keeps the backup an exact copy: new files, edits, deletes, renames and moves are all replayed within a couple of seconds. It runs in the system tray and starts when you sign in.

## Screenshots

<sub>Mockups drawn from the app's real layout and wording, with sample data. Shown in the dark theme; Mirrorline follows the Windows light/dark setting.</sub>

**Main window:** every pair at a glance (source paths in blue, backup paths in red, as in the logo), live copy progress and an activity log.

<img src="docs/screenshots/main.png" alt="Mirrorline main window with four sync pairs: two in sync, one copying with progress, one waiting for review" width="860">

**Review before the first sync:** a read-only preview of exactly what will be copied, updated and moved to trash. Nothing changes until you approve.

<img src="docs/screenshots/preview.png" alt="Review first sync dialog listing files to copy, update and move to trash" width="760">

**Adding a pair:** source, backup, trash retention, scan schedule, safety stop, size limit and exclusions.

<img src="docs/screenshots/pair.png" alt="Add sync pair dialog" width="620">

**System tray:** the icon is green when in sync, blue while syncing, orange when something needs you and grey when paused.

<img src="docs/screenshots/tray.png" alt="Mirrorline tray icon with a progress tooltip" width="380">

## Install

1. Download `Mirrorline-<version>.exe` from the latest release on the repo's **Releases** page ([CHANGELOG](CHANGELOG.md)).
2. Run it and choose **Yes** to install. It copies itself to `%LOCALAPPDATA%\Programs\Mirrorline` (per-user, no admin rights)
   and adds a Start menu shortcut and an entry in **Settings > Apps > Installed apps**. You can delete the download afterwards.
   - Choose **No** to run it without installing. "Start with Windows" then points at wherever the exe is.
3. **Upgrade:** download the newer exe and run it. It offers to upgrade the installed copy and restarts Mirrorline. Settings are kept.
   **From FileSync** (the name before 2.0.0): run the Mirrorline exe and choose **Yes**. It stops FileSync, moves your pairs
   and settings over, and removes FileSync's program folder, shortcut, Installed apps entry and sign-in entry. Your backups
   keep syncing without a new review, because the pairs and their IDs are unchanged.
   (Upgrading from FileSync 1.0.x / 1.1.0: exit it from the tray icon first.)
4. **Uninstall:** **Help > Uninstall Mirrorline...** in the app, or Windows **Settings > Apps**. Your backups are not touched.

Windows SmartScreen may warn that the exe is from an unknown publisher (it isn't code-signed): click **More info > Run anyway**.

### Building from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), then run `.\build.ps1`. It runs the tests and writes
`publish\Mirrorline.exe`. Every push also builds the exe on a Windows runner (repo **Actions** tab > run > *Artifacts*).

## Using it

1. Run `Mirrorline.exe` and click **Add pair...**
2. Choose the source and the backup location, then click OK. Mirrorline runs a **read-only preview scan** and the pair shows *Review needed*.
3. Click **Review changes**. You'll see every file that would be copied, updated (backup's old version goes to trash), or moved to trash because it's only on the backup. Filter or export the list, then click **Approve and start syncing**. Nothing on either drive is touched until you do. The same review happens if you later change a pair's source or backup path.
4. Close the window. Mirrorline keeps running in the tray (green = in sync, blue = syncing (blinks while copying), orange = needs attention,
   grey = paused). Right-click the tray icon to exit.

### Seeing what it's doing
- **Tray icon:** hover it for progress, e.g. "Mirrorline - 12% copied, ~47 min left". It stays blue for a few seconds after any change.
- **Main window:** the Status column shows live progress, e.g.
  `Copying 1,234 / 10,000 files · 45 GB / 380 GB (12%) · 120 MB/s · ~47 min left · film.mkv 34% of 2 GB`.
  The bar along the bottom shows the full path of the file being copied, with a progress bar.
- **Activity pane:** one line per file copied, updated, moved, renamed or sent to trash.
- **Notifications:** a summary when a large sync finishes (the first sync, 1 GB or more, 1,000 or more files, or over a minute),
  plus alerts for anything that needs you. Small live changes stay silent.

You can have as many pairs as you like (e.g. `D:\` → `E:\` and `C:\Users\you\Documents` → `F:\Docs`).

## How it works

| What happens on the source | What happens on the backup |
|---|---|
| File created or edited | Copied (2 s after the last write, so half-written files aren't copied) |
| File or folder renamed | Renamed. Nothing is re-copied |
| File or folder moved to another folder | Moved. Nothing is re-copied (matched by name + size + timestamp) |
| File or folder deleted | Moved to `<backup>\.filesync-trash\<date>\...` |
| File overwritten | Previous version moved to the trash, new version copied |
| **On the backup:** file deleted, edited, added or moved by hand | Put back to match the source within seconds (anything that doesn't belong goes to trash) |

- **The backup is hands-off.** Both drives are watched, and anything changed directly on the backup is put back to match the
  source. Don't keep other files inside the backup folder; use a separate folder or an exclusion.
- **Live watching** uses the Windows file-change API (`FileSystemWatcher`). That API can drop events under heavy load, so Mirrorline also runs a **full comparison** at startup, whenever the watcher reports an overflow, and on a schedule: daily by default,
  or at a set time (e.g. 03:00) per pair. Nothing changed while the app was closed or paused gets missed.
- **Drive wear:** live watching causes no disk activity, and a full scan reads only folder listings, never file contents. The
  thing to avoid is waking drives that spin down when idle. Each scheduled scan wakes both drives, which is why the default is
  daily rather than hourly.
- **Comparison** uses size plus last-modified time, the same approach as robocopy. Files are copied to a temp name and then swapped in, so a crash never leaves a half-written file in place of a good backup copy.
- **Not followed:** junctions and symbolic links. Never touched on either side: `$RECYCLE.BIN`, `System Volume Information`, `pagefile.sys`, `hiberfil.sys`, `swapfile.sys`.

## Skipping files

Per pair, in **Edit...**:
- **Choose...:** a tick-box tree of the source. Untick files or folders to exclude them.
- **Exclude:** one pattern per line. `Thumbs.db`, `*.tmp`, `node_modules` and `Vault` match that name anywhere.
  `\Private\Vault` or `Projects\*\bin` match a path relative to the source root (no drive letter); a leading `\` makes
  even a single name match only at the top, e.g. `\123`.
- **Skip files larger than ___ GB:** for huge files such as VeraCrypt containers. Over-limit files are never copied, and any copy
  already on the backup is never removed or overwritten.

Skipped and excluded files are ignored on **both** drives, so anything of theirs already on the backup stays as it is.

**VeraCrypt note:** if you *do* want containers backed up, untick **Preserve modification timestamp of file containers** in
VeraCrypt's Preferences. Otherwise a container's date never changes, and Mirrorline (like most backup tools) can't tell it was edited.

## Safety

A live mirror copies mistakes as faithfully as it copies good changes. These guards keep it from turning a problem on the source into a problem on the backup:

- **Trash with retention (default 30 days):** deleted and overwritten files stay recoverable from `.filesync-trash`, which is purged by day folder. Setting retention to 0 deletes permanently; the app warns you first.
- **Source unavailable** (drive unplugged, letter changed): syncing pauses and nothing is deleted. Mirrorline retries every minute.
- **Source empty but backup isn't:** safety stop.
- **A scan would remove more than 50% of the backup** (minimum 100 files): safety stop. This catches a different drive mounted at the source's letter.
- After a safety stop, nothing happens until you click **Approve deletions** (or fix the drive and click **Sync now**).
- **Backup drive check:** the first sync writes a hidden `.filesync-pair` marker (the pair's ID) to the backup folder. From then on
  the pair only syncs into a folder with that marker. If another drive gets the backup's letter, or the folder is missing, the pair shows
  *Unavailable* and nothing is written. It carries on by itself when the right drive comes back, or you can confirm a drive with **Use this backup...**.
  A folder holding another pair's marker (e.g. from another PC) is also refused, since two pairs mirroring into one folder would remove each other's files.
- **Links on the backup are never followed:** a junction or symbolic link inside the backup (for example one placed on a shared or
  prepared drive) is replaced by a real folder, and only the link itself goes to trash. Nothing outside the backup folder is written, moved or deleted.
- **Overlapping paths:** source inside backup (or vice versa), or two pairs sharing a backup location, are rejected. This also catches paths that reach the same folder under another name (a junction or symlink, a `subst` drive, a mapped drive or `\\localhost\c$`), and it is checked again before every sync in case such an alias was created later.

**This is not a full backup strategy.** If a file gets corrupted silently and you don't notice within the retention period, the backup holds the corrupted version too. Keep important data in at least one more place: offline, or with versioned history.

## Files

| Path | Contents |
|---|---|
| `%LOCALAPPDATA%\Programs\Mirrorline\Mirrorline.exe` | The installed app |
| `%LOCALAPPDATA%\Mirrorline\settings.json` | Pairs and options (including theme). Per-PC on purpose: pairs name drive letters, so they must not roam with the user profile. Settings from FileSync (`%LOCALAPPDATA%\FileSync\` or, before 1.9.0, `%APPDATA%\FileSync\`) are moved here automatically. |
| `<backup>\.filesync-pair` | Hidden marker naming the pair this backup belongs to. Don't copy it to another drive. Like `.filesync-trash`, it keeps the old name so backups made before the rename still match. |
| `%LOCALAPPDATA%\Mirrorline\logs\` | Daily activity logs (kept 14 days) |
| `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\Mirrorline` | Start-at-sign-in entry |
| `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\Mirrorline` | Installed apps entry |

## Project layout

```
src/Mirrorline.Core    sync engine (no UI): MirrorEngine, PairSyncer (watcher + queue), settings
src/Mirrorline.App     WinForms tray app
tests/               xUnit tests, including live FileSystemWatcher tests
```

## License

[MIT](LICENSE). Mirrorline is provided as is, without warranty of any kind. It deletes and overwrites files on the backup drive by design:
review the preview before approving a pair, and keep another copy of anything you can't afford to lose.
