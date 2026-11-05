# FileSync

Real-time, one-way mirror of a drive or folder to another local drive, for Windows. Pick a **source** (e.g. `D:\`) and a **backup** (e.g. `E:\`). FileSync keeps the backup an exact copy: new files, edits, deletes, renames and moves are all replayed within a couple of seconds. It runs in the system tray and starts when you sign in.

## Install / build

FileSync is a single self-contained `FileSync.exe`, so no .NET install is needed to run it.

- **From Releases (recommended):** download `FileSync.exe` from the latest release on the repo's **Releases** page. Each version is listed in [CHANGELOG.md](CHANGELOG.md).
- **From CI:** every push builds `FileSync.exe` on a Windows runner. Download it from the run's *Artifacts* on the repo's Actions tab.
- **Locally:** install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), then:

```powershell
.\build.ps1
```

This runs the tests and writes `publish\FileSync.exe`. Copy it somewhere permanent (e.g. `C:\Tools\FileSync\`) before you enable "start with Windows", because the startup entry points at the exe's current location.

To upgrade, exit FileSync from the tray, replace `FileSync.exe` and start it again. Settings are kept. The running version is shown in the window title.

## Using it

1. Run `FileSync.exe` and click **Add pair...**
2. Choose the source and the backup location, then click OK. FileSync runs a **read-only preview scan** and the pair shows *Review needed*.
3. Click **Review changes**. You'll see every file that would be copied, updated (backup's old version goes to trash), or moved to trash because it's only on the backup. Filter or export the list, then click **Approve and start syncing**. Nothing on either drive is touched until you do. The same review happens if you later change a pair's source or backup path.
4. Close the window. FileSync keeps running in the tray (green = in sync, blue = syncing, orange = needs attention, grey = paused). Right-click the tray icon to exit.

You can have as many pairs as you like (e.g. `D:\` → `E:\` and `C:\Users\you\Documents` → `F:\Docs`).

## How it works

| What happens on the source | What happens on the backup |
|---|---|
| File created or edited | Copied (2 s after the last write, so half-written files aren't copied) |
| File or folder renamed | Renamed. Nothing is re-copied |
| File or folder moved to another folder | Moved. Nothing is re-copied (matched by name + size + timestamp) |
| File or folder deleted | Moved to `<backup>\.filesync-trash\<date>\...` |
| File overwritten | Previous version moved to the trash, new version copied |

- **Live watching** uses the Windows file-change API (`FileSystemWatcher`). That API can drop events under heavy load, so FileSync also runs a **full comparison** at startup, every 60 minutes (configurable), and whenever the watcher reports an overflow. Nothing changed while the app was closed or paused gets missed.
- **Comparison** uses size plus last-modified time, the same approach as robocopy. Files are copied to a temp name and then swapped in, so a crash never leaves a half-written file in place of a good backup copy.
- **Not followed:** junctions and symbolic links. Never touched on either side: `$RECYCLE.BIN`, `System Volume Information`, `pagefile.sys`, `hiberfil.sys`, `swapfile.sys`.

## Safety

A live mirror copies mistakes as faithfully as it copies good changes. These guards keep it from turning a problem on the source into a problem on the backup:

- **Trash with retention (default 30 days):** deleted and overwritten files stay recoverable from `.filesync-trash`, which is purged by day folder. Setting retention to 0 deletes permanently; the app warns you first.
- **Source unavailable** (drive unplugged, letter changed): syncing pauses and nothing is deleted. FileSync retries every minute.
- **Source empty but backup isn't:** safety stop.
- **A scan would remove more than 50% of the backup** (minimum 100 files): safety stop. This catches a different drive mounted at the source's letter.
- After a safety stop, nothing happens until you click **Approve deletions** (or fix the drive and click **Sync now**).
- **Overlapping paths:** source inside backup (or vice versa), or two pairs sharing a backup location, are rejected.

**This is not a full backup strategy.** If a file gets corrupted silently and you don't notice within the retention period, the backup holds the corrupted version too. Keep important data in at least one more place: offline, or with versioned history.

## Files

| Path | Contents |
|---|---|
| `%APPDATA%\FileSync\settings.json` | Pairs and options |
| `%LOCALAPPDATA%\FileSync\logs\` | Daily activity logs (kept 14 days) |
| `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\FileSync` | Start-at-sign-in entry |

## Project layout

```
src/FileSync.Core    sync engine (no UI): MirrorEngine, PairSyncer (watcher + queue), settings
src/FileSync.App     WinForms tray app
tests/               xUnit tests, including live FileSystemWatcher tests
```
