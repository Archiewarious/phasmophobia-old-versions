using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace PhasmoLauncher
{
    /// <summary>What is known about Steam and the game on this PC. Read-only.</summary>
    public sealed class SteamEnv
    {
        public string SteamPath;                         // null: Steam not found
        public List<string> Libraries = new List<string>();
        public string GameDir;                           // ...\steamapps\common\Phasmophobia
        public string GameBuildId;
        public string GameManifest;
        public uint AccountId;                           // 0: unknown
        public string AccountSource;                     // where the account came from
        public string CloudConfigPath;
        public bool? CloudEnabled;                       // null: couldn't tell
        public bool CloudExplicit;                       // the value is in the file, not a default
        public string LaunchOptions;                     // the game's launch options in Steam

        public string SteamExe { get { return SteamPath == null ? null : System.IO.Path.Combine(SteamPath, "steam.exe"); } }
        public bool GameInstalled { get { return GameDir != null; } }

        public GameVersion InstalledVersion
        {
            get
            {
                GameVersion v = Catalog.FindByBuildId(GameBuildId);
                if (v == null) v = Catalog.FindByManifest(GameManifest);
                return v;
            }
        }

        public string ContentDir
        {
            get { return SteamPath == null ? null : System.IO.Path.Combine(SteamPath, "steamapps\\content\\app_" + Catalog.AppId); }
        }

        /// <summary>Launcher copy used in "via Steam" mode.</summary>
        public string ShimExe
        {
            get { return SteamPath == null ? null : System.IO.Path.Combine(SteamPath, "PhasmoLauncher\\PhasmoLauncher.exe"); }
        }

        public string ShimLaunchOptions
        {
            get { return "\"" + ShimExe + "\" --steam %command%"; }
        }

        /// <summary>Steam launch options point at our shim.</summary>
        public bool SteamModeConfigured
        {
            get
            {
                return LaunchOptions != null
                    && LaunchOptions.IndexOf("PhasmoLauncher.exe", StringComparison.OrdinalIgnoreCase) >= 0
                    && LaunchOptions.IndexOf("--steam", StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }

        public static SteamEnv Detect()
        {
            SteamEnv e = new SteamEnv();
            try { e.DetectAll(); }
            catch (Exception ex) { Log.Write("Ошибка поиска Steam: " + ex.Message); }
            return e;
        }

        void DetectAll()
        {
            string fakeSteam = SaveLayout.IsTest ? Environment.GetEnvironmentVariable(TestSteamVariable) : null;
            if (fakeSteam == "none") return;   // tests: Steam is not installed
            if (fakeSteam == "unknown")
            {
                // tests: Steam with the game installed, but a build the catalog doesn't know; nothing else of the real Steam is read
                SteamPath = FindSteamPath() ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PhasmoLauncherTestSteam");
                GameDir = System.IO.Path.Combine(SteamPath, "steamapps\\common\\Phasmophobia");
                GameBuildId = GameManifest = "999999999";
                return;
            }
            SteamPath = FindSteamPath();
            if (SteamPath == null) return;

            Libraries = ReadLibraries(SteamPath);
            foreach (string lib in Libraries)
            {
                string acf = System.IO.Path.Combine(lib, "steamapps\\appmanifest_" + Catalog.AppId + ".acf");
                if (!File.Exists(acf)) continue;
                VdfNode st = Vdf.Parse(File.ReadAllText(acf, Encoding.UTF8)).Child("AppState");
                if (st == null) continue;
                string installdir = st.Str("installdir");
                if (string.IsNullOrEmpty(installdir)) continue;
                GameDir = System.IO.Path.Combine(lib, "steamapps\\common\\" + installdir);
                GameBuildId = st.Str("buildid");
                GameManifest = st.Str("InstalledDepots", Catalog.DepotId, "manifest");
                break;
            }

            DetectAccount();
            ReadCloud();
            ReadLaunchOptions();
        }

        /// <summary>Tests: "none" — Steam not installed; "unknown" — the game's build is not in the catalog. Works only with PHASMOLAUNCHER_TEST_ROOT.</summary>
        public const string TestSteamVariable = "PHASMOLAUNCHER_TEST_STEAM";

        public static string FindSteamPath()
        {
            string[,] places =
            {
                { "HKCU", "Software\\Valve\\Steam", "SteamPath" },
                { "HKLM", "SOFTWARE\\WOW6432Node\\Valve\\Steam", "InstallPath" },
                { "HKLM", "SOFTWARE\\Valve\\Steam", "InstallPath" },
            };
            for (int i = 0; i < places.GetLength(0); i++)
            {
                RegistryKey hive = places[i, 0] == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
                try
                {
                    using (RegistryKey k = hive.OpenSubKey(places[i, 1]))
                    {
                        if (k == null) continue;
                        string p = k.GetValue(places[i, 2]) as string;
                        if (string.IsNullOrEmpty(p)) continue;
                        p = System.IO.Path.GetFullPath(p.Replace('/', '\\')).TrimEnd('\\');
                        if (File.Exists(System.IO.Path.Combine(p, "steam.exe"))) return NormalizeCase(p);
                    }
                }
                catch (Exception ex) { Log.Write("Реестр Steam: " + ex.Message); }
            }
            return null;
        }

        // SteamPath in the registry may be lowercase: take the real spelling from disk.
        static string NormalizeCase(string path)
        {
            try
            {
                DirectoryInfo di = new DirectoryInfo(path);
                if (di.Parent == null) return di.FullName.ToUpperInvariant();
                DirectoryInfo[] found = di.Parent.GetDirectories(di.Name);
                string parent = NormalizeCase(di.Parent.FullName);
                return System.IO.Path.Combine(parent, found.Length > 0 ? found[0].Name : di.Name);
            }
            catch { return path; }
        }

        /// <summary>Libraries from libraryfolders.vdf, new and old format. The Steam folder always comes first.</summary>
        public static List<string> ReadLibraries(string steamPath)
        {
            List<string> libs = new List<string>();
            libs.Add(steamPath);
            string[] files =
            {
                System.IO.Path.Combine(steamPath, "steamapps\\libraryfolders.vdf"),
                System.IO.Path.Combine(steamPath, "config\\libraryfolders.vdf"),
            };
            foreach (string f in files)
            {
                if (!File.Exists(f)) continue;
                try
                {
                    foreach (string p in ParseLibraryFolders(File.ReadAllText(f, Encoding.UTF8)))
                    {
                        bool dup = false;
                        foreach (string l in libs) if (FileUtil.SamePath(l, p)) dup = true;
                        if (!dup && Directory.Exists(p)) libs.Add(p);
                    }
                }
                catch (Exception ex) { Log.Write("libraryfolders.vdf: " + ex.Message); }
            }
            return libs;
        }

        public static List<string> ParseLibraryFolders(string text)
        {
            List<string> r = new List<string>();
            VdfNode root = Vdf.Parse(text);
            VdfNode lf = root.Child("libraryfolders");
            if (lf == null || !lf.IsBlock) return r;
            foreach (VdfNode c in lf.Children)
            {
                long n;
                if (!long.TryParse(c.Name, out n)) continue;           // TimeNextStatsReport, ContentStatsID
                string p = c.IsBlock ? c.Str("path") : c.Value;         // new format : old format
                if (!string.IsNullOrEmpty(p)) r.Add(p.Replace('/', '\\').TrimEnd('\\'));
            }
            return r;
        }

        void DetectAccount()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey("Software\\Valve\\Steam\\ActiveProcess"))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("ActiveUser");
                        if (v is int && (int)v != 0)
                        {
                            AccountId = unchecked((uint)(int)v);
                            AccountSource = "вошедший в Steam";
                            return;
                        }
                    }
                }
            }
            catch (Exception ex) { Log.Write("ActiveUser: " + ex.Message); }

            string lu = System.IO.Path.Combine(SteamPath, "config\\loginusers.vdf");
            if (!File.Exists(lu)) return;
            try
            {
                VdfNode users = Vdf.Parse(File.ReadAllText(lu, Encoding.UTF8)).Child("users");
                if (users == null || !users.IsBlock) return;
                ulong best = 0;
                long bestTs = -1;
                foreach (VdfNode u in users.Children)
                {
                    ulong id;
                    if (!ulong.TryParse(u.Name, out id) || !u.IsBlock) continue;
                    long ts;
                    long.TryParse(u.Str("Timestamp") ?? "0", out ts);
                    if (u.Str("MostRecent") == "1") ts = long.MaxValue;
                    if (ts > bestTs) { bestTs = ts; best = id; }
                }
                if (best != 0)
                {
                    AccountId = (uint)(best & 0xFFFFFFFF);
                    AccountSource = "последний вход (loginusers.vdf)";
                }
            }
            catch (Exception ex) { Log.Write("loginusers.vdf: " + ex.Message); }
        }

        public static readonly string[] CloudKeyPath =
            { "UserRoamingConfigStore", "Software", "Valve", "Steam", "apps", Catalog.AppId, "cloudenabled" };

        void ReadCloud()
        {
            if (AccountId == 0) return;
            CloudConfigPath = System.IO.Path.Combine(SteamPath,
                "userdata\\" + AccountId.ToString(CultureInfo.InvariantCulture) + "\\7\\remote\\sharedconfig.vdf");
            if (!File.Exists(CloudConfigPath)) return;
            try
            {
                string v = Vdf.Parse(File.ReadAllText(CloudConfigPath, Encoding.UTF8)).Str(CloudKeyPath);
                CloudExplicit = v != null;
                CloudEnabled = v == null ? true : v.Trim() != "0";    // no entry: Steam treats the cloud as on
            }
            catch (Exception ex) { Log.Write("sharedconfig.vdf: " + ex.Message); }
            // tests only: end-to-end session tests must not depend on the real cloud setting
            string fake = Environment.GetEnvironmentVariable(TestCloudVariable);
            if (fake != null && SaveLayout.IsTest)
            {
                CloudExplicit = true;
                CloudEnabled = fake.Trim() != "0";
            }
        }

        /// <summary>Tests: "0"/"1" treats the game's cloud as off/on. Works only together with PHASMOLAUNCHER_TEST_ROOT.</summary>
        public const string TestCloudVariable = "PHASMOLAUNCHER_TEST_CLOUD";

        void ReadLaunchOptions()
        {
            if (AccountId == 0) return;
            string f = System.IO.Path.Combine(SteamPath,
                "userdata\\" + AccountId.ToString(CultureInfo.InvariantCulture) + "\\config\\localconfig.vdf");
            if (!File.Exists(f)) return;
            try
            {
                LaunchOptions = Vdf.Parse(File.ReadAllText(f, Encoding.UTF8))
                    .Str("UserLocalConfigStore", "Software", "Valve", "Steam", "apps", Catalog.AppId, "LaunchOptions");
            }
            catch (Exception ex) { Log.Write("localconfig.vdf: " + ex.Message); }
        }

        public static bool SteamRunning()
        {
            Process[] ps = Process.GetProcessesByName("steam");
            bool any = ps.Length > 0;
            foreach (Process p in ps) p.Dispose();
            return any;
        }

        /// <summary>Steam is running and a user is signed in.</summary>
        public static bool SteamReady()
        {
            if (!SteamRunning()) return false;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey("Software\\Valve\\Steam\\ActiveProcess"))
                {
                    object v = k == null ? null : k.GetValue("ActiveUser");
                    return v is int && (int)v != 0;
                }
            }
            catch { return false; }
        }

        /// <summary>
        /// Starts a program through the Windows shell (verb null or "runas"). Tests replace it; it throws Win32Exception like Process.Start.
        /// </summary>
        public static Action<string, string, string> Starter = delegate (string exe, string args, string verb)
        {
            ProcessStartInfo psi = new ProcessStartInfo(exe, args ?? "");
            psi.UseShellExecute = true;
            psi.WorkingDirectory = System.IO.Path.GetDirectoryName(exe);
            if (verb != null) psi.Verb = verb;
            using (Process.Start(psi)) { }
        };

        const int ErrorElevationRequired = 740, ErrorCancelled = 1223;
        const string AdminHint = " Лучше запускать Steam без прав администратора: в свойствах steam.exe → «Совместимость» снимите галочку «Запускать эту программу от имени администратора». Тогда программа сможет перезапускать Steam сама.";

        /// <summary>
        /// Starts steam.exe through the shell, so a «run as administrator» flag on it brings up Windows' UAC prompt instead of
        /// failing with "requires elevation" (0.2.0 started it directly and Steam stayed closed). If the shell still asks for
        /// elevation, it is asked once more with runas. Throws SteamStartException with a message for the user.
        /// </summary>
        public static void StartSteam(string steamExe, string args)
        {
            bool shutdown = args != null && args.IndexOf("-shutdown", StringComparison.OrdinalIgnoreCase) >= 0;
            try { Starter(steamExe, args, null); return; }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode != ErrorElevationRequired) throw StartError(ex, shutdown);
                Log.Write("Steam просит права администратора — запускаю через runas" + (shutdown ? " (-shutdown)" : ""));
            }
            try { Starter(steamExe, args, "runas"); }
            catch (Win32Exception ex) { throw StartError(ex, shutdown); }
        }

        static SteamStartException StartError(Win32Exception ex, bool shutdown)
        {
            Log.Write("Steam " + (shutdown ? "-shutdown" : "запуск") + ": " + ex.NativeErrorCode + " " + ex.Message);
            string what = shutdown ? "закрыть Steam" : "запустить Steam";
            string text = ex.NativeErrorCode == ErrorCancelled || ex.NativeErrorCode == ErrorElevationRequired
                ? "Steam запускается с правами администратора, а разрешение Windows не дано, поэтому " + what + " не получилось." + AdminHint
                : "Не получилось " + what + ": " + ex.Message + ".";
            return new SteamStartException(text, ex);
        }

        /// <summary>Whether steam.exe carries Windows' «run as administrator» compatibility flag (current user or all users).</summary>
        public static bool RunsAsAdmin(string steamExe)
        {
            const string layers = "Software\\Microsoft\\Windows NT\\CurrentVersion\\AppCompatFlags\\Layers";
            foreach (RegistryKey hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                try
                {
                    using (RegistryKey k = hive.OpenSubKey(layers))
                    {
                        if (k == null) continue;
                        foreach (string name in k.GetValueNames())
                        {
                            if (!FileUtil.SamePath(name, steamExe)) continue;
                            string v = k.GetValue(name) as string;
                            if (v != null && v.IndexOf("RUNASADMIN", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                        }
                    }
                }
                catch (Exception) { }
            }
            return false;
        }

        public static void OpenUrl(string url)
        {
            ProcessStartInfo psi = new ProcessStartInfo(url);
            psi.UseShellExecute = true;
            using (Process.Start(psi)) { }
        }

        /// <summary>Writes cloudenabled to sharedconfig.vdf (only while Steam is closed). The old copy of the file is kept with the launcher data.</summary>
        public static void WriteCloudEnabled(string sharedConfigPath, bool enabled, string backupDir)
        {
            string text = File.ReadAllText(sharedConfigPath, Encoding.UTF8);
            if (backupDir != null)
            {
                Directory.CreateDirectory(backupDir);
                string bak = System.IO.Path.Combine(backupDir, "sharedconfig " +
                    DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture) + ".vdf");
                File.Copy(sharedConfigPath, bak, true);
            }
            string updated = Vdf.SetValue(text, CloudKeyPath, enabled ? "1" : "0");
            FileUtil.AtomicWrite(sharedConfigPath, updated);
        }

        /// <summary>
        /// Closes Steam (steam.exe -shutdown), sets cloudenabled = 0/1, starts Steam. Steam is started even if the write fails.
        /// progress gets Russian strings for the window. Returns the Steam start mark that WaitReady uses to wait for sign-in.
        /// </summary>
        public static SteamStart SetCloudWithRestart(string dataDir, bool enabled, Action<string> progress)
        {
            return SetCloudWithRestart(dataDir, enabled, progress, Detect(), SteamRunning);
        }

        /// <summary>
        /// The same with Steam's facts and the "is Steam running?" check given (tests). If -shutdown is refused, Steam keeps running
        /// and nothing is changed. If Steam was closed but doesn't start again, SteamStartException says so (SteamClosed, CloudWritten).
        /// </summary>
        public static SteamStart SetCloudWithRestart(string dataDir, bool enabled, Action<string> progress, SteamEnv env, Func<bool> running)
        {
            if (env.SteamPath == null) throw new IOException("Steam не найден.");
            if (env.CloudConfigPath == null || env.AccountId == 0)
                throw new IOException("Не удалось определить аккаунт Steam. Войдите в Steam и попробуйте ещё раз.");
            string admin = RunsAsAdmin(env.SteamExe) ? " Steam запущен от имени администратора: Windows спросит разрешение (дважды — закрыть и запустить)." : "";

            if (running())
            {
                progress("Закрываю Steam…" + admin);
                Log.Write("Облако: steam.exe -shutdown" + (admin.Length > 0 ? " (Steam от администратора)" : ""));
                StartSteam(env.SteamExe, "-shutdown");
                DateTime until = DateTime.UtcNow.AddSeconds(120);
                while (running())
                {
                    if (DateTime.UtcNow > until) throw new IOException("Steam не закрылся за 2 минуты. Закройте его вручную и нажмите кнопку ещё раз.");
                    Thread.Sleep(500);
                }
                Thread.Sleep(2000);
            }

            // Steam is closed now: it is started again even if the write fails
            Exception writeError = null;
            try
            {
                progress(enabled ? "Включаю облако в настройках Steam…" : "Выключаю облако в настройках Steam…");
                if (!File.Exists(env.CloudConfigPath))
                    throw new IOException("Нет файла " + env.CloudConfigPath);
                WriteCloudEnabled(env.CloudConfigPath, enabled, System.IO.Path.Combine(dataDir, "steam-config-backups"));
                Log.Write("Облако: cloudenabled = " + (enabled ? "1" : "0") + " в " + env.CloudConfigPath);
            }
            catch (Exception ex) { writeError = ex; }

            progress("Запускаю Steam…" + admin);
            SteamStart started = MarkStart(env.SteamPath);
            try { StartSteam(env.SteamExe, null); }
            catch (SteamStartException ex)
            {
                SteamStartException e = new SteamStartException("Steam закрыт и сам не запустился. " + ex.Message + " Запустите Steam сами.", ex);
                e.SteamClosed = true;
                e.CloudWritten = writeError == null;
                Log.Write("Облако: " + e.Message);
                throw e;
            }
            if (writeError != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(writeError).Throw();
            return started;
        }

        // ------------------------------------------------------------ Steam readiness after start

        /// <summary>
        /// Mark taken before starting Steam: its log lengths and the time. Steam appends logs\connection_log.txt and logs\console_log.txt;
        /// WaitReady only looks at lines after the mark, so "Logged On" from a previous run doesn't count.
        /// </summary>
        public static SteamStart MarkStart(string steamPath)
        {
            SteamStart s = new SteamStart();
            s.SteamPath = steamPath;
            s.ConnectionLen = LengthOf(System.IO.Path.Combine(steamPath, "logs\\connection_log.txt"));
            s.ConsoleLen = LengthOf(System.IO.Path.Combine(steamPath, "logs\\console_log.txt"));
            s.Utc = DateTime.UtcNow;
            return s;
        }

        static long LengthOf(string file)
        {
            try { return File.Exists(file) ? new FileInfo(file).Length : 0; }
            catch (IOException) { return 0; }
            catch (UnauthorizedAccessException) { return 0; }
        }

        /// <summary>File text after the mark. If the file is now shorter than the mark (Steam restarted the log), the whole file.</summary>
        public static string ReadAfter(string file, long mark)
        {
            try
            {
                if (!File.Exists(file)) return "";
                using (FileStream fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    fs.Seek(fs.Length < mark ? 0 : mark, SeekOrigin.Begin);
                    using (StreamReader r = new StreamReader(fs, Encoding.UTF8)) return r.ReadToEnd();
                }
            }
            catch (IOException) { return ""; }
            catch (UnauthorizedAccessException) { return ""; }
        }

        /// <summary>
        /// Whether Steam is ready, judged by new log lines (pure function). Signed in: connection_log has
        /// "[Logged On, ...]" (RecvMsgClientLogOnResponse). Offline Steam doesn't sign in; then "System startup time"
        /// in console_log plus 45 s after start is enough (offline mode works for the game).
        /// </summary>
        public static bool ReadyByLogs(string connectionNew, string consoleNew, TimeSpan sinceStart)
        {
            if (connectionNew.IndexOf("] [Logged On,", StringComparison.Ordinal) >= 0) return true;
            return consoleNew.IndexOf("System startup time", StringComparison.Ordinal) >= 0 && sinceStart >= TimeSpan.FromSeconds(45);
        }

        /// <summary>
        /// Waits until the Steam started after the mark is signed in: steam.exe is running, ActiveUser in the registry is not 0
        /// and ReadyByLogs holds. Then 2 s more. Not ready within timeoutSec: false and the reason.
        /// </summary>
        public static bool WaitReady(SteamStart start, int timeoutSec, out string why)
        {
            string conn = System.IO.Path.Combine(start.SteamPath, "logs\\connection_log.txt");
            string cons = System.IO.Path.Combine(start.SteamPath, "logs\\console_log.txt");
            DateTime until = start.Utc.AddSeconds(timeoutSec);
            while (DateTime.UtcNow < until)
            {
                if (SteamReady() && ReadyByLogs(ReadAfter(conn, start.ConnectionLen), ReadAfter(cons, start.ConsoleLen), DateTime.UtcNow - start.Utc))
                {
                    Log.Write("Steam готов: вошёл в аккаунт через " + (int)(DateTime.UtcNow - start.Utc).TotalSeconds + " с после запуска");
                    Thread.Sleep(2000);
                    why = null;
                    return true;
                }
                Thread.Sleep(1000);
            }
            why = SteamRunning() ? "Steam не вошёл в аккаунт за " + timeoutSec / 60 + " мин." : "Steam не запустился за " + timeoutSec / 60 + " мин.";
            Log.Write(why);
            return false;
        }
    }

    /// <summary>steam.exe could not be started or closed; the message is for the user.</summary>
    public sealed class SteamStartException : IOException
    {
        public bool SteamClosed;     // the launcher closed Steam and couldn't start it again
        public bool CloudWritten;    // ...after the cloud setting had been written

        public SteamStartException(string message, Exception inner) : base(message, inner) { }
    }

    /// <summary>Steam start mark (SteamEnv.MarkStart).</summary>
    public sealed class SteamStart
    {
        public string SteamPath;
        public long ConnectionLen, ConsoleLen;
        public DateTime Utc;
    }
}
