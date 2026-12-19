using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace PhasmoLauncher
{
    /// <summary>
    /// Where the save, game settings and launcher data live. Everything is passed in,
    /// so tests run on a copy and a test key and can't touch the original.
    /// </summary>
    public sealed class SaveLayout
    {
        public string LiveDir;          // ...\LocalLow\Kinetic Games\Phasmophobia
        public string DataDir;          // ...\LocalLow\PhasmoLauncher (same drive as LiveDir)
        public RegistryKey RegHive;     // Registry.CurrentUser
        public string RegParent;        // SOFTWARE\Kinetic Games
        public string RegName;          // Phasmophobia
        public int BackupsKeep = 10;
        /// <summary>Session lock: while it is held a game is running and saves must not change. Tests use their own.</summary>
        public string LockName = Session.MutexName;
        /// <summary>Whether the game is running. null: check for a real Phasmophobia.exe process (tests pass their own).</summary>
        public Func<bool> GameCheck;

        public string ParkedDir { get { return Path.Combine(DataDir, "parked"); } }
        public string SavesDir { get { return Path.Combine(DataDir, "saves"); } }
        public string BackupsDir { get { return Path.Combine(DataDir, "backups"); } }
        public string MigrationBackupsDir { get { return Path.Combine(BackupsDir, "переход"); } }
        public string JournalPath { get { return Path.Combine(DataDir, "journal.ini"); } }
        /// <summary>Unfinished registry key move (copy, compare, delete the source).</summary>
        public string RegMovePath { get { return Path.Combine(DataDir, "regmove.ini"); } }
        /// <summary>Unfinished migration of a version from the old layout.</summary>
        public string MigratePath { get { return Path.Combine(DataDir, "migrate.ini"); } }
        /// <summary>A version's saves folder: version.ini and one folder per save.</summary>
        public string VersionDir(string version) { return Path.Combine(SavesDir, version); }
        public string VersionIniPath(string version) { return Path.Combine(VersionDir(version), Slots.VersionIniName); }
        public string SlotDir(string version, string id) { return Path.Combine(VersionDir(version), id); }

        public string RegParked { get { return RegName + " [PhasmoLauncher parked]"; } }
        /// <summary>A version's key in the old layout (before multiple saves). Now only read by the migration and removed by "delete version".</summary>
        public string RegVersion(string version) { return RegName + " [PhasmoLauncher " + version + "]"; }

        public string RegFullName
        {
            get { return RegHive.Name + "\\" + RegParent + "\\" + RegName; }
        }

        public bool IsGameRunning() { return GameCheck != null ? GameCheck() : SaveSwap.GameRunning(); }

        /// <summary>Environment variable for end-to-end session tests: the save comes from &lt;folder&gt;\L, data from &lt;folder&gt;\D, the key is a test key.</summary>
        public const string TestRootVariable = "PHASMOLAUNCHER_TEST_ROOT";
        public static bool IsTest { get { return Environment.GetEnvironmentVariable(TestRootVariable) != null; } }

        /// <summary>Real paths on this PC.</summary>
        public static SaveLayout Real()
        {
            SaveLayout l = new SaveLayout();
            string test = Environment.GetEnvironmentVariable(TestRootVariable);
            if (!string.IsNullOrEmpty(test))
            {
                l.LiveDir = Path.Combine(test, "L");
                l.DataDir = Path.Combine(test, "D");
                l.RegHive = Registry.CurrentUser;
                l.RegParent = "Software\\PhasmoLauncherTest\\session\\Kinetic Games";
                l.RegName = "Phasmophobia";
                return l;
            }
            string ll = Native.LocalLowPath();
            l.LiveDir = Path.Combine(ll, "Kinetic Games\\Phasmophobia");
            l.DataDir = Path.Combine(ll, "PhasmoLauncher");
            l.RegHive = Registry.CurrentUser;
            l.RegParent = "SOFTWARE\\Kinetic Games";
            l.RegName = "Phasmophobia";
            return l;
        }

        /// <summary>Whether the version has at least one save.</summary>
        public bool HasVersionSave(string version)
        {
            return Slots.List(this, version).Count > 0;
        }
    }

    /// <summary>What is swapped in now: version, save (folder) and phase start, loading, playing.</summary>
    public sealed class JournalInfo
    {
        public string Version, Slot, Phase;
    }

    public static class Journal
    {
        public static JournalInfo Read(SaveLayout l)
        {
            if (!File.Exists(l.JournalPath)) return null;
            Ini i = Ini.Load(l.JournalPath);
            JournalInfo j = new JournalInfo();
            j.Version = i.Get("session", "version", "");
            j.Slot = i.Get("session", "slot");
            j.Phase = i.Get("session", "phase");
            return j;
        }

        public static bool Exists(SaveLayout l) { return File.Exists(l.JournalPath); }

        public static void Write(SaveLayout l, string version, string slot, string phase)
        {
            Ini ini = new Ini();
            ini.Set("session", "version", version);
            ini.Set("session", "slot", slot);
            ini.Set("session", "phase", phase);
            ini.Set("session", "time", Fmt.Now());
            ini.Set("session", "pid", Process.GetCurrentProcess().Id);
            ini.Save(l.JournalPath);
        }

        public static void Delete(SaveLayout l)
        {
            if (File.Exists(l.JournalPath)) File.Delete(l.JournalPath);
        }
    }

    /// <summary>
    /// Swaps the save for the duration of a game: folders are renamed, the main settings key
    /// is moved to [parked] by copy and compare, the save's settings are loaded from its registry.txt and written back
    /// after the game. Save files are not copied. Nothing of ours is lost; conflicts are moved aside.
    /// RegRenameKey is not used: renaming an existing key has crashed Windows (BSOD 0x3B in nt!CmRenameKey).
    /// </summary>
    public sealed class SaveSwap
    {
        readonly SaveLayout L;

        /// <summary>For tests: called after each step; throwing here simulates a crash at that point.</summary>
        public Action<string> Step;

        public SaveSwap(SaveLayout layout) { L = layout; }

        void Point(string name)
        {
            if (Step != null) Step(name);
        }

        // "-partial" points: the copy key exists but is still empty (incomplete copy).
        // "-copy" points: the copy is complete and verified, the source key is not deleted yet.
        public static readonly string[] SwapPoints = { "journal", "backup", "parked", "live",
            "reg-parked-partial", "reg-parked-copy", "reg-parked", "loading", "load-partial", "loaded", "playing" };
        public static readonly string[] ReturnPoints = { "ret-live", "ret-parked", "ret-dump-tmp", "ret-dump", "ret-reg-live",
            "ret-reg-parked-partial", "ret-reg-parked-copy", "ret-reg-parked", "ret-flushed", "ret-played" };

        /// <summary>
        /// Before an old version: journal, backup of the main save, 2 folder renames, main key to [parked],
        /// save settings from registry.txt into the live key. Only then may the game start.
        /// </summary>
        public void SwapIn(string version, string slotId)
        {
            Slots.CheckVersion(version);
            if (Journal.Exists(L) || Directory.Exists(L.ParkedDir) || File.Exists(L.RegMovePath))
                throw new InvalidOperationException("Сейв уже подменён. Сначала нужно восстановление.");
            SaveSlot slot = Slots.Find(L, version, slotId);
            if (slot == null) throw new IOException("Сейв «" + slotId + "» версии " + version + " не найден.");
            // damaged settings file: stop here, nothing has been touched yet
            RegData settings = slot.HasSettings ? RegFile.Load(slot.RegPath) : null;
            Directory.CreateDirectory(L.DataDir);

            Journal.Write(L, version, slot.Id, "start");
            Log.Write("Сеанс " + version + ", сейв «" + slot.Name + "»: журнал записан");
            Point("journal");

            Backups.MaybeBackup(L, "перед " + version);
            Point("backup");

            // folders
            if (Directory.Exists(L.LiveDir)) Move(L.LiveDir, L.ParkedDir);
            else Directory.CreateDirectory(L.ParkedDir);
            Point("parked");
            if (Directory.Exists(slot.GameDir)) Move(slot.GameDir, L.LiveDir);
            else Directory.CreateDirectory(L.LiveDir);
            Point("live");

            // registry
            using (RegistryKey parent = L.RegHive.CreateSubKey(L.RegParent))
            {
                if (KeyExists(parent, L.RegName)) TransferKey(parent, L.RegName, L.RegParked, "reg-parked");
                else parent.CreateSubKey(L.RegParked).Close();
                parent.Flush();
                Point("reg-parked");
                if (KeyExists(parent, L.RegName))
                    throw new IOException("Ключ настроек игры на месте, хотя должен был уйти в [parked]. Сеанс остановлен.");

                // sound, mouse, microphone, screen from the main key (now [parked]) over the save's own settings (6д)
                if (SettingsCarry.Enabled(L))
                {
                    RegData main = null;
                    using (RegistryKey pk = parent.OpenSubKey(L.RegParked))
                        if (pk != null) main = RegFile.Read(pk);
                    int carried;
                    RegData merged = SettingsCarry.Merge(settings, main, SettingsCarry.LanguageFor(version), out carried);
                    if (carried > 0)
                    {
                        settings = merged;
                        Log.Write("Сеанс " + version + ": из актуальной взято настроек: " + carried);
                    }
                }

                Journal.Write(L, version, slot.Id, "loading");
                Point("loading");
                if (settings != null)
                {
                    using (RegistryKey dst = parent.CreateSubKey(L.RegName))
                    {
                        RegFile.Apply(settings, dst, delegate { Point("load-partial"); });
                        dst.Flush();
                        if (!RegFile.Same(RegFile.Read(dst), settings))
                            throw new IOException("Настройки сейва записались в реестр не так, как в его файле.");
                    }
                }
                parent.Flush();
                Point("loaded");
            }
            Journal.Write(L, version, slot.Id, "playing");
            Point("playing");
            Log.Write("Сеанс " + version + ": сейв «" + slot.Name + "» и его настройки на месте игры");
        }

        /// <summary>
        /// Return and recovery are the same code. Safe to call any number of times.
        /// Call only while Phasmophobia.exe is not running. Returns what was done (or null).
        /// Main rule: the live key is deleted only when the main settings are in [parked]
        /// and its contents are already in the save's registry.txt (in loading the file is the source; in playing it was just written and verified).
        /// </summary>
        public string Recover()
        {
            List<string> done = new List<string>();
            string settled = SettlePendingTransfer();
            if (settled != null) done.Add(settled);

            JournalInfo j = Journal.Read(L);
            bool parkedDir = Directory.Exists(L.ParkedDir);
            bool parkedKey;
            using (RegistryKey p = L.RegHive.OpenSubKey(L.RegParent))
                parkedKey = p != null && KeyExists(p, L.RegParked);

            if (j == null && !parkedDir && !parkedKey)
            {
                if (done.Count == 0) return null;
                Log.Write("Восстановление: " + settled);
                return settled;
            }

            string version = j != null && j.Version.Length > 0 ? j.Version : "неизвестная";
            string slotId = j != null ? j.Slot : null;
            // journal from an older launcher (no phase) or a lost journal: treat as after a game, so progress is kept
            string phase = j != null && !string.IsNullOrEmpty(j.Phase) ? j.Phase : "playing";
            string slotDir = null;

            // folders
            if (parkedDir)
            {
                if (Directory.Exists(L.LiveDir))
                {
                    slotDir = Slots.EnsureForReturn(L, version, slotId);
                    string game = Path.Combine(slotDir, "game");
                    if (Directory.Exists(game)) FileUtil.MoveAside(game, "конфликт");
                    Move(L.LiveDir, game);
                    done.Add("сейв версии " + version + " вернулся в свою папку");
                    Point("ret-live");
                }
                Move(L.ParkedDir, L.LiveDir);
                done.Add("основной сейв вернулся на место");
                Point("ret-parked");
            }

            // registry
            if (parkedKey)
            {
                using (RegistryKey parent = L.RegHive.OpenSubKey(L.RegParent, true))
                {
                    if (KeyExists(parent, L.RegName))
                    {
                        if (phase == "loading")
                        {
                            parent.DeleteSubKeyTree(L.RegName);
                            parent.Flush();
                            done.Add("недогруженные настройки сейва убраны, его файл цел");
                        }
                        else if (phase == "start")
                        {
                            // should not happen: the key went to [parked] before the loading phase. Don't delete it, move it aside.
                            TransferKey(parent, L.RegName, L.RegName + " [PhasmoLauncher конфликт " +
                                DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture) + "]", "ret-reg-aside");
                            done.Add("непонятные настройки отложены с пометкой «конфликт»");
                        }
                        else
                        {
                            if (slotDir == null) slotDir = Slots.EnsureForReturn(L, version, slotId);
                            using (RegistryKey live = parent.OpenSubKey(L.RegName))
                                RegFile.Save(live, Path.Combine(slotDir, RegFile.FileName), delegate { Point("ret-dump-tmp"); });
                            Point("ret-dump");
                            parent.DeleteSubKeyTree(L.RegName);
                            parent.Flush();
                            done.Add("настройки версии " + version + " записаны в её сейв");
                        }
                        Point("ret-reg-live");
                    }
                    TransferKey(parent, L.RegParked, L.RegName, "ret-reg-parked");
                    done.Add("основные настройки вернулись");
                    Point("ret-reg-parked");
                    parent.Flush();
                    Point("ret-flushed");
                }
            }

            if (slotDir == null && !string.IsNullOrEmpty(slotId))
            {
                try { slotDir = L.SlotDir(version, slotId); } catch (ArgumentException) { }
            }
            if (slotDir != null)
            {
                string tmp = Path.Combine(slotDir, RegFile.FileName + ".tmp");
                if (File.Exists(tmp)) File.Delete(tmp);   // the dump was interrupted before the replace; the file is already rewritten or not needed
                if (phase == "playing") Slots.MarkPlayed(L, version, Path.GetFileName(slotDir));
            }
            Point("ret-played");

            Journal.Delete(L);
            string summary = done.Count == 0 ? "всё было на месте, журнал удалён" : string.Join(", ", done.ToArray());
            Log.Write("Восстановление (" + version + "): " + summary);
            return summary;
        }

        /// <summary>
        /// Moves a registry key within parent without RegRenameKey.
        /// Order: regmove.ini "copying", copy, flush and compare, "copied",
        /// delete the source, flush, delete regmove.ini. SettlePendingTransfer finishes a move interrupted at any step.
        /// </summary>
        void TransferKey(RegistryKey parent, string from, string to, string point)
        {
            if (KeyExists(parent, to))
                throw new IOException("Раздел реестра «" + to + "» уже есть, перенос «" + from + "» остановлен.");
            WriteTransfer(from, to, "copying");
            using (RegistryKey src = parent.OpenSubKey(from))
            using (RegistryKey dst = parent.CreateSubKey(to))
            {
                if (src == null) throw new IOException("Раздел реестра «" + from + "» не найден.");
                Point(point + "-partial");
                RegUtil.CopyTree(src, dst);
                dst.Flush();
                if (RegUtil.Export(src, "X") != RegUtil.Export(dst, "X"))
                    throw new IOException("Копия раздела реестра «" + from + "» не совпала с оригиналом.");
            }
            WriteTransfer(from, to, "copied");
            Point(point + "-copy");
            parent.DeleteSubKeyTree(from);
            parent.Flush();
            File.Delete(L.RegMovePath);
        }

        void WriteTransfer(string from, string to, string phase)
        {
            Ini ini = new Ini();
            ini.Set("transfer", "from", from);
            ini.Set("transfer", "to", to);
            ini.Set("transfer", "phase", phase);
            ini.Set("transfer", "time", Fmt.Now());
            ini.Save(L.RegMovePath);
        }

        /// <summary>
        /// Finishes a key move interrupted by a crash. Incomplete copy: it is deleted, the source is intact.
        /// Complete and verified copy: the source is deleted. Safe to call any number of times.
        /// </summary>
        string SettlePendingTransfer()
        {
            if (!File.Exists(L.RegMovePath)) return null;
            Ini ini = Ini.Load(L.RegMovePath);
            string from = ini.Get("transfer", "from", "");
            string to = ini.Get("transfer", "to", "");
            bool copied = ini.Get("transfer", "phase", "") == "copied";
            string result = null;
            using (RegistryKey parent = L.RegHive.OpenSubKey(L.RegParent, true))
            {
                if (parent != null && from.Length > 0 && to.Length > 0)
                {
                    if (copied)
                    {
                        if (KeyExists(parent, from)) parent.DeleteSubKeyTree(from);
                        result = "перенос раздела реестра «" + from + "» в «" + to + "» доведён";
                    }
                    else
                    {
                        if (KeyExists(parent, to)) parent.DeleteSubKeyTree(to);
                        result = "недоделанная копия раздела реестра «" + to + "» убрана, «" + from + "» цел";
                    }
                    parent.Flush();
                }
            }
            File.Delete(L.RegMovePath);
            Log.Write("Реестр: " + (result ?? "пустая запись о переносе удалена"));
            return result;
        }

        // Renames a save folder. If a file is busy for a moment (antivirus, Steam), retries for up to 10 seconds.
        static void Move(string from, string to)
        {
            FileUtil.MoveDirWithRetry(from, to, TimeSpan.FromSeconds(10));
        }

        /// <summary>What is left of the swap (null: nothing). Empty after a clean return.</summary>
        public string Leftover()
        {
            List<string> r = new List<string>();
            if (Journal.Exists(L)) r.Add("журнал сеанса");
            if (Directory.Exists(L.ParkedDir)) r.Add("отложенная папка сейва");
            if (File.Exists(L.RegMovePath)) r.Add("незаконченный перенос ключа реестра");
            using (RegistryKey p = L.RegHive.OpenSubKey(L.RegParent))
                if (p != null && KeyExists(p, L.RegParked)) r.Add("отложенные настройки в реестре");
            return r.Count == 0 ? null : string.Join(", ", r.ToArray());
        }

        internal static bool KeyExists(RegistryKey parent, string name)
        {
            using (RegistryKey k = parent.OpenSubKey(name)) return k != null;
        }

        /// <summary>
        /// Tests: only a game started from this folder (the stub next to the test exe) counts, so the owner's real game doesn't break them.
        /// Set by the test program; the launcher started by the tests gets it from PHASMOLAUNCHER_TEST_ROOT.
        /// </summary>
        public static string OnlyUnder = SaveLayout.IsTest ? AppDomain.CurrentDomain.BaseDirectory : null;

        public static bool GameRunning()
        {
            Process[] ps = GameProcesses();
            bool any = ps.Length > 0;
            foreach (Process p in ps) p.Dispose();
            return any;
        }

        /// <summary>Running Phasmophobia processes; the caller disposes them.</summary>
        public static Process[] GameProcesses()
        {
            List<Process> r = new List<Process>();
            foreach (Process p in Process.GetProcessesByName("Phasmophobia"))
            {
                if (OnlyUnder == null || StartedUnder(p, OnlyUnder)) r.Add(p);
                else p.Dispose();
            }
            return r.ToArray();
        }

        static bool StartedUnder(Process p, string folder)
        {
            try { return p.MainModule.FileName.StartsWith(folder, StringComparison.OrdinalIgnoreCase); }
            catch (Exception) { return false; }   // no access: not ours
        }
    }

    public static class RegUtil
    {
        /// <summary>Exact copy: type and bytes of every value as they are.</summary>
        public static void CopyTree(RegistryKey src, RegistryKey dst)
        {
            foreach (string name in src.GetValueNames())
            {
                int type;
                byte[] data = Native.RegGetRaw(src, name, out type);
                Native.RegSetRaw(dst, name, type, data);
            }
            foreach (string sub in src.GetSubKeyNames())
            {
                using (RegistryKey s = src.OpenSubKey(sub))
                using (RegistryKey d = dst.CreateSubKey(sub))
                    CopyTree(s, d);
            }
        }

        /// <summary>Exports a key in .reg format (Windows Registry Editor Version 5.00).</summary>
        public static string Export(RegistryKey key, string fullName)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("Windows Registry Editor Version 5.00\r\n\r\n");
            ExportKey(key, fullName, sb);
            return sb.ToString();
        }

        static void ExportKey(RegistryKey key, string fullName, StringBuilder sb)
        {
            sb.Append('[').Append(fullName).Append("]\r\n");
            foreach (string name in key.GetValueNames())
            {
                int type;
                byte[] raw;
                try { raw = Native.RegGetRaw(key, name, out type); }
                catch (IOException) { continue; }
                sb.Append(name.Length == 0 ? "@" : "\"" + Esc(name) + "\"").Append('=');
                string s;
                if (type == 4 && raw.Length == 4)                       // REG_DWORD
                    sb.Append("dword:").Append(BitConverter.ToUInt32(raw, 0).ToString("x8"));
                else if (type == 1 && PlainString(raw, out s))           // REG_SZ
                    sb.Append('"').Append(Esc(s)).Append('"');
                else if (type == 3)                                      // REG_BINARY
                    sb.Append("hex:").Append(Hex(raw));
                else                                                     // everything else, including Unity's 8-byte REG_DWORD
                    sb.Append("hex(").Append(type.ToString("x")).Append("):").Append(Hex(raw));
                sb.Append("\r\n");
            }
            sb.Append("\r\n");
            foreach (string sub in key.GetSubKeyNames())
            {
                using (RegistryKey s = key.OpenSubKey(sub))
                    if (s != null) ExportKey(s, fullName + "\\" + sub, sb);
            }
        }

        /// <summary>A REG_SZ that regedit writes in quotes: UTF-16 with one trailing NUL and no line breaks.</summary>
        static bool PlainString(byte[] raw, out string s)
        {
            s = null;
            if (raw.Length < 2 || raw.Length % 2 != 0) return false;
            string t = Encoding.Unicode.GetString(raw);
            if (t[t.Length - 1] != '\0') return false;
            t = t.Substring(0, t.Length - 1);
            if (t.IndexOf('\0') >= 0 || t.IndexOf('\n') >= 0 || t.IndexOf('\r') >= 0) return false;
            s = t;
            return true;
        }

        static string Esc(string s) { return s.Replace("\\", "\\\\").Replace("\"", "\\\""); }

        static string Hex(byte[] b)
        {
            StringBuilder sb = new StringBuilder(b.Length * 3);
            for (int i = 0; i < b.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(b[i].ToString("x2"));
            }
            return sb.ToString();
        }
    }

    /// <summary>Back up only if SaveFile.txt or SaveFile.es3 changed since the last backup.</summary>
    public static class Backups
    {
        static readonly string[] Watched = { "SaveFile.txt", "SaveFile.es3" };

        public static string Signature(string liveDir)
        {
            using (SHA1 sha = SHA1.Create())
            {
                MemoryStream ms = new MemoryStream();
                foreach (string name in Watched)
                {
                    string f = Path.Combine(liveDir, name);
                    byte[] tag = Encoding.UTF8.GetBytes(name + (File.Exists(f) ? ":1:" : ":0:"));
                    ms.Write(tag, 0, tag.Length);
                    if (File.Exists(f))
                    {
                        byte[] b = File.ReadAllBytes(f);
                        ms.Write(b, 0, b.Length);
                    }
                }
                return BitConverter.ToString(sha.ComputeHash(ms.ToArray())).Replace("-", "");
            }
        }

        /// <summary>Makes a backup if the save changed. Returns the zip path or null.</summary>
        public static string MaybeBackup(SaveLayout l, string why)
        {
            if (!Directory.Exists(l.LiveDir)) return null;
            string sig = Signature(l.LiveDir);
            string stateFile = Path.Combine(l.BackupsDir, "last.ini");
            Ini state = Ini.Load(stateFile);
            if (state.Get("backup", "signature") == sig)
            {
                Log.Write("Бэкап не нужен: сейв не менялся с " + state.Get("backup", "file", "?"));
                return null;
            }

            Directory.CreateDirectory(l.BackupsDir);
            string stamp = DateTime.Now.ToString("yyyy-MM-dd HH-mm", CultureInfo.InvariantCulture);
            string name = stamp + " " + why;
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            string zip = Path.Combine(l.BackupsDir, name + ".zip");
            int n = 2;
            while (File.Exists(zip)) zip = Path.Combine(l.BackupsDir, name + " (" + (n++) + ").zip");

            string tmp = zip + ".tmp";
            if (File.Exists(tmp)) File.Delete(tmp);
            using (FileStream fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
            {
                using (ZipArchive za = new ZipArchive(fs, ZipArchiveMode.Create, true))
                {
                    AddDir(za, l.LiveDir, "Phasmophobia/");
                    using (RegistryKey k = l.RegHive.OpenSubKey(l.RegParent + "\\" + l.RegName))
                    {
                        if (k != null)
                        {
                            ZipArchiveEntry e = za.CreateEntry("settings.reg");
                            using (Stream s = e.Open())
                            {
                                byte[] reg = Encoding.Unicode.GetPreamble();
                                s.Write(reg, 0, reg.Length);
                                byte[] body = Encoding.Unicode.GetBytes(RegUtil.Export(k, l.RegFullName));
                                s.Write(body, 0, body.Length);
                            }
                        }
                    }
                }
                fs.Flush(true);
            }
            File.Move(tmp, zip);

            state.Set("backup", "signature", sig);
            state.Set("backup", "file", Path.GetFileName(zip));
            state.Save(stateFile);
            Log.Write("Бэкап: " + zip);
            Prune(l);
            return zip;
        }

        internal static void AddDir(ZipArchive za, string dir, string prefix)
        {
            foreach (string f in Directory.GetFiles(dir))
            {
                string name = Path.GetFileName(f);
                if (FileUtil.IsPlayerLog(name)) continue;
                ZipArchiveEntry e = za.CreateEntry(prefix + name, CompressionLevel.Optimal);
                e.LastWriteTime = File.GetLastWriteTime(f);
                using (FileStream src = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (Stream dst = e.Open())
                    src.CopyTo(dst);
            }
            foreach (string d in Directory.GetDirectories(dir))
            {
                if (Native.IsReparsePoint(d)) continue;
                AddDir(za, d, prefix + Path.GetFileName(d) + "/");
            }
        }

        /// <summary>Keeps the last BackupsKeep backups (only our own zips in the backups folder).</summary>
        static void Prune(SaveLayout l)
        {
            List<FileInfo> zips = new List<FileInfo>(new DirectoryInfo(l.BackupsDir).GetFiles("*.zip"));
            zips.Sort(delegate (FileInfo a, FileInfo b) { return b.CreationTimeUtc.CompareTo(a.CreationTimeUtc); });
            for (int i = l.BackupsKeep; i < zips.Count; i++)
            {
                try
                {
                    zips[i].Delete();
                    Log.Write("Старый бэкап удалён (храним " + l.BackupsKeep + "): " + zips[i].Name);
                }
                catch (IOException) { }
            }
        }
    }
}
