using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace PhasmoLauncher
{
    /// <summary>One registry value as is: subkey, name, type, bytes.</summary>
    public sealed class RegValueRaw
    {
        public string Key;      // subkey relative to the game key, "" for the key itself
        public string Name;
        public int Type;
        public byte[] Data;
    }

    /// <summary>Key contents: subkeys (empty ones too) and values.</summary>
    public sealed class RegData
    {
        public readonly List<string> Keys = new List<string>();
        public readonly List<RegValueRaw> Values = new List<RegValueRaw>();
    }

    /// <summary>
    /// registry.txt holds the game settings inside a save: every value of the key as is, type and bytes,
    /// including Unity's 8-byte REG_DWORD. Not .reg: double-clicking a .reg would write it over the live game settings.
    /// The last line is the value count and a SHA-1 of everything above, so a truncated or damaged file is not loaded.
    /// </summary>
    public static class RegFile
    {
        public const string Header = "PhasmoLauncher registry 1";
        public const string FileName = "registry.txt";
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        public static RegData Read(RegistryKey key)
        {
            RegData d = new RegData();
            ReadKey(key, "", d);
            return d;
        }

        static void ReadKey(RegistryKey key, string path, RegData d)
        {
            d.Keys.Add(path);
            foreach (string name in key.GetValueNames())
            {
                RegValueRaw v = new RegValueRaw();
                v.Key = path;
                v.Name = name;
                v.Data = Native.RegGetRaw(key, name, out v.Type);
                d.Values.Add(v);
            }
            foreach (string sub in key.GetSubKeyNames())
            {
                using (RegistryKey s = key.OpenSubKey(sub))
                    if (s != null) ReadKey(s, path.Length == 0 ? sub : path + "\\" + sub, d);
            }
        }

        /// <summary>File text. Independent of registry order: subkeys and names are sorted.</summary>
        public static string Format(RegData d)
        {
            string body = Body(d);
            return body + "end\t" + d.Values.Count.ToString(CultureInfo.InvariantCulture) + "\t" + Sha(body) + "\n";
        }

        /// <summary>Whether two value sets match (name, type, bytes, subkeys).</summary>
        public static bool Same(RegData a, RegData b) { return Body(a) == Body(b); }

        static string Body(RegData d)
        {
            List<string> keys = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            keys.Add("");
            seen.Add("");
            foreach (string k in d.Keys) if (seen.Add(k)) keys.Add(k);
            foreach (RegValueRaw v in d.Values) if (seen.Add(v.Key)) keys.Add(v.Key);
            keys.Sort(StringComparer.OrdinalIgnoreCase);

            Dictionary<string, List<RegValueRaw>> byKey = new Dictionary<string, List<RegValueRaw>>(StringComparer.OrdinalIgnoreCase);
            foreach (RegValueRaw v in d.Values)
            {
                List<RegValueRaw> l;
                if (!byKey.TryGetValue(v.Key, out l)) { l = new List<RegValueRaw>(); byKey[v.Key] = l; }
                l.Add(v);
            }
            StringBuilder sb = new StringBuilder();
            sb.Append(Header).Append('\n');
            foreach (string k in keys)
            {
                sb.Append("key\t").Append(Esc(k)).Append('\n');
                List<RegValueRaw> l;
                if (!byKey.TryGetValue(k, out l)) continue;
                l.Sort(delegate (RegValueRaw x, RegValueRaw y) { return StringComparer.OrdinalIgnoreCase.Compare(x.Name, y.Name); });
                foreach (RegValueRaw v in l)
                    sb.Append("v\t").Append(v.Type.ToString(CultureInfo.InvariantCulture)).Append('\t')
                      .Append(Esc(v.Name)).Append('\t').Append(Hex(v.Data)).Append('\n');
            }
            return sb.ToString();
        }

        static InvalidDataException Bad(string why) { return new InvalidDataException("файл настроек повреждён: " + why); }

        public static RegData Parse(string text)
        {
            if (string.IsNullOrEmpty(text)) throw Bad("пустой");
            string[] lines = text.Split('\n');
            int n = lines.Length;
            if (n < 4 || lines[n - 1].Length != 0) throw Bad("обрезан");
            string end = lines[n - 2];
            string[] ep = end.Split('\t');
            if (ep.Length != 3 || ep[0] != "end") throw Bad("нет последней строки, файл обрезан");
            string body = text.Substring(0, text.Length - end.Length - 1);
            if (Sha(body) != ep[2]) throw Bad("хеш не сходится");
            if (lines[0] != Header) throw Bad("неизвестный формат");
            RegData d = new RegData();
            string cur = null;
            for (int i = 1; i < n - 2; i++)
            {
                string[] p = lines[i].Split('\t');
                if (p.Length == 2 && p[0] == "key")
                {
                    cur = Unesc(p[1]);
                    d.Keys.Add(cur);
                }
                else if (p.Length == 4 && p[0] == "v" && cur != null)
                {
                    RegValueRaw v = new RegValueRaw();
                    v.Key = cur;
                    if (!int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out v.Type)) throw Bad("строка " + (i + 1));
                    v.Name = Unesc(p[2]);
                    v.Data = Unhex(p[3]);
                    d.Values.Add(v);
                }
                else throw Bad("строка " + (i + 1));
            }
            int count;
            if (!int.TryParse(ep[1], NumberStyles.None, CultureInfo.InvariantCulture, out count) || count != d.Values.Count)
                throw Bad("не то число значений");
            return d;
        }

        public static RegData Load(string path)
        {
            try { return Parse(File.ReadAllText(path, Utf8)); }
            catch (InvalidDataException ex) { throw new InvalidDataException(ex.Message + " (" + path + ")"); }
        }

        /// <summary>Writes the values into the empty key dst. half is called midway, as a crash point for tests.</summary>
        public static void Apply(RegData d, RegistryKey dst, Action half)
        {
            foreach (string k in d.Keys)
                if (k.Length > 0) dst.CreateSubKey(k).Close();
            int i = 0;
            foreach (RegValueRaw v in d.Values)
            {
                if (half != null && i == d.Values.Count / 2) half();
                if (v.Key.Length == 0) Native.RegSetRaw(dst, v.Name, v.Type, v.Data);
                else using (RegistryKey s = dst.CreateSubKey(v.Key)) Native.RegSetRaw(s, v.Name, v.Type, v.Data);
                i++;
            }
        }

        /// <summary>
        /// Dumps a key to a file: path.tmp flushed to disk, read back and compared with the key, then path is replaced
        /// with one rename. beforeReplace is a crash point for tests.
        /// </summary>
        public static void Save(RegistryKey key, string path, Action beforeReplace)
        {
            Write(Read(key), path, beforeReplace);
            if (!Same(Load(path), Read(key))) throw new IOException("Файл " + path + " не совпал с настройками в реестре.");
        }

        /// <summary>Writes a value set to a file (via .tmp, with a compare).</summary>
        public static void Write(RegData d, string path, Action beforeReplace)
        {
            string tmp = path + ".tmp";
            FileUtil.WriteDurable(tmp, Utf8.GetBytes(Format(d)));
            if (!Same(Load(tmp), d)) throw new IOException("Файл " + tmp + " записался не так.");
            if (beforeReplace != null) beforeReplace();
            if (File.Exists(path)) Native.ReplaceFile(tmp, path);
            else File.Move(tmp, path);
        }

        static string Sha(string s)
        {
            using (SHA1 sha = SHA1.Create())
                return BitConverter.ToString(sha.ComputeHash(Utf8.GetBytes(s))).Replace("-", "").ToLowerInvariant();
        }

        static string Esc(string s)
        {
            StringBuilder sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (c == '\\') sb.Append("\\\\");
                else if (c == '\t') sb.Append("\\t");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else sb.Append(c);
            }
            return sb.ToString();
        }

        static string Unesc(string s)
        {
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c != '\\') { sb.Append(c); continue; }
                if (++i >= s.Length) throw Bad("экранирование");
                switch (s[i])
                {
                    case '\\': sb.Append('\\'); break;
                    case 't': sb.Append('\t'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    default: throw Bad("экранирование");
                }
            }
            return sb.ToString();
        }

        static string Hex(byte[] b)
        {
            StringBuilder sb = new StringBuilder(b.Length * 2);
            foreach (byte x in b) sb.Append(x.ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        static byte[] Unhex(string s)
        {
            if (s.Length % 2 != 0) throw Bad("байты");
            byte[] b = new byte[s.Length / 2];
            for (int i = 0; i < b.Length; i++)
            {
                int hi = HexDigit(s[i * 2]), lo = HexDigit(s[i * 2 + 1]);
                if (hi < 0 || lo < 0) throw Bad("байты");
                b[i] = (byte)(hi * 16 + lo);
            }
            return b;
        }

        static int HexDigit(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            return -1;
        }
    }

    /// <summary>
    /// One save of a version: folder saves\&lt;version&gt;\&lt;id&gt; with game\, registry.txt and slot.ini.
    /// id is the folder name "yyyy-MM-dd HH-mm Сейв 1": creation time and name (the full name is in slot.ini).
    /// </summary>
    public sealed class SaveSlot
    {
        public string Version, Id, Dir;
        public string Name, From, Source, Created, Played;   // From: empty | main | copy | migrated | restored; dates "yyyy-MM-dd HH:mm"

        public string GameDir { get { return Path.Combine(Dir, "game"); } }
        /// <summary>«Мой сейв»: built from the main save before every launch; can't be deleted, renamed or copied.</summary>
        public bool IsMine { get { return From == SaveKinds.Mine; } }
        public string RegPath { get { return Path.Combine(Dir, RegFile.FileName); } }
        public string IniPath { get { return Path.Combine(Dir, "slot.ini"); } }
        public bool HasSettings { get { return File.Exists(RegPath); } }

        /// <summary>"играли dd.MM.yyyy, HH:mm", "копия от ...", "новый, пустой", "новый, копия основного от ...".</summary>
        public string When
        {
            get
            {
                if (IsMine) return "оригинал, из основного перед каждым запуском";
                if (!string.IsNullOrEmpty(Played)) return "играли " + Show(Played);
                switch (From)
                {
                    case "copy": return "копия от " + Show(Created);
                    case "main": return "новый, копия основного от " + Show(Created);
                    case "empty": return "новый, пустой";
                    case "migrated": return "перенесён " + Show(Created);
                    case "restored": return "восстановлен " + Show(Created);
                    case SaveKinds.Progress: return "новый, из актуальной версии";
                    case SaveKinds.Standard: return "новый, 666";
                    case SaveKinds.NewGame: return "новый, с нуля";
                    case SaveKinds.Custom: return "новый, свои цифры";
                    case SaveKinds.MinePlus: return "из «" + (string.IsNullOrEmpty(Source) ? "Мой сейв" : Source) + "» от " + Show(Created);
                }
                return "создан " + Show(Created);
            }
        }

        public static string Stamp(DateTime t) { return t.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture); }

        public static string Show(string stamp)
        {
            DateTime t;
            if (DateTime.TryParseExact(stamp ?? "", "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t))
                return t.ToString("dd.MM.yyyy, HH:mm", CultureInfo.InvariantCulture);
            return stamp ?? "?";
        }
    }

    /// <summary>
    /// A version's saves. Each save is one folder; a new one appears in the list with a single rename
    /// ".new-&lt;id&gt;" to "&lt;id&gt;". All changes go through Exclusive: no session, no swap, no running game.
    /// </summary>
    public static class Slots
    {
        public const string VersionIniName = "version.ini";
        public const int NameMax = 40;

        /// <summary>For tests: crash points.</summary>
        public static Action<string> Step;

        /// <summary>Clock for the date in folder names; tests pass their own.</summary>
        public static Func<DateTime> Clock = delegate { return DateTime.Now; };

        /// <summary>Recycle Bin: true means the folder is gone. Tests pass their own so the Windows Recycle Bin is untouched.</summary>
        public static Func<string, bool> Recycle = Native.RecycleDir;

        static void Point(string p) { if (Step != null) Step(p); }

        public static void CheckVersion(string version)
        {
            if (string.IsNullOrEmpty(version) || version.Trim('.', ' ').Length == 0 || version.StartsWith(".")
                || version.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Странное имя версии: «" + version + "»");
        }

        static void CheckId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.StartsWith(".") || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Странное имя сейва: «" + id + "»");
        }

        /// <summary>saves\&lt;version&gt; already uses the saves-folder layout (has version.ini or a folder with slot.ini).</summary>
        public static bool IsNewFormat(string vdir)
        {
            if (!Directory.Exists(vdir)) return false;
            if (File.Exists(Path.Combine(vdir, VersionIniName))) return true;
            foreach (string d in Directory.GetDirectories(vdir))
                if (!Path.GetFileName(d).StartsWith(".") && File.Exists(Path.Combine(d, "slot.ini"))) return true;
            return false;
        }

        public static List<SaveSlot> List(SaveLayout L, string version)
        {
            List<SaveSlot> r = new List<SaveSlot>();
            string vdir = L.VersionDir(version);
            if (!Directory.Exists(vdir)) return r;
            foreach (string d in Directory.GetDirectories(vdir))
            {
                string id = Path.GetFileName(d);
                if (id.StartsWith(".") || !File.Exists(Path.Combine(d, "slot.ini"))) continue;
                r.Add(Load(version, d));
            }
            // «Мой сейв» first, the rest by id (the creation time)
            r.Sort(delegate (SaveSlot a, SaveSlot b) { return a.IsMine != b.IsMine ? (a.IsMine ? -1 : 1) : string.CompareOrdinal(a.Id, b.Id); });
            return r;
        }

        static SaveSlot Load(string version, string dir)
        {
            Ini i = Ini.Load(Path.Combine(dir, "slot.ini"));
            SaveSlot s = new SaveSlot();
            s.Version = version;
            s.Id = Path.GetFileName(dir);
            s.Dir = dir;
            s.Name = i.Get("slot", "name", s.Id);
            s.From = i.Get("slot", "from", "");
            s.Source = i.Get("slot", "source", "");
            s.Created = i.Get("slot", "created", "");
            s.Played = i.Get("slot", "played", "");
            return s;
        }

        public static SaveSlot Find(SaveLayout L, string version, string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (SaveSlot s in List(L, version)) if (s.Id == id) return s;
            return null;
        }

        /// <summary>The version's selected save (version.ini); no entry: the first one. null: no saves.</summary>
        public static string CurrentId(SaveLayout L, string version)
        {
            List<SaveSlot> all = List(L, version);
            if (all.Count == 0) return null;
            Ini vi = Ini.Load(L.VersionIniPath(version));
            string id = vi.Get("version", "current", "");
            foreach (SaveSlot s in all) if (s.Id == id) return id;
            // crash in the middle of renaming the selected save: the folder still has the old name
            string prev = vi.Get("version", "previous", "");
            foreach (SaveSlot s in all) if (s.Id == prev) return prev;
            return all[0].Id;
        }

        public static SaveSlot Current(SaveLayout L, string version)
        {
            return Find(L, version, CurrentId(L, version));
        }

        // ------------------------------------------------------------ locking

        /// <summary>Runs a change to saves only with no session (we hold its lock), no swap and no running game.</summary>
        public static T Exclusive<T>(SaveLayout L, Func<T> op)
        {
            using (Mutex m = new Mutex(false, L.LockName))
            {
                if (!Locks.TryTake(m, 0)) throw new InvalidOperationException("Идёт игра: сейвы можно менять после неё.");
                try
                {
                    if (L.IsGameRunning()) throw new InvalidOperationException("Phasmophobia запущена: сейвы можно менять после выхода из игры.");
                    string left = new SaveSwap(L).Leftover();
                    if (left != null) throw new InvalidOperationException("Сейв сейчас подменён (" + left + "). Откройте программу заново, она всё вернёт.");
                    return op();
                }
                finally { m.ReleaseMutex(); }
            }
        }

        // ------------------------------------------------------------ names

        /// <summary>User-entered name: no control characters, trimmed, at most 40 chars. Empty: null.</summary>
        public static string CleanName(string name)
        {
            if (name == null) return null;
            StringBuilder sb = new StringBuilder();
            foreach (char c in name) sb.Append(char.IsControl(c) ? ' ' : c);
            string s = sb.ToString().Trim();
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            s = Cut(s, NameMax);
            return s.Length == 0 ? null : s;
        }

        /// <summary>At most max chars, without splitting a UTF-16 surrogate pair (emoji).</summary>
        static string Cut(string s, int max)
        {
            if (s.Length <= max) return s;
            int n = max;
            if (char.IsHighSurrogate(s[n - 1])) n--;
            return s.Substring(0, n).TrimEnd();
        }

        /// <summary>A name this version doesn't have yet: "X", "X (2)", "X (3)"...</summary>
        public static string UniqueName(List<SaveSlot> all, string name, string exceptId)
        {
            string n = name;
            int k = 2;
            while (true)
            {
                bool taken = false;
                foreach (SaveSlot s in all)
                    if (s.Id != exceptId && string.Equals(s.Name, n, StringComparison.OrdinalIgnoreCase)) taken = true;
                if (!taken) return n;
                string suffix = " (" + (k++) + ")";
                n = Cut(name, NameMax - suffix.Length) + suffix;
            }
        }

        /// <summary>"Сейв N": one more than the largest N among names "Сейв k".</summary>
        public static string NextName(List<SaveSlot> all)
        {
            int max = 0;
            foreach (SaveSlot s in all)
            {
                int n;
                if (s.Name.StartsWith("Сейв ") && int.TryParse(s.Name.Substring(5), NumberStyles.None, CultureInfo.InvariantCulture, out n) && n > max) max = n;
            }
            return "Сейв " + (max + 1);
        }

        // ------------------------------------------------------------ creation

        /// <summary>Folder-safe name: characters not allowed by Windows, and trailing dots/spaces, become "_".</summary>
        public static string FolderName(string name)
        {
            char[] bad = Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder(name);
            for (int i = 0; i < sb.Length; i++) if (Array.IndexOf(bad, sb[i]) >= 0) sb[i] = '_';
            for (int i = sb.Length - 1; i >= 0 && (sb[i] == '.' || sb[i] == ' '); i--) sb[i] = '_';
            return sb.ToString();
        }

        /// <summary>Save folder "yyyy-MM-dd HH-mm Сейв 1"; if taken, " (2)", " (3)"... The save's own folder (exceptId) doesn't count as taken.</summary>
        static string NewId(string vdir, DateTime created, string name, string exceptId)
        {
            string b = created.ToString("yyyy-MM-dd HH-mm", CultureInfo.InvariantCulture) + " " + FolderName(name);
            string id = b;
            int n = 2;
            while (!string.Equals(id, exceptId, StringComparison.OrdinalIgnoreCase)
                   && (Directory.Exists(Path.Combine(vdir, id)) || Directory.Exists(Path.Combine(vdir, ".new-" + id))))
                id = b + " (" + (n++) + ")";
            return id;
        }

        /// <summary>Save creation time: from slot.ini, else from the start of the folder name, else now.</summary>
        static DateTime CreatedOf(SaveSlot s)
        {
            DateTime t;
            if (DateTime.TryParseExact(s.Created ?? "", "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) return t;
            if (s.Id.Length >= 16 && DateTime.TryParseExact(s.Id.Substring(0, 16), "yyyy-MM-dd HH-mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) return t;
            return Clock();
        }

        /// <summary>
        /// Builds a save in saves\&lt;version&gt;\.new-&lt;id&gt; and moves it into place with one rename.
        /// No locking here: callers are Create* (under Exclusive) and recovery (under the session lock).
        /// </summary>
        internal static SaveSlot Build(SaveLayout L, string version, string name, string from, string source,
                                       string gameFrom, RegData settings, bool select)
        {
            return Build(L, version, name, from, source, gameFrom, settings, select, null);
        }

        /// <summary>prepare gets the new save's game folder before the final rename (fills or fits the save file).</summary>
        internal static SaveSlot Build(SaveLayout L, string version, string name, string from, string source,
                                       string gameFrom, RegData settings, bool select, Action<string> prepare)
        {
            CheckVersion(version);
            string vdir = L.VersionDir(version);
            if (Directory.Exists(vdir) && !IsNewFormat(vdir) && Directory.GetFileSystemEntries(vdir).Length > 0)
                throw new IOException("Папка " + vdir + " ещё в старом виде: сначала переход на несколько сейвов.");
            Directory.CreateDirectory(vdir);
            DateTime now = Clock();
            string id = NewId(vdir, now, name, null);
            string tmp = Path.Combine(vdir, ".new-" + id);
            Directory.CreateDirectory(tmp);
            string game = Path.Combine(tmp, "game");
            if (gameFrom != null && Directory.Exists(gameFrom)) FileUtil.CopyTreeDurable(gameFrom, game);
            else Directory.CreateDirectory(game);
            if (settings != null) RegFile.Write(settings, Path.Combine(tmp, RegFile.FileName), null);
            if (prepare != null)
            {
                try { prepare(game); }
                catch (Exception)
                {
                    try { Directory.Delete(tmp, true); } catch (Exception) { }   // otherwise the next start cleans it
                    throw;
                }
            }
            Ini si = new Ini();
            si.Set("slot", "name", name);
            si.Set("slot", "from", from);
            if (!string.IsNullOrEmpty(source)) si.Set("slot", "source", source);
            si.Set("slot", "created", SaveSlot.Stamp(now));
            si.Set("slot", "played", "");
            si.Save(Path.Combine(tmp, "slot.ini"));
            Point("new-built");
            string dir = Path.Combine(vdir, id);
            FileUtil.MoveDirWithRetry(tmp, dir, TimeSpan.FromSeconds(10));
            Point("new-moved");
            if (select || !File.Exists(L.VersionIniPath(version))) SetCurrent(L, version, id);
            Log.Write("Сейв «" + name + "» версии " + version + " создан (" + from + (string.IsNullOrEmpty(source) ? "" : " «" + source + "»") + "), папка " + id);
            return Load(version, dir);
        }

        static void SetCurrent(SaveLayout L, string version, string id)
        {
            Ini v = new Ini();
            v.Set("version", "current", id);
            v.Save(L.VersionIniPath(version));
        }

        public static SaveSlot CreateEmpty(SaveLayout L, string version, string name, bool select)
        {
            return Exclusive(L, delegate
            {
                List<SaveSlot> all = List(L, version);
                return Build(L, version, UniqueName(all, CleanName(name) ?? NextName(all), null), "empty", null, null, null, select);
            });
        }

        /// <summary>Copy of the main save: live folder files except Player*.log and all values of the live key (read-only).</summary>
        public static SaveSlot CreateFromMain(SaveLayout L, string version, string name, bool select)
        {
            return Exclusive(L, delegate
            {
                List<SaveSlot> all = List(L, version);
                RegData settings = null;
                using (RegistryKey k = L.RegHive.OpenSubKey(L.RegParent + "\\" + L.RegName))
                    if (k != null) settings = RegFile.Read(k);
                return Build(L, version, UniqueName(all, CleanName(name) ?? NextName(all), null), "main", null, L.LiveDir, settings, select);
            });
        }

        /// <summary>
        /// A save of one of the kinds: «Мой сейв» (one per version) or a template «666», «0 (бомж)», «Свой» (numbers), in the version's own format.
        /// «Мой сейв» and the D and E templates start from a copy of the main save (files; settings for «Мой сейв»), read-only;
        /// B and C templates from nothing. The file is filled and fitted while the folder is still .new-&lt;id&gt;: the save appears ready or not at all.
        /// </summary>
        public static SaveSlot CreateKind(SaveLayout L, GameVersion v, string kind, string buildDir, bool select)
        {
            return CreateKind(L, v, kind, buildDir, select, null);
        }

        public static SaveSlot CreateKind(SaveLayout L, GameVersion v, string kind, string buildDir, bool select, SaveProgress numbers)
        {
            return CreateKind(L, v, kind, buildDir, select, numbers, null);
        }

        /// <summary>name: the user's name for a template save; null or blank: the kind's title. «Мой сейв» keeps its own.</summary>
        public static SaveSlot CreateKind(SaveLayout L, GameVersion v, string kind, string buildDir, bool select, SaveProgress numbers, string name)
        {
            return Exclusive(L, delegate
            {
                BuildFacts f = SaveAdapter.Detect(buildDir);
                if (f == null || f.Gen == SaveGen.Unknown) throw new IOException("Не удалось определить формат сейва версии " + v.Name + ".");
                string mainText = kind == SaveKinds.Mine ? MainSave.Text(L) : MainSave.TextOrNull(L);
                OldProgress old = f.Gen == SaveGen.E ? null : MainSave.Old(mainText);
                if (kind == SaveKinds.Mine)
                {
                    SaveSlot have = FindMine(L, v.Name);
                    if (have != null) { if (select) SetCurrent(L, v.Name, have.Id); return have; }
                    if (!SaveKinds.MineAvailable(f.Gen, mainText))
                        throw new InvalidOperationException(mainText == null ? "Основного сейва нет." : "В основном сейве нет прогресса до престижей.");
                }
                else if (Array.IndexOf(SaveKinds.Templates, kind) < 0) throw new InvalidOperationException("Неизвестный вид сейва: " + kind);
                if (kind == SaveKinds.Custom)
                {
                    if (numbers == null) throw new ArgumentException("Для «Свой» нужны уровень и деньги.");
                    string why = SaveEdit.Check(v, f.Gen, numbers.Level, numbers.Prestige, numbers.Money);
                    if (why != null) throw new ArgumentException(why);
                }
                RegData settings = null;
                string gameFrom = null;
                if (kind == SaveKinds.Mine)
                {
                    using (RegistryKey k = L.RegHive.OpenSubKey(L.RegParent + "\\" + L.RegName))
                        if (k != null) settings = RegFile.Read(k);
                    gameFrom = L.LiveDir;
                }
                else if ((f.Gen == SaveGen.D || f.Gen == SaveGen.E) && mainText != null) gameFrom = L.LiveDir;
                if (kind != SaveKinds.Mine) settings = SettingsCarry.FirstRun(L, v.Name);   // no terms and language questions on the first launch
                List<SaveSlot> all = List(L, v.Name);
                string title = UniqueName(all, (kind != SaveKinds.Mine ? CleanName(name) : null) ?? SaveKinds.Title(kind), null);
                return Build(L, v.Name, title, kind, null, gameFrom, settings, select, delegate (string game)
                {
                    SaveKinds.Fill(game, kind, f.Gen, f, old, numbers);
                    SaveFit.Fit(game, v, buildDir, f, null);
                });
            });
        }

        public static SaveSlot FindMine(SaveLayout L, string version)
        {
            foreach (SaveSlot s in List(L, version)) if (s.IsMine) return s;
            return null;
        }

        /// <summary>
        /// Before a launch on «Мой сейв» (session lock): remembers the save file as the game gets it. If the session breaks
        /// before KeepMine, the next start or launch still finds the game's progress by the changed hash.
        /// </summary>
        internal static void MarkMinePending(SaveSlot s, string file)
        {
            string p = Path.Combine(s.GameDir, file);
            Ini i = Ini.Load(s.IniPath);
            i.Set("mine", "pending", "1");
            i.Set("mine", "file", file);
            i.Set("mine", "sha", File.Exists(p) ? FileSha(p) : "");
            i.Save(s.IniPath);
        }

        static string FileSha(string path)
        {
            using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
        }

        /// <summary>
        /// After a game on «Мой сейв» (session lock held, or Exclusive): if the game changed the save, the whole save goes
        /// into a new «Мой сейв + прогресс», which becomes the selected one. «Мой сейв» is built again before its next launch.
        /// Returns the new save, or null (nothing pending, or the game changed nothing).
        /// </summary>
        public static SaveSlot KeepMine(SaveLayout L, string version, string id)
        {
            SaveSlot s = Find(L, version, id);
            if (s == null || !s.IsMine) return null;
            Ini i = Ini.Load(s.IniPath);
            if (i.Get("mine", "pending", "") != "1") return null;
            string file = i.Get("mine", "file", "");
            string p = file.Length > 0 ? Path.Combine(s.GameDir, file) : null;
            SaveSlot copy = null;
            if (p != null && File.Exists(p) && FileSha(p) != i.Get("mine", "sha", ""))
            {
                RegData settings = s.HasSettings ? RegFile.Load(s.RegPath) : null;
                copy = Build(L, version, UniqueName(List(L, version), SaveKinds.Title(SaveKinds.MinePlus), null),
                             SaveKinds.MinePlus, s.Name, s.GameDir, settings, true);
                Point("mine-kept");
                MarkPlayed(L, version, copy.Id);
                Log.Write("Игра на «" + s.Name + "» версии " + version + " сохранена в «" + copy.Name + "», он выбран");
            }
            else Log.Write("Игра на «" + s.Name + "» версии " + version + " сейв не изменила: копии нет");
            i.Set("mine", "pending", "");
            i.Save(s.IniPath);
            return copy;
        }

        /// <summary>At the window's start (session lock): progress left in «Мой сейв» by a broken session, for every version.</summary>
        public static int KeepAllMine(SaveLayout L)
        {
            int n = 0;
            if (!Directory.Exists(L.SavesDir)) return 0;
            foreach (string vdir in Directory.GetDirectories(L.SavesDir))
            {
                string version = Path.GetFileName(vdir);
                if (version.StartsWith(".") || !IsNewFormat(vdir)) continue;
                try
                {
                    SaveSlot m = FindMine(L, version);
                    if (m != null && KeepMine(L, version, m.Id) != null) n++;
                }
                catch (Exception ex) { Log.Write("«Мой сейв» " + version + ": " + ex.Message); }
            }
            return n;
        }

        /// <summary>Copy of a save of this version, named "Копия «X»".</summary>
        public static SaveSlot CreateCopy(SaveLayout L, string version, string sourceId, bool select)
        {
            return Exclusive(L, delegate
            {
                SaveSlot src = Find(L, version, sourceId);
                if (src == null) throw new IOException("Сейва «" + sourceId + "» больше нет.");
                if (src.IsMine) throw new InvalidOperationException("«" + src.Name + "» собирается из основного перед каждым запуском: его копию сделает сама игра на нём.");
                RegData settings = src.HasSettings ? RegFile.Load(src.RegPath) : null;
                List<SaveSlot> all = List(L, version);
                string name = UniqueName(all, CleanName("Копия «" + src.Name + "»"), null);
                return Build(L, version, name, "copy", src.Name, src.GameDir, settings, select);
            });
        }

        /// <summary>
        /// New name into slot.ini, then the folder with one rename (same date prefix). For the selected save,
        /// version.ini keeps both the new and the old folder name before the rename, so a crash midway doesn't lose the selection.
        /// </summary>
        public static SaveSlot Rename(SaveLayout L, string version, string id, string name)
        {
            return Exclusive(L, delegate
            {
                string clean = CleanName(name);
                if (clean == null) throw new ArgumentException("Имя не может быть пустым.");
                SaveSlot s = Find(L, version, id);
                if (s == null) throw new IOException("Сейва больше нет.");
                if (s.IsMine) throw new InvalidOperationException("«" + s.Name + "» переименовать нельзя.");
                clean = UniqueName(List(L, version), clean, id);
                string vdir = L.VersionDir(version);
                string newId = NewId(vdir, CreatedOf(s), clean, id);
                if (string.Equals(newId, id, StringComparison.OrdinalIgnoreCase)) newId = id;   // only the case differs: the folder stays
                if (clean == s.Name && newId == id) return s;
                if (clean != s.Name)
                {
                    Ini si = Ini.Load(s.IniPath);
                    si.Set("slot", "name", clean);
                    si.Save(s.IniPath);
                }
                Point("ren-ini");
                if (newId != id)
                {
                    bool current = CurrentId(L, version) == id;
                    if (current)
                    {
                        Ini v = new Ini();
                        v.Set("version", "current", newId);
                        v.Set("version", "previous", id);
                        v.Save(L.VersionIniPath(version));
                    }
                    Point("ren-current");
                    FileUtil.MoveDirWithRetry(s.Dir, Path.Combine(vdir, newId), TimeSpan.FromSeconds(10));
                    Point("ren-moved");
                    if (current) SetCurrent(L, version, newId);
                }
                Log.Write("Сейв «" + s.Name + "» версии " + version + " переименован в «" + clean + "»" + (newId != id ? ", папка " + newId : ""));
                return Find(L, version, newId);
            });
        }

        public static string Select(SaveLayout L, string version, string id)
        {
            return Exclusive(L, delegate
            {
                if (Find(L, version, id) == null) throw new IOException("Сейва больше нет.");
                if (CurrentId(L, version) != id || !File.Exists(L.VersionIniPath(version))) SetCurrent(L, version, id);
                return id;
            });
        }

        /// <summary>Marks the save as played: the latest write time of the files in game\ (the game's Player.log is there too).</summary>
        internal static void MarkPlayed(SaveLayout L, string version, string id)
        {
            SaveSlot s = Find(L, version, id);
            if (s == null || !Directory.Exists(s.GameDir)) return;
            DateTime last = DateTime.MinValue;
            foreach (string f in Directory.GetFiles(s.GameDir, "*", SearchOption.AllDirectories))
            {
                DateTime t = File.GetLastWriteTime(f);
                if (t > last) last = t;
            }
            if (last == DateTime.MinValue) return;
            string stamp = SaveSlot.Stamp(last);
            if (stamp == s.Played) return;
            Ini si = Ini.Load(s.IniPath);
            si.Set("slot", "played", stamp);
            si.Save(s.IniPath);
        }

        /// <summary>
        /// Save folder to return into after a game. If it exists, that one. If not (journal without a save, folder removed by hand), a new save
        /// "Восстановлен ..." (or "Сейв 1" if the version has no saves), so progress is not lost.
        /// </summary>
        internal static string EnsureForReturn(SaveLayout L, string version, string id)
        {
            if (!string.IsNullOrEmpty(id))
            {
                CheckId(id);
                string d = L.SlotDir(version, id);
                if (Directory.Exists(d) && File.Exists(Path.Combine(d, "slot.ini"))) return d;
            }
            string vdir = L.VersionDir(version);
            if (Directory.Exists(vdir) && !IsNewFormat(vdir) && Directory.GetFileSystemEntries(vdir).Length > 0)
                Migration.One(L, version);
            List<SaveSlot> all = List(L, version);
            string name = all.Count == 0 ? "Сейв 1" : UniqueName(all, "Восстановлен " + DateTime.Now.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture), null);
            SaveSlot s = Build(L, version, name, "restored", null, null, null, all.Count == 0);
            Directory.Delete(s.GameDir);   // empty: the live folder is about to move here
            return s.Dir;
        }

        // ------------------------------------------------------------ deletion

        /// <summary>Deletes a save (not the selected one): the whole folder goes to the Windows Recycle Bin; without one, permanently, with checks.</summary>
        public static string Delete(SaveLayout L, string version, string id)
        {
            return Exclusive(L, delegate
            {
                SaveSlot s = Find(L, version, id);
                if (s == null) return null;
                if (s.IsMine) throw new InvalidOperationException("«" + s.Name + "» удалить нельзя: это ваш основной сейв, программа его не хранит.");
                if (CurrentId(L, version) == id) throw new InvalidOperationException("Выбранный сейв удалить нельзя: сначала отметьте другой.");
                RemoveDir(s.Dir, L.VersionDir(version));
                Log.Write("Сейв «" + s.Name + "» версии " + version + " удалён (в корзину), папка " + id);
                return s.Name;
            });
        }

        /// <summary>All saves of a version (folder saves\&lt;version&gt;) and its old-layout key "[PhasmoLauncher &lt;version&gt;]".</summary>
        public static string DeleteVersion(SaveLayout L, string version)
        {
            CheckVersion(version);
            return Exclusive(L, delegate
            {
                List<string> done = new List<string>();
                string vdir = L.VersionDir(version);
                if (Directory.Exists(vdir))
                {
                    RemoveDir(vdir, L.SavesDir);
                    done.Add("сейвы");
                }
                using (RegistryKey p = L.RegHive.OpenSubKey(L.RegParent, true))
                {
                    string key = L.RegVersion(version);
                    if (p != null && SaveSwap.KeyExists(p, key))
                    {
                        p.DeleteSubKeyTree(key, false);
                        p.Flush();
                        done.Add("настройки старой схемы в реестре");
                    }
                }
                if (done.Count == 0) return null;
                string r = string.Join(" и ", done.ToArray());
                Log.Write("Сейв версии " + version + " удалён: " + r);
                return r;
            });
        }

        static void RemoveDir(string dir, string parent)
        {
            if (!FileUtil.SamePath(Path.GetDirectoryName(Path.GetFullPath(dir).TrimEnd('\\')), parent))
                throw new IOException("Папка " + dir + " не там, где должна быть.");
            TreePlan plan;
            string why = FileUtil.PlanTree(dir, out plan);
            if (why != null) throw new IOException("Не удаляю " + dir + ": " + why);
            if (Recycle(dir)) return;
            if (Directory.Exists(dir)) FileUtil.DeleteTree(plan, null);   // no Recycle Bin: permanently
        }

        /// <summary>Leftovers of unfinished saves (saves\&lt;version&gt;\.new-*): the source is intact, these are temp copies.</summary>
        internal static int CleanupTemp(SaveLayout L)
        {
            if (!Directory.Exists(L.SavesDir)) return 0;
            int n = 0;
            foreach (string vdir in Directory.GetDirectories(L.SavesDir))
            {
                if (Path.GetFileName(vdir).StartsWith(".")) continue;
                foreach (string d in Directory.GetDirectories(vdir, ".new-*"))
                {
                    TreePlan plan;
                    if (FileUtil.PlanTree(d, out plan) != null) continue;
                    FileUtil.DeleteTree(plan, null);
                    Log.Write("Убрана недоделанная копия сейва: " + d);
                    n++;
                }
            }
            return n;
        }
    }

    /// <summary>
    /// Migration from the old layout (saves\&lt;version&gt; with game files directly inside, plus the key "[PhasmoLauncher &lt;version&gt;]")
    /// to save folders: zip backup, folder renames, registry.txt from the key, compare, delete the key.
    /// Keys are never renamed (see Native: RegRenameKey).
    /// </summary>
    public static class Migration
    {
        public static Action<string> Step;
        static void Point(string p) { if (Step != null) Step(p); }

        static string Prefix(SaveLayout L) { return L.RegName + " [PhasmoLauncher "; }

        /// <summary>Versions still in the old layout or stuck mid-migration.</summary>
        public static List<string> Pending(SaveLayout L)
        {
            List<string> r = new List<string>();
            Ini mi = Ini.Load(L.MigratePath);
            string started = mi.Get("migrate", "version");
            if (!string.IsNullOrEmpty(started)) Add(r, started);
            if (Directory.Exists(L.SavesDir))
            {
                foreach (string d in Directory.GetDirectories(L.SavesDir))
                {
                    string n = Path.GetFileName(d);
                    if (n.StartsWith(".old-") || n.StartsWith(".new-")) { Add(r, n.Substring(5)); continue; }
                    if (n.StartsWith(".") || n.Contains(" [")) continue;   // temporary, or set aside as "конфликт"
                    if (!Slots.IsNewFormat(d) && Directory.GetFileSystemEntries(d).Length > 0) Add(r, n);
                }
            }
            using (RegistryKey p = L.RegHive.OpenSubKey(L.RegParent))
            {
                if (p != null)
                {
                    foreach (string k in p.GetSubKeyNames())
                    {
                        string v = LegacyKeyVersion(L, k);
                        if (v == null) continue;
                        // a key next to an already moved folder with no migration record is not ours; leave it alone
                        if (Slots.IsNewFormat(L.VersionDir(v)) && v != started) continue;
                        Add(r, v);
                    }
                }
            }
            return r;
        }

        static void Add(List<string> r, string v)
        {
            if (v.Length == 0 || r.Contains(v)) return;
            try { Slots.CheckVersion(v); } catch (ArgumentException) { return; }
            r.Add(v);
        }

        /// <summary>"Phasmophobia [PhasmoLauncher 0.8.1.7]" to "0.8.1.7"; parked and "конфликт" give null.</summary>
        static string LegacyKeyVersion(SaveLayout L, string key)
        {
            string pre = Prefix(L);
            if (!key.StartsWith(pre, StringComparison.Ordinal) || !key.EndsWith("]")) return null;
            string v = key.Substring(pre.Length, key.Length - pre.Length - 1);
            // "parked" and set-aside "[PhasmoLauncher конфликт <date>]" are not versions (version names have no spaces)
            if (v == "parked" || v.Contains("[") || v.Contains("]") || v.Contains(" ")) return null;
            return v;
        }

        /// <summary>Migrates if there is anything to migrate. Only with no swap (after Recover) and under the session lock. null: nothing to do.</summary>
        public static string Run(SaveLayout L)
        {
            if (new SaveSwap(L).Leftover() != null) return null;
            List<string> versions = Pending(L);
            if (versions.Count == 0)
            {
                if (File.Exists(L.MigratePath)) File.Delete(L.MigratePath);
                return null;
            }
            string zip = Backup(L, versions);
            Log.Write("Переход на несколько сейвов: " + string.Join(", ", versions.ToArray()) + ", бэкап " + zip);
            Point("mig-zip");
            List<string> done = new List<string>();
            foreach (string v in versions)
            {
                string r = One(L, v);
                if (r != null) done.Add(r);
            }
            return done.Count == 0 ? null : "переход на несколько сейвов: " + string.Join("; ", done.ToArray());
        }

        /// <summary>One version. Calling again after a crash finishes what was started.</summary>
        internal static string One(SaveLayout L, string v)
        {
            Slots.CheckVersion(v);
            string vdir = L.VersionDir(v), old = Path.Combine(L.SavesDir, ".old-" + v), neu = Path.Combine(L.SavesDir, ".new-" + v);
            string keyName = L.RegVersion(v);
            Ini mi = Ini.Load(L.MigratePath);
            string id = mi.Get("migrate", "version") == v ? mi.Get("migrate", "id") : null;

            // crash before step 3: roll back and start over
            if (Directory.Exists(old))
            {
                if (Directory.Exists(neu)) RemoveOurTemp(neu);
                if (Directory.Exists(vdir)) FileUtil.MoveAside(vdir, "конфликт");
                FileUtil.MoveDirWithRetry(old, vdir, TimeSpan.FromSeconds(10));
                Log.Write("Переход " + v + ": откат прерванного шага");
            }
            // crash after step 3: finish
            else if (Directory.Exists(neu))
            {
                if (Directory.Exists(vdir)) RemoveOurTemp(neu);
                else
                {
                    string[] inner = Directory.GetDirectories(neu);
                    if (inner.Length == 1)
                    {
                        string game = Path.Combine(inner[0], "game");
                        if (!Directory.Exists(game)) Directory.CreateDirectory(game);
                        if (id == null) id = Path.GetFileName(inner[0]);
                        FileUtil.MoveDirWithRetry(neu, vdir, TimeSpan.FromSeconds(10));
                        Point("mig-final");
                    }
                    else RemoveOurTemp(neu);
                }
            }

            bool legacyDir = Directory.Exists(vdir) && !Slots.IsNewFormat(vdir) && Directory.GetFileSystemEntries(vdir).Length > 0;
            bool hasKey;
            using (RegistryKey p = L.RegHive.OpenSubKey(L.RegParent)) hasKey = p != null && SaveSwap.KeyExists(p, keyName);
            string result = null;

            if (legacyDir || (hasKey && !Slots.IsNewFormat(vdir)))
            {
                if (Directory.Exists(vdir) && !legacyDir) Directory.Delete(vdir);   // empty folder, no saves
                DateTime now = Slots.Clock();
                id = now.ToString("yyyy-MM-dd HH-mm", CultureInfo.InvariantCulture) + " Сейв 1";
                Ini w = new Ini();
                w.Set("migrate", "version", v);
                w.Set("migrate", "id", id);
                w.Set("migrate", "started", Fmt.Now());
                w.Save(L.MigratePath);

                string played = null;
                if (legacyDir)
                {
                    DateTime last = DateTime.MinValue;
                    foreach (string f in Directory.GetFiles(vdir, "*", SearchOption.AllDirectories))
                    {
                        DateTime t = File.GetLastWriteTime(f);
                        if (t > last) last = t;
                    }
                    if (last > DateTime.MinValue) played = SaveSlot.Stamp(last);
                    FileUtil.MoveDirWithRetry(vdir, old, TimeSpan.FromSeconds(10));
                }
                Point("mig-old");

                string sdir = Path.Combine(neu, id);
                Directory.CreateDirectory(sdir);
                if (hasKey)
                {
                    using (RegistryKey k = L.RegHive.OpenSubKey(L.RegParent + "\\" + keyName))
                        RegFile.Save(k, Path.Combine(sdir, RegFile.FileName), null);
                }
                Ini si = new Ini();
                si.Set("slot", "name", "Сейв 1");
                si.Set("slot", "from", "migrated");
                si.Set("slot", "created", SaveSlot.Stamp(now));
                si.Set("slot", "played", played ?? "");
                si.Save(Path.Combine(sdir, "slot.ini"));
                Ini vi = new Ini();
                vi.Set("version", "current", id);
                vi.Save(Path.Combine(neu, Slots.VersionIniName));
                Point("mig-new");

                if (legacyDir) FileUtil.MoveDirWithRetry(old, Path.Combine(sdir, "game"), TimeSpan.FromSeconds(10));
                else Directory.CreateDirectory(Path.Combine(sdir, "game"));
                Point("mig-game");

                FileUtil.MoveDirWithRetry(neu, vdir, TimeSpan.FromSeconds(10));
                Point("mig-final");
                result = v + ": " + (legacyDir && hasKey ? "сейв и настройки перенесены" : legacyDir ? "сейв перенесён" : "настройки перенесены") + " в «Сейв 1»";
            }

            // step 5: the key is deleted only after comparing it with the save's registry.txt
            using (RegistryKey p = L.RegHive.OpenSubKey(L.RegParent, true))
            {
                if (p != null && SaveSwap.KeyExists(p, keyName) && id != null)
                {
                    string reg = Path.Combine(L.SlotDir(v, id), RegFile.FileName);
                    bool same;
                    using (RegistryKey k = p.OpenSubKey(keyName))
                        same = File.Exists(reg) && RegFile.Same(RegFile.Load(reg), RegFile.Read(k));
                    if (same)
                    {
                        Ini w = Ini.Load(L.MigratePath);
                        w.Set("migrate", "phase", "verified");
                        w.Save(L.MigratePath);
                        Point("mig-verified");
                        p.DeleteSubKeyTree(keyName, false);
                        p.Flush();
                        Log.Write("Переход " + v + ": ключ «" + keyName + "» сверен с " + reg + " и удалён");
                    }
                    else
                    {
                        Log.Write("Переход " + v + ": ключ «" + keyName + "» не совпал с " + reg + ", оставлен");
                        result = v + ": настройки не совпали с файлом, ключ в реестре оставлен";
                    }
                }
            }
            if (File.Exists(L.MigratePath) && Ini.Load(L.MigratePath).Get("migrate", "version") == v) File.Delete(L.MigratePath);
            if (result != null) Log.Write("Переход " + result);
            return result;
        }

        /// <summary>Migration temp folder: deleted only if it holds no game files (only our ini and registry.txt).</summary>
        static void RemoveOurTemp(string neu)
        {
            foreach (string f in Directory.GetFiles(neu, "*", SearchOption.AllDirectories))
            {
                string n = Path.GetFileName(f);
                bool ours = n == "slot.ini" || n == Slots.VersionIniName || n.StartsWith(RegFile.FileName) || n.EndsWith(".tmp");
                if (!ours || f.Contains("\\game\\")) { FileUtil.MoveAside(neu, "конфликт"); return; }
            }
            TreePlan plan;
            if (FileUtil.PlanTree(neu, out plan) != null) { FileUtil.MoveAside(neu, "конфликт"); return; }
            FileUtil.DeleteTree(plan, null);
        }

        /// <summary>Zip of everything old: save folders (without Player*.log), .reg and raw registry.txt of the keys. The "переход" subfolder is never cleaned.</summary>
        static string Backup(SaveLayout L, List<string> versions)
        {
            Directory.CreateDirectory(L.MigrationBackupsDir);
            string name = DateTime.Now.ToString("yyyy-MM-dd HH-mm", CultureInfo.InvariantCulture) + " до нескольких сейвов";
            string zip = Path.Combine(L.MigrationBackupsDir, name + ".zip");
            int n = 2;
            while (File.Exists(zip)) zip = Path.Combine(L.MigrationBackupsDir, name + " (" + (n++) + ").zip");
            string tmp = zip + ".tmp";
            if (File.Exists(tmp)) File.Delete(tmp);
            using (FileStream fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
            {
                using (ZipArchive za = new ZipArchive(fs, ZipArchiveMode.Create, true))
                {
                    foreach (string v in versions)
                    {
                        string vdir = L.VersionDir(v);
                        if (Directory.Exists(vdir) && !Slots.IsNewFormat(vdir)) Backups.AddDir(za, vdir, "saves/" + v + "/");
                        foreach (string extra in new[] { ".old-" + v, ".new-" + v })
                        {
                            string d = Path.Combine(L.SavesDir, extra);
                            if (Directory.Exists(d)) Backups.AddDir(za, d, "saves/" + extra + "/");
                        }
                        using (RegistryKey k = L.RegHive.OpenSubKey(L.RegParent + "\\" + L.RegVersion(v)))
                        {
                            if (k == null) continue;
                            ZipArchiveEntry e = za.CreateEntry(v + ".reg");
                            using (Stream s = e.Open())
                            {
                                byte[] pre = Encoding.Unicode.GetPreamble();
                                s.Write(pre, 0, pre.Length);
                                byte[] body = Encoding.Unicode.GetBytes(RegUtil.Export(k, L.RegHive.Name + "\\" + L.RegParent + "\\" + L.RegVersion(v)));
                                s.Write(body, 0, body.Length);
                            }
                            ZipArchiveEntry raw = za.CreateEntry(v + "." + RegFile.FileName);
                            using (Stream s = raw.Open())
                            {
                                byte[] b = new UTF8Encoding(false).GetBytes(RegFile.Format(RegFile.Read(k)));
                                s.Write(b, 0, b.Length);
                            }
                        }
                    }
                }
                fs.Flush(true);
            }
            File.Move(tmp, zip);
            return zip;
        }
    }
}
