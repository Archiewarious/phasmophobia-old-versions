# Phasmophobia Old Versions Launcher: download and play old versions of Phasmophobia

**English** | [Русский](README.ru.md)

**Version 0.2** · Windows 10/11 · free, MIT License

A launcher for anyone who wants to play an old version of Phasmophobia. It downloads any past version of the game through Steam, runs it, and then puts everything back. Your current version, main save and progress stay safe.

- A list of 53 Phasmophobia versions since 2020, with release dates and a short description of each.
- One-click download of any version through Steam, to the drive you choose.
- Every old version has its own saves, as many as you like. "Мой сейв" is your progress from the main save, rebuilt before every launch; what you play on it is kept in "Мой сейв + прогресс". You can also create "666" (level 666, money and every item), "0" (a fresh start) or your own level and money.
- Your main save and game settings are set aside before you play and restored when the game closes.
- The first time you play a version, it takes "Мой сейв" (or "0" if there is no main save). Old versions get the progress they can read: prestige and levels they didn't have are cut before every launch.
- If you turn it on in Settings, statistics you earn in an old version (ghosts, photos, games played) are added to your main save. Sound, mouse and screen settings come from the current version.
- If the game crashes or rejects the save, the launcher says so and prepares an error report with personal data removed.
- The launcher updates itself from this page. Identical files of downloaded versions can be stored once (off by default, in Settings).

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

What changes inside save files:

- **Old version's save.** Right before every launch, prestige, levels, ghosts and maps the version doesn't know are cut, otherwise the game would throw the save away. «Мой сейв» (My save) is built from your current save before every launch and never changes; a game on it is kept in a new «Мой сейв + прогресс». «Создать сохранение» (Create save) adds a save from a template: 666, 0 (from scratch) or your own level and money. Every save but «Мой сейв» keeps its progress.
- **Main save.** Only one thing is written into it: statistics counters grown in an old version are added to it after the game (a zip backup first). Level, money and items never go back. Off by default; turned on in Settings: «Переносить статистику в актуальную версию».
- **Returning a backup.** Settings → «Резервные копии» (Backups) shows each copy with its level and money and puts it back with one button. The save it replaces goes to `AppData\LocalLow\PhasmoLauncher\replaced`.

## Steam Cloud

If Steam Cloud is on for Phasmophobia, Steam would upload the old version's save to the cloud in place of your main save when the game closes. So before an old version starts, the launcher turns Steam Cloud off for Phasmophobia: it closes Steam, changes the setting and starts Steam again (1–2 minutes).

If the checkbox under the Play button («Автоматически возвращать актуальную версию и облако Steam», "Automatically restore the current version and Steam Cloud") is on, the launcher restarts Steam the same way after the game and turns the cloud back on.

If Steam is set to run as administrator, Windows asks for permission twice during that restart (to close Steam and to start it). If you say no, or Steam doesn't come back for another reason, the launcher tells you to start Steam yourself. It is better to run Steam without administrator rights: steam.exe → Properties → Compatibility → clear «Run this program as an administrator». Otherwise an old version started without those rights may not see Steam.

## Voice chat in 0.9–0.10

Versions on Photon Voice (0.9.0.0 and 0.9.3.1 are checked) connect voice chat to Kinetic's voice server, which has been shut down. The game retries every 1.5 seconds and freezes for about a second each time, so online play lags. The version card shows «Голос: сервер Kinetic отключён» (Voice: Kinetic's server is off) with a «Починить голос» (Fix voice) button.

- It changes 3 files of that version (`resources.assets`, `level1`, `level13`): the voice server's AppId and one setting that asks for Steam authentication. The originals stay next to them as `*.orig-voice`, so the version takes about 310 MB more.
- «Вернуть как было» (Undo) on the card puts the originals back.
- Voice goes through the launcher's own Photon Voice application: the free plan allows 20 players online at once. Voice works between players whose versions are fixed the same way.
- With «Чинить голос в старых версиях» in Settings, on by default, a newly downloaded version gets the voice fix without asking, and at start the launcher fixes the already downloaded versions that still need it, also without asking (the originals stay, and a notice says what changed). «Вернуть как было» on the card is remembered per version (`settings.ini`, `[fixAsked]`): a reverted version is not fixed again by itself, and the button on the card stays. The profile below is never switched on by itself.

