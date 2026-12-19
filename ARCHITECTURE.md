# Phasmophobia Old Versions Launcher: architecture

How the launcher works inside: where it keeps data, how it swaps saves, what happens after a crash or power loss, and how it deals with Steam. For using the launcher, see [README.md](README.md).

Goals: copy nothing that does not need copying, put no load on the PC, switch versions fast, and behave the same on any Windows 10/11 PC with any paths and drives.

## 1. Principles

1. **At rest, everything looks like plain Steam.** The game folder, the save folder, the settings key and `steamapps\content` are in their normal state. Anything temporary (a swapped save, a junction) exists only during a game or a download and is recorded in a journal.
2. **Rename, don't copy.** Saves and builds move only within one drive. The one exception is the game's settings key in the registry: it is small and is moved by copying, because renaming a registry key has crashed Windows (section 5.2). The only large disk write is the Steam download itself, and it lands straight where the build will stay.
3. **Never delete anything automatically.** On a conflict the old item is set aside with a date in its name.
4. **Journal first, then act.** Recovery can run any number of times and always reaches the same result.
5. **When nothing is happening, the launcher does nothing.** No services, no autostart, no timers.

## 2. Language and platform

C# and WinForms on .NET Framework 4.8, built with the compiler that ships with Windows (`csc.exe` v4.0.30319, C# 5).

| Option | What friends must install | Size | Start-up | Why not |
|---|---|---|---|---|
| **C# + .NET Framework 4.8** | nothing | ~240 KB | 0.2–0.4 s | chosen |
| C++ / Win32 | nothing | ~300 KB | instant | three times the code and the bugs, to save 20 MB of RAM |
| .NET 8 | a runtime, or a 60+ MB exe | 60+ MB | 0.3 s | a heavy file for the same result |
| Rust | nothing | 2–5 MB | instant | needs a toolchain, harder UI, friends can't rebuild it themselves |
| Python, AutoHotkey, PowerShell | nothing | 10+ MB | slow | antivirus false positives, console windows popping up |
| Electron, Tauri | WebView2 | 5–150 MB | 1 s or more | far too heavy for a list and a few buttons |

- .NET Framework 4.8 is built into Windows 10 1903 and later and into Windows 11. Older Windows 10 builds have 4.6–4.7; the launcher only needs what 4.5 offers.
- One exe and nothing next to it. The manifest is embedded: text stays sharp at 125–150 % scaling, and no administrator rights are requested.
- No ready-made tool does this. Players download builds through the Steam console and swap folders by hand.

## 3. Processes

One file, `PhasmoLauncher.exe`, in three roles:

| Role | Started by | What it does |
|---|---|---|
| Window | the user, by double-click | version list, downloads, the Play button. Never touches saves itself |
| Session | the window, `--session <version>`, no window of its own | backup → swap save → run the game → wait for it to exit → restore |
| Steam shim | Steam, `--steam %command%` | the same as a session |

- The session and the shim are the same code. While it runs it holds the mutex `PhasmoLauncher.Session`; that is how the window learns, without polling, that a session has ended.
- The window can be closed in the middle of a game: the session finishes on its own.
- A second window never opens; the first one is brought to the front instead.

## 4. Where things live

Launcher data is per Windows user. It sits on the same drive as the game save, so a save can be swapped by a plain rename:

```
%USERPROFILE%\AppData\LocalLow\
  Kinetic Games\Phasmophobia\              live save: the only one the game reads
  PhasmoLauncher\
    settings.ini                           download drive, launch mode, number of backups, favourites
    journal.ini                            what is swapped right now; no file = everything is in place
    download.ini                           the download in progress
    request.ini                            "run version X" for the Steam shim, valid for 2 minutes; slot= is the save
    regmove.ini                            an unfinished registry key move; no file = no moves
    migrate.ini                            an unfinished migration from the old save layout
    saves\0.16.1.2\                        saves of this version: version.ini and one folder per save (section 5.1)
    parked\                                the main save while an old version runs
    backups\<date time> перед 0.16.1.2.zip       the last 10 are kept
    backups\переход\                       zip of everything from the old layout, made before migration; never pruned
    last-session.ini                       the last session: version, save, result, what Fit changed, exit code, problems (16.5)
    stats.ini                              an unfinished statistics transfer into the main save; no file = none (16.4)
    restore.ini                            an unfinished return of the main save from a backup; no file = none (16.7)
    .restore-<id>\                         a backup being unpacked; removed if restore.ini doesn't name it
    replaced\<date time>\                  the main save that a returned backup replaced; never deleted by the launcher
    online.ini                             what own sessions showed about online, per version (16.8)
    status.json                            cached copy of the repository's status.json (16.8)
    reports\<date time> <version>.zip      «Отчёт об ошибке» archives (16.5)
    log.txt
HKCU\SOFTWARE\Kinetic Games\
  Phasmophobia                             live game settings
  Phasmophobia [PhasmoLauncher parked]     the main settings while an old version runs
```

Folder and file names that the user may open (backups, saves) are in Russian, like the rest of the interface.

On every drive that holds builds:

```
<Steam library>\PhasmoLauncher\            or X:\PhasmoLauncher if the drive has no Steam library
  library.ini                              marker: builds are found again even after a Windows reinstall
  builds\0.16.1.2\                         the build plus build.ini (version, manifest, size, download date;
                                           [save]: the save generation found in the code, cached; [dedup]: hard-link pass done, own bytes;
                                           [voice]: voice technology, state and places, cached, section 17)
                                           voice.ini, cloud.ini: an unfinished voice or profile fix or undo; no file = none (17, 18)
  _download\                               Steam writes here during a download
```

In the Steam folder:

```
<Steam>\PhasmoLauncher\PhasmoLauncher.exe       copy of the launcher for the "through Steam" mode
<Steam>\steamapps\content\app_739630            junction to <drive>\PhasmoLauncher\_download, only during a download
```

- Saves are kept apart from builds: deleting or moving a build never touches that version's saves.
- Saves belong to the Windows user, just like the game's own save. Builds on disk are shared by all users.
- The launcher puts nothing into the game's save folder. Steam Cloud syncs that whole folder, and any extra file would end up in the cloud.
- The main save of the current version is not part of any version's save list.

## 5. Saves

### 5.1 How a save is stored

```
PhasmoLauncher\saves\
  0.10.1.2\
    version.ini                      current=2025-03-14 20-15 Сейв 1   (the selected save)
    2025-03-14 20-15 Сейв 1\         one save = one folder
      slot.ini                       name and dates
      registry.txt                   game settings: every value of the key, as is
      game\                          the files from LocalLow\Kinetic Games\Phasmophobia
    2025-03-13 22-40 Перед кровавой луной\
    .new-2025-03-14 20-20 Сейв 2\    a new save or copy being built; not listed
```

