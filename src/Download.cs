using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PhasmoLauncher
{
    public enum DownloadState { Waiting, Running, Completed, Denied, Interrupted }

    /// <summary>A running download. Kept in download.ini, so the window can be closed.</summary>
    public sealed class DownloadJob
    {
        public string Version;
        public string Manifest;
        public string Root;              // ...\PhasmoLauncher on the chosen drive
        public string SteamPath;
        public bool Junction;            // content\app_739630 → Root\_download
        public long ConsoleOffset;       // console_log.txt size before the start, bytes
        public long ContentOffset;
        public string Started;

        // tracking state (not saved)
        public DownloadState State = DownloadState.Waiting;
        public long Total = -1;          // bytes, from content_log.txt
        public long OnDisk;
        public long WriteSpeed = -1;     // bytes/s from steam.exe I/O counters
        public string Message;
        long lastIo = -1;
        DateTime lastIoTime;
        public bool StateFileSeen;

        public string ContentDir { get { return Path.Combine(SteamPath, "steamapps\\content\\app_" + Catalog.AppId); } }
        public string DownloadDir { get { return Path.Combine(Root, "_download"); } }

        /// <summary>Where the depot folder really is (behind the junction, on the chosen drive).</summary>
        public string DepotDir
        {
            get { return Path.Combine(Junction ? DownloadDir : ContentDir, "depot_" + Catalog.DepotId); }
        }

        public string StateFile
        {
            get { return Path.Combine(Junction ? DownloadDir : ContentDir, "state_" + Catalog.AppId + "_" + Catalog.DepotId + ".patch"); }
        }

        public string BuildDir { get { return Path.Combine(Path.Combine(Root, "builds"), Version); } }

        public void Save(string path)
        {
            Ini i = new Ini();
            i.Set("download", "version", Version);
            i.Set("download", "manifest", Manifest);
            i.Set("download", "root", Root);
            i.Set("download", "steam", SteamPath);
            i.Set("download", "junction", Junction ? "1" : "0");
            i.Set("download", "consoleOffset", ConsoleOffset);
            i.Set("download", "contentOffset", ContentOffset);
            i.Set("download", "started", Started);
            i.Save(path);
        }

        public static DownloadJob Load(string path)
        {
            if (!File.Exists(path)) return null;
            Ini i = Ini.Load(path);
            DownloadJob j = new DownloadJob();
            j.Version = i.Get("download", "version");
            j.Manifest = i.Get("download", "manifest");
            j.Root = i.Get("download", "root");
            j.SteamPath = i.Get("download", "steam");
            j.Junction = i.Get("download", "junction") == "1";
            j.ConsoleOffset = i.GetLong("download", "consoleOffset", 0);
            j.ContentOffset = i.GetLong("download", "contentOffset", 0);
            j.Started = i.Get("download", "started", "");
            if (j.Version == null || j.Root == null || j.SteamPath == null) return null;
            return j;
        }

        internal void UpdateIo()
        {
            long sum = 0;
            bool any = false;
            Process[] ps = Process.GetProcessesByName("steam");
            foreach (Process p in ps)
            {
                long w = Native.ProcessWriteBytes(p.Id);
                if (w >= 0) { sum += w; any = true; }
                p.Dispose();
            }
            DateTime now = DateTime.UtcNow;
            if (any && lastIo >= 0 && sum >= lastIo)
            {
                double sec = (now - lastIoTime).TotalSeconds;
                if (sec > 0.5) WriteSpeed = (long)((sum - lastIo) / sec);
            }
            if (any) { lastIo = sum; lastIoTime = now; }
        }
    }

    public static class Downloader
    {
        public const string ConsoleLog = "logs\\console_log.txt";
        public const string ContentLog = "logs\\content_log.txt";

        public enum Check { Ok, Busy, Leftover, JunctionFailed }

        /// <summary>
        /// Prepares a download: checks content\app_739630, points it at Root\_download if useJunction,
        /// and remembers how far Steam's logs were read. Steam checks (running, free space) are done by the window.
        /// </summary>
        public static Check Prepare(string steamPath, GameVersion v, string root, bool useJunction,
            out DownloadJob job, out string message)
        {
            job = new DownloadJob();
            job.Version = v.Name;
            job.Manifest = v.Manifest;
            job.Root = root;
            job.SteamPath = steamPath;
            job.Junction = useJunction;
            job.Started = Fmt.Now();
            message = null;

            string content = job.ContentDir;
            Directory.CreateDirectory(Path.GetDirectoryName(content));

            // what is in content\app_739630
            if (Native.IsReparsePoint(content))
            {
                Log.Write("Загрузка: убираю старый junction " + content + " → " + Native.JunctionTarget(content));
                Native.DeleteJunction(content);
            }
            else if (Directory.Exists(content))
            {
                if (Directory.GetFileSystemEntries(content).Length > 0)
                {
                    message = content;
                    return Check.Busy;
                }
                if (useJunction && !Native.RemoveEmptyDirectory(content))
                {
                    message = "Не удалось убрать пустую папку " + content;
                    return Check.JunctionFailed;
                }
            }

            Directory.CreateDirectory(root);
            Builds.WriteLibraryMarker(root);
            if (Directory.Exists(job.DepotDir) && Directory.GetFileSystemEntries(job.DepotDir).Length > 0)
            {
                message = job.DepotDir;
                return Check.Leftover;
            }

            if (useJunction)
            {
                Directory.CreateDirectory(job.DownloadDir);
                try { Native.CreateJunction(content, job.DownloadDir); }
                catch (Exception ex)
                {
                    message = ex.Message;
                    return Check.JunctionFailed;
                }
                Log.Write("Загрузка: junction " + content + " → " + job.DownloadDir);
            }

            job.ConsoleOffset = FileLength(Path.Combine(steamPath, ConsoleLog));
            job.ContentOffset = FileLength(Path.Combine(steamPath, ContentLog));
            return Check.Ok;
        }

        static long FileLength(string f)
        {
            try { return File.Exists(f) ? new FileInfo(f).Length : 0; }
            catch (IOException) { return 0; }
        }

        static readonly Regex RxStarted = new Regex(@"Downloading depot " + Catalog.DepotId + @" \((\d+) files?, ([\d.,]+) MB\)");
        static readonly Regex RxComplete = new Regex(@"Depot download complete : ""([^""]*)"" \(manifest (\d+)\)");
        static readonly Regex RxStage = new Regex(@"AppID " + Catalog.AppId + @" update started : .*stage \d+/(\d+)");

        /// <summary>New log lines from offset. If the file got shorter, Steam started a new log.</summary>
        static string ReadNew(string file, ref long offset, out bool rotated)
        {
            rotated = false;
            if (!File.Exists(file)) return "";
            using (FileStream fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (fs.Length < offset) { rotated = true; offset = 0; }
                if (fs.Length == offset) return "";
                fs.Seek(offset, SeekOrigin.Begin);
                byte[] b = new byte[fs.Length - offset];
                int n = 0;
                while (n < b.Length)
                {
                    int r = fs.Read(b, n, b.Length - n);
                    if (r <= 0) break;
                    n += r;
                }
                // read whole lines only
                int end = n;
                while (end > 0 && b[end - 1] != (byte)'\n') end--;
                offset += end;
                return Encoding.UTF8.GetString(b, 0, end);
            }
        }

        /// <summary>One tracking step (every 2-3 seconds, from a background thread).</summary>
        public static void Poll(DownloadJob job, bool checkSteam)
        {
            if (job.State == DownloadState.Completed || job.State == DownloadState.Denied || job.State == DownloadState.Interrupted)
                return;

            bool rotated;
            string fresh = ReadNew(Path.Combine(job.SteamPath, ConsoleLog), ref job.ConsoleOffset, out rotated);
            foreach (string line in fresh.Split('\n'))
            {
                Match m = RxStarted.Match(line);
                if (m.Success)
                {
                    job.State = DownloadState.Running;
                    job.Message = "Steam качает: " + m.Groups[1].Value + " файлов, " + m.Groups[2].Value + " МБ сжатыми";
                }
                m = RxComplete.Match(line);
                if (m.Success && m.Groups[1].Value.EndsWith("depot_" + Catalog.DepotId, StringComparison.OrdinalIgnoreCase))
                {
                    if (m.Groups[2].Value == job.Manifest)
                    {
                        job.State = DownloadState.Completed;
                        job.Message = "Steam сообщил: загрузка закончена";
                    }
                }
                if (line.IndexOf("Access Denied", StringComparison.OrdinalIgnoreCase) >= 0
                    || line.IndexOf("manifest request code", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (job.State != DownloadState.Completed)
                    {
                        job.State = DownloadState.Denied;
                        job.Message = "Steam эту сборку больше не отдаёт: " + line.Trim();
                    }
                }
            }

            bool rotated2;
            string content = ReadNew(Path.Combine(job.SteamPath, ContentLog), ref job.ContentOffset, out rotated2);
            foreach (string line in content.Split('\n'))
            {
                Match m = RxStage.Match(line);
                long total;
                if (m.Success && long.TryParse(m.Groups[1].Value, out total) && total > 0) job.Total = total;
            }

            if (File.Exists(job.StateFile)) job.StateFileSeen = true;
            if (Directory.Exists(job.DepotDir)) job.OnDisk = FileUtil.DirSize(job.DepotDir);
            job.UpdateIo();

            if (job.State == DownloadState.Completed || job.State == DownloadState.Denied) return;
            if (rotated || (checkSteam && !SteamEnv.SteamRunning()))
            {
                job.State = DownloadState.Interrupted;
                job.Message = "Steam закрылся посреди загрузки. Докачки у Steam нет, можно начать заново.";
            }
        }

        /// <summary>Done: depot_739631 to builds\&lt;version&gt;, write steam_appid.txt and build.ini, remove the junction.</summary>
        public static string Complete(DownloadJob job, TimeSpan retry)
        {
            GameVersion v = Catalog.Find(job.Version);
            if (v == null) throw new InvalidOperationException("Неизвестная версия " + job.Version);
            if (!Directory.Exists(job.DepotDir)) throw new IOException("Нет папки " + job.DepotDir);

            string builds = Path.Combine(job.Root, "builds");
            Directory.CreateDirectory(builds);
            string dst = job.BuildDir;
            if (Directory.Exists(dst)) FileUtil.MoveAside(dst, "конфликт");
            FileUtil.MoveDirWithRetry(job.DepotDir, dst, retry);
            Log.Write("Загрузка " + job.Version + ": " + job.DepotDir + " → " + dst);

            long size = FileUtil.DirSize(dst);
            Builds.WriteBuildFiles(dst, v, size);
            RemoveJunction(job);
            if (job.Junction) Native.RemoveEmptyDirectory(job.DownloadDir);
            return dst;
        }

        /// <summary>Removes the download junction if it is ours. Files on disk are not touched.</summary>
        public static void RemoveJunction(DownloadJob job)
        {
            if (!job.Junction) return;
            string content = job.ContentDir;
            if (!Native.IsReparsePoint(content)) return;
            string target = Native.JunctionTarget(content);
            if (target != null && !FileUtil.SamePath(target, job.DownloadDir))
            {
                Log.Write("Загрузка: junction " + content + " ведёт в " + target + ", не наш — не трогаю");
                return;
            }
            Native.DeleteJunction(content);
            Log.Write("Загрузка: junction убран");
        }

        public static string Percent(DownloadJob job)
        {
            if (job.Total <= 0) return "";
            double p = Math.Min(99.9, job.OnDisk * 100.0 / job.Total);
            return p.ToString("0.0", CultureInfo.GetCultureInfo("ru-RU")) + " %";
        }
    }
}
