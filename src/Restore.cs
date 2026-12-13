using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;

namespace PhasmoLauncher
{
    /// <summary>A backup of the main save: backups\&lt;date&gt; &lt;why&gt;.zip.</summary>
    public sealed class BackupInfo
    {
        public string Path;
        public DateTime When;
        public string Why;            // "перед 0.8.1.7"
        public SaveProgress Progress; // from SaveFile.txt inside the zip; null: not readable
    }

    /// <summary>
    /// Returning the main save from a backup (6е): the current one goes into a backup first, the zip is unpacked next to the
    /// data (same drive), checked, then two renames under restore.ini. The replaced folder is kept in replaced\, nothing is deleted.
    /// Settings (.reg) are not returned.
    /// </summary>
    public static class Restore
    {
        public const string JournalName = "restore.ini";
        const string Prefix = "Phasmophobia/";

        /// <summary>Own backups, newest first (the "переход" subfolder is not listed).</summary>
        public static List<BackupInfo> List(SaveLayout L)
        {
            List<BackupInfo> r = new List<BackupInfo>();
            if (!Directory.Exists(L.BackupsDir)) return r;
            foreach (string z in Directory.GetFiles(L.BackupsDir, "*.zip"))
            {
                BackupInfo b = new BackupInfo();
                b.Path = z;
                string name = System.IO.Path.GetFileNameWithoutExtension(z);
                DateTime t;
                if (name.Length >= 16 && DateTime.TryParseExact(name.Substring(0, 16), "yyyy-MM-dd HH-mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t))
                {
                    b.When = t;
                    b.Why = name.Substring(16).Trim();
                }
                else
                {
                    b.When = File.GetCreationTime(z);
                    b.Why = name;
                }
                b.Progress = ReadProgress(z);
                r.Add(b);
            }
            r.Sort(delegate (BackupInfo a, BackupInfo b) { int c = b.When.CompareTo(a.When); return c != 0 ? c : string.CompareOrdinal(b.Path, a.Path); });
            return r;
        }

        /// <summary>Level, prestige, money of SaveFile.txt inside a backup, without unpacking to disk.</summary>
        public static SaveProgress ReadProgress(string zip)
        {
            try
            {
                using (ZipArchive za = ZipFile(zip))
                {
                    ZipArchiveEntry e = za.GetEntry(Prefix + SaveAdapter.FileDE);
                    if (e == null) return null;
                    using (Stream s = e.Open())
                    using (MemoryStream ms = new MemoryStream())
                    {
                        s.CopyTo(ms);
                        return SaveAdapter.Progress(SaveGen.E, Es3.Decrypt(ms.ToArray()));
                    }
                }
            }
            catch (Exception) { return null; }
        }

        static ZipArchive ZipFile(string path)
        {
            return new ZipArchive(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read), ZipArchiveMode.Read, false);
        }

        /// <summary>
        /// Puts a backup in place of the main save. Only with no session, no swap and no game (Slots.Exclusive).
        /// Returns the backup made of the save that was there (null if that one was already backed up).
        /// </summary>
        public static string Run(SaveLayout L, string zip)
        {
            return Slots.Exclusive(L, delegate
            {
                Recover(L);
                if (!File.Exists(zip)) throw new IOException("Резервной копии больше нет.");
                // read before the new backup: its pruning keeps 10 copies and may delete the oldest one, this one
                byte[] zipBytes = File.ReadAllBytes(zip);
                string before = Backups.MaybeBackup(L, "перед возвратом");

                // unpack next to the data, flush, check
                string id = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                string tmp = System.IO.Path.Combine(L.DataDir, ".restore-" + id);
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                Directory.CreateDirectory(tmp);
                bool hasSave = false;
                using (ZipArchive za = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read, false))
                {
                    foreach (ZipArchiveEntry e in za.Entries)
                    {
                        if (!e.FullName.StartsWith(Prefix, StringComparison.Ordinal) || e.FullName.EndsWith("/")) continue;
                        string rel = e.FullName.Substring(Prefix.Length).Replace('/', '\\');
                        string dst = System.IO.Path.GetFullPath(System.IO.Path.Combine(tmp, rel));
                        if (!dst.StartsWith(tmp + "\\", StringComparison.OrdinalIgnoreCase)) throw new IOException("Странный путь в архиве: " + e.FullName);
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dst));
                        using (Stream s = e.Open())
                        using (MemoryStream ms = new MemoryStream())
                        {
                            s.CopyTo(ms);
                            FileUtil.WriteDurable(dst, ms.ToArray());
                        }
                        File.SetLastWriteTime(dst, e.LastWriteTime.DateTime);
                        if (rel.Equals(SaveAdapter.FileDE, StringComparison.OrdinalIgnoreCase))
                        {
                            Es3.Decrypt(File.ReadAllBytes(dst));   // throws if the file is damaged
                            hasSave = true;
                        }
                    }
                }
                if (!hasSave)
                {
                    Directory.Delete(tmp, true);
                    throw new IOException("В копии нет SaveFile.txt.");
                }

                string replaced = System.IO.Path.Combine(System.IO.Path.Combine(L.DataDir, "replaced"),
                                                         DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture));
                Ini j = new Ini();
                j.Set("restore", "stage", "swap");
                j.Set("restore", "tmp", tmp);
                j.Set("restore", "replaced", replaced);
                j.Set("restore", "from", zip);
                j.Save(System.IO.Path.Combine(L.DataDir, JournalName));
                Point("restore-journal");
                Swap(L, tmp, replaced);
                File.Delete(System.IO.Path.Combine(L.DataDir, JournalName));
                Log.Write("Основной сейв возвращён из " + System.IO.Path.GetFileName(zip) + "; прежний — в " + replaced);
                return before;
            });
        }

        static void Swap(SaveLayout L, string tmp, string replaced)
        {
            if (Directory.Exists(tmp))
            {
                if (Directory.Exists(L.LiveDir))
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(replaced));
                    FileUtil.MoveDirWithRetry(L.LiveDir, replaced, TimeSpan.FromSeconds(10));
                }
                Point("restore-replaced");
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(L.LiveDir));
                FileUtil.MoveDirWithRetry(tmp, L.LiveDir, TimeSpan.FromSeconds(10));
            }
        }

        /// <summary>
        /// After a crash: a .restore-* without the journal is removed (the save wasn't touched); with the journal the renames are
        /// finished; all in place — the journal is removed. Safe to call any time no session runs.
        /// </summary>
        public static void Recover(SaveLayout L)
        {
            string journal = System.IO.Path.Combine(L.DataDir, JournalName);
            string tmpKeep = null;
            if (File.Exists(journal))
            {
                Ini j = Ini.Load(journal);
                string tmp = j.Get("restore", "tmp"), replaced = j.Get("restore", "replaced");
                if (tmp != null && replaced != null)
                {
                    if (Directory.Exists(tmp) && Directory.Exists(L.LiveDir) && Directory.Exists(replaced))
                    {
                        // both moved? no: live is there and replaced is there, so the first rename happened and the second not yet —
                        // impossible to have all three unless live came back by itself; keep everything, only finish nothing
                        Log.Write("Возврат сейва: и живая папка, и копия, и прежняя на месте — ничего не трогаю, " + tmp);
                        tmpKeep = tmp;
                    }
                    else
                    {
                        Swap(L, tmp, replaced);
                        Log.Write("Возврат сейва из копии доделан после обрыва");
                    }
                }
                File.Delete(journal);
            }
            if (Directory.Exists(L.DataDir))
                foreach (string d in Directory.GetDirectories(L.DataDir, ".restore-*"))
                {
                    if (tmpKeep != null && FileUtil.SamePath(d, tmpKeep)) continue;
                    try { Directory.Delete(d, true); Log.Write("Недоделанный возврат сейва убран: " + d); }
                    catch (Exception ex) { Log.Write("Не удалось убрать " + d + ": " + ex.Message); }
                }
        }

        /// <summary>Test hook: throws at a named point to simulate a crash.</summary>
        public static Action<string> CrashAt;
        static void Point(string name) { if (CrashAt != null) CrashAt(name); }
    }
}