- **Folder name** is `<date> <time> <name>`, so a save is easy to recognise in Explorer. The date and time are when the save was created (`yyyy-MM-dd HH-mm`), so folders sort in order and never clash. If the folder already exists, ` (2)`, ` (3)`… is appended.
- **Characters** not allowed in Windows names (`<>:"/\|?*` and control characters) and trailing dots or spaces become `_` in the folder name. The full name is kept in `slot.ini`: «Кровавая луна: 2/3?» → folder `2025-03-14 20-15 Кровавая луна_ 2_3_`.
- **Length.** A name is at most 40 characters, a folder name at most 61. The longest path inside the game save is 95 characters; with a normal profile path the full file path comes to about 225, under the 260 limit.
- **The folder name is the save's id.** `version.ini`, the journal (`slot=`), `request.ini` (`slot=`) and the session's `--slot` refer to it. A save can only be renamed when no session is running, so the journal is always empty at that point.
- **Game files are in `game\`.** During a game it is this subfolder that becomes the live folder, so `slot.ini` and `registry.txt` never land in the game's folder, which Steam Cloud syncs.
- **`slot.ini`:**
  ```
  [slot]
  name=Перед кровавой луной
  created=2025-03-13 22:40
  from=копия «Сейв 1»       empty / copy of main / copy of «…» / migrated / recovered
  played=2025-03-14 20:15   empty until played
  ```
  The line above the Play button shows this name. "Played" is `played`, written by the restore after a game: the latest write time of the files in `game\`.
- **`registry.txt`** is the launcher's own UTF-8 text format, tab-separated:
  ```
  PhasmoLauncher registry 1
  key	
  v	4	UnityGraphicsQuality_h1669003810	03000000
  v	4	MasterVolume_h…	000000000000e03f            8-byte REG_DWORD (the float 0.5)
  v	3	Language_h…	456e676c69736800            Unity string: REG_BINARY, UTF-8 with a trailing zero
  key	Sub\\Path
  v	3	Blob_h12345	
  end	228	<SHA-1 of all lines above>
  ```
  - `key` is a subkey (empty = the key itself).
  - `v` is a value: the registry type as a number, the name, and the bytes in hex, unchanged. That covers Unity's 8-byte REG_DWORD values, strings without a trailing zero, and empty values.
  - `\`, tabs and line breaks in names are escaped.
  - The `end` line holds the value count and a hash. A truncated or damaged file is never loaded: the game does not start, the window says the save's settings are damaged, and the game files stay intact.
  - The file is written through a `.tmp` file, flushed to disk and swapped in (`FileUtil.AtomicWrite`), then read back and compared with the key.
  - Why not `.reg`: double-clicking a `.reg` file imports it straight into the game's live key over the main settings, because the key path is written inside the file. The own format has no path, and only the launcher applies it, to a key it chose itself.
  - No `registry.txt` means the save has no settings yet (a new empty save). The game creates defaults.

Why version settings live in a file and not in per-version registry keys:
1. The whole save is one folder. Copy, delete, rename and backup are operations on one folder, and one rename makes each of them atomic. With keys, every operation would span two stores with no shared transaction, each needing its own journal and recovery.
2. The registry is the riskiest place to work (the 0x3B crashes, section 5.2). With a file, the registry changes only at the start and end of a game. Listing, copying, renaming and deleting saves never touch it, and `HKCU\SOFTWARE\Kinetic Games` does not fill up with "versions × saves" keys.
3. Speed is the same: loading 230 values from a file is as many writes as moving a key.
4. A whole save can go into a zip, the Recycle Bin or another PC.

The main settings stay a `[parked]` key during a game, not a file, because that path is proven (moved with verification, tested at every break point) and lasts only while the game runs. If the launcher disappears mid-game, the settings remain visible in regedit right next to the game's key.

### 5.2 Moving a registry key without renaming it

Renaming the real `HKCU\SOFTWARE\Kinetic Games\Phasmophobia` key with `RegRenameKey` crashed Windows twice with a 0x3B blue screen. The stack was `nt!NtRenameKey → CmRenameKey → CmpReferenceSecurityNode → CmpKeySecurityIncrementReferenceCount`: the kernel writes a reference count into the hive and hits an access violation. It looks related to the hive page having already been flushed to disk: freshly created test keys, whose pages were still dirty, never crashed. So the launcher does not use `RegRenameKey` anywhere.

Every key move goes like this:
1. `regmove.ini` records the source, the target and the stage "copying".
2. The key is copied under the new name. Each value is transferred as is, type and bytes, through `RegQueryValueEx`/`RegSetValueEx`. .NET can't be used here: Unity stores float settings as 8-byte REG_DWORD values, which .NET reads as Int64 and cannot write back. The real key has 11 such values out of 228.
3. The copy is flushed to disk (`RegFlushKey`) and compared with the original, value by value.
4. `regmove.ini` records the stage "copied", the source key is deleted, the registry is flushed, and `regmove.ini` is deleted.

After an interruption, recovery finishes this file first. An incomplete copy is deleted and the source key stays intact; a complete copy means the source key is deleted. Copying the main settings into a new save only reads the live key into `registry.txt`; the key itself does not change.

### 5.3 Starting a session

The journal `journal.ini` stores `version`, `slot` (the save's folder name) and `phase`: `start` → `loading` → `playing`. It is always written through a `.tmp` file and a swap.

Run by the session or the Steam shim, holding the `PhasmoLauncher.Session` mutex:
1. Checks: no journal, no `parked`, no `regmove.ini`; the game is not running; the save folder exists; `registry.txt`, if present, reads cleanly and its hash matches.
2. Journal: version, save, `phase=start`.
3. Backup of the main save, if `SaveFile.txt` or `SaveFile.es3` changed since the last backup. The zip gets everything except `Player*.log`, plus a `.reg` with the game settings.
4. Rename: live folder → `parked`. If there is no live folder, an empty `parked` is created.
5. Rename: `<save>\game` → live folder. If there is no `game`, an empty live folder is created.
6. Move the key `Phasmophobia` → `[parked]`: copy → verify → delete, through `regmove.ini` (section 5.2).
7. Journal: `phase=loading`. The values from `registry.txt` are written into a new `Phasmophobia` key (`RegSetValueEx`, type and bytes unchanged), then `RegFlushKey` and a comparison with the file. If a `Phasmophobia` key somehow already exists at this point, the session stops and restores everything.
8. Journal: `phase=playing`. Only now does the game start.

The main save folder and the version's `game` folder move by rename, which is instant. Only the main settings key (into `[parked]`, ~230 values, verified) and the values from `registry.txt` (into the live key) are copied. Save files are never copied, neither at the start nor at the end.

On the very first run of a version whose save format is unknown, the user chooses between an empty save and a copy of the main one. That is the "New empty" or "Copy of main" operation (section 5.6) named «Сейв 1» and selected, followed by a normal session. A known format starts at once (section 16.2).

### 5.4 Restoring

The same code runs after the game exits and during recovery; running it twice changes nothing. It starts only when no `Phasmophobia.exe` process exists. After the game exits the session waits 5 more seconds; if the game restarted itself, it waits for that one too.

1. Finish `regmove.ini`, if present (section 5.2).
2. Folders, if `parked` exists: live folder → `<save>\game`, then `parked` → live folder.
   - If something already sits in `game`, it is set aside and marked as a conflict.
   - If the save folder is gone, it is recreated with a `slot.ini` named «Восстановлен <date>».
3. Registry, if the `[parked]` key exists:
   - `phase=loading`: the live key is a half-loaded copy of the file and is deleted. `registry.txt` is not touched.
   - `phase=playing` with a live key: the key is dumped into `registry.txt.tmp`, flushed, read back, compared with the key and swapped in for `registry.txt`. Only then is the live key deleted.
   - `[parked]` → `Phasmophobia` (moved with verification), then `RegFlushKey`.
4. If the phase was `playing`, `played` is written to `slot.ini`. The journal is deleted.

**The main rule.** The launcher deletes the live key only when both hold:
- the main settings are already in `[parked]`;
- the live key's contents are already in `registry.txt`: in `loading` the file is the source, in `playing` it has just been written and verified.

Without a `[parked]` key, the live key is the main one, and recovery leaves it alone.

### 5.5 If something was interrupted

The journal is checked every time the window or the shim starts. In the "through Steam" mode the shim restores the save before the current version starts, even after a sudden power-off.

| Interrupted at | State on disk and in the registry | What recovery does |
|---|---|---|
| steps 2–3 | everything in place, journal `start` | deletes the journal |
| between 4 and 5 | `parked` exists, no live folder | `parked` → live |
| between 5 and 6 | live folder is the version's save, main key in place | live → `game`, `parked` → live, leaves the key alone |
| inside 6 | `regmove.ini` | incomplete copy: deletes the copy, key intact; complete: deletes the source |
| inside 7 (`loading`) | `[parked]` exists, live key partly loaded | deletes the live key, `registry.txt` intact, then a normal restore |
| during the game (`playing`) | everything swapped | full restore, settings dumped to the file |
| dump: `.tmp` written but not swapped in | old `registry.txt`, live key intact | deletes `.tmp`, dumps again |
| dump swapped the file, live key not yet deleted | new `registry.txt` | dumps again (same contents), deletes the live key |
| live key deleted, `[parked]` not moved back | `[parked]` exists, no live key | moves `[parked]` → `Phasmophobia` |
| after everything | the journal is left over | deletes the journal |

**Write order.** Every launcher file (journal, `slot.ini`, `registry.txt`, `version.ini`, copied files) is flushed to disk before a rename makes it visible. NTFS logs renames in order, so after a power loss the disk holds the state after some whole step, never half a folder. LocalLow is on the system drive, which is always NTFS on Windows 10/11, so this holds on any PC.

If anything is not where it is expected (for example, the version's save already exists and the live folder also holds an old save), nothing is deleted: the extra item is set aside, marked as a conflict, with a date.

### 5.6 Save operations

All operations run only in the window and only when no session is running:
- the window takes the `PhasmoLauncher.Session` mutex without waiting. If it is held, a game is running: the buttons are disabled and the window says which save is in play;
- the window checks that there is no journal, no `parked`, no `regmove.ini` and no `Phasmophobia.exe` process;
- the mutex is held until the operation finishes (milliseconds). A Steam shim started at that moment waits up to 5 s for it.

The lock covers all versions at once: one rule is easier to verify.

| Operation | How |
|---|---|
| New empty | `.new-<id>\`: empty `game\`, `slot.ini` («Сейв N»), no `registry.txt` → rename to `<id>` → `version.ini current=<id>` |
| Copy of main | `.new-<id>\game\` ← the live folder's files except `Player*.log` (about 0.7 MB, mostly card PNGs); `registry.txt` ← the live key (read only); `slot.ini` → verify → rename |
| Copy of save "X" | the same from `X\game` and `X\registry.txt`, named «Копия «X»» |
| Rename | the new name goes into `slot.ini` (`AtomicWrite`), then the folder is renamed in one step to `<same date> <new name>`. For the selected save, `version.ini` first gets `current=<new folder>` and `previous=<old folder>`, so an interrupted rename leaves the same save selected; afterwards only `current` remains. If the new name maps to the same folder (case or replaced characters only), the folder does not move. Names are 1–40 characters with no control characters; an empty name is rejected, and a name already used in this version gets ` (2)` |
| Select | `version.ini current=<id>` (`AtomicWrite`) on «Готово» or «Играть на этом сейве» |
| Delete (any but the selected one) | the whole save folder goes to the Windows Recycle Bin (`SHFileOperation`, `FOF_ALLOWUNDO`, no dialogs) |

- **Delete** has no confirmation, so the Recycle Bin is the undo. A folder restored from the Recycle Bin shows up in the list again (its name starts with the creation time, not a number, so it never takes another save's place). If the Recycle Bin is off or unavailable, the save is deleted permanently with the same checks as "Delete version": the path sits directly in `saves\<version>` and contains no links.
- **Atomicity.** A new folder appears in the list only after the single rename `.new-<id>` → `<id>`. An interruption before it leaves just `.new-*`, which the next start deletes: it is the launcher's temporary copy, and the source is intact.
- **Names.** A new save is called «Сейв N», where N is one more than the highest number among this version's «Сейв k» names.
- **The selected save** has no Delete button, so a version with saves always keeps at least one.
- `request.ini` carries `slot=` for the shim; without it the shim takes `current` from `version.ini`.
- **"Delete version" with "and its saves" ticked** sends the whole `saves\<version>` folder to the Recycle Bin, falling back to a checked permanent delete. A leftover `Phasmophobia [PhasmoLauncher <version>]` key from the old layout is deleted with `DeleteSubKeyTree`. All under the same mutex.

### 5.7 Migration from the old layout

The first releases kept a version's game files directly in `saves\<version>\` and its settings in a registry key `Phasmophobia [PhasmoLauncher <version>]`. The old layout is recognised when `saves\<version>` has no `version.ini` and no folders with `slot.ini`, or when such a key exists. A key counts as a version key only if the "version" part has no spaces or brackets: set-aside keys like `Phasmophobia [PhasmoLauncher конфликт <date>]` are not versions and are left alone. Folders with ` [` in the name (set aside) are skipped too.

Migration must work whether a version has a folder and a key, only a folder, only a key, or neither. It runs when the window, a session or the shim starts: after `Recover()`, with a clean journal, under the session mutex, before the list is built. The version's build is not needed: saves migrate even if the build was deleted.

1. A zip backup of everything old goes to `backups\переход\<date> до нескольких сейвов.zip`:
   - the `saves\<version>\` folders in full, except `Player*.log`;
   - for each key, `<version>.reg` (human-readable) and `<version>.registry.txt` (raw bytes).

   It is written through `.tmp`, flushed and renamed. The "keep the last 10" rule does not prune `переход\`.
2. Each version migrates on its own, with its own `migrate.ini` record (version, id, stage):
   1. Rename `saves\<version>` → `saves\.old-<version>`.
   2. Create `saves\.new-<version>\<id>\` with:
      - `slot.ini`: name «Сейв 1», marked as migrated, `played` = the latest write time of the old files;
      - `registry.txt` from the key: the key is only read, and the file is compared with it. No key, no file;
      - `version.ini` with `current=<id>`, where `<id>` is `<migration date> Сейв 1`.
   3. Rename `saves\.old-<version>` → `saves\.new-<version>\<id>\game`: no files are copied. With no old folder, an empty `game` is created.
   4. Rename `saves\.new-<version>` → `saves\<version>`.
   5. Verify: `registry.txt` is read back and compared with the key value by value (name, type, bytes).
      - Match: `migrate.ini` records "verified", the version key is deleted with `DeleteSubKeyTree`, then `RegFlushKey`.
      - Mismatch: the key stays, and a line goes to the log and the window.
   6. `migrate.ini` is deleted.

If migration was interrupted:
- `.old-<version>` exists: roll back. `.new-<version>` is deleted (it holds only the launcher's `slot.ini`, `registry.txt` and `version.ini`), `.old-<version>` is renamed back to `<version>`, and migration starts over;
- `.new-<version>` with `game` exists but `<version>` doesn't: continue from step 4;
- `<version>` is already in the new layout but the version key remains: continue from step 5;
- the key is gone but `migrate.ini` remains: delete `migrate.ini`.

Migration only reads, compares and deletes whole keys. Set-aside folders and keys marked as conflicts are left alone and get a log line. Going back to an older launcher after migration is not supported: it won't see the saves, but it won't damage them either.

## 6. Builds and downloads

### Choosing a drive
- The main window has a "where to download" list. Each drive shows its letter and label, SSD or HDD, free space and the folder path. The last item is "Other folder…".
- Only local drives are listed: network drives can't hold a junction, and FAT32 can't hold files over 4 GB.
- The default is the drive with a Steam library and the most free space. After that the launcher remembers the last choice.
- In the version list, every downloaded build shows which drive it is on.

### Downloading
1. Checks:
   - Steam is running;
   - the chosen drive has enough space. Estimate: 0.20 and newer 50 GB, 2023–2026 35 GB, 2020–2022 15 GB;
   - `content\app_739630` does not exist, is empty, or is a junction left from a previous download.
2. If the chosen drive is not the Steam drive, `content\app_739630` becomes a junction to `<drive>\PhasmoLauncher\_download`. If the junction can't be created, the launcher offers to download to the Steam drive.
3. The command goes to the clipboard and `steam://open/console` opens. If another program holds the clipboard, the command is shown in a field with a Copy button. The user presses Ctrl+V and Enter in the console themselves: there is deliberately no auto-paste and no bundled DepotDownloader. The console's input line is not visible through UI Automation (Steam exposes only 4 elements), so the launcher can't verify where keystrokes would go.
4. Every 2–3 seconds a background thread updates:
   - the percentage. The total size is known from the first second: the console prints "Downloading depot 739631 (N files, X MB)", and `<Steam>\logs\content_log.txt` gets an `update started : download 0/<bytes> … stage 0/<bytes>` line;
   - the folder size;
   - Steam's disk write speed, from the I/O counters of `steam.exe`. It is needed because Steam may pre-allocate space for `download_depot`, so the folder size can run ahead of the real download;
   - new lines of `<Steam>\logs\console_log.txt`. Only appended data is read.
5. The console prints `Depot download complete : "<path>\depot_739631" (manifest <id>)`. The line reaches `console_log.txt` a few seconds after the last file is written. While a download is in progress, `state_739630_739631.patch` sits next to the folder, and Steam deletes it at the end. Then:
   - `depot_739631` is renamed to `builds\<version>`. If Steam still holds files, the launcher retries for up to 30 seconds;
   - `steam_appid.txt` and `build.ini` are written;
   - the junction is removed.
6. If the console prints "Access Denied" or "manifest request code", the launcher reports that Steam no longer serves this build and offers to remove the partial download.
7. The download is recorded in `download.ini`, so the window can be closed: tracking resumes on the next open. If Steam closes mid-download, the launcher reports the download as interrupted. Steam can't resume it; it has to start over.

### Downloaded builds
- Builds are found in the background after the window is shown: in known folders, in `X:\PhasmoLauncher` and in Steam libraries on every drive. A sleeping HDD never delays the window.
- The size comes from `build.ini`; 30 GB folders are not re-measured.
- Download progress shows everywhere: a "Downloading N %" badge in the version row, step ② in the card, an item in the status bar. `download.ini` keeps the log offsets from the start, so after reopening the window the logs are re-read from the start of the download and the percentage is right at once.

### Deleting a version
- "Delete version" link in the card of a downloaded version. The current Steam version can't be deleted and has no link.
- Confirmation shows how much space is freed, on which drive, and that the only way back is to download again. A "Delete this version's saves too" checkbox is off by default.
- Checks before deleting; if any fails, nothing is deleted:
  - the folder sits directly in `<root>\PhasmoLauncher\builds\` and is not a link itself;
  - it contains `Phasmophobia.exe`;
  - there are no reparse points inside (junctions, symlinks); the walk never enters them;
  - the version is not being played, downloaded, or waiting for a Steam Cloud restore.
- Deletion is permanent, bypassing the Recycle Bin: 27 GB would not fit. It runs in the background file by file with a progress bar in the card. `Phasmophobia.exe` goes last, so an interrupted delete leaves the version listed and it can be deleted again.
- With the checkbox, the version's saves go too (section 5.6). Without it, the saves stay: download the version again and the progress is still there.
- Afterwards the card says the version was deleted, how much was freed, what happened to the saves, and offers "Download again".

## 7. Launch modes

### Direct (default, no setup)
The session runs `<build>\Phasmophobia.exe` with a `steam_appid.txt` (739630) next to it. Steam must be running; if it is closed, the launcher starts it. Online play with friends works in this mode.

### Through Steam (optional, turned on in Settings)
- Only needed for the Steam overlay and friend invites.
- One-time setup. In Steam: Phasmophobia → Properties → General → Launch Options, paste
  `"<Steam>\PhasmoLauncher\PhasmoLauncher.exe" --steam %command%`.
  The launcher puts this line on the clipboard. To check the setup it does a test launch through Steam without the game: Steam shows "in game" for a second.
- Steam points at the launcher's copy in the Steam folder, not at the downloaded exe, so the original file can be moved or deleted. The window refreshes that copy whenever no session is running.
- "Play" in the Steam library works as before and starts the current version. The shim only checks that the main save is in place.
- The "Steam · current" row in the window simply starts the game through Steam.
- Pros:
  - the game starts exactly like it normally does from Steam;
  - the game folder is not touched;
  - while the shim runs, Steam considers the game running and doesn't install updates.
- Cons:
  - if `<Steam>\PhasmoLauncher` is deleted, Steam can't start the game until the launch options line is cleared. The window has a "How to turn off" button;
  - it doesn't work if the game is owned but not installed in Steam. Direct mode still works then.

How an old version starts in this mode:

```
Window:  "Play 0.16.1.2" → request.ini → steam://rungameid/739630
Steam:   cloud sync (nothing if the cloud is off), starts the shim
Shim:    journal → backup if the save changed → 2 folder renames and 2 key moves → Phasmophobia.exe from the build
         … game …
Shim:    2 folder renames and 2 key moves back → journal deleted → exit
Steam:   "game closed", cloud sync
```

## 8. Steam Cloud

- **How it is read.** `<Steam>\userdata\<ActiveUser>\7\remote\sharedconfig.vdf` → `apps\739630\cloudenabled`. Steam writes this file right after the setting is toggled, so the launcher always sees the real state.
- **An old version never starts while the cloud is on.** In direct mode Steam syncs the cloud when the game exits, even if it was not started from Steam. That happens before the launcher restores the save, so the old save would be uploaded.
- **Play turns the cloud off itself.** If the cloud is on when Play is pressed for an old version, the window (after asking which save to start from, if needed) closes Steam (`steam.exe -shutdown`), sets `cloudenabled` = 0, starts Steam, waits for it to sign in and starts the game. The version screen shows the current stage («Выключаю облако Steam…», 1–2 minutes). Steam picks up the edited file on start and uploads it to its own cloud. If anything fails (a download, delete, game or cloud restore in progress, no account, Steam didn't close or didn't sign in, the cloud still on after the restart), the reason is shown on the version screen and the game does not start.
- **Waiting for Steam to be ready (`SteamEnv.WaitReady`).** A fixed delay is not reliable: `ActiveUser` in the registry is set at once, and the pid in `ActiveProcess` doesn't match the `steam.exe` process. Before starting Steam the launcher records the lengths of `logs\connection_log.txt` and `logs\console_log.txt` (`MarkStart`), then reads only new lines once a second. Steam is ready when `steam.exe` is running, `ActiveUser` is not 0 and the new `connection_log` lines contain `[Logged On, …]` (`RecvMsgClientLogOnResponse() : processing complete`, usually 2 s after start). Offline, Steam never signs in; then `System startup time` in `console_log` plus 45 s since start is enough. Then 2 more seconds. Limit: 3 minutes. The log check is a pure function, `SteamEnv.ReadyByLogs`, tested on lines from real logs. A session that started a closed Steam itself waits the same way.
- **Manually, in Settings.** The "Steam Cloud for Phasmophobia" section shows the state and a Turn off/Turn on button (with a confirmation and the same Steam restart). It is disabled during a download, delete, game or cloud restore.
- **Through-Steam mode.** Steam's `cloud_log.txt` shows "AC Exit" only after Steam stops tracking the shim, i.e. after the save has been restored. The cloud is still turned off in this mode: after a power loss mid-game, "AC Launch" on the next start runs before the shim restores the save, and Steam would see the old version's save.
- **Turning the cloud back on after a game: the «Автоматически возвращать актуальную версию и облако Steam» checkbox.** It sits under every Play button for an old version: in the card, "Play again" after a game, and step ③ of a download. Off by default, shared by all versions (`settings.ini`, `[settings] cloudBack=1`). The current version doesn't have it.
  - The session process turns the cloud back on, not the window, so it works with the window closed. The window passes the choice as `--session … --cloud-back`, or in `request.ini` for the through-Steam mode; there the shim, on exit, starts `PhasmoLauncher.exe --cloud-back`, which waits for the shim to end (Steam waits for the shim, so Steam can't be restarted from inside it).
  - The cloud-back process takes the `PhasmoLauncher.CloudBack` mutex as soon as it starts. While it is held, a new session or shim refuses to start an old version (exit code 8, "Steam is still restarting after the last game") instead of racing the restart.
  - Order: the game closed → save and settings restored, journal deleted, no parked folder or key, no `regmove.ini` → session mutex released → close Steam → `cloudenabled` = 1 in `sharedconfig.vdf` → start Steam.
  - The cloud is NOT turned on if the session ended with an error, recovery left something behind, `Phasmophobia.exe` is still alive, `download.ini` records a download, or Steam or `sharedconfig.vdf` can't be found. The reason goes to `log.txt` and `cloud-back.ini`; the process shows it in a message box and the window shows it in the card.
  - The "is it time" decision is a pure function, `CloudBack.Decide`, with tests. Under test (`PHASMOLAUNCHER_TEST_ROOT`) Steam is never touched; the result is only recorded.
  - Progress shows in the "Game closed" card and in the status bar.
  - If the current version was played with the cloud off, Steam may report a cloud conflict. The "Game closed" card warns about it in one line: keep the files from this computer unless you played on another PC.
- **Steam set to run as administrator.** `steam.exe` is started through the Windows shell (`SteamEnv.StartSteam`, `UseShellExecute`), so a «run this program as an administrator» flag brings up the UAC prompt instead of failing. Up to 0.2.x it was started directly, which fails with "The requested operation requires elevation"; a friend's Steam stayed closed before and after a game. If the shell still answers "elevation required", the start is tried once more with `runas`. A refused UAC prompt or any other failure is a `SteamStartException` with a message for the user, never a stack trace:
  - `-shutdown` refused: Steam keeps running, nothing is written, the game does not start;
  - Steam closed but not started again (`SteamClosed`, `CloudWritten`): the window says «Steam закрыт и сам не запустился… Запустите Steam сами» and that the cloud is already off (Play again once Steam is up); after a game the cloud-back process records `nosteam` and says the cloud is on but Steam must be started by hand; a session that had to start a closed Steam stops at once with the same advice instead of waiting 3 minutes; «Запустить Steam» before a download says it in a message.
  - While Steam carries the flag (`AppCompatFlags\Layers` of the current user or the machine), the progress line warns that Windows will ask twice. The messages advise running Steam without administrator rights: a game started without them may not reach an elevated Steam.
  - Tests replace `SteamEnv.Starter`; the real Steam and UAC are never touched.
- **The game's own cloud backup is not managed.** It exists since version 0.8.0.0. For solo play on old versions the window suggests Steam's offline mode.

## 9. Performance

| Action | Disk work | Time |
|---|---|---|
| Open the launcher | the registry and 3–4 small Steam files; drives are scanned in the background | window in under 0.5 s |
| Pick a version | nothing | instant |
| Play, direct mode | 2 folder renames, 2 registry key moves (~230 values copied, hive flushed), a ~0.5 MB zip if the save changed | ~0.1–0.3 s before the game starts |
| Play through Steam | the same plus Steam's launch | 1–3 s, Steam's time |
| Exit the game | 2 folder renames, 2 key moves | a fraction of a second |
| Download | Steam writes straight to the chosen drive, one rename at the end | as fast as Steam downloads |
| During a game | the launcher waits for the process | 0 % CPU, ~20 MB RAM |

## 10. Compatibility

- Windows 10 (1607 and later) and Windows 11, 64-bit. The game is 64-bit only.
- **Paths** come only from the registry and Steam's own files: `SteamPath`, `libraryfolders.vdf` (old and new format), `appmanifest_739630.acf`. LocalLow comes from the system API, not from string concatenation. Spaces, Cyrillic and any drive letters work.
- **Several Steam accounts.** The cloud setting is read for the account that is signed in.
- **Game location.** Any Steam library. If the game is not installed in Steam, downloads and direct mode still work.
- **No administrator rights.** Users normally have full access to the Steam folder. If not, the launcher says exactly what failed.
- **Unsigned exe.** On the first run of a downloaded copy, Windows SmartScreen shows a warning ("More info" → "Run anyway"). Building from source with `build.cmd` avoids it: an exe built on your own PC triggers no warning. There are no packers or obfuscation, to avoid alarming antivirus software.

## 11. User interface

The window is a shell over the core: saves, sessions, downloads and the cloud work as described above, and the window only shows their state and calls them.

**Look.** Dark theme: background `#0A0C0B`, panels `#0F1311`/`#141917`, lines `#1E2723`/`#2A3830`, text `#ECEAE3`/`#AEB6B0`/`#8B958F`, accent `#8FE3A7`, warning `#E9B44C`, error `#EF6B5E`. A custom title bar («PHASMOPHOBIA · СТАРЫЕ ВЕРСИИ», minimise, close) with no system frame: the window drags by the title, resizes by its edges and has a shadow. Everything is painted on one surface (GDI+); the search box is the only native Windows control. The fonts Oswald, Manrope, JetBrains Mono and Caveat (OFL) are embedded if they are in `fonts\` at build time; otherwise Bahnschrift SemiCondensed, Segoe UI, Consolas and Segoe Print are used. Sizes are given for 100 % and multiplied by the Windows scale (100–200 %). Minimum window size is 960×660 at 100 %.

**Screens.**
1. First-run wizard, two steps (the cloud is handled by Play, section 8). Steps on the left, the current step on the right, Back/Next at the bottom.
   - "Check": Steam, the game, the save. Anything missing gets a card with a hint and "Check again". Next is enabled once Steam is found: old versions work without the game installed and without a save.
   - "Drive for versions": drive cards (letter, label, SSD/HDD, used space, how many versions fit), a path line and "Other folder…". "Done" saves the choice and `wizardDone` in `settings.ini`.
2. Library. Left: search, filters "All / ★ Favourites N / Downloaded", the list grouped by year. Each row shows the version and its release day and month («15 авг»; the year is in the group header; if it doesn't fit before the badge, the date moves to a second line), a badge on the right ("In Steam", "Downloaded", "Downloading N %", "Deleting" or "Playing") and a star. Right: the selected version with its badge, a favourite toggle, the version number with a large release date («Вышла 15 августа 2024», or just the month when the day is unknown), a short tagline, the description, "Size" and "Save" cards, up to three warnings (solo only, voice through Windows, `SaveFile.es3`) and one big Download or Play button. The status bar at the bottom: Steam, cloud on/off (or "turning off"/"turning on" while Steam restarts; text only), the drive and free space, download and delete progress, Settings.
3. Download: the right side of the library for a version being downloaded, three steps chosen by the download state, not by buttons:
   - ① `Waiting`: the command on the clipboard, a drawn Steam console with the command, the Ctrl+V and Enter keys, "Copy again", "Open console", "Cancel";
   - ② `Running`: a progress bar, "X of Y GB · speed · ≈ time left"; the window can be closed, and the only way to stop is closing Steam. `Denied`/`Interrupted` show here too, with "Remove partial download" and "Close";
   - ③ `Completed`: the version path, Play and, under it, the cloud-back checkbox (section 8).
4. Play: the right side of the library for a downloaded version:
   - before a version's first run with an unknown save format: "Which save to start from?": Empty / Copy of yours / Cancel;
   - the save row above Play («Сейв: <name> · играли <when>») with a «Сменить» button that opens the "Saves of this version" dialog (section 5.6), and in it «Создать сохранение» (section 16.2);
   - during a session: a blinking "Playing" dot and three steps (save set aside ✓, game ●, back after exit ○);
   - under Play, the cloud-back checkbox with a caption (section 8); above the version number, "Open folder" and "Delete version" links (section 6);
   - after a session: "Your save is in place", which save the progress went to, and "Play again" with the same checkbox, until another version is selected. If the checkbox was on, a cloud-back panel: in progress / turned on, with the conflict hint / not turned on and why;
   - deleting: "Delete X?" with the saves checkbox → "Deleting…" progress → "Version deleted" and "Download again".
5. Settings (a dialog over the library): the download drive, Steam Cloud for the game (state and Turn off/Turn on), the optional through-Steam launch (overlay, invites) with its instructions and check. At the bottom: "Open data folder" (`LocalLow\PhasmoLauncher` in Explorer, created if missing), links to the backups folder and `log.txt`, a one-line caption on what that folder holds, and "Run first-time setup again" to the left of Close (so the dialog fits at the smallest window height). There is no portable mode; data always lives in LocalLow.

**When the wizard shows.** On opening the window, if any of these holds:
- `settings.ini` has no `wizardDone=1` (first run);
- Steam is not found or the game is not installed: from step 1.

The wizard also opens at step 2 (drive) from Settings and before the first download if no drive is chosen. Otherwise the library opens straight away.

**Personal favourites.** Every user has their own stars: `settings.ini`, `[favorites] versions=0.8.1.7,0.10.1.2` (class `Favorites`). A star is toggled by clicking it in a list row (always visible on favourites, shown on hover on other rows) or with the toggle in the right panel. The "★ Favourites N" filter uses this list. On first run, while the key is missing, it is filled from `Catalog.DefaultStars` and written at once. After that only the user's choice counts: if all stars are removed, `versions=` stays empty and is never refilled.

**Messages.** Results (save restored after a crash, cloud turned off, errors) appear as a line above the status bar with an OK button. Questions use a dark dialog in the same style.

## 12. Tests

`tests\run-tests.cmd` builds a separate copy of the exe and runs the tests. They work on a `SaveLayout` in the tests' temporary folder and on `HKCU\Software\PhasmoLauncherTest\…`. Core code takes paths, keys, the "is the game running?" check and the Recycle Bin as parameters. Every test has a guard: `LiveDir` and `DataDir` are inside the tests' work folder, `RegParent` is under `Software\PhasmoLauncherTest`, and mutex names start with `PhasmoLauncherTest.`.

- **Mutexes.** `SaveLayout.LockName` is unique per test, and the "is the game running?" check is `SaveLayout.GameCheck`, so tests and a real session never interfere. End-to-end checks run the real `PhasmoLauncher.exe` with `PHASMOLAUNCHER_TEST_ROOT` set: it then uses test folders, the test key and the `PhasmoLauncherTest.Session` mutex.
- **Independence from the PC.** The tests must pass whatever this PC has: a running game, Steam, a game build the catalog doesn't know yet. With `PHASMOLAUNCHER_TEST_ROOT` the launcher looks for builds only in the folders it is given (no disks, no Steam libraries), takes its own window mutex, and `PHASMOLAUNCHER_TEST_STEAM` (`none`, `unknown`) makes Steam absent or the installed build unknown. `SaveSwap.OnlyUnder` makes only a game started from the test exe's folder (the stubs) count as "the game is running", so the owner's real game neither fails the session tests nor holds them for the 90 seconds. The "on this PC" tests (`TestRealSteam`, `TestCloudEdit`, `TestDetectReal`) only look, and skip what isn't there. `TestWindowStarts` starts the real window on a throwaway profile in four states (first run, no Steam, build not in the catalog, versions removed) and fails on «Необработанная ошибка» in its log.
- **Recycle Bin.** In tests `Slots.Recycle` moves the folder into the work folder's `recycle\`. The real Recycle Bin (`SHFileOperationW`) is never called; a test only checks that its structure layout matches `shellapi.h` (x64: 56 bytes, `fFlags` at +32).
- **Old keys.** Tests flush their test key first, so it behaves like an "old" key whose hive pages are already on disk (section 5.2).

What is covered:
1. **`registry.txt`** reads back byte for byte: 8-byte REG_DWORD; REG_SZ without a trailing zero and with extra zeros; empty REG_BINARY; REG_MULTI_SZ, REG_EXPAND_SZ, REG_QWORD; the default (unnamed) value; names with tabs, line breaks, `\` and non-ASCII; subkeys; a set shaped like the real key (228 values, 11 of them 8 bytes). `RegSetValueExW` appends a zero to a string written without one (checked with `NtQueryValueKey`), so neither the game nor the launcher can write such a string through Win32, while `RegQueryValueExW` returns the bytes as stored. A truncated file, an extra line or a wrong hash is rejected.
2. **Session.** The "game" changes files and settings. After the restore the save has new `game\` and `registry.txt` and a `played` date; the main save and key are bit-for-bit as before; `Leftover()` is empty; no `.tmp` files remain.
3. **Interruption at every point of start and restore**, including `loading` with half the values and both dump points. `Recover()` runs twice, then: the main save and key are as before the game; the version's save is entirely "before" or entirely "after", never a mix; after an interruption in `loading`, `registry.txt` is unchanged.
4. **A save without `registry.txt`** (new empty): the game creates the key, and the file appears after the restore.
5. **Operations:** new empty, copy of main, copy of a save, rename, select, delete. An interruption before the final rename leaves the list unchanged and `.new-*` is removed on the next start. The selected save can't be deleted. Any operation refuses and changes nothing if there is a journal, `parked` or `regmove.ini`, the mutex is held, or the game is "running". Names: empty, long, duplicates → ` (2)`, quotes, Unicode, «Сейв N» numbering after deletes. Folders (with a fixed clock), forbidden characters, taken folders, rename following the selection, and an interruption at every point of renaming the selected save.
6. **Recycle Bin.** A save goes to the test Recycle Bin whole and shows up again when restored. With the Recycle Bin unavailable, it is deleted permanently with checks; a link inside the folder is refused.
7. **Migration:** folder and key, folder only, key only, neither, two versions at once. The zip holds the files, `.reg` and raw bytes; after migration `game\` matches the old files by hash and `registry.txt` matches the deleted key; a second run does nothing; an interruption at every stage ends the same way, and the key is deleted only after verification; conflict folders and keys stay.
8. **"Delete version" with saves.** All of the version's saves and any old key go; the main save and other versions' saves stay.
9. **Shim.** With `slot=` in `request.ini` the game runs on that save, without it on `current`.
10. **Whole session** through `--session` on a test root, with a selected save.
11. **Cloud restore race.** While the cloud-back mutex is held, the shim and the session refuse to start an old version.
12. **Sources and exe.** Every P/Invoke in the built exe is read by reflection: neither the method name nor the `DllImport` `EntryPoint` contains `RenameKey`. The exe bytes contain no "RenameKey" (ASCII or UTF-16), no `GetProcAddress`, `LoadLibrary` or `GetDelegateForFunctionPointer`. In the sources "RenameKey" appears only in comments.
13. **Screenshots** of every screen, for visual review.
14. **Save formats (0.2).** ES3 and `saveData.txt` encrypt and decrypt byte for byte (a real save is read from `--save-source`, never copied into the repository); point edits keep the rest of the text; a repeated key is refused. The generation is found from build strings on synthetic builds and, read-only, on the downloaded ones (0.8.1.7: D, 36 of 38 counters, exactly six unknown ghosts). Fit, «Мой сейв» and the templates «666», «0 (бомж)», «Свой» for B–E (with an interruption before the final rename), «Мой сейв» built again before a launch, the game's result kept in «Мой сейв + прогресс» (also after a broken session), the limits of «Свой», the statistics transfer with interruptions at the journal and after the write and a foreign change, settings from the current version, the game log and the error report (no personal data, at most 3500 characters), returning a backup with interruptions, updates without network, online status and hard links.

15. **Voice (17).** The SerializedFile reader on files the test writes itself: formats 21 and 22, with and without typetree, a short or cut file is a `FormatException`. Finding the places in a build shaped like 0.9.3.1 (next to an unrelated MonoBehaviour that also ends with 1,1,1,1), the `build.ini` cache, no `PunVoiceClient` → no row, Steam's install never looked at. «Устроено иначе» (an unknown AppId, two ServerSettings, no `usePunAuthValues` in the code, a field not 0/1) changes nothing. The fix gives exactly the bytes computed by the test, keeps a hard link of another build on the original, a second fix does nothing, the undo is byte for byte; a part-fixed build, a leftover `.orig-voice`, a forged original. An interruption at every point of the fix and of the undo, recovery twice: every file wholly original or wholly fixed, then the operation finishes. No free space, a game, a folder outside `builds`, the mutex held by another fix. The game log signs; the hard-link pass leaves `.orig-voice` alone. With `--voice-source <build>` a real build is read (only read) and must give the three places of the table.

16. **Profile (18).** `JsonSpans`: escapes, non-ASCII, a surrogate pair, a BOM, positions; trailing commas, unclosed strings, bad escapes, control characters, bad UTF-8 and a key twice are errors. When the file is changed and when not (no file, no Cloud Save, Vivox, another value, no key, broken JSON, `Keys`/`Values` of different length, Steam's install). The edit equals the expected bytes on one-line, pretty-printed and BOM files, a second fix does nothing, the undo is byte for byte, a forged `.orig-cloud` is refused; with the voice fix in the same build each undoes alone. An interruption at every point of the fix and of the undo. Steam started as administrator (8): `runas` retry, a refused UAC prompt, other errors, Steam closed but not started.

The tests need the version table and a save backup. By default they are looked up one folder above the repository; the paths can be passed as `--table` and `--save-source`.

## 13. Verified in practice

- **Cloud.** When the setting is toggled in the game's properties, Steam writes `sharedconfig.vdf` about a second later (`console_log.txt` logs "saving roaming config store"). If Steam is closed, the value edited and Steam started again, it takes the edited file and uploads it to its own cloud. That is why the launcher can turn the cloud off itself.
- **Downloading through a junction.** `content\app_<app>` → a folder on another drive works without administrator rights: Steam writes the files there, though its log shows a path on the Steam drive. "Depot download complete" reaches `console_log.txt` about 20 seconds after the last file. `state_<app>_<depot>.patch` exists only during the download. Renaming the finished `depot_<depot>` folder into `builds\…` takes milliseconds, and the junction is removed without harm to the files.
- **Test launch through Steam without the game.** Steam writes the launch options line to `localconfig.vdf` right after the properties window closes. `steam://rungameid/739630` starts the shim about a second later with `%command%` = `"…\steamapps\common\Phasmophobia\Phasmophobia.exe"` and `SteamAppId=739630`.
- **Cloud order from `cloud_log.txt`.** "AC Launch" comes before the shim starts, "AC Exit" after Steam stops tracking the shim. With the cloud off, Steam still scans the files on launch and exit ("Sync Disabled") but uploads nothing.
- **Real sessions.** Several versions (0.10.1.2, 0.8.1.7, a September 2020 build) were downloaded, played and deleted on a real PC, with the save swap, backups and cloud restore working as described.
- **Online with friends** works with old versions in direct mode.

## 14. Risks

- **Windows bugs in registry code.** `RegRenameKey` on the old key crashed Windows twice. Key renames are gone; what remains is ordinary key creation, writes and deletion, which Windows and games do all the time. A future Windows build could bring a similar bug, so any new registry operation should first be tested on an "old" key (hive flushed to disk), not a freshly created one.
- **A stale shim in the Steam folder.** Steam runs the copy `<Steam>\PhasmoLauncher\PhasmoLauncher.exe`. The window refreshes it on start, but after code changes the copy must be replaced right away, or Steam will run old code.
- Steam may stop serving old builds at any time.
- No resume: closing Steam in the middle of a 30 GB download means starting over.
- The console and launch options are part of Steam's UI, and Valve may change them.
- Kinetic Games may shut old versions out of the Photon servers.
- **Writing into the main save** (statistics, 16.4) is new in 0.2. It is limited to statistics counters, always after a backup and through a journal, and can be turned off.
- **Hard links** (16.9): if something writes inside a build's file in place (a mod, an antivirus "repair"), every linked build changes. The game itself doesn't modify its files.

## 15. Not included, could be added

- Moving a build to another drive. That is a 20–47 GB copy, so only as a separate button.
- Updating the version list without rebuilding. The list is compiled into the exe.
- Running an old build from the real game folder (swap `common\Phasmophobia` for a junction during the game), in case some version's multiplayer ever needs it.

## 16. Save formats and the 0.2 features

The game changed its save four times. A version reads only its own generation; the launcher works with each in its own format and never converts a whole file: it edits single values in the decrypted text and writes the file back.

| Generation | Versions | File | Encryption | Progress |
|---|---|---|---|---|
| B | 2020 | `saveData.txt` | XOR of UTF-16 code units with a fixed key, stored as UTF-8 | `myTotalExp`, `PlayersMoney` in `IntData` records |
| C | ~0.6 | `SaveFile.es3` | ES3: AES-128-CBC, IV = first 16 bytes, PBKDF2-SHA1 (100 iterations, salt = IV) | `myTotalExp`, `PlayersMoney`, `*Inventory` |
| D | 0.7–0.8 | `SaveFile.txt` | ES3 | `Level`, `Experience`, `PlayersMoney`, `*Inventory`, statistics |
| E | 0.9+ | `SaveFile.txt` | ES3 | `NewLevel`, `Prestige`, `PrestigeIndex`, … |

### 16.1 SaveAdapter

- **Detect(build)** reads the build's own code: `global-metadata.dat` (IL2CPP, literals back to back) or `Assembly-CSharp.dll` (Mono, UTF-16 user strings). The generation follows from the strings: `NewLevel` → E, `SaveFile.txt` → D, `SaveFile.es3` → C, `saveData.txt` → B. The same scan lists which of the 38 statistics counters, the three dictionaries and the `*Inventory` items the version knows, and which ghost names exist in its code (an identifier lies between zero bytes: `\0Gallu\0`). About 0.5 s per build; the result is cached in `build.ini` `[save]` with the code file's size and time. Nothing is written into Steam's own install.
- **Point edits.** `Es3Text` finds a key with a regex and replaces only its value (int, float with the shortest round-trip text, a dictionary body keeping its key style). A key that occurs twice is an error, not a guess. `saveData.txt` gets new entries in the game's own layout `{"Key":"…","Value":N}`. Item keys are the ones found in the build: 2020-09 spells two of them as the game wrote them, `CrucifixNnventory` and `DSLRDameraInventory`.
- **Writing.** The new text is encrypted, decrypted again and compared, written to `.launcher-tmp` with a flush, checked once more and swapped in with `File.Replace`. An unchanged text is not written. The previous file goes to `<save>\edit-backup\` (the last 10).

### 16.2 New saves and Fit

- **Kinds of saves (owner's decision, 13.12).** The list of a version's saves, top to bottom:
  - **«Мой сейв»** (`from=mine`, one per version): built from the **fresh** main save before every launch (0.9+: the main `SaveFile.txt` and the game's `.bac`; B–D: the file of the version's format from the main folder, or none, plus the pre-prestige `Level`/`myTotalExp`, money and items), then Fit. It keeps nothing of its own and can't be deleted, renamed or copied by hand. It exists only if it can be built: 0.9+ needs a main save, older versions its pre-prestige progress. It appears when the version's saves dialog is opened or on the first run.
  - **«Мой сейв + прогресс»** (`from=mineplus`, «… (2)», …): what a game on «Мой сейв» left. Before the launch `slot.ini` of «Мой сейв» gets `[mine] pending=1` and the SHA-256 of the save file; after the save returns, under the same session lock, a changed file means the whole save (game folder and settings) is copied into a new «Мой сейв + прогресс», which becomes the selected one, then `pending` is cleared. An unchanged file makes no copy. If the session breaks in between, the window's start (`KeepAllMine`) or the next launch on «Мой сейв» makes the copy before anything is rebuilt. An earlier «+ прогресс» is never overwritten.
  - **Templates** of «Создать сохранение»: «666 (не бомж)» (level 666, 666 666 $, 666 of every item), «0 (бомж)» (level 1, 0 $, no items), «Свой» (level, prestige for 0.9+, money within the version's limits; items of the main save). In D and E a template is a copy of the main save with only the progress set (level, experience 0, money, prestige and `PrestigeIndex`, items): 0.8.1.7 takes its own cloud backup instead of an empty folder or a file of a few keys (checked 12.12), and 0.9+ replaces an empty save from the cloud. B and C: «0 (бомж)» is an empty folder, the others a file written from nothing. The file is filled while the save is still `.new-<id>`: it appears ready or not at all. The window has a name field («666 (не бомж)», «0 (бомж)», «Свой <level>» until the user types a name). A template save gets no game settings except the first-run answers (`EULA`, `FirstSession`, `PhotoSensitivityWarning`, `AudioHasBeenSet`) and the language: from the last played save of the same version that has them, else from the main key, the language from the main key or «Мой сейв» only where `SettingsCarry.LanguageFor` allows (13.12: without them every new save asked terms and language on its first launch).
  - Older saves («Сейв 1», «Мой прогресс», «Стандартный 666» of 0.2 before 13.12, copies) are ordinary saves that keep their progress.
- **First run.** «Мой сейв» if it can be built, otherwise «0 (бомж)»; no question. An unknown save format still asks (empty or a copy of the main save).
- **There is no «Изменить»:** the numbers of an existing save are never rewritten. «Свой» makes a new save instead.
- **Fit**, right before every launch: prestige above what the version knows is cut (0 before 0.9, 20 before 0.17), `PrestigeIndex` ≤ `Prestige`, `RoleIndex` above the build's roles (0–8 in 0.9.0.0, 0–10 in 0.9.3.1, 0 elsewhere) goes to 0 (otherwise `ProfileCard.AssignPlayer` throws and the lobby cards and results do not load), the level of 0.9.x ≤ 999 (experience 0); ghosts the build doesn't know and maps that didn't exist yet are removed from the statistics dictionaries. What changed goes to the log and to the line above the card.

### 16.3 Settings from the current version

After the save's `registry.txt` is loaded into the live key, values from a white list are copied from `[parked]` (the main key) as they are: sound and voice, mouse and controls, Unity's screen values, and the language for 0.8+ only. Unity names a value `<name>_h<hash of the name>`, so a setting has the same name in every version. Lists whose items differ between versions (resolution index, quality, `Custom.*`), progress, identity, `EULA` and key bindings are never copied. The merged set is written and compared like any other. Settings checkbox, on by default.

### 16.4 Statistics both ways

- **Before a launch** (D and E): the counters the version knows and the dictionaries filtered by Fit are written from the main save over the version's own; what was written is kept in `<save>\stats-start.txt`.
- **After the game**, when the main save is back: what grew since `stats-start.txt` (decreases are skipped) is added to the main save — added, not overwritten, so games played meanwhile on another PC are not lost. Before that a backup `перед статистикой из <version>`, then `stats.ini` with the main save's hash before and after, then the usual tmp → flush → check → replace.
- **Not this session's game:** if the game's log says it took its cloud backup («Successfully reverted to backup»), nothing is transferred. The current state is read with the same filter as the start, so ghosts and maps the version doesn't know never count as new.
- **Interrupted:** hash = after → clean up; = before → apply again from the journal; anything else → do nothing and say so. `stats-start.txt` is removed after a transfer, so a difference is never added twice.
- This is the only write to the main save, and only statistics: level, experience, prestige, money and items never go back. Settings checkbox, off by default.

### 16.5 Game log and the error report

- After a session the game's `Player.log` (in `<save>\game\` after the return), Unity's crash folder made during the session and the exit code are read. `GameLog.Analyze` is a pure function looking for message text (method names are obfuscated in newer builds): server and region, own room, other players, offline room, `HACKER DETECTED`, `RevertToCloudBackup`, exceptions with two stack lines (repeats glued), the GPU. No sign means "unknown", not "broken".
- A problem (crash, rejected save, save from the cloud, error exit, session error) is the line above the card with «Отчёт об ошибке». The report is a text under 3500 characters for one Telegram message and `reports\<date> <version>.zip` with the logs of the session, `slot.ini`, `build.ini`, `last-session.ini` and, only if ticked, the save. The profile path, user and computer names, UnityID, player ids and tokens, Steam IDs and IP addresses are removed from everything before it is shown. Nothing is sent.

### 16.6 After the game

No separate screen: the card of the version opens with one line on top — where the progress went, what Fit changed, the statistics transfer, a problem if any — and the cloud restore status.

### 16.7 Returning the main save from a backup

The backups window shows level, prestige and money from `SaveFile.txt` inside each zip, read in memory. Returning (only with no session, swap or game): the current save goes into a backup `перед возвратом`; the zip is unpacked into `<data>\.restore-<id>\` and `SaveFile.txt` is checked; `restore.ini`; the live folder is renamed to `replaced\<date>`, the unpacked one into its place. After an interruption the renames are finished or the unpacked copy is removed. Settings are not returned.

### 16.8 Card facts, online and updates

- Under the description: progression (from the generation), which save (the selected one with its numbers, or what the first run will suggest), online.
- **Online** comes from three sources, the freshest wins: own sessions (`online.ini`, from the game log), `status.json` of the repository (plain text, unknown fields skipped, notes cut), and what was checked at release time.
- **Updates.** On start, in the background with a 3 s timeout: `HEAD releases/latest` without following the redirect; the version is the tag in `Location`. The same background step fetches `status.json`. A newer release shows «Доступна X — Обновить» in the status bar. The update runs only from that button: the exe and `PhasmoLauncher.exe.sha256` of the release are downloaded, the hash is checked, the running exe becomes `.old` (Windows allows renaming a running exe), the new one takes its name and starts. `.old` is removed on the next start or put back if the new exe is missing. Not during a game or a version deletion; a read-only folder gets the release page instead. `release.cmd` runs the tests and writes both files into `dist\`; the tag and the release are made by hand.
- **The new exe is started with `--updated`.** The old window still holds the single-instance mutex for a moment while it closes; without the flag the new exe would see "already running", bring the closing window forward and exit, leaving nothing open. With it, the new exe waits for the mutex up to 20 s (an abandoned mutex counts as taken).
- **What keeps working later.** A redirect without a tag (the repository renamed or moved) is followed by hand, up to 4 hops; if there is still no tag, `api.github.com/repos/.../releases/latest` is asked for `tag_name`. Downloads follow redirects themselves. Every future release must keep this contract, or older launchers stop updating: tag `vX.Y.Z` (or `vX.Y.Z.W`), a normal release (not draft, not pre-release, so it is "latest"), assets named exactly `PhasmoLauncher.exe` and `PhasmoLauncher.exe.sha256`. 0.1.0 had no updater: its users move to 0.2.0 by hand.

### 16.9 Identical files once

After a scan, in the background with low disk priority, each build of the launcher's `builds` folders gets one pass: a file with the same relative path and size in another build on the same drive is compared byte by byte, and if equal, a hard link to it is created under a temporary name and moved over the file with one rename. Steam's own install is never linked: if Steam patches a file in place during an update, a linked old version would change with it. Off by default until it is checked on real downloads (0.8.1.7 and 0.21.0.1 share 4.49 GB byte for byte, mostly voice recognition models). «Удалить версию» counts only files with one name as freed; the card shows "своих N ГБ". Settings checkbox, off by default.

## 17. Voice in old versions

Versions on Photon Voice connect to Kinetic's voice application, which Photon has archived: the server answers `ApplicationArchived`, the client reconnects every ~1.5 s and the main thread freezes for ~1 s on every attempt, so a room lags. A fix by hand on 0.9.3.1 (15.12.2026) removed the lags. «Починить голос» does the same two edits:

1. `resources.assets`, ScriptableObject `PhotonServerSettings`: the voice AppId → the launcher's Photon Voice application (`VoiceFix.OurAppId`, one for everyone, owner's decision 15.12.2026; free plan, 20 concurrent users).
2. Every MonoBehaviour `PunVoiceClient` (in 0.9.x in `level1` and `level13`): `usePunAuthValues` 1 → 0. Otherwise voice sends Steam authentication, which the new application doesn't have ("Authentication type not supported").

### Finding the places

`UnityFiles.cs` reads SerializedFile metadata, formats 17–22, little-endian: the header (format 22 has 64-bit sizes), the type table (`classID`, `scriptTypeIndex`; a typetree is skipped if present), the object table, script references and external files. Objects are read on request; nothing is written. A damaged or unknown file is a `FormatException`.

`VoiceFix.Scan(Phasmophobia_Data)`:
1. The code (`global-metadata.dat`, or the dlls in `Managed` for Mono) must contain the identifier `PunVoiceClient`; otherwise the version has another voice (Vivox, Dissonance) and the card has no row. Namespaces are no sign: 0.9.0.0 has `Unity.Services.Vivox.*` while its voice is Photon.
2. `globalgamemanagers.assets` → MonoScripts (≈4000 small objects) → the `pathID`s of `Photon.Voice.PUN.PunVoiceClient` and `Photon.Pun.ServerSettings`.
3. `levelN`, `sharedassetsN.assets`, `resources.assets`: a MonoBehaviour's type names its script reference (file index + path id into `globalgamemanagers.assets`), so only the found objects are read.
4. **ServerSettings**: exactly one object, `m_Name = "PhotonServerSettings"`; after the name a GUID (Realtime), then GUIDs or empty strings, then the first other string (AppVersion). The voice AppId is the last GUID before AppVersion (there are four AppId strings in 0.9.x — Realtime, Fusion, Chat, Voice — and another PUN may lack Fusion, so the position by count is not trusted). It must be a known Kinetic AppId (`KineticAppIds`) or ours.
5. **PunVoiceClient**: the code has `usePunAuthValues`; the last four int32 of each object (AutoConnectAndJoin, AutoLeaveAndDisconnect, usePunAppSettings, usePunAuthValues) are 0 or 1.
6. Anything that doesn't match: «эта версия устроена иначе, не трогаю», with the reason in `log.txt`, and nothing is changed.

Result: `None` (no row), `Original` (some place still Kinetic's), `Fixed`, `Unknown`. Places are file, `pathID`, offset. `Detect(build)` caches them in `build.ini` `[voice]` with the size and time of `globalgamemanagers.assets` and of the files with places; it runs in the background scan (0.5–1 s per build the first time) and only for the launcher's own builds.

Checked on the real builds (read only): 0.9.0.0 — `resources.assets` @0x16ea82d0, `level1` @0x654fab8, `level13` @0x328eb68; 0.9.3.1 — `resources.assets` @0xab77348, `level1` @0x3acaf38, `level13` @0x3946fd0, the same bytes the fix by hand changed.

### Changing the files

A source file is never opened for writing. For each file with places to change:
1. copy to `<file>.voice-tmp` (same folder, same drive), flushed;
2. the edit in the copy: 36 bytes of the AppId (same length, nothing moves) or the 4 bytes of `usePunAuthValues`;
3. the copy is parsed again (every object at its offset, the new values in place) and compared with the original byte by byte: only the edited bytes may differ;
4. `<file>` → `<file>.orig-voice`, `<file>.voice-tmp` → `<file>` (two renames).

A hard link of another build to the original (16.9) keeps pointing at the untouched original, now named `.orig-voice`. The name is the one of the manual fix, so a build fixed by hand is recognised as fixed and can be undone.

**«Вернуть как было»**: `.orig-voice` files are checked first (same size; at each place the original value, or the same value as now for a place the version already had right; at least one original), then `<file>` → `<file>.voice-del`, `<file>.orig-voice` → `<file>`, `.voice-del` deleted.

The copy, rename, journal and recovery machinery is `BuildPatch` (`BuildPatch.cs`), shared with the profile fix (section 18); `VoiceFix` gives it the files, the edit and the check.

**Journal** `voice.ini` in the build folder (`op=fix|revert`, the files), written before the first copy. Recovery (window scan, `Fix`/`Revert` themselves, and `BuildPatch.BeforeLaunch` in the session and the shim for that build):
- fix: a file already renamed to `.orig-voice` with its `.voice-tmp` present gets the copy under its name (the copy was verified before the first rename); a file still in place loses its unfinished `.voice-tmp`;
- revert: a file renamed to `.voice-del` gets `.orig-voice` back under its name; then `.voice-del` goes.

Every file ends wholly original or wholly edited. A half-fixed build shows «Починить голос» again, which does the rest.

**Locks and refusals.** `Fix` and `Revert` (of the voice and of the profile) hold one mutex, `PhasmoLauncher.Voice`; the window doesn't start them during a game, a session, a download or a deletion of that version, and while a Phasmophobia process exists. A session or the Steam shim launching a build while the mutex is held refuses (exit code 14); the window disables Play and «Удалить версию» for the version being changed. The hard-link pass stops while the mutex is held and never links `*.orig-voice`, `*.voice-tmp`, `*.voice-del`. Not enough free space for copies of the files (+64 MB) — nothing starts. A leftover `.orig-voice` next to a file still to fix — nothing starts. Steam's own install is never changed: only builds in `<root>\PhasmoLauncher\builds\`.

### Window

- The card of a downloaded version, under «Онлайн», a «Голос» row: «сервер Kinetic отключён, из-за этого лаги» + «Починить голос» (with a confirmation: «Меняет N файла этой версии, оригиналы остаются, вернуть можно кнопкой»), «через сервер лаунчера» + «Вернуть как было», «исправляю файлы… 2 из 3», «эта версия устроена иначе, не трогаю». No row for other voice technologies. The button or link stands right after the text on the same line (rows of 30 px), so the «Голос» and «Профиль» rows fit a 660 px window; when the window is short, «Прокачка», then «Сейв», then «Онлайн» give way to them.
- Settings: «Чинить голос в старых версиях», on by default (`[settings] voiceFix`). After a download finishes and the scan has looked at the build, its voice is fixed without a question if it is `Original`. The cloud profile (section 18) is never switched on by itself: only the button on the card does that.
- The fix at start (`FixOffer.cs`, `MainForm.OfferFixes`): once per run of the window, after a scan, when the checkbox is on and nothing blocks (wizard, a dialog, a game, a download, a deletion, an update, a fix in progress), every version in the builds folder (never the Steam game) with `Original` voice that is not opted out is fixed one after another through the same `StartFix`, without a question; the notice after each fix says what changed. «Вернуть как было» (`FixOp.VoiceRevert`) writes `[fixAsked] <version>=voice` to `settings.ini`, and that version is not fixed by itself again (the button on the card still works; a version downloaded later is fixed). Only the voice: the profile (phasmo-offline) is never switched on by itself.
- After a game, `GameLog` looks for `ApplicationArchived` / `Operation 230` (Kinetic's server) and `MaxCcuReached` (the launcher's server is full); the line above the card says so. After a game the card shows no fact rows (the line needs the room), so «Починить голос» is a link under that line, like «Отчёт об ошибке»; pressing it brings the card with the «Голос» row back to show the progress.

### Risks

- The free Photon plan holds 20 concurrent connections. Above that new players are refused and the reconnect loop with lags may come back; then a per-user AppId and a "turn voice off" mode (`AutoConnectAndJoin` 1 → 0) are the next step.
- The AppId is public (in the code and the exe): anyone can spend its limit.
- Only 0.9.0.0 and 0.9.3.1 are checked. Other 0.9.x–0.10.0.0 and 2020 – July 2021 builds are not: the code looks at the files, not at a version list, and a build that looks different gets «не трогаю».
- Voice between two players on the fixed build is not checked yet.

## 18. Kinetic's cloud profile in old versions

0.9.x signs in to Unity Gaming Services and takes level and prestige from Kinetic's Cloud Save over the version's own save: the log shows «Prestige: 22 | New Level: 512» while the save and the registry hold the 999 / 20 that Fit wrote. A prestige the version doesn't know breaks `CloudEvents.GetLegacyBadge` → NullReferenceException in `ProfileCard.AssignPlayer`. On a client it happens inside Photon's `DispatchIncomingCommands`, which drops the rest of the batch, so that player never gets the ghost type and the results screen. Checked in the game on 15.12.2026 with a fix by hand (owner's decision: the launcher does it).

**The fix.** `Phasmophobia_Data\StreamingAssets\UnityServicesProjectConfiguration.json` (`ProfileFix`): the value of `com.unity.services.core.environment-name` → `phasmo-offline`, an environment that doesn't exist. `com.unity.services.core.cloud-environment` stays `production`. Result: the profile card shows the level of the local save, the results screen and the ghost type load, and at every start the game shows one «Failed to connect to Unity Gaming Services … invalid environment name» window, closed with «Принять». Not checked yet: money and experience for a contract without the cloud.

**Reading the file as JSON.** `JsonSpans` is a strict reader over the file's UTF-8 bytes (a BOM is skipped and kept) that records where every value lies. The value is found by key: the index of `environment-name` in `Keys`, then `Values[i].m_Value`, which must be a string; `Keys` and `Values` must be the same length, a key may occur only once. Only the bytes of that string change; the rest of the file stays byte for byte (in 0.9.3.1: 2491 → 2495 bytes, exactly the manual fix).

**When.** The file must name `com.unity.services.cloudsave.*` or `com.unity.services.cloudcode.*`. A file that also names `com.unity.services.vivox.*` is left alone (no row): there Unity's services carry the voice, and a wrong environment would cut it. The value `production` → «Отключить облако Kinetic»; `phasmo-offline` → already done (a build fixed by hand with `.orig-cloud` is recognised and can be undone); anything else, a broken file, no key → «эта версия устроена иначе, не трогаю». Read on every scan (2.5 KB), not cached. Only builds in `<root>\PhasmoLauncher\builds\`: the current version in Steam also has Cloud Save, Cloud Code and Vivox and is never touched.

**Changing.** `BuildPatch` as in section 17, kind «Профиль»: journal `cloud.ini`, `.orig-cloud`, `.cloud-tmp`, `.cloud-del`, the same lock. The copy is checked by parsing it again: the environment name is `phasmo-offline`, every other key and value equals the original's (compared as parsed JSON), and the bytes before and after the value are the original's. «Вернуть как было» first checks that `.orig-cloud` is the original of this very file: the current file must be it with only the value changed, and its value must be `production`.

**Window.** A «Профиль» row under «Голос»: «из облака Kinetic поверх сейва» + «Отключить облако Kinetic» (the confirmation says what breaks, that one file changes and the original stays, and warns about the Unity window at start), then «из сейва программы · окно Unity при запуске: «Принять»» + «Вернуть как было». README says the same.

## Sources

- Running another exe through Steam launch options (`%command%`) on Windows: [EzioTheDeadPoet's guide](https://gist.github.com/EzioTheDeadPoet/9fbba3751cee957a2c1f7ac33e7539b2), [Steam discussion](https://steamcommunity.com/discussions/forum/0/3719440592186750251).
- Steam syncs the cloud when a game started outside Steam exits: [developer notes](https://notes.adamlearns.com/notes/adam-learns---notes/game-development/steam-valve/steam-cloud/), [Steam logs in an ultrakill-mac issue](https://github.com/Yash-Singh1/ultrakill-mac/issues/1), [Steamworks: Steam Cloud](https://partner.steamgames.com/doc/features/cloud).
- Space pre-allocation during `download_depot`: [Steam Client Beta](https://steamcommunity.com/groups/SteamClientBeta/discussions/0/1621724915784376270/).
- How players switch versions by hand today: [Steam guide 3720780373](https://steamcommunity.com/sharedfiles/filedetails/?id=3720780373), [Steam guide 2532508661](https://steamcommunity.com/sharedfiles/filedetails/?id=2532508661).
