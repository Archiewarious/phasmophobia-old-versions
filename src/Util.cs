using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace PhasmoLauncher
{
    /// <summary>Simple ini: [section] and key=value. Written atomically.</summary>
    public sealed class Ini
    {
        readonly List<string> order = new List<string>();
        readonly Dictionary<string, Dictionary<string, string>> data =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        public static Ini Load(string path)
        {
            Ini ini = new Ini();
            if (!File.Exists(path)) return ini;
            string section = "";
            foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(";")) continue;
                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    section = line.Substring(1, line.Length - 2).Trim();
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                ini.Set(section, line.Substring(0, eq).Trim(), line.Substring(eq + 1).Trim());
            }
            return ini;
        }

        public string Get(string section, string key)
        {
            Dictionary<string, string> s;
            string v;
            if (data.TryGetValue(section, out s) && s.TryGetValue(key, out v)) return v;
            return null;
        }

        /// <summary>Keys of a section in file order (none if there is no such section).</summary>
        public List<string> Keys(string section)
        {
            Dictionary<string, string> s;
            return data.TryGetValue(section, out s) ? new List<string>(s.Keys) : new List<string>();
        }

        public string Get(string section, string key, string def)
        {
            string v = Get(section, key);
            return v ?? def;
        }

        public long GetLong(string section, string key, long def)
        {
            long r;
            string v = Get(section, key);
            if (v != null && long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out r)) return r;
            return def;
        }

        public void Set(string section, string key, string value)
        {
            Dictionary<string, string> s;
            if (!data.TryGetValue(section, out s))
            {
                s = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                data[section] = s;
                order.Add(section);
            }
            s[key] = (value ?? "").Replace("\r", " ").Replace("\n", " ");
        }

        public void Set(string section, string key, long value)
        {
            Set(section, key, value.ToString(CultureInfo.InvariantCulture));
        }

        public string Serialize()
        {
            StringBuilder sb = new StringBuilder();
            foreach (string sec in order)
            {
                if (sec.Length > 0) sb.Append('[').Append(sec).Append("]\r\n");
                foreach (KeyValuePair<string, string> kv in data[sec])
                    sb.Append(kv.Key).Append('=').Append(kv.Value).Append("\r\n");
                sb.Append("\r\n");
            }
            return sb.ToString();
        }

        public void Save(string path)
        {
            FileUtil.AtomicWrite(path, Serialize());
        }
    }

    /// <summary>Inventory of a folder to delete: files, subfolders (top-down), total size.</summary>
    public sealed class TreePlan
    {
        public string Dir;
        public List<string> Files = new List<string>();
        public List<string> Dirs = new List<string>();
        public long Bytes;
        public long OwnBytes;   // files with one name only: what deleting frees (others stay with another build, 6з)
    }

    public static class FileUtil
    {
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        /// <summary>Writes a whole file: temp file, flush to disk, replace.</summary>
        public static void AtomicWrite(string path, string text)
        {
            AtomicWrite(path, Utf8.GetBytes(text));
        }

        public static void AtomicWrite(string path, byte[] bytes)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = path + ".tmp";
            using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
            if (File.Exists(path))
            {
                try { File.Replace(tmp, path, null); return; }
                catch (IOException) { }
                catch (PlatformNotSupportedException) { }
                File.Delete(path);
            }
            File.Move(tmp, path);
        }

        /// <summary>Moves a folder or file aside as "name [конфликт yyyy-MM-dd HH-mm-ss]".</summary>
        public static string MoveAside(string path, string reason)
        {
            string stamp = DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
            string baseName = path.TrimEnd('\\') + " [" + reason + " " + stamp + "]";
            string target = baseName;
            int n = 2;
            while (Directory.Exists(target) || File.Exists(target))
                target = baseName + " (" + (n++) + ")";
            if (Directory.Exists(path)) Directory.Move(path, target);
            else File.Move(path, target);
            Log.Write("Отложено: " + path + " → " + target);
            return target;
        }

        /// <summary>Writes a new file and flushes it to disk (before the rename that makes it visible).</summary>
        public static void WriteDurable(string path, byte[] bytes)
        {
            using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
        }

        /// <summary>
        /// Copies a tree for a new save: skips Player*.log and links, flushes each file to disk,
        /// keeps modification times. The target becomes visible later, with one rename.
        /// </summary>
        public static void CopyTreeDurable(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string f in Directory.GetFiles(from))
            {
                string name = Path.GetFileName(f);
                if (IsPlayerLog(name)) continue;
                string dst = Path.Combine(to, name);
                using (FileStream src = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (FileStream o = new FileStream(dst, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
                {
                    src.CopyTo(o);
                    o.Flush(true);
                }
                File.SetLastWriteTimeUtc(dst, File.GetLastWriteTimeUtc(f));
            }
            foreach (string d in Directory.GetDirectories(from))
            {
                if (Native.IsReparsePoint(d)) continue;
                CopyTreeDurable(d, Path.Combine(to, Path.GetFileName(d)));
            }
        }

        /// <summary>
        /// Inventory of a folder before deletion. Does not follow reparse points (junctions, symlinks):
        /// if it finds one, returns the reason and the folder must not be deleted. null: all fine.
        /// </summary>
        public static string PlanTree(string dir, out TreePlan plan)
        {
            plan = new TreePlan();
            plan.Dir = dir;
            if (!Directory.Exists(dir)) return "папки нет";
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return "это ссылка, а не папка";
            Stack<string> todo = new Stack<string>();
            todo.Push(dir);
            while (todo.Count > 0)
            {
                string d = todo.Pop();
                foreach (FileSystemInfo e in new DirectoryInfo(d).EnumerateFileSystemInfos())
                {
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) return "внутри ссылка " + e.FullName;
                    if ((e.Attributes & FileAttributes.Directory) != 0)
                    {
                        plan.Dirs.Add(e.FullName);
                        todo.Push(e.FullName);
                    }
                    else
                    {
                        plan.Files.Add(e.FullName);
                        long len = ((FileInfo)e).Length;
                        plan.Bytes += len;
                        uint vol, links;
                        ulong idx;
                        if (!Native.FileId(e.FullName, out vol, out idx, out links) || links <= 1) plan.OwnBytes += len;
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// Deletes by inventory, permanently (not to the Recycle Bin): files, then folders bottom-up, then the folder itself.
        /// Files listed in last go at the very end. progress gets the number of bytes deleted.
        /// </summary>
        public static void DeleteTree(TreePlan plan, Action<long> progress, params string[] last)
        {
            long done = 0;
            List<string> tail = new List<string>();
            foreach (string f in plan.Files)
            {
                bool later = false;
                foreach (string l in last) if (SamePath(f, l)) later = true;
                if (later) { tail.Add(f); continue; }
                done += DeleteFile(f);
                if (progress != null) progress(done);
            }
            foreach (string f in tail)
            {
                done += DeleteFile(f);
                if (progress != null) progress(done);
            }
            for (int i = plan.Dirs.Count - 1; i >= 0; i--)
                if (Directory.Exists(plan.Dirs[i])) Directory.Delete(plan.Dirs[i], false);   // not recursive: empty only
            Directory.Delete(plan.Dir, false);
        }

        static long DeleteFile(string f)
        {
            FileInfo fi = new FileInfo(f);
            if (!fi.Exists) return 0;
            long n = fi.Length;
            if ((fi.Attributes & FileAttributes.ReadOnly) != 0) fi.Attributes &= ~FileAttributes.ReadOnly;
            fi.Delete();
            return n;
        }

        public static bool IsPlayerLog(string fileName)
        {
            return fileName.StartsWith("Player", StringComparison.OrdinalIgnoreCase)
                && fileName.EndsWith(".log", StringComparison.OrdinalIgnoreCase);
        }

        public static long DirSize(string dir)
        {
            long total = 0;
            try
            {
                foreach (FileInfo f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    try { total += f.Length; } catch (IOException) { }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return total;
        }

        /// <summary>Retries a folder rename until timeout (Steam may still hold files).</summary>
        public static void MoveDirWithRetry(string from, string to, TimeSpan timeout)
        {
            DateTime until = DateTime.UtcNow + timeout;
            while (true)
            {
                try { Directory.Move(from, to); return; }
                catch (IOException)
                {
                    if (DateTime.UtcNow > until) throw;
                }
                catch (UnauthorizedAccessException)
                {
                    if (DateTime.UtcNow > until) throw;
                }
                Thread.Sleep(1000);
            }
        }

        public static bool SamePath(string a, string b)
        {
            if (a == null || b == null) return false;
            try
            {
                return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static bool SameVolume(string a, string b)
        {
            try
            {
                return string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }

    /// <summary>Named mutexes. An abandoned mutex counts as taken.</summary>
    public static class Locks
    {
        public static bool TryTake(Mutex m, int ms)
        {
            try { return m.WaitOne(ms); }
            catch (AbandonedMutexException) { return true; }
        }

        /// <summary>Whether someone else holds the mutex. Does not keep it.</summary>
        public static bool Busy(string name)
        {
            using (Mutex m = new Mutex(false, name))
            {
                if (!TryTake(m, 0)) return true;
                m.ReleaseMutex();
                return false;
            }
        }
    }

    /// <summary>Program log: log.txt in the data folder.</summary>
    public static class Log
    {
        public static string FilePath;   // null: don't write
        public static string Role = "окно";
        static readonly object sync = new object();

        /// <summary>Writes to &lt;data folder&gt;\log.txt. The window, session, shim and cloud restore all log here.</summary>
        public static void Open(string dataDir)
        {
            FilePath = Path.Combine(dataDir, "log.txt");
        }

        public static void Write(string msg)
        {
            if (FilePath == null) return;
            lock (sync)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    FileInfo fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > 1024 * 1024)
                    {
                        string old = Path.Combine(fi.DirectoryName, "log.old.txt");
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(FilePath, old);
                    }
                    File.AppendAllText(FilePath,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " [" + Role + "] " + msg + "\r\n",
                        Encoding.UTF8);
                }
                catch { }
            }
        }
    }

    public static class Fmt
    {
        public static string Size(long bytes)
        {
            CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
            if (bytes < 0) return "?";
            if (bytes >= 1024L * 1024 * 1024) return (bytes / (1024.0 * 1024 * 1024)).ToString("0.0", ru) + " ГБ";
            if (bytes >= 1024L * 1024) return (bytes / (1024.0 * 1024)).ToString("0.0", ru) + " МБ";
            if (bytes >= 1024) return (bytes / 1024.0).ToString("0", ru) + " КБ";
            return bytes + " Б";
        }

        /// <summary>Command-line argument quoted by Windows rules.</summary>
        public static string QuoteArg(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return a;
            StringBuilder sb = new StringBuilder("\"");
            int bs = 0;
            foreach (char c in a)
            {
                if (c == '\\') { bs++; continue; }
                if (c == '"') { sb.Append('\\', bs * 2 + 1); sb.Append('"'); bs = 0; continue; }
                sb.Append('\\', bs); bs = 0;
                sb.Append(c);
            }
            sb.Append('\\', bs * 2);
            sb.Append('"');
            return sb.ToString();
        }

        public static string JoinArgs(IList<string> args, int start)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = start; i < args.Count; i++)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(QuoteArg(args[i]));
            }
            return sb.ToString();
        }

        public static string Now()
        {
            return DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }
    }
}
