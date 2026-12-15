using System;
using System.IO;
using System.Threading;

namespace PhasmoLauncher
{
    /// <summary>Facts after a game, used to decide whether to turn the cloud back on.</summary>
    public sealed class CloudBackFacts
    {
        public bool Wanted;          // checkbox was on when Play was pressed
        public bool SessionOk;       // session ended without errors, the save was returned
        public string Leftover;      // what is left of the swap (null: nothing)
        public bool GameRunning;     // Phasmophobia.exe is still running
        public string Download;      // version from download.ini (null: no download)
        public bool? CloudEnabled;   // current value in sharedconfig.vdf
        public bool SteamFound;
        public bool ConfigFound;     // the account's sharedconfig.vdf exists
    }

    /// <summary>Cloud restore state from cloud-back.ini, for the window.</summary>
    public sealed class CloudBackStatus
    {
        public string State;         // working | done | skipped | failed | none | test
        public string Text;
        public string Version;
        public DateTime Utc;
        public bool Final { get { return State != "working"; } }
    }

    /// <summary>
    /// The "restore current version and Steam Cloud" checkbox: after an old version the session process itself
    /// closes Steam, sets cloudenabled = 1 and starts Steam again. The window is not needed for this.
    /// </summary>
    public static class CloudBack
    {
        public static readonly string MutexName = SaveLayout.IsTest
            ? "PhasmoLauncherTest.CloudBack" : "PhasmoLauncher.CloudBack";

        public static string StatePath(string dataDir) { return Path.Combine(dataDir, "cloud-back.ini"); }

        /// <summary>
        /// Pure function. true: turn the cloud on. false with reason == null: nothing to do
        /// (checkbox off or cloud already on). false with reason != null: must not turn it on; show the reason.
        /// </summary>
        public static bool Decide(CloudBackFacts f, out string reason)
        {
            reason = null;
            if (!f.Wanted) return false;
            if (f.CloudEnabled == true) return false;
            if (!f.SessionOk) reason = "сеанс закончился с ошибкой. Откройте программу: она вернёт сейв";
            else if (f.Leftover != null) reason = "сейв вернулся не до конца (" + f.Leftover + "). Откройте программу: она доведёт возврат";
            else if (f.GameRunning) reason = "Phasmophobia ещё запущена";
            else if (f.Download != null) reason = "идёт загрузка версии " + f.Download + ", перезапуск Steam её оборвёт";
            else if (!f.SteamFound) reason = "не найден Steam";
            else if (!f.ConfigFound) reason = "не найден файл настроек облака Steam (sharedconfig.vdf)";
            return reason == null;
        }

        /// <summary>Collects facts: save, processes, download.ini, Steam settings. Read-only.</summary>
        public static CloudBackFacts Gather(SaveLayout L, bool wanted, bool sessionOk, out SteamEnv env)
        {
            CloudBackFacts f = new CloudBackFacts();
            f.Wanted = wanted;
            f.SessionOk = sessionOk;
            try { f.Leftover = new SaveSwap(L).Leftover(); }
            catch (Exception ex) { f.Leftover = "не удалось проверить: " + ex.Message; }
            f.GameRunning = SaveSwap.GameRunning();
            DownloadJob j = DownloadJob.Load(Path.Combine(L.DataDir, "download.ini"));
            if (j != null) f.Download = j.Version;
            env = SteamEnv.Detect();
            f.SteamFound = env.SteamPath != null;
            f.ConfigFound = env.CloudConfigPath != null && File.Exists(env.CloudConfigPath);
            f.CloudEnabled = env.CloudEnabled;
            return f;
        }

