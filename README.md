# Phasmophobia Old Versions Launcher: download and play old versions of Phasmophobia

**English** | [Русский](README.ru.md)

**Version 0.1** · Windows 10/11 · free, MIT License

A launcher for anyone who wants to play an old version of Phasmophobia. It downloads any past version of the game through Steam, runs it, and then puts everything back. Your current version, main save and progress stay safe.

- A list of 53 Phasmophobia versions since 2020, with release dates and a short description of each.
- One-click download of any version through Steam, to the drive you choose.
- Every old version has its own saves, as many as you like: a new empty one, a copy of your main save, or a copy of another save.
- Your main save and game settings are set aside before you play and restored when the game closes.

You need Windows 10 or 11 and Phasmophobia on Steam. Nothing else to install. The interface is in Russian.

## How to start

1. Download `PhasmoLauncher.exe` from [Releases](../../releases) and put it in any folder. It is a single file and needs nothing next to it.
2. Run it. The exe is not signed, so Windows may show "Windows protected your PC". Click "More info" → "Run anyway".
3. The launcher checks Steam, the game and your save, and asks which drive to download versions to.
4. Pick a version in the list, click «Скачать» (Download), and when it is done, «Играть» (Play).

## Questions you may have

**How do I play an old version of Phasmophobia?**
With this launcher: pick a version, download it, click Play. To go back to the current version, close the old one and start the game from Steam as usual. The current version is never removed.

**Where can I download an old version of Phasmophobia?**
Old versions come from Steam's own servers, officially, through the Steam console (`download_depot`). The launcher does this for you. You need to own Phasmophobia on Steam. Pirated copies are not supported.

**How do I downgrade Phasmophobia without losing progress?**
There is nothing to downgrade: the old version is installed in a separate folder next to the current one. Your main save is set aside before you play and restored afterwards, and the old version gets its own save.

**Can I play an old version with friends?**
Yes, online works. Everyone needs the same version: each player downloads it with this launcher. The exception is the earliest builds, before 29 October 2020, which are single-player only.

**Which versions are available?**
53 versions, from early 2020 builds up to 0.21.0.1 (December 2026). The launcher lists them all with release dates.

**How much disk space do I need?**
The same as the game itself: a recent version takes about 27 GB. You can remove a version you no longer need with «Удалить версию» (Delete version).

## What the launcher does with your save

The game save is in `%USERPROFILE%\AppData\LocalLow\Kinetic Games\Phasmophobia`, and the game settings are in the registry under `HKCU\SOFTWARE\Kinetic Games\Phasmophobia`.

Before an old version starts:

1. If the main save has changed since last time, a zip copy goes to `AppData\LocalLow\PhasmoLauncher\backups` (the last 10 are kept).
2. The main save folder is moved to `AppData\LocalLow\PhasmoLauncher\parked`, and the save of the chosen version takes its place.
3. The settings key is moved to `Phasmophobia [PhasmoLauncher parked]`, and the settings of the version's save are loaded into `Phasmophobia`.

When the game closes, everything runs in reverse: the progress and settings of the old version go back to its save, and your main save and settings return. Every step is written to a journal. If the PC shuts down in the middle of a game, the launcher finishes the restore on its next start.

Saves of old versions are in `AppData\LocalLow\PhasmoLauncher\saves\<version>\`, one folder per save. A deleted save goes to the Windows Recycle Bin.

## Steam Cloud

If Steam Cloud is on for Phasmophobia, Steam would upload the old version's save to the cloud in place of your main save when the game closes. So before an old version starts, the launcher turns Steam Cloud off for Phasmophobia: it closes Steam, changes the setting and starts Steam again (1–2 minutes).

If the checkbox under the Play button («Автоматически возвращать актуальную версию и облако Steam», "Automatically restore the current version and Steam Cloud") is on, the launcher restarts Steam the same way after the game and turns the cloud back on.

## How to undo everything

- **Steam Cloud.** «Настройки» (Settings) → «Облако Steam для Phasmophobia» → «Включить» (Turn on). Or in Steam itself: Library → Phasmophobia → Properties → General → Steam Cloud.
- **Main save.** It always comes back on its own after the game or on the launcher's next start. Copies are in `AppData\LocalLow\PhasmoLauncher\backups`.
- **Launch through Steam** (if you turned it on in Settings). Click «Выключить» (Turn off) in the same place and clear the line in Steam: Phasmophobia → Properties → General → Launch Options. Then delete the `<Steam folder>\PhasmoLauncher` folder.
- **Downloaded versions.** The «Удалить версию» (Delete version) button in the launcher, or the `PhasmoLauncher\builds` folder on the chosen drive.
- **The whole launcher.** Close the game and the launcher, then delete `PhasmoLauncher.exe` and the `AppData\LocalLow\PhasmoLauncher` folder. That folder holds the saves of old versions and backups of your main save, so keep a copy if you still need them.

## Building from source

Nothing to install: the C# compiler ships with Windows.

```
build.cmd
```

`PhasmoLauncher.exe` appears next to `build.cmd`. Any `*.ttf` fonts placed in `fonts\` are embedded in the exe; without them the window uses system fonts. An exe built on your own PC does not trigger SmartScreen.

Tests: `tests\run-tests.cmd`. They work on a copy of a save and on the test key `HKCU\Software\PhasmoLauncherTest` and never touch the real save. The tests need the version table and a save backup. By default they look one folder above the repository (`Версии и манифесты Phasmophobia.md` and `save-backups\`); the paths can also be passed: `tests\run-tests.cmd --table <table file> --save-source <save folder>`.

The internals are described in [ARCHITECTURE.md](ARCHITECTURE.md).

## Disclaimer

This is an unofficial tool, not affiliated with Kinetic Games or Valve. Phasmophobia is a trademark of Kinetic Games. The launcher contains no game files and does not bypass buying the game: everything is downloaded from Steam to an account that owns it.
