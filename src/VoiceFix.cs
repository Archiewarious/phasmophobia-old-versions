using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace PhasmoLauncher
{
    public enum VoiceState
    {
        None,       // no Photon Voice in this version (or not a launcher build): no row on the card
        Original,   // Kinetic's archived voice server: «Починить голос»
        Fixed,      // the launcher's voice server: «Вернуть как было»
        Unknown,    // Photon Voice, but the files are not as expected: nothing is touched
    }

    /// <summary>One value to change: the voice AppId in PhotonServerSettings or usePunAuthValues of a PunVoiceClient.</summary>
    public sealed class VoicePlace
    {
        public string File;      // name inside Phasmophobia_Data
        public long PathId;
        public long Offset;      // absolute, in the file
        public bool AppId;       // true: 36 ASCII bytes of the AppId; false: int32 usePunAuthValues
        public bool Fixed;
    }

    public sealed class VoiceInfo
    {
        public VoiceState State;
        public string Why;                                   // Unknown: what did not match
        public List<VoicePlace> Places = new List<VoicePlace>();

        /// <summary>Files with places still to change, in a stable order.</summary>
        public List<string> FilesToFix()
        {
            List<string> r = new List<string>();
            foreach (VoicePlace p in Places) if (!p.Fixed && !r.Contains(p.File)) r.Add(p.File);
            return r;
        }

        public List<string> Files()
        {
            List<string> r = new List<string>();
            foreach (VoicePlace p in Places) if (!r.Contains(p.File)) r.Add(p.File);
            return r;
        }
    }

    /// <summary>
    /// «Починить голос» (voice architecture, 15.12.2026): versions on Photon Voice connect to Kinetic's voice application,
    /// which Photon has archived; the client retries every ~1.5 s and the game freezes for ~1 s each time.
    /// The fix puts the launcher's voice AppId into PhotonServerSettings and turns usePunAuthValues off in every PunVoiceClient
    /// (the new application has no Steam authentication). The places are found by class names through the files' own tables.
    /// A source file is never opened for writing: copy → edit the copy → verify → renames, so a hard link to the original
    /// (identical files of another build) stays untouched. Journal voice.ini in the build folder; Recover finishes or undoes.
    /// </summary>
    public static class VoiceFix
    {
        /// <summary>The launcher author's Photon Voice application «phasmo-voice» (owner's decision 15.12.2026: one AppId for everyone).</summary>
        public const string OurAppId = "77cd0440-0b50-4157-a956-496f6abbdc58";
        /// <summary>Kinetic's voice AppIds that are known to be archived.</summary>
        public static readonly string[] KineticAppIds = { "ba74ed69-8973-4bc2-a3a6-f83d9d1e0f3c" };

        public const string JournalName = "voice.ini";
        public const string OrigSuffix = ".orig-voice", TmpSuffix = ".voice-tmp", DelSuffix = ".voice-del";
        public const int CacheVersion = 1;
        const string Ggm = "globalgamemanagers.assets";

        /// <summary>Held while files of any build are being changed. Tests use their own name.</summary>
        public static string MutexName = SaveLayout.IsTest ? "PhasmoLauncherTest.Voice" : "PhasmoLauncher.Voice";

        /// <summary>Free bytes on the drive of a folder. Tests replace it.</summary>
        public static Func<string, long> FreeSpace = delegate (string dir) { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))).AvailableFreeSpace; };

        /// <summary>Test hook: throws at a named point to simulate a crash.</summary>
        public static Action<string> CrashAt;
        static void Point(string name) { if (CrashAt != null) CrashAt(name); }

        public static bool IsRunning() { return Locks.Busy(MutexName); }

        /// <summary>Whether a file name belongs to the fix (dedup leaves them alone).</summary>
        public static bool IsOwnFile(string name)
        {
            return name.EndsWith(OrigSuffix, StringComparison.OrdinalIgnoreCase) || name.EndsWith(TmpSuffix, StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(DelSuffix, StringComparison.OrdinalIgnoreCase);
        }

        static string DataDir(string buildDir) { return Path.Combine(buildDir, "Phasmophobia_Data"); }

        static readonly Regex Guid = new Regex("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$");
        static readonly Regex SceneOrAssets = new Regex("^(level[0-9]+|sharedassets[0-9]+\\.assets|resources\\.assets)$", RegexOptions.IgnoreCase);

        static bool IsKinetic(string appId)
        {
            foreach (string k in KineticAppIds) if (string.Equals(k, appId, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // ------------------------------------------------------------ finding the places (only reads)

        /// <summary>
        /// Looks at the files of Phasmophobia_Data, reading only metadata and the objects found:
        /// globalgamemanagers.assets → MonoScripts of PunVoiceClient and ServerSettings → MonoBehaviours with these scripts
        /// in levelN, sharedassetsN.assets and resources.assets → the checks of the architecture (section 3).
        /// </summary>
        public static VoiceInfo Scan(string dataDir)
        {
            VoiceInfo r = new VoiceInfo();
            bool[] code = CodeHas(dataDir, "PunVoiceClient", "usePunAuthValues");
            if (!code[0]) { r.State = VoiceState.None; return r; }
            try { ScanFiles(dataDir, code[1], r); }
            catch (Exception ex)
            {
                if (!(ex is FormatException || ex is IOException || ex is UnauthorizedAccessException)) throw;
                r.Places.Clear();
                r.State = VoiceState.Unknown;
                r.Why = ex.Message;
            }
            return r;
        }

        static VoiceInfo Unknown(VoiceInfo r, string why)
        {
            r.State = VoiceState.Unknown;
            r.Why = why;
            r.Places.Clear();
            return r;
        }

        static void ScanFiles(string dataDir, bool authField, VoiceInfo r)
        {
            string ggmPath = Path.Combine(dataDir, Ggm);
            if (!File.Exists(ggmPath)) { Unknown(r, "нет " + Ggm); return; }
            UnityFile ggm = UnityFile.Open(ggmPath);
            long voiceScript = 0, settingsScript = 0;
            foreach (UnityObject o in ggm.Objects)
            {
                if (o.ClassId != UnityFile.ClassMonoScript) continue;
                string ns, cls;
                if (!MonoScriptName(ggm.Read(o), out ns, out cls)) continue;
                if (ns == "Photon.Voice.PUN" && cls == "PunVoiceClient") voiceScript = o.PathId;
                else if (ns == "Photon.Pun" && cls == "ServerSettings") settingsScript = o.PathId;
            }
            if (voiceScript == 0) { r.State = VoiceState.None; return; }
            if (settingsScript == 0) { Unknown(r, "нет скрипта Photon.Pun.ServerSettings"); return; }
            if (!authField) { Unknown(r, "в коде нет поля usePunAuthValues"); return; }

            int settingsFound = 0, voiceFound = 0;
            List<string> files = new List<string>();
            foreach (string f in Directory.GetFiles(dataDir))
                if (SceneOrAssets.IsMatch(Path.GetFileName(f))) files.Add(f);
            files.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (string f in files)
            {
                UnityFile u = UnityFile.Open(f);
                foreach (UnityObject o in u.Objects)
                {
                    if (o.ScriptIndex < 0 || o.ScriptIndex >= u.Scripts.Count) continue;
                    UnityScriptRef s = u.Scripts[o.ScriptIndex];
                    if (!string.Equals(u.ScriptFile(s), Ggm, StringComparison.OrdinalIgnoreCase)) continue;
                    if (s.PathId == settingsScript)
                    {
                        settingsFound++;
                        string why;
                        VoicePlace p = AppIdPlace(u, o, out why);
                        if (p == null) { Unknown(r, why); return; }
                        r.Places.Add(p);
                    }
                    else if (s.PathId == voiceScript)
                    {
                        voiceFound++;
                        string why;
                        VoicePlace p = AuthPlace(u, o, out why);
                        if (p == null) { Unknown(r, why); return; }
                        r.Places.Add(p);
                    }
                }
            }
            if (settingsFound != 1) { Unknown(r, "объектов ServerSettings: " + settingsFound); return; }
            if (voiceFound == 0) { Unknown(r, "в сценах нет PunVoiceClient"); return; }
            r.State = r.FilesToFix().Count == 0 ? VoiceState.Fixed : VoiceState.Original;
        }

        /// <summary>MonoScript: m_Name, m_ExecutionOrder, m_PropertiesHash, m_ClassName, m_Namespace, m_AssemblyName.</summary>
        static bool MonoScriptName(byte[] b, out string ns, out string cls)
        {
            ns = cls = null;
            try
            {
                UnityFields f = new UnityFields(b);
                f.Str(1024);
                f.Skip(4 + 16);
                cls = f.Str(1024);
                ns = f.Str(1024);
                return true;
            }
            catch (FormatException) { return false; }
        }

        /// <summary>MonoBehaviour header: m_GameObject, m_Enabled (aligned), m_Script, m_Name.</summary>
        static string BehaviourName(UnityFields f)
        {
            f.SkipPPtr();
            f.Skip(4);
            f.SkipPPtr();
            return f.Str(1024);
        }

        /// <summary>
        /// PhotonServerSettings: after the name come AppSettings strings — the Realtime GUID, then GUIDs or empty strings
        /// (Fusion, Chat, Voice; Fusion may be missing in other PUN versions), then the first other string, AppVersion.
        /// The voice AppId is the last GUID before AppVersion and must be Kinetic's or ours.
        /// </summary>
        static VoicePlace AppIdPlace(UnityFile u, UnityObject o, out string why)
        {
            why = null;
            string file = Path.GetFileName(u.FilePath);
            try
            {
                UnityFields f = new UnityFields(u.Read(o));
                string name = BehaviourName(f);
                if (name != "PhotonServerSettings") { why = file + ": ServerSettings называется «" + name + "»"; return null; }
                string realtime = f.Str(64);
                if (!Guid.IsMatch(realtime)) { why = file + ": первая строка ServerSettings не GUID"; return null; }
                string voice = null;
                int voiceAt = -1;
                string appVersion = null;
                for (int i = 0; i < 8 && appVersion == null; i++)
                {
                    string s = f.Str(256);
                    if (s.Length == 0) continue;
                    if (Guid.IsMatch(s)) { voice = s; voiceAt = f.StringStart; continue; }
                    appVersion = s;
                }
                if (appVersion == null || !Printable(appVersion)) { why = file + ": после AppId нет AppVersion"; return null; }
                if (voice == null) { why = file + ": нет голосового AppId"; return null; }
                bool ours = string.Equals(voice, OurAppId, StringComparison.OrdinalIgnoreCase);
                if (!ours && !IsKinetic(voice)) { why = file + ": голосовой AppId незнакомый"; return null; }
                VoicePlace p = new VoicePlace();
                p.File = file;
                p.PathId = o.PathId;
                p.Offset = o.Offset + voiceAt;
                p.AppId = true;
                p.Fixed = ours;
                return p;
            }
            catch (FormatException ex) { why = file + ": " + ex.Message; return null; }
        }

        static bool Printable(string s)
        {
            foreach (char c in s) if (c < ' ') return false;
            return true;
        }

        /// <summary>PunVoiceClient: the last four int32 are AutoConnectAndJoin, AutoLeaveAndDisconnect, usePunAppSettings, usePunAuthValues, each 0 or 1.</summary>
        static VoicePlace AuthPlace(UnityFile u, UnityObject o, out string why)
        {
            why = null;
            string file = Path.GetFileName(u.FilePath);
            try
            {
                byte[] b = u.Read(o);
                UnityFields f = new UnityFields(b);
                BehaviourName(f);
                if (f.Left < 16) { why = file + ": PunVoiceClient слишком короткий"; return null; }
                for (int i = 4; i >= 1; i--)
                {
                    int v = BitConverter.ToInt32(b, b.Length - 4 * i);
                    if (v != 0 && v != 1) { why = file + ": у PunVoiceClient последние поля не 0/1"; return null; }
                }
                VoicePlace p = new VoicePlace();
                p.File = file;
                p.PathId = o.PathId;
                p.Offset = o.Offset + b.Length - 4;
                p.AppId = false;
                p.Fixed = BitConverter.ToInt32(b, b.Length - 4) == 0;
                return p;
            }
            catch (FormatException ex) { why = file + ": " + ex.Message; return null; }
        }

        /// <summary>Whether the build's code knows each name: global-metadata.dat (IL2CPP) or the dlls in Managed (Mono).</summary>
        static bool[] CodeHas(string dataDir, params string[] names)
        {
            bool[] r = new bool[names.Length];
            List<string> files = new List<string>();
            string meta = Path.Combine(dataDir, "il2cpp_data\\Metadata\\global-metadata.dat");
            if (File.Exists(meta)) files.Add(meta);
            else if (Directory.Exists(Path.Combine(dataDir, "Managed"))) files.AddRange(Directory.GetFiles(Path.Combine(dataDir, "Managed"), "*.dll"));
            Encoding latin = Encoding.GetEncoding(28591);
            foreach (string f in files)
            {
                string s = latin.GetString(File.ReadAllBytes(f));
                for (int i = 0; i < names.Length; i++)
                    if (!r[i] && s.IndexOf("\0" + names[i] + "\0", StringComparison.Ordinal) >= 0) r[i] = true;
            }
            return r;
        }

        // ------------------------------------------------------------ cache in build.ini [voice]

        static string Stamp(string dataDir, IEnumerable<string> names)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string n in names)
            {
                FileInfo fi = new FileInfo(Path.Combine(dataDir, n));
                if (!fi.Exists) return null;
                if (sb.Length > 0) sb.Append(';');
                sb.Append(n).Append(':').Append(fi.Length.ToString(CultureInfo.InvariantCulture))
                  .Append(':').Append(fi.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        static List<string> StampFiles(VoiceInfo v)
        {
            List<string> r = new List<string> { Ggm };
            foreach (string f in v.Files()) if (!r.Contains(f)) r.Add(f);
            return r;
        }

        /// <summary>
        /// What the build's voice is. Answers from build.ini while the files keep their size and time; otherwise scans
        /// (a few seconds) and caches. Only the launcher's own builds (never Steam's install): None for others.
        /// </summary>
        public static VoiceInfo Detect(string buildDir)
        {
            VoiceInfo none = new VoiceInfo();
            string dataDir = DataDir(buildDir);
            if (!Builds.InBuildsFolder(buildDir) || !File.Exists(Path.Combine(dataDir, Ggm))) return none;
            string iniPath = Path.Combine(buildDir, "build.ini");
            Ini ini = Ini.Load(iniPath);
            VoiceInfo cached = FromCache(ini, dataDir);
            if (cached != null) return cached;
            VoiceInfo v = Scan(dataDir);
            Store(buildDir, v);
            Log.Write("Голос " + Path.GetFileName(buildDir) + ": " + Describe(v));
            return v;
        }

        static VoiceInfo FromCache(Ini ini, string dataDir)
        {
            if (ini.GetLong("voice", "cache", 0) != CacheVersion) return null;
            VoiceInfo v = new VoiceInfo();
            try { v.State = (VoiceState)Enum.Parse(typeof(VoiceState), ini.Get("voice", "state", "")); }
            catch (ArgumentException) { return null; }
            v.Why = ini.Get("voice", "why");
            foreach (string s in (ini.Get("voice", "places") ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] p = s.Split('|');
                if (p.Length != 5) return null;
                VoicePlace x = new VoicePlace();
                x.File = p[0];
                if (!long.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out x.PathId)) return null;
                if (!long.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out x.Offset)) return null;
                x.AppId = p[3] == "appid";
                x.Fixed = p[4] == "1";
                v.Places.Add(x);
            }
            string stamp = Stamp(dataDir, StampFiles(v));
            return stamp != null && stamp == ini.Get("voice", "stamp") ? v : null;
        }

        static void Store(string buildDir, VoiceInfo v)
        {
            if (!Builds.InBuildsFolder(buildDir)) return;
            string iniPath = Path.Combine(buildDir, "build.ini");
            Ini ini = Ini.Load(iniPath);
            ini.Set("voice", "cache", CacheVersion);
            ini.Set("voice", "tech", v.State == VoiceState.None ? "other" : "photon");
            ini.Set("voice", "state", v.State.ToString());
            ini.Set("voice", "why", v.Why ?? "");
            List<string> places = new List<string>();
            foreach (VoicePlace p in v.Places)
                places.Add(p.File + "|" + p.PathId.ToString(CultureInfo.InvariantCulture) + "|" + p.Offset.ToString(CultureInfo.InvariantCulture) +
                           "|" + (p.AppId ? "appid" : "auth") + "|" + (p.Fixed ? "1" : "0"));
            ini.Set("voice", "places", string.Join(";", places.ToArray()));
            ini.Set("voice", "stamp", Stamp(DataDir(buildDir), StampFiles(v)) ?? "");
            try { ini.Save(iniPath); }
            catch (IOException ex) { Log.Write("build.ini не записан: " + ex.Message); }
            catch (UnauthorizedAccessException ex) { Log.Write("build.ini не записан: " + ex.Message); }
        }

        public static string Describe(VoiceInfo v)
        {
            switch (v.State)
            {
                case VoiceState.None: return "не Photon Voice";
                case VoiceState.Original: return "сервер Kinetic, мест " + v.Places.Count + ", файлов " + v.FilesToFix().Count;
                case VoiceState.Fixed: return "сервер лаунчера, мест " + v.Places.Count;
                default: return "устроено иначе: " + v.Why;
            }
        }

        // ------------------------------------------------------------ changing the files

        /// <summary>
        /// Changes the version's files: each file is copied to .voice-tmp, edited, read again and compared byte by byte with
        /// the original, then the original becomes .orig-voice and the copy takes its name (two renames).
        /// blocked: why it can't run now (a game, a download…), or null. progress(done, total) counts files.
        /// Returns the state after. Throws InvalidOperationException with a message for the user when it refuses.
        /// </summary>
        public static VoiceInfo Fix(string buildDir, Func<string> blocked, Action<int, int> progress)
        {
            return Exclusive(buildDir, blocked, delegate
            {
                string dataDir = DataDir(buildDir);
                VoiceInfo v = Scan(dataDir);
                if (v.State == VoiceState.Unknown) throw new InvalidOperationException("Эта версия устроена иначе, файлы не тронуты: " + v.Why);
                if (v.State != VoiceState.Original) { Store(buildDir, v); return v; }
                List<string> files = v.FilesToFix();
                long need = 64L << 20;
                foreach (string f in files)
                {
                    string p = Path.Combine(dataDir, f);
                    if (File.Exists(p + OrigSuffix)) throw new InvalidOperationException("Рядом с " + f + " уже лежит " + f + OrigSuffix + " — непонятно, какой из них оригинал. Файлы не тронуты.");
                    need += new FileInfo(p).Length;
                }
                long free = FreeSpace(dataDir);
                if (free < need) throw new InvalidOperationException("На диске не хватает места: нужно " + Fmt.Size(need) + ", свободно " + Fmt.Size(free) + ". Файлы не тронуты.");

                Ini j = new Ini();
                j.Set("voice", "op", "fix");
                j.Set("voice", "files", string.Join(",", files.ToArray()));
                j.Set("voice", "started", Fmt.Now());
                j.Save(Path.Combine(buildDir, JournalName));
                Point("fix-journal");
                for (int i = 0; i < files.Count; i++)
                {
                    if (progress != null) progress(i, files.Count);
                    FixFile(dataDir, files[i], v.Places);
                }
                if (progress != null) progress(files.Count, files.Count);
                File.Delete(Path.Combine(buildDir, JournalName));
                VoiceInfo after = Scan(dataDir);
                Store(buildDir, after);
                Log.Write("Голос " + Path.GetFileName(buildDir) + " починен: " + string.Join(", ", files.ToArray()) + " → " + Describe(after));
                return after;
            });
        }

        static void FixFile(string dataDir, string name, List<VoicePlace> all)
        {
            string path = Path.Combine(dataDir, name), tmp = path + TmpSuffix, orig = path + OrigSuffix;
            List<VoicePlace> places = all.FindAll(delegate (VoicePlace p) { return p.File == name && !p.Fixed; });
            if (File.Exists(tmp)) File.Delete(tmp);
            CopyDurable(path, tmp);
            Point("fix-copy:" + name);
            using (FileStream fs = new FileStream(tmp, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                foreach (VoicePlace p in places)
                {
                    byte[] now = new byte[p.AppId ? 36 : 4];
                    fs.Position = p.Offset;
                    if (fs.Read(now, 0, now.Length) != now.Length || !IsOriginalValue(p, now)) throw new IOException(name + ": в копии не то значение, что ожидалось");
                    byte[] nw = p.AppId ? Encoding.ASCII.GetBytes(OurAppId) : new byte[4];
                    fs.Position = p.Offset;
                    fs.Write(nw, 0, nw.Length);
                }
                fs.Flush(true);
            }
            Verify(path, tmp, places);
            Point("fix-verified:" + name);
            File.Move(path, orig);
            Point("fix-orig:" + name);
            File.Move(tmp, path);
            Point("fix-done:" + name);
        }

        static bool IsOriginalValue(VoicePlace p, byte[] b)
        {
            if (p.AppId) return IsKinetic(Encoding.ASCII.GetString(b));
            int v = BitConverter.ToInt32(b, 0);
            return v == 1;
        }

        /// <summary>
        /// The edited copy is parsed again: each object is where it was and holds the new value; then it is compared with
        /// the original byte by byte, and only the edited bytes may differ.
        /// </summary>
        static void Verify(string original, string copy, List<VoicePlace> places)
        {
            UnityFile u = UnityFile.Open(copy);
            foreach (VoicePlace p in places)
            {
                UnityObject o = u.Objects.Find(delegate (UnityObject x) { return x.PathId == p.PathId; });
                if (o == null) throw new IOException("в копии нет объекта " + p.PathId);
                string why;
                VoicePlace again = p.AppId ? AppIdPlace(u, o, out why) : AuthPlace(u, o, out why);
                if (again == null) throw new IOException("копия не читается: " + why);
                if (again.Offset != p.Offset || !again.Fixed) throw new IOException("в копии значение не поменялось: " + Path.GetFileName(original));
            }
            using (FileStream a = new FileStream(original, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan))
            using (FileStream b = new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan))
            {
                if (a.Length != b.Length) throw new IOException("копия другого размера: " + Path.GetFileName(original));
                byte[] x = new byte[1 << 20], y = new byte[1 << 20];
                long pos = 0;
                while (true)
                {
                    int n = Fill(a, x), m = Fill(b, y);
                    if (n != m) throw new IOException("копия читается не так, как оригинал");
                    if (n == 0) break;
                    for (int i = 0; i < n; i++)
                    {
                        if (x[i] == y[i]) continue;
                        long at = pos + i;
                        bool edited = false;
                        foreach (VoicePlace p in places)
                            if (at >= p.Offset && at < p.Offset + (p.AppId ? 36 : 4)) edited = true;
                        if (!edited) throw new IOException("копия отличается от оригинала не только в правке: " + Path.GetFileName(original) + " @" + at);
                    }
                    pos += n;
                }
            }
        }

        static int Fill(Stream s, byte[] buf)
        {
            int got = 0, n;
            while (got < buf.Length && (n = s.Read(buf, got, buf.Length - got)) > 0) got += n;
            return got;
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

        /// <summary>
        /// «Вернуть как было»: for every edited file with an .orig-voice next to it, the edited one becomes .voice-del,
        /// .orig-voice takes its name, .voice-del is deleted. The originals are checked first (same size, original values).
        /// </summary>
        public static VoiceInfo Revert(string buildDir, Func<string> blocked, Action<int, int> progress)
        {
            return Exclusive(buildDir, blocked, delegate
            {
                string dataDir = DataDir(buildDir);
                VoiceInfo v = Scan(dataDir);
                List<string> files = new List<string>();
                foreach (VoicePlace p in v.Places)
                    if (p.Fixed && !files.Contains(p.File) && File.Exists(Path.Combine(dataDir, p.File) + OrigSuffix)) files.Add(p.File);
                if (files.Count == 0) throw new InvalidOperationException("Оригиналов (*" + OrigSuffix + ") рядом нет — вернуть нечего.");
                foreach (string f in files)
                {
                    string path = Path.Combine(dataDir, f), orig = path + OrigSuffix;
                    if (new FileInfo(orig).Length != new FileInfo(path).Length) throw new InvalidOperationException(f + OrigSuffix + " другого размера — не похоже на оригинал. Файлы не тронуты.");
                    // each place holds the original value there, or the same value as now (a place this version had right already);
                    // at least one must be original, or this is not the file the fix set aside
                    bool anyOriginal = false, bad = false;
                    using (FileStream fs = new FileStream(orig, FileMode.Open, FileAccess.Read, FileShare.Read))
                        foreach (VoicePlace p in v.Places)
                        {
                            if (p.File != f) continue;
                            byte[] b = new byte[p.AppId ? 36 : 4];
                            fs.Position = p.Offset;
                            if (fs.Read(b, 0, b.Length) != b.Length) bad = true;
                            else if (IsOriginalValue(p, b)) anyOriginal = true;
                            else if (p.AppId || BitConverter.ToInt32(b, 0) != 0) bad = true;
                        }
                    if (bad || !anyOriginal) throw new InvalidOperationException("В " + f + OrigSuffix + " не исходные значения — не похоже на оригинал. Файлы не тронуты.");
                }
                Ini j = new Ini();
                j.Set("voice", "op", "revert");
                j.Set("voice", "files", string.Join(",", files.ToArray()));
                j.Set("voice", "started", Fmt.Now());
                j.Save(Path.Combine(buildDir, JournalName));
                Point("revert-journal");
                for (int i = 0; i < files.Count; i++)
                {
                    if (progress != null) progress(i, files.Count);
                    string path = Path.Combine(dataDir, files[i]);
                    if (File.Exists(path + DelSuffix)) File.Delete(path + DelSuffix);
                    File.Move(path, path + DelSuffix);
                    Point("revert-del:" + files[i]);
                    File.Move(path + OrigSuffix, path);
                    Point("revert-orig:" + files[i]);
                    File.Delete(path + DelSuffix);
                }
                if (progress != null) progress(files.Count, files.Count);
                File.Delete(Path.Combine(buildDir, JournalName));
                VoiceInfo after = Scan(dataDir);
                Store(buildDir, after);
                Log.Write("Голос " + Path.GetFileName(buildDir) + " возвращён как было: " + string.Join(", ", files.ToArray()) + " → " + Describe(after));
                return after;
            });
        }

        static VoiceInfo Exclusive(string buildDir, Func<string> blocked, Func<VoiceInfo> op)
        {
            if (!Builds.InBuildsFolder(buildDir) || !File.Exists(Path.Combine(buildDir, "Phasmophobia.exe")))
                throw new InvalidOperationException("Это не версия из папки программы: её файлы не меняются.");
            using (Mutex m = new Mutex(false, MutexName))
            {
                if (!Locks.TryTake(m, 0)) throw new InvalidOperationException("Голос уже чинится, подождите.");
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

        // ------------------------------------------------------------ after a crash

        /// <summary>
        /// Before a launch: null if the build can run, or why not (the fix is running right now). Finishes an interrupted fix.
        /// </summary>
        public static string BeforeLaunch(string buildDir)
        {
            if (!File.Exists(Path.Combine(buildDir, JournalName)) && !IsRunning()) return null;
            using (Mutex m = new Mutex(false, MutexName))
            {
                if (!Locks.TryTake(m, 0)) return "Программа сейчас чинит голос в версии. Подождите несколько секунд.";
                try { RecoverLocked(buildDir); }
                finally { m.ReleaseMutex(); }
            }
            return null;
        }

        /// <summary>Finishes or undoes an interrupted fix or revert (see RecoverLocked). Does nothing while another one runs.</summary>
        public static void Recover(string buildDir)
        {
            if (!File.Exists(Path.Combine(buildDir, JournalName))) return;
            using (Mutex m = new Mutex(false, MutexName))
            {
                if (!Locks.TryTake(m, 0)) return;
                try { RecoverLocked(buildDir); }
                finally { m.ReleaseMutex(); }
            }
        }

        /// <summary>
        /// Fix: a file that already became .orig-voice gets its verified copy back under its name (the copy was checked before
        /// the first rename); a file still in place loses its unfinished copy. Revert: a file that became .voice-del gets
        /// its original back, then .voice-del goes. Either way every file is whole: original or fully edited.
        /// </summary>
        static void RecoverLocked(string buildDir)
        {
            string journal = Path.Combine(buildDir, JournalName);
            if (!File.Exists(journal)) return;
            Ini j = Ini.Load(journal);
            string op = j.Get("voice", "op", "");
            string dataDir = DataDir(buildDir);
            foreach (string f in (j.Get("voice", "files") ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (f.IndexOfAny(new[] { '\\', '/', ':' }) >= 0 || f.Contains("..")) continue;
                string path = Path.Combine(dataDir, f);
                if (op == "fix")
                {
                    if (!File.Exists(path) && File.Exists(path + OrigSuffix) && File.Exists(path + TmpSuffix)) File.Move(path + TmpSuffix, path);
                    if (File.Exists(path) && File.Exists(path + TmpSuffix)) File.Delete(path + TmpSuffix);
                }
                else if (op == "revert")
                {
                    if (!File.Exists(path) && File.Exists(path + OrigSuffix) && File.Exists(path + DelSuffix)) File.Move(path + OrigSuffix, path);
                    if (File.Exists(path) && File.Exists(path + DelSuffix)) File.Delete(path + DelSuffix);
                }
            }
            File.Delete(journal);
            Log.Write("Голос " + Path.GetFileName(buildDir) + ": недоделанное (" + op + ") доведено после обрыва");
        }
    }
}