        /// <summary>After a session (session lock already released): decide and, if it's time, close Steam, set cloudenabled = 1, start Steam.</summary>
        public static void Run(SaveLayout L, string version, bool sessionOk)
        {
            using (Mutex m = new Mutex(false, MutexName))
            {
                if (!Locks.TryTake(m, 0)) { Log.Write("Облако: возврат уже идёт в другом процессе"); return; }
                try
                {
                    SteamEnv env;
                    CloudBackFacts f = Gather(L, true, sessionOk, out env);
                    string why;
                    if (!Decide(f, out why))
                    {
                        if (why == null)
                        {
                            Log.Write("Облако: уже включено, возвращать нечего");
                            Write(L, version, "none", "Облако Steam уже включено.");
                            return;
                        }
                        Log.Write("Облако не включено: " + why);
                        Write(L, version, "skipped", why);
                        Notify("Облако Steam не включено: " + why + ".");
                        return;
                    }
                    if (SaveLayout.IsTest)
                    {
                        Log.Write("Облако: пора включать (проверка — Steam не трогаю)");
                        Write(L, version, "test", "пора включать");
                        return;
                    }
                    Write(L, version, "working", "Закрываю Steam…");
                    SteamEnv.SetCloudWithRestart(L.DataDir, true, delegate (string s) { Write(L, version, "working", s); });
                    Log.Write("Облако: включено, Steam запускается");
                    Write(L, version, "done", "Облако Steam снова включено.");
                }
                catch (SteamStartException ex)
                {
                    Log.Write("Облако: " + ex);
                    if (ex.SteamClosed && ex.CloudWritten)
                    {
                        // the cloud is on in Steam's settings, only Steam itself is down: the user must start it
                        Write(L, version, "nosteam", ex.Message);
                        Notify("Облако Steam для Phasmophobia включено, но " + char.ToLower(ex.Message[0]) + ex.Message.Substring(1));
                    }
                    else
                    {
                        Write(L, version, "failed", ex.Message);
                        Notify("Не получилось включить облако Steam: " + ex.Message +
                               "\n\nВключите его вручную: Библиотека Steam → Phasmophobia → Свойства → Общие → Steam Cloud.");
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("Облако: " + ex);
                    Write(L, version, "failed", ex.Message);
                    Notify("Не получилось включить облако Steam: " + ex.Message +
                           "\n\nВключите его вручную: Библиотека Steam → Phasmophobia → Свойства → Общие → Steam Cloud.");
                }
                finally { m.ReleaseMutex(); }
            }
        }

        /// <summary>Whether a cloud restore is in progress (its lock is held). Does not keep the lock.</summary>
        public static bool IsRunning() { return Locks.Busy(MutexName); }

        public static CloudBackStatus Read(string dataDir)
        {
            string f = StatePath(dataDir);
            if (!File.Exists(f)) return null;
            try
            {
                Ini i = Ini.Load(f);
                CloudBackStatus s = new CloudBackStatus();
                s.State = i.Get("cloud", "state", "");
                s.Text = i.Get("cloud", "text", "");
                s.Version = i.Get("cloud", "version", "");
                s.Utc = new DateTime(i.GetLong("cloud", "ticks", 0), DateTimeKind.Utc);
                return s.State.Length == 0 ? null : s;
            }
            catch (Exception) { return null; }
        }

        static void Write(SaveLayout L, string version, string state, string text)
        {
            try
            {
                Ini i = new Ini();
                i.Set("cloud", "state", state);
                i.Set("cloud", "text", text);
                i.Set("cloud", "version", version ?? "");
                i.Set("cloud", "time", Fmt.Now());
                i.Set("cloud", "ticks", DateTime.UtcNow.Ticks);
                Directory.CreateDirectory(L.DataDir);
                i.Save(StatePath(L.DataDir));
            }
            catch (Exception ex) { Log.Write("cloud-back.ini: " + ex.Message); }
        }

        // If the launcher window is open, it shows the reason on the version card itself.
        static void Notify(string text)
        {
            if (SaveLayout.IsTest) return;
            Mutex w;
            if (Mutex.TryOpenExisting("PhasmoLauncher.Window", out w)) { w.Dispose(); return; }
            try { Ask.Info(null, text); }
            catch (Exception ex) { Log.Write("Сообщение об облаке: " + ex.Message); }
        }
    }
}