**Profile from Kinetic's cloud.** In 0.9.x the game takes your level and prestige from Kinetic's cloud over the version's save. Prestige above 20 is unknown to these versions, and then other players in the room don't get the ghost type and the results screen. The «Профиль» (Profile) row on the card has «Отключить облако Kinetic» (Turn off Kinetic's cloud):

- it changes one file, `StreamingAssets\UnityServicesProjectConfiguration.json`: the Unity services environment name gets a name that doesn't exist. The original stays next to it as `.orig-cloud`; «Вернуть как было» (Undo) puts it back;
- **every time the game starts it shows a «Failed to connect to Unity Gaming Services… invalid environment name» window.** Click «Принять» (Accept): after that the game works, and the profile comes from the launcher's save;
- versions whose voice runs through Unity's services (Vivox), and the current Steam version, are not touched.
- A version whose files look different is not touched («эта версия устроена иначе, не трогаю»). The current Steam version is never touched.

## How to undo everything

- **Steam Cloud.** «Настройки» (Settings) → «Облако Steam для Phasmophobia» → «Включить» (Turn on). Or in Steam itself: Library → Phasmophobia → Properties → General → Steam Cloud.
- **Main save.** It always comes back on its own after the game or on the launcher's next start. Copies are in `AppData\LocalLow\PhasmoLauncher\backups`.
- **Launch through Steam** (if you turned it on in Settings). Click «Выключить» (Turn off) in the same place and clear the line in Steam: Phasmophobia → Properties → General → Launch Options. Then delete the `<Steam folder>\PhasmoLauncher` folder.
- **Statistics in the main save.** Settings → «Резервные копии» → «Вернуть» (Restore) on the copy named «перед статистикой из …».
- **Voice and profile fixes.** «Вернуть как было» (Undo) in the «Голос» and «Профиль» rows of the version's card.
- **Downloaded versions.** The «Удалить версию» (Delete version) button in the launcher, or the `PhasmoLauncher\builds` folder on the chosen drive.
- **The whole launcher.** Close the game and the launcher, then delete `PhasmoLauncher.exe` and the `AppData\LocalLow\PhasmoLauncher` folder. That folder holds the saves of old versions and backups of your main save, so keep a copy if you still need them.

## Updates

On start the launcher checks the latest release here (a single request, 3 seconds at most). If there is a newer one, the status bar shows «Доступна X — Обновить». The update starts only when you click it: the new exe is downloaded, its SHA-256 is compared with the release's `.sha256` file, and the launcher restarts. The previous exe is kept as `PhasmoLauncher.exe.old` until the next start.

## Building from source

Nothing to install: the C# compiler ships with Windows.

```
build.cmd
```

`PhasmoLauncher.exe` appears next to `build.cmd`. Any `*.ttf` fonts placed in `fonts\` are embedded in the exe; without them the window uses system fonts. An exe built on your own PC does not trigger SmartScreen.

Tests: `tests\run-tests.cmd`. They work on a copy of a save and on the test key `HKCU\Software\PhasmoLauncherTest` and never touch the real save. The tests need the version table and a save backup. By default they look one folder above the repository (`Версии и манифесты Phasmophobia.md` and `save-backups\`); the paths can also be passed: `tests\run-tests.cmd --table <table file> --save-source <save folder>`.

A release is prepared by `release.cmd`: it runs the tests and puts the exe and its `PhasmoLauncher.exe.sha256` into `dist\`. It publishes nothing.

The internals are described in [ARCHITECTURE.md](ARCHITECTURE.md).

## Disclaimer

This is an unofficial tool, not affiliated with Kinetic Games or Valve. Phasmophobia is a trademark of Kinetic Games. The launcher contains no game files and does not bypass buying the game: everything is downloaded from Steam to an account that owns it.
