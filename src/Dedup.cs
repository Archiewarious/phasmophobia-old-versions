using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace PhasmoLauncher
{
    /// <summary>
    /// Identical files of the launcher's builds kept once (6з): NTFS hard links between builds on the same drive.
    /// A candidate has the same relative path and size; files are compared byte by byte (different files usually differ early).
    /// The link is made under a temporary name and moved over the file with one rename, so the file never disappears.
    /// Steam's own install is never linked: Steam may write its files in place.
    /// </summary>
    public static class Dedup
    {
        public const string TmpSuffix = ".link-tmp";

        public sealed class Result
        {
            public int Linked, Shared, Failed;
            public long Saved;
        }

        /// <summary>The «Хранить одинаковые файлы один раз» checkbox, off by default.</summary>
        public static bool Enabled(Ini settings) { return settings.Get("settings", "dedup", "0") == "1"; }

        static IEnumerable<string> Files(string dir)
        {
            Stack<string> st = new Stack<string>();
            st.Push(dir);
            while (st.Count > 0)
            {
                string d = st.Pop();
                string[] files, dirs;
                try { files = Directory.GetFiles(d); dirs = Directory.GetDirectories(d); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                foreach (string f in files) yield return f;
                foreach (string s in dirs) if (!Native.IsReparsePoint(s)) st.Push(s);
            }
        }

        public static bool SameVolume(string a, string b)
        {
            return string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Byte by byte, stops at the first difference.</summary>
        public static bool SameBytes(string a, string b)
        {
            using (FileStream x = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan))
            using (FileStream y = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan))
            {
                if (x.Length != y.Length) return false;
                byte[] p = new byte[1 << 20], q = new byte[1 << 20];
                while (true)
                {
                    int n = Fill(x, p), m = Fill(y, q);
                    if (n != m) return false;
                    if (n == 0) return true;
                    for (int i = 0; i < n; i++) if (p[i] != q[i]) return false;
                }
            }
        }

        static int Fill(Stream s, byte[] buf)
        {
            int got = 0, n;
            while (got < buf.Length && (n = s.Read(buf, got, buf.Length - got)) > 0) got += n;
            return got;
        }

        /// <summary>
        /// Links files of target to identical files of the other builds (same drive only). cancel is checked between files.
        /// Leftover .link-tmp files of an interrupted pass are removed.
        /// </summary>
        public static Result Run(string target, IList<string> others, Func<bool> cancel)
        {
            Result r = new Result();
            List<string> pool = new List<string>();
            foreach (string o in others)
                if (!FileUtil.SamePath(o, target) && Directory.Exists(o) && SameVolume(o, target)) pool.Add(o);
            string root = Path.GetFullPath(target).TrimEnd('\\');
            foreach (string f in Files(root))
            {
                if (cancel != null && cancel()) break;
                if (f.EndsWith(TmpSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(f); } catch (Exception) { }
                    continue;
                }
                if (pool.Count == 0 || BuildPatch.IsOwnFile(f)) continue;   // the voice fix's originals and copies stay apart
                string rel = f.Substring(root.Length + 1);
                long size;
                try { size = new FileInfo(f).Length; }
                catch (Exception) { continue; }
                if (size == 0) continue;
                foreach (string o in pool)
                {
                    string c = Path.Combine(o, rel);
                    try
                    {
                        if (!File.Exists(c) || new FileInfo(c).Length != size) continue;
                        uint v1, v2, l1, l2;
                        ulong i1, i2;
                        if (Native.FileId(f, out v1, out i1, out l1) && Native.FileId(c, out v2, out i2, out l2) && v1 == v2 && i1 == i2)
                        {
                            r.Shared++;
                            break;
                        }
                        if (!SameBytes(f, c)) continue;
                        string tmp = f + TmpSuffix;
                        if (File.Exists(tmp)) File.Delete(tmp);
                        Native.HardLink(tmp, c);
                        try { Native.ReplaceFile(tmp, f); }
                        catch (Exception)
                        {
                            try { File.Delete(tmp); } catch (Exception) { }
                            throw;
                        }
                        r.Linked++;
                        r.Saved += size;
                        break;
                    }
                    catch (Exception ex)
                    {
                        // a file in use (a running game) or no rights: it stays a separate copy
                        if (r.Failed++ < 3) Log.Write("Одинаковые файлы: " + rel + " — " + ex.Message);
                        break;
                    }
                }
            }
            return r;
        }

        /// <summary>Bytes of files that only this build has (one name): what deleting it frees.</summary>
        public static long OwnBytes(string dir)
        {
            long own = 0;
            foreach (string f in Files(dir))
            {
                try
                {
                    uint v, links;
                    ulong i;
                    long len = new FileInfo(f).Length;
                    if (!Native.FileId(f, out v, out i, out links) || links <= 1) own += len;
                }
                catch (Exception) { }
            }
            return own;
        }

        /// <summary>
        /// One pass for every build of the list that hasn't had it ([dedup] done=1 in build.ini), then the own size of each build
        /// on that drive is written to its build.ini ([dedup] own). Only builds in the launcher's builds folders.
        /// </summary>
        public static int PassAll(List<BuildInfo> builds, Func<string, bool> skip, Func<bool> cancel, bool recount)
        {
            List<BuildInfo> mine = builds.FindAll(delegate (BuildInfo b) { return Builds.InBuildsFolder(b.Dir); });
            int passes = 0;
            Native.BackgroundMode(true);
            try
            {
                foreach (BuildInfo b in mine)
                {
                    if (cancel()) break;
                    if (skip(b.Version)) continue;
                    string ini = Path.Combine(b.Dir, "build.ini");
                    Ini i = Ini.Load(ini);
                    if (i.Get("dedup", "done") == "1") continue;
                    List<string> others = new List<string>();
                    foreach (BuildInfo o in mine) if (o != b && !skip(o.Version)) others.Add(o.Dir);
                    Result r = Run(b.Dir, others, cancel);
                    if (cancel()) break;
                    Log.Write("Одинаковые файлы " + b.Version + ": связано " + r.Linked + " (" + Fmt.Size(r.Saved) + "), уже общих " + r.Shared +
                              (r.Failed > 0 ? ", не вышло " + r.Failed : ""));
                    passes++;
                    foreach (BuildInfo o in mine)
                    {
                        if (!SameVolume(o.Dir, b.Dir)) continue;
                        string oi = Path.Combine(o.Dir, "build.ini");
                        Ini x = Ini.Load(oi);
                        x.Set("dedup", "own", OwnBytes(o.Dir).ToString(CultureInfo.InvariantCulture));
                        if (o == b) x.Set("dedup", "done", "1");
                        x.Save(oi);
                    }
                }
            }
            finally { Native.BackgroundMode(false); }
            if (recount && passes == 0 && !cancel())
                foreach (BuildInfo o in mine)
                {
                    string oi = Path.Combine(o.Dir, "build.ini");
                    Ini x = Ini.Load(oi);
                    x.Set("dedup", "own", OwnBytes(o.Dir).ToString(CultureInfo.InvariantCulture));
                    x.Save(oi);
                }
            return passes;
        }
    }
}
