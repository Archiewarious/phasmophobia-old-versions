using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace PhasmoLauncher
{
    /// <summary>"Run version X" request for the Steam shim. Valid for 2 minutes.</summary>
    public sealed class PlayRequest
    {
        public string Action = "play";   // play | probe
        public string Version;
        public string Build;
        public string Slot;              // the version's save folder; empty: the selected one (version.ini)
        public bool CopyCurrent;         // from an older window: the version has no saves yet, so "Сейв 1" is a copy of the main save
        public bool CloudBack;           // turn the Steam cloud back on after the game
        public DateTime CreatedUtc;

        public static string PathIn(string dataDir) { return System.IO.Path.Combine(dataDir, "request.ini"); }

        public void Save(string dataDir)
        {
            Ini i = new Ini();
            i.Set("request", "action", Action);
            i.Set("request", "version", Version ?? "");
            i.Set("request", "build", Build ?? "");
            i.Set("request", "slot", Slot ?? "");
            i.Set("request", "save", CopyCurrent ? "copy" : "empty");
            i.Set("request", "cloudBack", CloudBack ? "1" : "0");
            i.Set("request", "created", CreatedUtc.Ticks);
            i.Save(PathIn(dataDir));
        }

        /// <summary>Reads and deletes the request. Expired: null.</summary>
        public static PlayRequest Take(string dataDir)
        {
            string f = PathIn(dataDir);
            if (!File.Exists(f)) return null;
            Ini i = Ini.Load(f);
            File.Delete(f);
            PlayRequest r = new PlayRequest();
            r.Action = i.Get("request", "action", "play");
            r.Version = i.Get("request", "version");
            r.Build = i.Get("request", "build");
            r.Slot = i.Get("request", "slot");
            if (r.Slot == "") r.Slot = null;
            r.CopyCurrent = i.Get("request", "save") == "copy";
            r.CloudBack = i.Get("request", "cloudBack") == "1";
            r.CreatedUtc = new DateTime(i.GetLong("request", "created", 0), DateTimeKind.Utc);
            TimeSpan age = DateTime.UtcNow - r.CreatedUtc;
            if (age > TimeSpan.FromMinutes(2) || age < TimeSpan.FromMinutes(-1))
            {
                Log.Write("Запрос на запуск просрочен (" + (int)age.TotalSeconds + " с), не использую");
                return null;
            }
            return r;
        }
    }

    /// <summary>Session (--session) and Steam shim (--steam) share this code.</summary>
    public static class Session
    {
        /// <summary>Session lock. Tests on a test root use their own, so they don't interfere with the real game and window.</summary>
        public static readonly string MutexName = SaveLayout.IsTest
            ? "PhasmoLauncherTest.Session" : "PhasmoLauncher.Session";

        public static string ProbePath(string dataDir) { return System.IO.Path.Combine(dataDir, "probe.ini"); }

        static void Error(string text)
        {
            Log.Write("Ошибка: " + text);
            if (SaveLayout.IsTest) return;   // session test: no dialogs
            MessageBox.Show(text, "Phasmophobia — старые версии", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        /// <summary>
        /// --session &lt;version&gt; --build &lt;folder&gt; [--slot &lt;save&gt;] [--cloud-back]: direct mode.
        /// Without --slot: the version's selected save; with no saves: see ResolveSlot (--save copy: older windows asked for a copy of the main save).
        /// </summary>
        public static int RunDirect(string[] args)
        {
            Log.Role = "сеанс";
            string version = null, build = null, slot = null;
            bool copy = false, cloudBack = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--session" && i + 1 < args.Length) version = args[++i];
                else if (args[i] == "--build" && i + 1 < args.Length) build = args[++i];
                else if (args[i] == "--slot" && i + 1 < args.Length) slot = args[++i];
                else if (args[i] == "--save" && i + 1 < args.Length) copy = args[++i] == "copy";
                else if (args[i] == "--cloud-back") cloudBack = true;
            }
            if (version == null || build == null) { Error("Не хватает параметров сеанса."); return 2; }

            SaveLayout L = SaveLayout.Real();
            Log.Open(L.DataDir);
            Log.Write("Старт: напрямую, версия " + version + ", сборка " + build + (slot != null ? ", сейв " + slot : copy ? ", копия сейва" : "") + (cloudBack ? ", потом вернуть облако" : ""));

            int result;
            using (Mutex m = new Mutex(false, L.LockName))
            {
                if (!Acquire(m)) { Error("Уже идёт другой сеанс игры."); return 3; }
                try
                {
                    if (L.IsGameRunning()) { Error("Phasmophobia уже запущена. Закройте её и попробуйте ещё раз."); return 4; }
                    if (CloudBack.IsRunning()) { Error("Steam ещё перезапускается после прошлой игры. Подождите 1–2 минуты."); return 8; }
                    SaveSwap swap = new SaveSwap(L);
                    Prepare(L, swap);

                    string exe = System.IO.Path.Combine(build, "Phasmophobia.exe");
                    if (!File.Exists(exe)) { Error("Нет файла " + exe); return 5; }
                    string voice = BuildPatch.BeforeLaunch(build);
                    if (voice != null) { Error(voice); return 14; }

                    SteamEnv env = SteamEnv.Detect();
                    if (env.CloudEnabled != false)
                    {
                        Error("Облако Steam для Phasmophobia включено (или не удалось это проверить). " +
                              "В режиме «напрямую» Steam отправит старый сейв в облако при выходе из игры. Сначала выключите облако.");
                        return 6;
                    }
                    if (!EnsureSteam(env)) return 7;
                    string appid = System.IO.Path.Combine(build, "steam_appid.txt");
                    if (!File.Exists(appid)) File.WriteAllText(appid, Catalog.AppId);

                    string slotId;
                    try { slotId = ResolveSlot(L, version, slot, copy, build); }
                    catch (Exception ex)
                    {
                        Log.Write("Сейв для " + version + ": " + ex);
                        Error("Не удалось подготовить сейв: " + ex.Message + "\n\nТекущий сейв на месте.");
                        return 12;
                    }
                    result = Play(L, swap, version, slotId, exe, "", build);
                }
                finally { m.ReleaseMutex(); }
            }
            // session lock released: the window already shows the save is back, and the cloud is restored here
            if (cloudBack) CloudBack.Run(L, version, result == 0);
            return result;
        }

        /// <summary>
        /// --cloud-back &lt;version&gt; --ok 0|1 --after &lt;pid&gt;: restores the cloud after the Steam shim.
        /// Steam waits for the shim to exit, so it can't be restarted from inside. This process waits for the shim and does the rest.
        /// </summary>
        public static int RunCloudBack(string[] args)
        {
            Log.Role = "облако";
            string version = null;
            bool ok = false;
            int after = 0;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--cloud-back" && i + 1 < args.Length) version = args[++i];
                else if (args[i] == "--ok" && i + 1 < args.Length) ok = args[++i] == "1";
                else if (args[i] == "--after" && i + 1 < args.Length) int.TryParse(args[++i], out after);
            }
            SaveLayout L = SaveLayout.Real();
            Log.Open(L.DataDir);
            // Hold the lock while waiting too, so the window and the shim refuse an old version until the cloud is back.
            using (Mutex m = new Mutex(false, CloudBack.MutexName))
            {
                if (!Locks.TryTake(m, 0)) { Log.Write("Облако: возврат уже идёт в другом процессе"); return 0; }
                try
                {
                    if (after > 0)
                    {
                        try { using (Process p = Process.GetProcessById(after)) p.WaitForExit(); }
                        catch (ArgumentException) { }   // already exited
                    }
                    Thread.Sleep(SaveLayout.IsTest ? 300 : 5000);   // let Steam register that the game exited
                    CloudBack.Run(L, version, ok);     // takes the same mutex again; it is re-entrant on this thread
                }
                finally { m.ReleaseMutex(); }
            }
            return 0;
        }

        static void StartCloudBackHelper(string version, bool ok)
        {
            try
            {
                string args = "--cloud-back " + Fmt.QuoteArg(version) + " --ok " + (ok ? "1" : "0") +
                              " --after " + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture);
                ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, args);
                psi.UseShellExecute = false;
                using (Process.Start(psi)) { }
                Log.Write("Облако вернёт отдельный процесс после выхода прослойки");
            }
            catch (Exception ex) { Log.Write("Возврат облака не запущен: " + ex.Message); }
        }

        /// <summary>--steam %command%: Steam starts the game through the launcher.</summary>
        public static int RunSteamShim(string[] args)
        {
            Log.Role = "прослойка";
            List<string> cmd = new List<string>();
            for (int i = 1; i < args.Length; i++) cmd.Add(args[i]);

            SaveLayout L = SaveLayout.Real();
            Log.Open(L.DataDir);
            Log.Write("Старт из Steam: " + Fmt.JoinArgs(cmd, 0));
            if (cmd.Count == 0) { Error("Steam не передал команду игры. В параметрах запуска должно быть: ... --steam %command%"); return 2; }

            using (Mutex m = new Mutex(false, L.LockName))
            {
                if (!Acquire(m)) { Error("Уже идёт другой сеанс игры."); return 3; }
                try
                {
                    if (L.IsGameRunning()) { Error("Phasmophobia уже запущена."); return 4; }
                    SaveSwap swap = new SaveSwap(L);
                    Prepare(L, swap);    // return the current save, even after a sudden power-off

                    PlayRequest req = PlayRequest.Take(L.DataDir);
                    if (req != null && req.Action == "probe")
                    {
                        Ini p = new Ini();
                        p.Set("probe", "ok", "1");
                        p.Set("probe", "time", Fmt.Now());
                        p.Set("probe", "command", Fmt.JoinArgs(cmd, 0));
                        p.Set("probe", "steamAppId", Environment.GetEnvironmentVariable("SteamAppId") ?? "");
                        p.Save(ProbePath(L.DataDir));
                        Log.Write("Пробный запуск: Steam запустил прослойку, игра не запускается");
                        return 0;
                    }

                    string exe = cmd[0];
                    string rest = Fmt.JoinArgs(cmd, 1);
                    if (req != null && req.Action == "play" && !string.IsNullOrEmpty(req.Version) && !string.IsNullOrEmpty(req.Build))
                    {
                        if (CloudBack.IsRunning()) { Error("Steam ещё перезапускается после прошлой игры. Подождите 1–2 минуты."); return 8; }
                        string oldExe = System.IO.Path.Combine(req.Build, "Phasmophobia.exe");
                        if (!File.Exists(oldExe)) { Error("Нет файла " + oldExe); return 5; }
                        string voice = BuildPatch.BeforeLaunch(req.Build);
                        if (voice != null) { Error(voice); return 14; }
                        SteamEnv env = SteamEnv.Detect();
                        if (env.CloudEnabled != false)
                        {
                            Error("Облако Steam для Phasmophobia включено. Пока это так, старые версии не запускаются. Сначала выключите облако.");
                            return 6;
                        }
                        string appid = System.IO.Path.Combine(req.Build, "steam_appid.txt");
                        if (!File.Exists(appid)) File.WriteAllText(appid, Catalog.AppId);
                        string slotId;
                        try { slotId = ResolveSlot(L, req.Version, req.Slot, req.CopyCurrent, req.Build); }
                        catch (Exception ex)
                        {
                            Log.Write("Сейв для " + req.Version + ": " + ex);
                            Error("Не удалось подготовить сейв: " + ex.Message + "\n\nТекущий сейв на месте.");
                            return 12;
                        }
                        int r = Play(L, swap, req.Version, slotId, oldExe, rest, req.Build);
                        if (req.CloudBack) StartCloudBackHelper(req.Version, r == 0);
                        return r;
                    }

                    // current version: the save is already in place, just run what Steam passed
                    Log.Write("Текущая версия: " + exe);
                    Process game = StartGame(exe, rest, System.IO.Path.GetDirectoryName(exe));
                    WaitForGame(game);
                    Log.Write("Текущая версия закрыта");
                    return 0;
                }
                finally { m.ReleaseMutex(); }
            }
        }

        // The window holds the lock for a split second, so wait up to 5 s instead of giving up at once.
        static bool Acquire(Mutex m) { return Locks.TryTake(m, 5000); }

        /// <summary>Before a session: finish returning the last one, remove unfinished copies, migrate the old save layout.</summary>
        static void Prepare(SaveLayout L, SaveSwap swap)
        {
            swap.Recover();
            Restore.Recover(L);
            string stats = StatsSync.Recover(L);
            if (stats != null) Log.Write(stats);
            Slots.CleanupTemp(L);
            string migrated = Migration.Run(L);
            if (migrated != null) Log.Write(migrated);
        }

        /// <summary>Save to play: the given one, else the selected one, else «Мой сейв» or «0 (бомж)»; "Сейв 1" only for an unknown save format.</summary>
        static string ResolveSlot(SaveLayout L, string version, string slot, bool copy, string buildDir)
        {
            if (!string.IsNullOrEmpty(slot))
            {
                if (Slots.Find(L, version, slot) == null) throw new IOException("сейва «" + slot + "» у версии " + version + " нет.");
                return slot;
            }
            string cur = Slots.CurrentId(L, version);
            if (cur != null) return cur;
            // first run: «Мой сейв» if it can be built, otherwise «0 (бомж)»
            GameVersion v = Catalog.Find(version);
            BuildFacts f = v != null && buildDir != null ? SaveAdapter.Detect(buildDir) : null;
            if (f != null && f.Gen != SaveGen.Unknown)
                return Slots.CreateKind(L, v, SaveKinds.First(SaveKinds.MineAvailable(f.Gen, MainSave.TextOrNull(L))), buildDir, true).Id;
            SaveSlot s = copy ? Slots.CreateFromMain(L, version, "Сейв 1", true) : Slots.CreateEmpty(L, version, "Сейв 1", true);
            return s.Id;
        }

        static int Play(SaveLayout L, SaveSwap swap, string version, string slotId, string exe, string args, string workDir)
        {
            bool swapped = false;
            SessionRecord rec = SessionRecord.Begin(L, version, slotId);
            rec.Extra["build"] = workDir;
            DateTime startUtc = DateTime.UtcNow;
            try
            {
                BuildFacts bf = SaveAdapter.Detect(workDir);
                if (bf != null) { rec.Extra["gen"] = bf.Gen.ToString(); rec.Save(); }
                // the version's save within its limits, before anything is swapped (the main save is only read)
                SaveSlot slot = Slots.Find(L, version, slotId);
                if (slot != null)
                {
                    rec.Fit = SaveFit.BeforeLaunch(L, slot, Catalog.Find(version), workDir);
                    rec.SlotName = slot.Name;
                    if (bf != null) rec.Extra["before"] = SlotProgress(slot, bf.Gen);   // for the error report: what the game got
                    rec.Save();
                }
                swap.SwapIn(version, slotId);
                swapped = true;
                Process game = StartGame(exe, args, workDir);
                Log.Write("Игра " + version + " запущена, pid " + game.Id);
                startUtc = DateTime.UtcNow;
                rec.ExitCode = WaitForGame(game);
                Log.Write("Игра " + version + " закрыта" + (rec.ExitCode != int.MinValue ? ", код выхода " + rec.ExitCode : ""));
                string crash = GameLog.FindCrash(GameLog.CrashesDir, startUtc, DateTime.UtcNow);
                if (crash != null) { rec.Extra["crash"] = crash; Log.Write("Папка падения Unity: " + crash); }
            }
            catch (Exception ex)
            {
                Log.Write("Сбой сеанса: " + ex);
                rec.End(swapped ? "game-failed" : "prepare-failed", ex.Message);
                if (L.IsGameRunning())
                {
                    Error("Сбой: " + ex.Message + "\n\nИгра ещё запущена. Сейв вернётся при следующем запуске программы после выхода из игры.");
                    return 10;
                }
                try { swap.Recover(); }
                catch (Exception ex2)
                {
                    Log.Write("Восстановление не удалось: " + ex2);
                    Error("Сбой: " + ex.Message + "\n\nВернуть сейв не получилось: " + ex2.Message +
                          "\nОткройте программу ещё раз — она повторит восстановление. Журнал: " + L.JournalPath);
                    return 11;
                }
                Error((swapped ? "Игра не запустилась: " : "Не удалось подготовить сейв: ") + ex.Message + "\n\nТекущий сейв на месте.");
                return 12;
            }

            try
            {
                string r = swap.Recover();
                Log.Write("Сейв возвращён: " + r);
                // statistics back into the main save (it is in place now); a failure here doesn't fail the session
                try
                {
                    SaveSlot played = Slots.Find(L, version, slotId);
                    string st = played != null ? StatsSync.Pull(L, played, Catalog.Find(version), workDir) : null;
                    if (st != null) rec.Extra["stats"] = st;
                }
                catch (Exception ex)
                {
                    Log.Write("Статистика не перенесена: " + ex);
                    rec.Extra["stats"] = "Статистика не перенесена в актуальную версию: " + ex.Message;
                }
                // a game on «Мой сейв» goes into a new «Мой сейв + прогресс»; «Мой сейв» itself is built again next time
                // a failure here doesn't fail the session either: pending stays, KeepAllMine makes the copy at the next start
                try
                {
                    SaveSlot kept = Slots.KeepMine(L, version, slotId);
                    if (kept != null) { rec.Extra["kept"] = kept.Id; rec.Extra["keptName"] = kept.Name; }
                }
                catch (Exception ex) { Log.Write("«Мой сейв + прогресс» отложен до следующего запуска: " + ex); }
                AfterGame(L, rec, version, slotId);
                rec.End("ok", null);
            }
            catch (Exception ex)
            {
                Log.Write("Возврат не удался: " + ex);
                rec.End("restore-failed", ex.Message);
                Error("Не удалось вернуть текущий сейв: " + ex.Message +
                      "\nОткройте программу ещё раз — она повторит восстановление.");
                return 13;
            }
            return 0;
        }

        /// <summary>What the game's Player.log says (it lies in the save's game folder after the return), for the line above the card.</summary>
        static void AfterGame(SaveLayout L, SessionRecord rec, string version, string slotId)
        {
            try
            {
                SaveSlot s = Slots.Find(L, version, slotId);
                string gen;
                if (s != null && rec.Extra.TryGetValue("gen", out gen))
                    try { rec.Extra["after"] = SlotProgress(s, (SaveGen)Enum.Parse(typeof(SaveGen), gen)); } catch (ArgumentException) { }
                string log = s == null ? null : Path.Combine(s.GameDir, "Player.log");
                GameLogResult g = log != null && File.Exists(log) ? GameLog.Analyze(File.ReadAllText(log)) : null;
                if (g != null)
                {
                    string online = g.OnlineText();
                    if (online.Length > 0) rec.Extra["online"] = online;
                    if (g.Gpu != null) rec.Extra["gpu"] = g.Gpu;
                    if (g.ErrorCount > 0) rec.Extra["errors"] = g.ErrorCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    if (g.VoiceArchived) rec.Extra["voice"] = "archived";
                    else if (g.VoiceFull) rec.Extra["voice"] = "full";
                    OnlineStatus.RecordOwn(L.DataDir, version, g, DateTime.Now);
                }
                string problem = GameLog.Problem(g, rec.Extra.ContainsKey("crash"), rec.ExitCode);
                if (problem != null) { rec.Extra["problem"] = problem; Log.Write("После игры: " + problem); }
            }
            catch (Exception ex) { Log.Write("Лог игры не прочитан: " + ex.Message); }
        }

        /// <summary>Level, prestige and money of a version's save as the launcher reads them; a few words if it can't.</summary>
        static string SlotProgress(SaveSlot s, SaveGen g)
        {
            try
            {
                string file = SaveAdapter.FileOf(g);
                if (file == null) return null;
                string p = Path.Combine(s.GameDir, file);
                if (!File.Exists(p)) return "файла сейва нет";
                SaveProgress pr = SaveAdapter.Progress(g, SaveAdapter.Decode(g, File.ReadAllBytes(p)));
                return pr == null ? "не читается" : pr.Short();
            }
            catch (Exception ex) { return "не читается: " + ex.Message; }
        }

        static Process StartGame(string exe, string args, string workDir)
        {
            ProcessStartInfo psi = new ProcessStartInfo(exe, args ?? "");
            psi.UseShellExecute = false;
            psi.WorkingDirectory = workDir;
            return Process.Start(psi);
        }

        /// <summary>Waits for the game to exit; if it restarts within 5 s, waits for that too. 0% CPU.</summary>
        /// <summary>Returns the exit code of the started process (int.MinValue: unknown).</summary>
        static int WaitForGame(Process game)
        {
            int code = int.MinValue;
            using (game)
            {
                game.WaitForExit();
                try { code = game.ExitCode; }
                catch (Exception) { }
            }
            while (true)
            {
                Thread.Sleep(5000);
                Process[] ps = Process.GetProcessesByName("Phasmophobia");
                if (ps.Length == 0) return code;
                Log.Write("Игра снова запущена (" + ps.Length + "), жду и её");
                foreach (Process p in ps)
                {
                    using (p) p.WaitForExit();
                }
            }
        }

        /// <summary>Steam must be running (otherwise the game won't see the account). Starts it if closed.</summary>
        static bool EnsureSteam(SteamEnv env)
        {
            if (SteamEnv.SteamReady()) return true;
            if (env.SteamExe == null) { Error("Steam не найден."); return false; }
            if (!SteamEnv.SteamRunning())
            {
                Log.Write("Steam закрыт — запускаю");
                SteamStart start = SteamEnv.MarkStart(env.SteamPath);
                try { SteamEnv.StartSteam(env.SteamExe, null); }
                catch (SteamStartException ex)
                {
                    Error(ex.Message + " Запустите Steam сами, войдите в аккаунт и попробуйте ещё раз.");
                    return false;
                }
                string why;
                if (SteamEnv.WaitReady(start, 180, out why)) return true;
                Error(why + " Запустите Steam, войдите в аккаунт и попробуйте ещё раз.");
                return false;
            }
            DateTime until = DateTime.UtcNow.AddMinutes(3);
            while (DateTime.UtcNow < until)
            {
                if (SteamEnv.SteamReady()) { Thread.Sleep(3000); return true; }
                Thread.Sleep(1000);
            }
            Error("Steam не запустился за 3 минуты. Запустите его и попробуйте ещё раз.");
            return false;
        }

        /// <summary>Whether a session is running (its lock is held). Does not keep the lock.</summary>
        public static bool IsRunning() { return Locks.Busy(MutexName); }

        /// <summary>
        /// Recovery when the window starts: only if there is no session and no game. Also removes unfinished save copies
        /// and migrates the old save layout (migrated: what was moved, or null).
        /// </summary>
        public static string RecoverIfIdle(SaveLayout L, out string migrated)
        {
            migrated = null;
            using (Mutex m = new Mutex(false, L.LockName))
            {
                if (!Locks.TryTake(m, 0)) return null;
                try
                {
                    if (L.IsGameRunning()) return null;
                    string r = new SaveSwap(L).Recover();
                    Restore.Recover(L);
                    string stats = StatsSync.Recover(L);
                    if (stats != null) Log.Write(stats);
                    Slots.CleanupTemp(L);
                    Slots.KeepAllMine(L);
                    migrated = Migration.Run(L);
                    if (migrated != null) Log.Write(migrated);
                    return r;
                }
                finally { m.ReleaseMutex(); }
            }
        }
    }
}
