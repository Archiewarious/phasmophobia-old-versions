using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace PhasmoLauncher
{
    /// <summary>One kind of change to a build's files: its name for logs and journal, and the suffixes of its files.</summary>
    public sealed class PatchKind
    {
        public string Name;          // "голос", "профиль"
        public string Journal;       // voice.ini, cloud.ini (in the build folder)
        public string OrigSuffix;    // the original, set aside: .orig-voice, .orig-cloud
        public string TmpSuffix;     // the edited copy before it takes the name
        public string DelSuffix;     // the edited file while the original comes back

        public PatchKind(string name, string journal, string tag)
        {
            Name = name;
            Journal = journal;
            OrigSuffix = ".orig-" + tag;
            TmpSuffix = "." + tag + "-tmp";
            DelSuffix = "." + tag + "-del";
        }
    }

    /// <summary>
    /// Changing files of a launcher build without ever opening a source file for writing (voice fix, Kinetic cloud profile):
    /// copy → edit the copy → verify it against the original → original becomes .orig-*, the copy takes its name (two renames).
    /// «Вернуть как было»: the edited file becomes .*-del, .orig-* takes its name, .*-del is deleted. A journal in the build folder
    /// is written before the first copy; recovery finishes or undoes so that every file is wholly original or wholly edited.
    /// One lock for all kinds; only builds in &lt;root&gt;\PhasmoLauncher\builds\ (never Steam's install).
    /// Files are named relative to Phasmophobia_Data.
    /// </summary>
    public static class BuildPatch
    {
        public static readonly PatchKind[] Kinds = { VoiceFix.Kind, ProfileFix.Kind };

        /// <summary>Held while files of any build are being changed. Tests use their own name.</summary>
        public static string MutexName = SaveLayout.IsTest ? "PhasmoLauncherTest.Voice" : "PhasmoLauncher.Voice";

        /// <summary>Free bytes on the drive of a folder. Tests replace it.</summary>
        public static Func<string, long> FreeSpace = delegate (string dir) { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))).AvailableFreeSpace; };

        /// <summary>Test hook: throws at a named point to simulate a crash.</summary>
        public static Action<string> CrashAt;
        static void Point(string name) { if (CrashAt != null) CrashAt(name); }

        public static bool IsRunning() { return Locks.Busy(MutexName); }

        public static string DataDir(string buildDir) { return Path.Combine(buildDir, "Phasmophobia_Data"); }

        /// <summary>Whether a file name belongs to a change (dedup leaves them alone).</summary>
        public static bool IsOwnFile(string name)
        {
            foreach (PatchKind k in Kinds)
                if (name.EndsWith(k.OrigSuffix, StringComparison.OrdinalIgnoreCase) || name.EndsWith(k.TmpSuffix, StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(k.DelSuffix, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>
        /// Runs op under the lock, after blocked() (null: may run) and after finishing interrupted changes of this build.
        /// Throws InvalidOperationException with a message for the user when it refuses.
        /// </summary>
        public static T Exclusive<T>(string buildDir, Func<string> blocked, Func<T> op)
        {
            if (!Builds.InBuildsFolder(buildDir) || !File.Exists(Path.Combine(buildDir, "Phasmophobia.exe")))
                throw new InvalidOperationException("Это не версия из папки программы: её файлы не меняются.");
            using (Mutex m = new Mutex(false, MutexName))
            {
                if (!Locks.TryTake(m, 0)) throw new InvalidOperationException("Программа уже меняет файлы версии, подождите.");
                try
                {
                    string why = blocked != null ? blocked() : null;
                    if (why != null) throw new InvalidOperationException(why);
                    RecoverLocked(buildDir);
                    return op();
                }
                finally { m.ReleaseMutex(); }
            }
        }

        /// <summary>
        /// Edits files (call inside Exclusive): for each, copy to TmpSuffix (flushed), edit(original, copy), verify(original, copy),
        /// then the renames. Refuses before the journal if an .orig-* already lies next to a file or the drive lacks room for the copies.
        /// </summary>
        public static void Change(string buildDir, PatchKind k, List<string> files, Action<string, string> edit, Action<string, string> verify, Action<int, int> progress)
        {
            string dataDir = DataDir(buildDir);
            long need = 64L << 20;
            foreach (string f in files)
            {
                string p = Path.Combine(dataDir, f);
                if (File.Exists(p + k.OrigSuffix)) throw new InvalidOperationException("Рядом с " + f + " уже лежит " + Path.GetFileName(f) + k.OrigSuffix + " — непонятно, какой из них оригинал. Файлы не тронуты.");
                need += new FileInfo(p).Length;
            }
            long free = FreeSpace(dataDir);
            if (free < need) throw new InvalidOperationException("На диске не хватает места: нужно " + Fmt.Size(need) + ", свободно " + Fmt.Size(free) + ". Файлы не тронуты.");
            WriteJournal(buildDir, k, "fix", files);
            Point("fix-journal");
            for (int i = 0; i < files.Count; i++)
            {
                if (progress != null) progress(i, files.Count);
                string name = files[i], path = Path.Combine(dataDir, name), tmp = path + k.TmpSuffix;
                if (File.Exists(tmp)) File.Delete(tmp);
                CopyDurable(path, tmp);
                Point("fix-copy:" + name);
                edit(path, tmp);
                verify(path, tmp);
                Point("fix-verified:" + name);
                File.Move(path, path + k.OrigSuffix);
                Point("fix-orig:" + name);
                File.Move(tmp, path);
                Point("fix-done:" + name);
            }
            if (progress != null) progress(files.Count, files.Count);
            File.Delete(Path.Combine(buildDir, k.Journal));
        }

        /// <summary>Puts the originals back (call inside Exclusive, after checking they are originals).</summary>
        public static void Undo(string buildDir, PatchKind k, List<string> files, Action<int, int> progress)
        {
            string dataDir = DataDir(buildDir);
            WriteJournal(buildDir, k, "revert", files);
            Point("revert-journal");
            for (int i = 0; i < files.Count; i++)
            {
                if (progress != null) progress(i, files.Count);
                string path = Path.Combine(dataDir, files[i]);
                if (File.Exists(path + k.DelSuffix)) File.Delete(path + k.DelSuffix);
                File.Move(path, path + k.DelSuffix);
                Point("revert-del:" + files[i]);
                File.Move(path + k.OrigSuffix, path);
                Point("revert-orig:" + files[i]);
                File.Delete(path + k.DelSuffix);
            }
            if (progress != null) progress(files.Count, files.Count);
            File.Delete(Path.Combine(buildDir, k.Journal));
        }

        static void WriteJournal(string buildDir, PatchKind k, string op, List<string> files)
        {
            Ini j = new Ini();
            j.Set("patch", "op", op);
            j.Set("patch", "files", string.Join("|", files.ToArray()));
            j.Set("patch", "started", Fmt.Now());
            j.Save(Path.Combine(buildDir, k.Journal));
        }

        static void CopyDurable(string from, string to)
        {
            using (FileStream src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
            using (FileStream o = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
            {
                src.CopyTo(o, 1 << 20);
                o.Flush(true);
            }
            File.SetLastWriteTimeUtc(to, DateTime.UtcNow);
        }

        /// <summary>Writes a whole edited copy and flushes it (an edit that changes the length).</summary>
        public static void WriteCopy(string tmp, byte[] bytes)
        {
            using (FileStream o = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                o.Write(bytes, 0, bytes.Length);
                o.Flush(true);
            }
        }

        // ------------------------------------------------------------ after a crash

        static bool AnyJournal(string buildDir)
        {
            foreach (PatchKind k in Kinds) if (File.Exists(Path.Combine(buildDir, k.Journal))) return true;
            return false;
        }

        /// <summary>Before a launch: null if the build can run, or why not (its files are being changed). Finishes interrupted changes.</summary>
        public static string BeforeLaunch(string buildDir)
        {
            if (!AnyJournal(buildDir) && !IsRunning()) return null;
            using (Mutex m = new Mutex(false, MutexName))
            {
                if (!Locks.TryTake(m, 0)) return "Программа сейчас меняет файлы версии. Подождите несколько секунд.";
                try { RecoverLocked(buildDir); }
                finally { m.ReleaseMutex(); }
            }
            return null;
        }

        /// <summary>Finishes or undoes interrupted changes of a build (see RecoverLocked). Does nothing while another change runs.</summary>
        public static void Recover(string buildDir)
        {
            if (!AnyJournal(buildDir)) return;
            using (Mutex m = new Mutex(false, MutexName))
            {
                if (!Locks.TryTake(m, 0)) return;
                try { RecoverLocked(buildDir); }
                finally { m.ReleaseMutex(); }
            }
        }

        /// <summary>
        /// Fix: a file that already became .orig-* gets its verified copy back under its name (the copy was checked before the first
        /// rename); a file still in place loses its unfinished copy. Revert: a file that became .*-del gets its original back, then
        /// .*-del goes. Either way every file is whole: original or fully edited.
        /// </summary>
        static void RecoverLocked(string buildDir)
        {
            string dataDir = DataDir(buildDir);
            foreach (PatchKind k in Kinds)
            {
                string journal = Path.Combine(buildDir, k.Journal);
                if (!File.Exists(journal)) continue;
                Ini j = Ini.Load(journal);
                string op = j.Get("patch", "op", "");
                foreach (string f in (j.Get("patch", "files") ?? "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (f.Contains("..") || f.IndexOf(':') >= 0 || Path.IsPathRooted(f)) continue;
                    string path = Path.Combine(dataDir, f);
                    if (op == "fix")
                    {
                        if (!File.Exists(path) && File.Exists(path + k.OrigSuffix) && File.Exists(path + k.TmpSuffix)) File.Move(path + k.TmpSuffix, path);
                        if (File.Exists(path) && File.Exists(path + k.TmpSuffix)) File.Delete(path + k.TmpSuffix);
                    }
                    else if (op == "revert")
                    {
                        if (!File.Exists(path) && File.Exists(path + k.OrigSuffix) && File.Exists(path + k.DelSuffix)) File.Move(path + k.OrigSuffix, path);
                        if (File.Exists(path) && File.Exists(path + k.DelSuffix)) File.Delete(path + k.DelSuffix);
                    }
                }
                File.Delete(journal);
                Log.Write(k.Name + " " + Path.GetFileName(buildDir) + ": недоделанное (" + op + ") доведено после обрыва");
            }
        }
    }
}
