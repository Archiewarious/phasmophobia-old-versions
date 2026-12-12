using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PhasmoLauncher
{
    /// <summary>
    /// Save generations (ARCHITECTURE.md, "Save formats"):
    /// B saveData.txt (XOR), C SaveFile.es3 (ES3), D SaveFile.txt with Level, E SaveFile.txt with NewLevel and prestige.
    /// </summary>
    public enum SaveGen { Unknown = 0, B = 1, C = 2, D = 3, E = 4 }

    /// <summary>Easy Save 3 encryption: AES-128-CBC, IV = first 16 bytes, key = PBKDF2-HMAC-SHA1(password, IV, 100).</summary>
    public static class Es3
    {
        public const string Password = "t36gref9u84y7f43g";
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        static byte[] Key(byte[] iv)
        {
            using (Rfc2898DeriveBytes kdf = new Rfc2898DeriveBytes(Encoding.ASCII.GetBytes(Password), iv, 100))
                return kdf.GetBytes(16);
        }

        public static string Decrypt(byte[] data)
        {
            if (data == null || data.Length < 32 || data.Length % 16 != 0) throw new InvalidDataException("это не файл ES3");
            byte[] iv = new byte[16];
            Buffer.BlockCopy(data, 0, iv, 0, 16);
            using (AesCryptoServiceProvider aes = new AesCryptoServiceProvider())
            {
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = Key(iv);
                aes.IV = iv;
                try
                {
                    using (ICryptoTransform t = aes.CreateDecryptor())
                        return Utf8.GetString(t.TransformFinalBlock(data, 16, data.Length - 16));
                }
                catch (CryptographicException) { throw new InvalidDataException("файл ES3 не расшифровывается"); }
            }
        }

        public static byte[] Encrypt(string text)
        {
            byte[] iv = new byte[16];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(iv);
            byte[] plain = Utf8.GetBytes(text);
            using (AesCryptoServiceProvider aes = new AesCryptoServiceProvider())
            {
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = Key(iv);
                aes.IV = iv;
                using (ICryptoTransform t = aes.CreateEncryptor())
                {
                    byte[] body = t.TransformFinalBlock(plain, 0, plain.Length);
                    byte[] r = new byte[16 + body.Length];
                    Buffer.BlockCopy(iv, 0, r, 0, 16);
                    Buffer.BlockCopy(body, 0, r, 16, body.Length);
                    return r;
                }
            }
        }
    }

    /// <summary>saveData.txt of the first builds: every UTF-16 char XOR the key, the file itself is UTF-8.</summary>
    public static class XorSave
    {
        public const string Key = "CHANGE ME TO YOUR OWN RANDOM STRING";
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        public static string Apply(string s)
        {
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++) sb.Append((char)(s[i] ^ Key[i % Key.Length]));
            return sb.ToString();
        }

        public static string Decode(byte[] file)
        {
            int skip = file.Length >= 3 && file[0] == 0xEF && file[1] == 0xBB && file[2] == 0xBF ? 3 : 0;
            return Apply(Utf8.GetString(file, skip, file.Length - skip));
        }

        public static byte[] Encode(string json) { return Utf8.GetBytes(Apply(json)); }
    }

    /// <summary>
    /// Point edits in the JSON text ES3 writes. The text is never parsed whole: ES3 writes dictionaries
    /// with bare numeric keys, which is not standard JSON. Only the matched number is replaced; everything else stays byte for byte.
    /// Every key must occur exactly once at the top level, otherwise nothing is changed.
    /// </summary>
    public sealed class Es3Text
    {
        public string Text;
        public Es3Text(string text) { Text = text; }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        const string Num = @"-?[0-9]+(?:\.[0-9]+)?(?:[eE][-+]?[0-9]+)?";

        // "Key" : { "__type" : "<type>", "value" : <value> }
        static Regex Entry(string key, string type, string value)
        {
            return new Regex("(?<=[{,][ \\t\\r\\n]*)\"" + Regex.Escape(key) + "\"[ \\t\\r\\n]*:[ \\t\\r\\n]*\\{[ \\t\\r\\n]*\"__type\"[ \\t\\r\\n]*:[ \\t\\r\\n]*\"(?<type>" + type +
                             ")\"[ \\t\\r\\n]*,[ \\t\\r\\n]*\"value\"[ \\t\\r\\n]*:[ \\t\\r\\n]*(?<value>" + value + ")");
        }

        Match One(string key, string type, string value)
        {
            MatchCollection m = Entry(key, type, value).Matches(Text);
            if (m.Count > 1) throw new InvalidDataException("в сейве ключ " + key + " встречается " + m.Count + " раза");
            return m.Count == 1 ? m[0] : null;
        }

        public bool Has(string key) { return One(key, "[^\"]*", "[^,}]*|\\{[^{}]*\\}") != null; }

        public long? GetInt(string key)
        {
            Match m = One(key, "int|long|short|byte", "-?[0-9]+");
            if (m == null) return null;
            long v;
            return long.TryParse(m.Groups["value"].Value, NumberStyles.Integer, Inv, out v) ? v : (long?)null;
        }

        /// <summary>int or float counter: raw text of the number and its type.</summary>
        public bool GetNumber(string key, out double value, out bool isFloat)
        {
            value = 0;
            isFloat = false;
            Match m = One(key, "int|long|float|double", Num);
            if (m == null) return false;
            isFloat = m.Groups["type"].Value == "float" || m.Groups["type"].Value == "double";
            return double.TryParse(m.Groups["value"].Value, NumberStyles.Float, Inv, out value);
        }

        void Replace(Match m, string newValue)
        {
            Group g = m.Groups["value"];
            Text = Text.Substring(0, g.Index) + newValue + Text.Substring(g.Index + g.Length);
        }

        /// <summary>Sets an int key. If it is missing and add is true, it is added after the opening brace. false: missing and not added.</summary>
        public bool SetInt(string key, long value, bool add)
        {
            if (value > int.MaxValue) value = int.MaxValue;
            if (value < int.MinValue) value = int.MinValue;
            Match m = One(key, "int|long|short|byte", "-?[0-9]+");
            string s = value.ToString(Inv);
            if (m != null)
            {
                if (m.Groups["value"].Value != s) Replace(m, s);
                return true;
            }
            if (!add) return false;
            Insert(key, "int", s);
            return true;
        }

        /// <summary>Sets a number keeping its type (float written as the shortest round-trip text).</summary>
        public bool SetNumber(string key, double value)
        {
            Match m = One(key, "int|long|float|double", Num);
            if (m == null) return false;
            string t = m.Groups["type"].Value;
            string s;
            if (t == "float") s = ((float)value).ToString("R", Inv);
            else if (t == "double") s = value.ToString("R", Inv);
            else s = ((long)Math.Max(int.MinValue, Math.Min(int.MaxValue, Math.Round(value)))).ToString(Inv);
            if (m.Groups["value"].Value != s) Replace(m, s);
            return true;
        }

        /// <summary>Adds a number that is not in the file yet (int or float).</summary>
        public void InsertNumber(string key, bool isFloat, double value)
        {
            if (Has(key)) throw new InvalidOperationException("ключ " + key + " уже есть");
            Insert(key, isFloat ? "float" : "int", isFloat ? ((float)value).ToString("R", Inv)
                                                           : ((long)Math.Max(int.MinValue, Math.Min(int.MaxValue, Math.Round(value)))).ToString(Inv));
        }

        /// <summary>The __type of a key as written (for adding the same dictionary to another save); null: no such key.</summary>
        public string TypeOf(string key)
        {
            Match m = One(key, "[^\"]*", "[^,}]*|\\{[^{}]*\\}");
            return m == null ? null : m.Groups["type"].Value;
        }

        /// <summary>Adds a dictionary that is not in the file yet, with the given __type.</summary>
        public void InsertDict(string key, string type, List<KeyValuePair<string, long>> items)
        {
            if (Has(key)) throw new InvalidOperationException("ключ " + key + " уже есть");
            Insert(key, type, "{\n\t}");
            SetDict(key, items);
        }

        void Insert(string key, string type, string value)
        {
            int brace = Text.IndexOf('{');
            if (brace < 0) throw new InvalidDataException("в сейве нет JSON");
            bool empty = Text.Substring(brace + 1).Trim().StartsWith("}");
            string entry = "\n\t\"" + key + "\" : {\n\t\t\"__type\" : \"" + type + "\",\n\t\t\"value\" : " + value + "\n\t}" + (empty ? "\n" : ",");
            Text = Text.Substring(0, brace + 1) + entry + Text.Substring(brace + 1);
        }

        /// <summary>All int keys whose name matches a regex (for *Inventory).</summary>
        public List<string> IntKeys(string namePattern)
        {
            List<string> r = new List<string>();
            Regex re = new Regex("(?<=[{,][ \\t\\r\\n]*)\"(?<key>" + namePattern + ")\"[ \\t\\r\\n]*:[ \\t\\r\\n]*\\{[ \\t\\r\\n]*\"__type\"[ \\t\\r\\n]*:[ \\t\\r\\n]*\"int\"");
            foreach (Match m in re.Matches(Text)) r.Add(m.Groups["key"].Value);
            return r;
        }

        static readonly Regex DictItem = new Regex("(?<key>\"(?:[^\"\\\\]|\\\\.)*\"|-?[0-9]+)[ \\t\\r\\n]*:[ \\t\\r\\n]*(?<value>-?[0-9]+)");

        /// <summary>Dictionary&lt;string|int, int&gt; in order; keys as written ("Yokai" without quotes, "11"). null: no such key.</summary>
        public List<KeyValuePair<string, long>> GetDict(string key)
        {
            Match m = One(key, "[^\"]*Dictionary[^\"]*", "\\{[^{}]*\\}");
            if (m == null) return null;
            List<KeyValuePair<string, long>> r = new List<KeyValuePair<string, long>>();
            foreach (Match i in DictItem.Matches(m.Groups["value"].Value))
            {
                string k = i.Groups["key"].Value;
                if (k.StartsWith("\"")) k = k.Substring(1, k.Length - 2);
                r.Add(new KeyValuePair<string, long>(k, long.Parse(i.Groups["value"].Value, Inv)));
            }
            return r;
        }

        /// <summary>Rewrites the dictionary body, keeping the key style (quoted strings or bare numbers).</summary>
        public bool SetDict(string key, List<KeyValuePair<string, long>> items)
        {
            Match m = One(key, "[^\"]*Dictionary[^\"]*", "\\{[^{}]*\\}");
            if (m == null) return false;
            bool quoted = m.Groups["type"].Value.Contains("[[System.String");
            StringBuilder sb = new StringBuilder("{");
            for (int i = 0; i < items.Count; i++)
            {
                if (i > 0) sb.Append(',');
                if (quoted) sb.Append('"').Append(items[i].Key.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"');
                else sb.Append(items[i].Key);
                sb.Append(':').Append(Math.Min(int.MaxValue, items[i].Value).ToString(Inv));
            }
            // ES3 puts the closing brace of a dictionary on its own line; keep whatever was there
            string old = m.Groups["value"].Value;
            int tail = old.Length - 1;
            while (tail > 0 && char.IsWhiteSpace(old[tail - 1])) tail--;
            sb.Append(old.Substring(tail));
            if (old != sb.ToString()) Replace(m, sb.ToString());
            return true;
        }
    }

    /// <summary>What the launcher shows and edits: level, prestige, money.</summary>
    public sealed class SaveProgress
    {
        public SaveGen Gen;
        public long Level;
        public long Prestige = -1;   // -1: the generation has no prestige
        public long Money;
        public long Exp = -1;        // B and C store experience; level = exp / 100

        public string Short()
        {
            CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
            string s = "ур. " + Level.ToString("#,0", ru);
            if (Prestige >= 0) s += " · престиж " + Prestige.ToString(CultureInfo.InvariantCulture);
            return s + " · " + Money.ToString("#,0", ru) + " $";
        }
    }

    /// <summary>
    /// What a build knows, from the strings in its own code: global-metadata.dat (IL2CPP) or Assembly-CSharp.dll (Mono).
    /// Cached in build.ini, section [save].
    /// </summary>
    public sealed class BuildFacts
    {
        public SaveGen Gen;
        public List<string> Stats = new List<string>();       // counters of Catalog.StatCounters this build knows
        public List<string> Dicts = new List<string>();       // mostCommonGhosts, ghostKills, playedMaps
        public List<string> Inventory = new List<string>();   // item keys as the version writes them: "TripodInventory"
        public HashSet<string> GhostsKnown = new HashSet<string>(StringComparer.Ordinal);
        public HashSet<string> GhostsUnknown = new HashSet<string>(StringComparer.Ordinal);
        public string CodeFile;                                // file the strings came from
    }

    public static class SaveAdapter
    {
        public const string FileB = "saveData.txt";
        public const string FileC = "SaveFile.es3";
        public const string FileDE = "SaveFile.txt";
        public const int CacheVersion = 2;

        public static string FileOf(SaveGen g)
        {
            switch (g)
            {
                case SaveGen.B: return FileB;
                case SaveGen.C: return FileC;
                case SaveGen.D:
                case SaveGen.E: return FileDE;
            }
            return null;
        }

        // ------------------------------------------------------------ detect

        /// <summary>The file with the build's code strings, or null.</summary>
        public static string CodeFile(string buildDir)
        {
            string data = Path.Combine(buildDir, "Phasmophobia_Data");
            string il2cpp = Path.Combine(data, "il2cpp_data\\Metadata\\global-metadata.dat");
            if (File.Exists(il2cpp)) return il2cpp;
            string mono = Path.Combine(data, "Managed\\Assembly-CSharp.dll");
            return File.Exists(mono) ? mono : null;
        }

        /// <summary>Code strings as one Latin-1 string (one char per byte): ordinal IndexOf works for UTF-8 and, with UTF16 below, for UTF-16LE.</summary>
        sealed class Strings
        {
            readonly string s;
            public Strings(byte[] b) { s = Encoding.GetEncoding(28591).GetString(b); }
            static string Latin(byte[] b) { return Encoding.GetEncoding(28591).GetString(b); }
            /// <summary>The text as a UTF-8 or UTF-16LE (Mono user strings) literal or identifier.</summary>
            public bool Has(string text)
            {
                return s.IndexOf(Latin(Encoding.UTF8.GetBytes(text)), StringComparison.Ordinal) >= 0
                    || s.IndexOf(Latin(Encoding.Unicode.GetBytes(text)), StringComparison.Ordinal) >= 0;
            }
            /// <summary>An identifier: zero byte on both sides (type, field and enum names).</summary>
            public bool HasName(string name)
            {
                return s.IndexOf("\0" + Latin(Encoding.UTF8.GetBytes(name)) + "\0", StringComparison.Ordinal) >= 0;
            }
        }

        static Strings Load(string codeFile) { return new Strings(File.ReadAllBytes(codeFile)); }

        /// <summary>The newest marker wins: newer builds still contain the old file names for migration.</summary>
        static SaveGen GenFrom(Strings s)
        {
            if (s.Has("NewLevel")) return SaveGen.E;
            if (s.Has(FileDE)) return SaveGen.D;
            if (s.Has(FileC)) return SaveGen.C;
            if (s.Has(FileB)) return SaveGen.B;
            return SaveGen.Unknown;
        }

        static string Stamp(string file)
        {
            FileInfo fi = new FileInfo(file);
            return fi.Length.ToString(CultureInfo.InvariantCulture) + "-" + fi.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
        }

        static List<string> Split(string s)
        {
            List<string> r = new List<string>();
            if (!string.IsNullOrEmpty(s)) foreach (string p in s.Split(',')) if (p.Trim().Length > 0) r.Add(p.Trim());
            return r;
        }

        /// <summary>
        /// Generation and known keys of a build. The first call reads the code file (~50 ms per 20–30 MB),
        /// then build.ini answers. null: the build has no readable code file.
        /// </summary>
        public static BuildFacts Detect(string buildDir)
        {
            string code = CodeFile(buildDir);
            if (code == null) return null;
            string iniPath = Path.Combine(buildDir, "build.ini");
            Ini ini = Ini.Load(iniPath);
            string stamp = Stamp(code);
            BuildFacts f = new BuildFacts();
            f.CodeFile = code;
            if (ini.Get("save", "scanned") == stamp && ini.GetLong("save", "cache", 0) == CacheVersion)
            {
                try { f.Gen = (SaveGen)Enum.Parse(typeof(SaveGen), ini.Get("save", "gen", "Unknown")); }
                catch (ArgumentException) { f.Gen = SaveGen.Unknown; }
                f.Stats = Split(ini.Get("save", "stats"));
                f.Dicts = Split(ini.Get("save", "dicts"));
                f.Inventory = Split(ini.Get("save", "inventory"));
                foreach (string g in Split(ini.Get("save", "ghostsKnown"))) f.GhostsKnown.Add(g);
                foreach (string g in Split(ini.Get("save", "ghostsUnknown"))) f.GhostsUnknown.Add(g);
                return f;
            }
            Strings s = Load(code);
            f.Gen = GenFrom(s);
            foreach (string k in Catalog.StatCounters) if (s.Has(k)) f.Stats.Add(k);
            foreach (string k in Catalog.StatDicts) if (s.Has(k)) f.Dicts.Add(k);
            foreach (string k in Catalog.InventoryItems)
            {
                if (s.Has(k + "Inventory")) { f.Inventory.Add(k + "Inventory"); continue; }
                foreach (string[] t in Catalog.InventoryTypos) if (t[0] == k && s.Has(t[1])) f.Inventory.Add(t[1]);
            }
            foreach (string g in Catalog.KnownGhostNames)
                if (s.HasName(g)) f.GhostsKnown.Add(g); else f.GhostsUnknown.Add(g);
            Store(iniPath, ini, f, stamp);
            Log.Write("Сборка " + Path.GetFileName(buildDir) + ": поколение сейва " + f.Gen + ", счётчиков " + f.Stats.Count +
                      ", предметов " + f.Inventory.Count + ", незнакомых призраков " + f.GhostsUnknown.Count);
            return f;
        }

        /// <summary>The cache goes only into the launcher's own builds (never into Steam's game folder).</summary>
        static void Store(string iniPath, Ini ini, BuildFacts f, string stamp)
        {
            if (!Builds.InBuildsFolder(Path.GetDirectoryName(iniPath))) return;
            ini.Set("save", "cache", CacheVersion);
            ini.Set("save", "scanned", stamp);
            ini.Set("save", "gen", f.Gen.ToString());
            ini.Set("save", "stats", string.Join(",", f.Stats.ToArray()));
            ini.Set("save", "dicts", string.Join(",", f.Dicts.ToArray()));
            ini.Set("save", "inventory", string.Join(",", f.Inventory.ToArray()));
            ini.Set("save", "ghostsKnown", string.Join(",", new List<string>(f.GhostsKnown).ToArray()));
            ini.Set("save", "ghostsUnknown", string.Join(",", new List<string>(f.GhostsUnknown).ToArray()));
            try { ini.Save(iniPath); }
            catch (IOException ex) { Log.Write("build.ini не записан: " + ex.Message); }
            catch (UnauthorizedAccessException ex) { Log.Write("build.ini не записан: " + ex.Message); }
        }

        /// <summary>
        /// Whether the build knows each ghost name (as an identifier "\0Name\0" in its code). Names not checked yet
        /// (a ghost newer than the launcher) are looked up once and added to the cache.
        /// </summary>
        public static void CheckGhosts(string buildDir, BuildFacts f, IEnumerable<string> names)
        {
            List<string> todo = new List<string>();
            foreach (string n in names)
                if (!f.GhostsKnown.Contains(n) && !f.GhostsUnknown.Contains(n) && !todo.Contains(n)) todo.Add(n);
            if (todo.Count == 0 || f.CodeFile == null || !File.Exists(f.CodeFile)) return;
            Strings s = Load(f.CodeFile);
            foreach (string n in todo)
                if (s.HasName(n)) f.GhostsKnown.Add(n); else f.GhostsUnknown.Add(n);
            string iniPath = Path.Combine(buildDir, "build.ini");
            Store(iniPath, Ini.Load(iniPath), f, Stamp(f.CodeFile));
        }

        // ------------------------------------------------------------ files

        /// <summary>The decrypted text of the generation's file in a game folder; null if the file is missing.</summary>
        public static string ReadText(string gameDir, SaveGen g)
        {
            string name = FileOf(g);
            if (name == null) return null;
            string p = Path.Combine(gameDir, name);
            if (!File.Exists(p)) return null;
            return Decode(g, File.ReadAllBytes(p));
        }

        public static string Decode(SaveGen g, byte[] data)
        {
            return g == SaveGen.B ? XorSave.Decode(data) : Es3.Decrypt(data);
        }

        public static byte[] Encode(SaveGen g, string text)
        {
            return g == SaveGen.B ? XorSave.Encode(text) : Es3.Encrypt(text);
        }

        /// <summary>Level, prestige and money from the decrypted text of a generation's file.</summary>
        public static SaveProgress Progress(SaveGen g, string text)
        {
            SaveProgress p = new SaveProgress();
            p.Gen = g;
            if (g == SaveGen.B)
            {
                BText b = new BText(text);
                p.Exp = b.GetInt("myTotalExp") ?? 0;
                p.Level = p.Exp / 100;
                p.Money = b.GetInt("PlayersMoney") ?? 0;
                return p;
            }
            Es3Text t = new Es3Text(text);
            p.Money = t.GetInt("PlayersMoney") ?? 0;
            switch (g)
            {
                case SaveGen.C:
                    p.Exp = t.GetInt("myTotalExp") ?? 0;
                    p.Level = p.Exp / 100;
                    break;
                case SaveGen.D:
                    p.Level = t.GetInt("Level") ?? 1;
                    p.Exp = t.GetInt("Experience") ?? 0;
                    break;
                default:
                    p.Level = t.GetInt("NewLevel") ?? 1;
                    p.Prestige = t.GetInt("Prestige") ?? 0;
                    p.Exp = t.GetInt("Experience") ?? 0;
                    break;
            }
            return p;
        }

        public static SaveProgress ReadProgress(string gameDir, SaveGen g)
        {
            string text = ReadText(gameDir, g);
            return text == null ? null : Progress(g, text);
        }

        /// <summary>
        /// Writes a save file in place: through .tmp, flushed, checked by decrypting, then swapped in.
        /// The previous file goes to editBackupDir (if given). Nothing happens if the text did not change. true: written.
        /// </summary>
        public static bool WriteFile(string path, SaveGen g, string newText, string editBackupDir)
        {
            byte[] old = File.Exists(path) ? File.ReadAllBytes(path) : null;
            if (old != null)
            {
                string oldText = null;
                try { oldText = Decode(g, old); }
                catch (InvalidDataException) { }
                if (oldText == newText) return false;
            }
            byte[] data = Encode(g, newText);
            if (Decode(g, data) != newText) throw new IOException("сейв не прошёл проверку после шифрования");
            if (old != null && editBackupDir != null) EditBackups.Keep(editBackupDir, path, old);
            WriteBytes(path, g, data, newText);
            return true;
        }

        /// <summary>Puts already encoded bytes in place: .tmp, flushed, checked by decoding against text, then swapped in.</summary>
        public static void WriteBytes(string path, SaveGen g, byte[] data, string newText)
        {
            string dir = Path.GetDirectoryName(path);
            Directory.CreateDirectory(dir);
            string tmp = path + ".launcher-tmp";
            FileUtil.WriteDurable(tmp, data);
            if (Decode(g, File.ReadAllBytes(tmp)) != newText)
            {
                File.Delete(tmp);
                throw new IOException("сейв на диске не совпал с записанным");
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
    }

    /// <summary>Previous save files kept next to slot.ini in &lt;save&gt;\edit-backup\, the last 10.</summary>
    public static class EditBackups
    {
        public const int Keep10 = 10;
        public static Func<DateTime> Clock = delegate { return DateTime.Now; };

        public static void Keep(string dir, string file, byte[] data)
        {
            Directory.CreateDirectory(dir);
            string stamp = Clock().ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
            string target = Path.Combine(dir, stamp + " " + Path.GetFileName(file));
            int n = 2;
            while (File.Exists(target)) target = Path.Combine(dir, stamp + " (" + (n++) + ") " + Path.GetFileName(file));
            FileUtil.WriteDurable(target, data);
            string[] all = Directory.GetFiles(dir);
            Array.Sort(all, StringComparer.Ordinal);
            for (int i = 0; i < all.Length - Keep10; i++)
            {
                try { File.Delete(all[i]); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }
}

namespace PhasmoLauncher
{
    /// <summary>
    /// Point edits in saveData.txt (generation B): {"StringData":[…],"IntData":[…],"FloatData":[…],"BoolData":[…]}.
    /// An int entry is an object inside IntData that holds the key as a string and one integer value.
    /// </summary>
    public sealed class BText
    {
        public string Text;
        public BText(string text) { Text = text; }

        // the IntData array body (between [ and ])
        bool IntArray(out int start, out int end)
        {
            start = end = -1;
            Match m = Regex.Match(Text, "\"IntData\"\\s*:\\s*\\[");
            if (!m.Success) return false;
            start = m.Index + m.Length;
            int depth = 0;
            bool str = false;
            for (int i = start; i < Text.Length; i++)
            {
                char c = Text[i];
                if (str) { if (c == '\\') i++; else if (c == '"') str = false; continue; }
                if (c == '"') str = true;
                else if (c == '[' || c == '{') depth++;
                else if (c == '}') depth--;
                else if (c == ']') { if (depth == 0) { end = i; return true; } depth--; }
            }
            return false;
        }

        Match Entry(string key)
        {
            int s, e;
            if (!IntArray(out s, out e)) return null;
            Regex re = new Regex("\\{[^{}]*\"" + Regex.Escape(key) + "\"[^{}]*\\}");
            MatchCollection all = re.Matches(Text.Substring(s, e - s));
            if (all.Count > 1) throw new InvalidDataException("в saveData.txt ключ " + key + " встречается " + all.Count + " раза");
            return all.Count == 1 ? all[0] : null;
        }

        static readonly Regex Value = new Regex("(?<=:\\s*)-?[0-9]+(?=\\s*[,}])");

        public long? GetInt(string key)
        {
            Match m = Entry(key);
            if (m == null) return null;
            MatchCollection v = Value.Matches(m.Value);
            if (v.Count != 1) throw new InvalidDataException("в saveData.txt у " + key + " не одно число");
            return long.Parse(v[0].Value, CultureInfo.InvariantCulture);
        }

        /// <summary>Changes an int entry; with add, a missing one is appended as Catalog.BIntEntry. false: no entry and no add.</summary>
        public bool SetInt(string key, long value, bool add)
        {
            if (value > int.MaxValue) value = int.MaxValue;
            int s, e;
            Match m = Entry(key);
            if (m == null)
            {
                if (!add) return false;
                if (!IntArray(out s, out e)) throw new InvalidDataException("в saveData.txt нет IntData");
                string entry = string.Format(CultureInfo.InvariantCulture, Catalog.BIntEntry, key, value);
                bool empty = Text.Substring(s, e - s).Trim().Length == 0;
                Text = Text.Substring(0, e) + (empty ? "" : ",") + entry + Text.Substring(e);
                return true;
            }
            IntArray(out s, out e);
            MatchCollection v = Value.Matches(m.Value);
            if (v.Count != 1) throw new InvalidDataException("в saveData.txt у " + key + " не одно число");
            int at = s + m.Index + v[0].Index;
            Text = Text.Substring(0, at) + value.ToString(CultureInfo.InvariantCulture) + Text.Substring(at + v[0].Length);
            return true;
        }
    }
}
