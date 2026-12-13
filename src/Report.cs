using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace PhasmoLauncher
{
    /// <summary>
    /// «Отчёт об ошибке» for the last session: a short text (fits one Telegram message) and a zip in &lt;data&gt;\reports.
    /// Personal data is scrubbed from everything before it is shown. Nothing is sent anywhere.
    /// </summary>
    public static class Report
    {
        public const int MaxText = 3500;
        public const int LogTail = 15;

        public static string AppVersion
        {
            get
            {
                object[] a = typeof(Report).Assembly.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false);
                return a.Length > 0 ? ((AssemblyInformationalVersionAttribute)a[0]).InformationalVersion : "?";
            }
        }

        // ------------------------------------------------------------ scrubbing

        static readonly Regex SteamId = new Regex("7656119[0-9]{10}");
        static readonly Regex SteamAccount = new Regex("(userdata[\\\\/])[0-9]+", RegexOptions.IgnoreCase);   // Steam\userdata\<account id>
        static readonly Regex UnityId = new Regex("(UnityID:?\\s*)[^\\s,;]+", RegexOptions.IgnoreCase);
        static readonly Regex Tokens = new Regex("((?:player_id|playerId|session_token|sessionToken|access_token)[\"']?\\s*[:=]\\s*[\"']?)[^\\s,;\"']+", RegexOptions.IgnoreCase);
        static readonly Regex Ip = new Regex("\\b([1-9][0-9]{0,2})\\.([0-9]{1,3})\\.([0-9]{1,3})\\.([0-9]{1,3})\\b");

        /// <summary>Profile path, user and machine names, UnityID, player ids and tokens, Steam IDs, IP addresses. Game versions 0.x.y.z stay.</summary>
        public static string Scrub(string text, string profile, string user, string machine)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            if (!string.IsNullOrEmpty(profile))
            {
                text = ReplaceIgnoreCase(text, profile, "%USERPROFILE%");
                text = ReplaceIgnoreCase(text, profile.Replace('\\', '/'), "%USERPROFILE%");
            }
            text = UnityId.Replace(text, "$1<UnityID>");
            text = Tokens.Replace(text, "$1<скрыто>");
            text = SteamId.Replace(text, "<SteamID>");
            text = SteamAccount.Replace(text, "$1<SteamID>");
            text = Ip.Replace(text, "<IP>");
            foreach (string name in new[] { user, machine })
                if (!string.IsNullOrEmpty(name) && name.Length >= 3)
                    text = Regex.Replace(text, "(?<![\\p{L}\\p{N}])" + Regex.Escape(name) + "(?![\\p{L}\\p{N}])", name == user ? "%USERNAME%" : "%COMPUTERNAME%", RegexOptions.IgnoreCase);
            return text;
        }

        public static string Scrub(string text)
        {
            return Scrub(text, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName, Environment.MachineName);
        }

        static string ReplaceIgnoreCase(string s, string what, string with)
        {
            return Regex.Replace(s, Regex.Escape(what), with.Replace("$", "$$"), RegexOptions.IgnoreCase);
        }

        // ------------------------------------------------------------ the text

        /// <summary>"Windows 10.0.26200.7462 (25H2)": the real build (Environment.OSVersion says 6.2.9200 without an app manifest).</summary>
        static string WindowsVersion()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    object build = k == null ? null : k.GetValue("CurrentBuildNumber"), ubr = k == null ? null : k.GetValue("UBR");
                    object disp = k == null ? null : k.GetValue("DisplayVersion");
                    if (build != null)
                        return "Windows 10.0." + build + (ubr != null ? "." + ubr : "") + (disp != null ? " (" + disp + ")" : "");
                }
            }
            catch (Exception) { }
            return "Windows " + Environment.OSVersion.Version;
        }

        static string ReadShared(string path)
        {
            try
            {
                if (path == null || !File.Exists(path)) return null;
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader r = new StreamReader(fs, Encoding.UTF8, true))
                    return r.ReadToEnd();
            }
            catch (Exception) { return null; }
        }

        /// <summary>Lines of the launcher's log.txt written during the session (by their time stamps).</summary>
        public static List<string> LogSlice(string logText, DateTime from, DateTime to)
        {
            List<string> r = new List<string>();
            if (logText == null) return r;
            bool inside = false;
            foreach (string l in logText.Replace("\r\n", "\n").Split('\n'))
            {
                DateTime t;
                if (l.Length >= 19 && DateTime.TryParseExact(l.Substring(0, 19), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out t))
                    inside = t >= from.AddSeconds(-60) && t <= to.AddSeconds(60);
                if (inside && l.Length > 0) r.Add(l);
            }
            return r;
        }

        static string ResultText(SessionRecord r)
        {
            switch (r.Result)
            {
                case "ok": return "сеанс закончен, сейв возвращён";
                case "running": return "сеанс не закончен (идёт или оборвался)";
                case "prepare-failed": return "сейв не подготовлен: " + r.Error;
                case "game-failed": return "игра не запустилась или сеанс сломался: " + r.Error;
                case "restore-failed": return "сейв не вернулся: " + r.Error;
            }
            return r.Result + (r.Error != null ? ": " + r.Error : "");
        }

        /// <summary>Player.log of the session: after the return it lies in &lt;save&gt;\game.</summary>
        public static string PlayerLogPath(SaveLayout L, SessionRecord r, string name)
        {
            if (r == null || r.Version == null || r.Slot == null) return null;
            SaveSlot s = Slots.Find(L, r.Version, r.Slot);
            return s == null ? null : Path.Combine(s.GameDir, name);
        }

        static string OnOff(bool on) { return on ? "вкл" : "выкл"; }

        static string KindText(string from)
        {
            switch (from ?? "")
            {
                case SaveKinds.Mine: return "«Мой сейв» (собран из основного)";
                case SaveKinds.MinePlus: return "«Мой сейв + прогресс»";
                case SaveKinds.Progress: return "«Мой прогресс» (до 13.12)";
                case SaveKinds.Standard: case SaveKinds.NewGame: case SaveKinds.Custom: return "шаблон «" + SaveKinds.Title(from) + "»";
                case "copy": return "копия другого сейва";
                case "main": return "копия основного";
                case "empty": return "пустой";
                case "migrated": return "перенесён из 0.1";
                case "": return "вид не записан";
            }
            return from;
        }

        /// <summary>The short text (scrubbed, at most MaxText characters).</summary>
        public static string Text(SaveLayout L, SessionRecord r)
        {
            if (r == null) return "Отчёт об ошибке · лаунчер " + AppVersion + "\nСеансов ещё не было.";
            CultureInfo inv = CultureInfo.InvariantCulture;
            GameLogResult g = GameLog.Analyze(ReadShared(PlayerLogPath(L, r, "Player.log")));
            string crash;
            r.Extra.TryGetValue("crash", out crash);
            string gen;
            r.Extra.TryGetValue("gen", out gen);

            StringBuilder head = new StringBuilder();
            head.Append("Отчёт об ошибке · лаунчер ").Append(AppVersion).Append(" · ").Append(WindowsVersion()).Append('\n');
            head.Append("Версия ").Append(r.Version ?? "?");
            if (!string.IsNullOrEmpty(gen)) head.Append(" (поколение ").Append(gen).Append(')');
            head.Append(" · сейв «").Append(r.SlotName ?? r.Slot ?? "?").Append('»');
            if (r.Fit.Count > 0) head.Append(" · Fit: ").Append(string.Join("; ", r.Fit.ToArray()));
            head.Append('\n');
            // what the save was and what the game made of it: a cloud revert or a reset shows here at once
            SaveSlot rs = r.Version != null && r.Slot != null ? Slots.Find(L, r.Version, r.Slot) : null;
            string before, after;
            r.Extra.TryGetValue("before", out before);
            r.Extra.TryGetValue("after", out after);
            head.Append("Сейв: ").Append(rs == null ? "не найден" : KindText(rs.From))
                .Append(" · до игры: ").Append(before ?? "?").Append(" · после: ").Append(after ?? "?").Append('\n');
            Ini set = Ini.Load(Path.Combine(L.DataDir, "settings.ini"));
            head.Append("Галочки: статистика ").Append(OnOff(StatsSync.Enabled(L)))
                .Append(" · настройки из актуальной ").Append(OnOff(SettingsCarry.Enabled(L)))
                .Append(" · одинаковые файлы ").Append(OnOff(Dedup.Enabled(set)))
                .Append(" · возвращать облако ").Append(OnOff(set.Get("settings", "cloudBack", "0") == "1")).Append('\n');
            head.Append("Сеанс ").Append(r.Started.ToString("dd.MM HH:mm", inv));
            if (r.Ended > r.Started) head.Append('–').Append(r.Ended.ToString("HH:mm", inv));
            head.Append(" · ").Append(ResultText(r));
            if (!string.IsNullOrEmpty(crash)) head.Append(" · игра вылетела (").Append(Path.GetFileName(crash)).Append(')');
            if (r.ExitCode != int.MinValue) head.Append(" · код выхода ").Append(r.ExitCode.ToString(inv));
            head.Append('\n');
            head.Append("Видеокарта: ").Append(g.Gpu ?? "не видно в логе").Append(" · Онлайн: ");
            string online = g.OnlineText();
            head.Append(online.Length > 0 ? online : "не определено").Append('\n');
            string st;
            if (r.Extra.TryGetValue("stats", out st)) head.Append(st).Append('\n');   // not a problem by itself; a failed transfer says so

            List<string> problems = new List<string>();
            if (g.Rejected != null) problems.Add(g.Rejected);
            if (g.FromCloud) problems.Add("Игра взяла сейв из облака (RevertToCloudBackup)");
            foreach (string e in g.Errors) problems.Add(e);
            if (g.ErrorCount > 0) problems.Add("Всего строк с Exception: " + g.ErrorCount);

            List<string> tail = LogSlice(ReadShared(Log.FilePath), r.Started, r.Ended > r.Started ? r.Ended : DateTime.Now);
            if (tail.Count > LogTail) tail = tail.GetRange(tail.Count - LogTail, LogTail);

            // fit into MaxText: problems first, then as much of the log tail as fits
            StringBuilder sb = new StringBuilder(head.ToString());
            sb.Append(problems.Count > 0 ? "Проблемы:\n" : "Проблемы: в логе игры не найдено\n");
            foreach (string p in problems)
            {
                string line = "  " + p + "\n";
                if (sb.Length + line.Length > MaxText - 200) { sb.Append("  …\n"); break; }
                sb.Append(line);
            }
            sb.Append("Лаунчер: последние строки журнала этого сеанса\n");
            List<string> fit = new List<string>();
            int room = MaxText - sb.Length;
            for (int i = tail.Count - 1; i >= 0; i--)
            {
                string line = "  " + (tail[i].Length > 220 ? tail[i].Substring(0, 220) + "…" : tail[i]) + "\n";
                if (line.Length > room) break;
                fit.Insert(0, line);
                room -= line.Length;
            }
            foreach (string l in fit) sb.Append(l);
            string text = Scrub(sb.ToString().TrimEnd('\n'));
            return text.Length > MaxText ? text.Substring(0, MaxText - 1) + "…" : text;
        }

        // ------------------------------------------------------------ the archive

        /// <summary>
        /// reports\&lt;date&gt; &lt;version&gt;.zip: the text, Player.log and Player-prev.log of the session, Player.log of the crash,
        /// the launcher log of the session, slot.ini, build.ini, last-session.ini; the save only if asked. All text scrubbed.
        /// </summary>
        public static string Zip(SaveLayout L, SessionRecord r, string text, bool withSave)
        {
            string dir = Path.Combine(L.DataDir, "reports");
            Directory.CreateDirectory(dir);
            string name = DateTime.Now.ToString("yyyy-MM-dd HH-mm", CultureInfo.InvariantCulture) + " " + (r != null && r.Version != null ? r.Version : "лаунчер");
            foreach (char ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
            string zip = Path.Combine(dir, name + ".zip");
            int n = 2;
            while (File.Exists(zip)) zip = Path.Combine(dir, name + " (" + (n++) + ").zip");
            string tmp = zip + ".tmp";
            if (File.Exists(tmp)) File.Delete(tmp);
            using (FileStream fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (ZipArchive za = new ZipArchive(fs, ZipArchiveMode.Create, true))
                {
                    AddText(za, "отчёт.txt", text);
                    // the launcher's whole state: full log, its settings, unfinished journals
                    AddText(za, "лаунчер-log-полный.txt", ReadShared(Path.Combine(L.DataDir, "log.txt")));
                    AddText(za, "settings.ini", ReadShared(Path.Combine(L.DataDir, "settings.ini")));
                    AddText(za, "stats.ini", ReadShared(Path.Combine(L.DataDir, StatsSync.JournalFile)));
                    AddText(za, "restore.ini", ReadShared(Path.Combine(L.DataDir, Restore.JournalName)));
                    if (r != null)
                    {
                        AddText(za, "Player.log", ReadShared(PlayerLogPath(L, r, "Player.log")));
                        AddText(za, "Player-prev.log", ReadShared(PlayerLogPath(L, r, "Player-prev.log")));
                        // Unity's crash folder: every text file; the memory dump is left out (it can't be cleaned of personal data)
                        string crash;
                        if (r.Extra.TryGetValue("crash", out crash) && Directory.Exists(crash))
                            foreach (string f in Directory.GetFiles(crash))
                                if (!f.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase) && new FileInfo(f).Length < 32L << 20)
                                    AddText(za, "вылет/" + Path.GetFileName(f), ReadShared(f));
                        List<string> slice = LogSlice(ReadShared(Path.Combine(L.DataDir, "log.txt")), r.Started, r.Ended > r.Started ? r.Ended : DateTime.Now);
                        AddText(za, "лаунчер-log.txt", string.Join("\r\n", slice.ToArray()));
                        AddText(za, "last-session.ini", ReadShared(Path.Combine(L.DataDir, SessionRecord.FileName)));
                        SaveSlot s = r.Version != null && r.Slot != null ? Slots.Find(L, r.Version, r.Slot) : null;
                        if (s != null)
                        {
                            AddText(za, "slot.ini", ReadShared(Path.Combine(s.Dir, "slot.ini")));
                            if (withSave && Directory.Exists(s.GameDir))
                                foreach (string f in new[] { SaveAdapter.FileB, SaveAdapter.FileC, SaveAdapter.FileDE })
                                {
                                    string p = Path.Combine(s.GameDir, f);
                                    if (!File.Exists(p)) continue;
                                    ZipArchiveEntry e = za.CreateEntry("сейв/" + f, CompressionLevel.Optimal);
                                    using (FileStream src = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                                    using (Stream dst = e.Open()) src.CopyTo(dst);
                                }
                        }
                        string build;
                        if (r.Extra.TryGetValue("build", out build)) AddText(za, "build.ini", ReadShared(Path.Combine(build, "build.ini")));
                    }
                }
                fs.Flush(true);
            }
            File.Move(tmp, zip);
            Log.Write("Отчёт об ошибке: " + zip);
            return zip;
        }

        static void AddText(ZipArchive za, string name, string text)
        {
            if (text == null) return;
            ZipArchiveEntry e = za.CreateEntry(name, CompressionLevel.Optimal);
            using (Stream s = e.Open())
            {
                byte[] b = new UTF8Encoding(true).GetBytes(Scrub(text));
                byte[] bom = new UTF8Encoding(true).GetPreamble();
                s.Write(bom, 0, bom.Length);
                s.Write(b, 0, b.Length);
            }
        }
    }
}
