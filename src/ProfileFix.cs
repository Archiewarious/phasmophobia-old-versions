using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace PhasmoLauncher
{
    /// <summary>A JSON value with where it lies in the file's bytes (strings: the bytes between the quotes).</summary>
    public sealed class JsonNode
    {
        public enum Type { Object, Array, String, Number, Bool, Null }
        public Type Kind;
        public string Text;                                                   // a string's decoded value, a number's or literal's text
        public int Start, End;                                                // bytes [Start, End): for a string, inside the quotes
        public readonly List<KeyValuePair<string, JsonNode>> Members = new List<KeyValuePair<string, JsonNode>>();
        public readonly List<JsonNode> Items = new List<JsonNode>();

        /// <summary>The member of an object, or null. A key that occurs twice is an error, not a guess.</summary>
        public JsonNode this[string key]
        {
            get
            {
                JsonNode r = null;
                foreach (KeyValuePair<string, JsonNode> m in Members)
                    if (m.Key == key)
                    {
                        if (r != null) throw new FormatException("ключ «" + key + "» дважды");
                        r = m.Value;
                    }
                return r;
            }
        }
    }

    /// <summary>
    /// A strict JSON reader over UTF-8 bytes (an optional BOM is skipped) that keeps the byte positions of every value,
    /// so one string can be replaced while every other byte stays as it was. Anything not JSON is a FormatException.
    /// </summary>
    public sealed class JsonSpans
    {
        static readonly Encoding Strict = new UTF8Encoding(false, true);   // broken UTF-8 is an error, not '?'
        readonly byte[] b;
        int p;

        JsonSpans(byte[] bytes) { b = bytes; }

        public static JsonNode Parse(byte[] bytes)
        {
            JsonSpans j = new JsonSpans(bytes);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) j.p = 3;
            try
            {
                JsonNode n = j.Value(0);
                j.Ws();
                if (j.p != bytes.Length) throw j.Bad("лишнее после конца");
                return n;
            }
            catch (DecoderFallbackException) { throw j.Bad("не UTF-8"); }
        }

        FormatException Bad(string what) { return new FormatException("JSON: " + what + " (байт " + p + ")"); }

        void Ws() { while (p < b.Length && (b[p] == ' ' || b[p] == '\t' || b[p] == '\n' || b[p] == '\r')) p++; }

        JsonNode Value(int depth)
        {
            if (depth > 64) throw Bad("слишком глубоко");
            Ws();
            if (p >= b.Length) throw Bad("файл кончился");
            byte c = b[p];
            JsonNode n = new JsonNode();
            if (c == '{')
            {
                n.Kind = JsonNode.Type.Object;
                n.Start = p++;
                Ws();
                if (p < b.Length && b[p] == '}') { n.End = ++p; return n; }
                while (true)
                {
                    Ws();
                    if (p >= b.Length || b[p] != '"') throw Bad("ждал ключ");
                    JsonNode k = Str();
                    Ws();
                    if (p >= b.Length || b[p] != ':') throw Bad("ждал «:»");
                    p++;
                    n.Members.Add(new KeyValuePair<string, JsonNode>(k.Text, Value(depth + 1)));
                    Ws();
                    if (p < b.Length && b[p] == ',') { p++; continue; }
                    if (p < b.Length && b[p] == '}') { n.End = ++p; return n; }
                    throw Bad("ждал «,» или «}»");
                }
            }
            if (c == '[')
            {
                n.Kind = JsonNode.Type.Array;
                n.Start = p++;
                Ws();
                if (p < b.Length && b[p] == ']') { n.End = ++p; return n; }
                while (true)
                {
                    n.Items.Add(Value(depth + 1));
                    Ws();
                    if (p < b.Length && b[p] == ',') { p++; continue; }
                    if (p < b.Length && b[p] == ']') { n.End = ++p; return n; }
                    throw Bad("ждал «,» или «]»");
                }
            }
            if (c == '"') return Str();
            if (Word("true")) { n.Kind = JsonNode.Type.Bool; n.Text = "true"; return n; }
            if (Word("false")) { n.Kind = JsonNode.Type.Bool; n.Text = "false"; return n; }
            if (Word("null")) { n.Kind = JsonNode.Type.Null; return n; }
            if (c == '-' || (c >= '0' && c <= '9'))
            {
                n.Kind = JsonNode.Type.Number;
                n.Start = p;
                while (p < b.Length && "+-0123456789.eE".IndexOf((char)b[p]) >= 0) p++;
                n.End = p;
                n.Text = Encoding.ASCII.GetString(b, n.Start, n.End - n.Start);
                double d;
                if (!double.TryParse(n.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) throw Bad("неверное число");
                return n;
            }
            throw Bad("неожиданный символ");
        }

        bool Word(string w)
        {
            if (p + w.Length > b.Length) return false;
            for (int i = 0; i < w.Length; i++) if (b[p + i] != w[i]) return false;
            p += w.Length;
            return true;
        }

        JsonNode Str()
        {
            JsonNode n = new JsonNode();
            n.Kind = JsonNode.Type.String;
            n.Start = ++p;
            StringBuilder sb = new StringBuilder();
            int run = p;   // start of the plain bytes not yet decoded
            while (true)
            {
                if (p >= b.Length) throw Bad("строка без конца");
                byte c = b[p];
                if (c == '"') break;
                if (c < 0x20) throw Bad("управляющий символ в строке");
                if (c != '\\') { p++; continue; }
                sb.Append(Strict.GetString(b, run, p - run));
                if (p + 1 >= b.Length) throw Bad("строка без конца");
                char e = (char)b[p + 1];
                p += 2;
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        int code;
                        if (p + 4 > b.Length || !int.TryParse(Encoding.ASCII.GetString(b, p, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out code)) throw Bad("неверное \\u");
                        p += 4;
                        sb.Append((char)code);   // a surrogate pair comes as two escapes and ends up whole
                        break;
                    default: throw Bad("неверное экранирование");
                }
                run = p;
            }
            sb.Append(Strict.GetString(b, run, p - run));
            n.End = p++;
            n.Text = sb.ToString();
            return n;
        }
    }

    public enum ProfileState
    {
        None,       // no services file, no Cloud Save / Cloud Code in it, or Unity's services also carry Vivox voice: no row
        Original,   // the game takes the profile from Kinetic's cloud: «Отключить облако Kinetic»
        Fixed,      // the environment name points nowhere: the profile comes from the launcher's save
        Unknown,    // the file is not as expected: nothing is touched
    }

    public sealed class ProfileInfo
    {
        public ProfileState State;
        public string Why;
    }

    /// <summary>
    /// Kinetic's cloud profile over the launcher's save (owner's decision 15.12.2026, checked in the game the same day):
    /// 0.9.x signs in to Unity Gaming Services and takes level and prestige from Kinetic's Cloud Save, over the version's own save
    /// (prestige 22 or level 1695 where the save holds 20 / 999); a prestige the version doesn't know breaks ProfileCard, and
    /// the error inside Photon's dispatch drops the ghost type and the results screen for that player.
    /// The fix points com.unity.services.core.environment-name in StreamingAssets\UnityServicesProjectConfiguration.json to a
    /// name that doesn't exist: the game shows one «Failed to connect to Unity Gaming Services … invalid environment name»
    /// window at start, and after «Принять» plays on the local save. cloud-environment is not touched.
    /// The file is read as JSON; only that string's bytes change. Same copy/verify/rename/journal as the voice (BuildPatch).
    /// </summary>
    public static class ProfileFix
    {
        public const string FileName = "StreamingAssets\\UnityServicesProjectConfiguration.json";
        public const string EnvKey = "com.unity.services.core.environment-name";
        public const string Production = "production", Offline = "phasmo-offline";

        /// <summary>Journal cloud.ini; .orig-cloud is the name of the manual fix, so a build fixed by hand is recognised.</summary>
        public static readonly PatchKind Kind = new PatchKind("Профиль", "cloud.ini", "cloud");

        /// <summary>Where the environment name's value lies, and the parsed file. Throws FormatException if the file is not as expected.</summary>
        static JsonNode EnvValue(byte[] bytes, out JsonNode root, out bool cloud, out bool vivox)
        {
            root = JsonSpans.Parse(bytes);
            cloud = vivox = false;
            if (root.Kind != JsonNode.Type.Object) throw new FormatException("не объект");
            JsonNode keys = root["Keys"], values = root["Values"];
            if (keys == null || values == null || keys.Kind != JsonNode.Type.Array || values.Kind != JsonNode.Type.Array)
                throw new FormatException("нет массивов Keys и Values");
            if (keys.Items.Count != values.Items.Count) throw new FormatException("Keys и Values разной длины");
            int at = -1;
            for (int i = 0; i < keys.Items.Count; i++)
            {
                JsonNode k = keys.Items[i];
                if (k.Kind != JsonNode.Type.String) throw new FormatException("ключ не строка");
                if (k.Text.StartsWith("com.unity.services.cloudsave.", StringComparison.Ordinal) || k.Text.StartsWith("com.unity.services.cloudcode.", StringComparison.Ordinal)) cloud = true;
                if (k.Text.StartsWith("com.unity.services.vivox.", StringComparison.Ordinal)) vivox = true;
                if (k.Text != EnvKey) continue;
                if (at >= 0) throw new FormatException(EnvKey + " дважды");
                at = i;
            }
            if (at < 0) return null;
            JsonNode v = values.Items[at];
            JsonNode s = v.Kind == JsonNode.Type.Object ? v["m_Value"] : null;
            if (s == null || s.Kind != JsonNode.Type.String) throw new FormatException("у " + EnvKey + " нет строки m_Value");
            return s;
        }

        /// <summary>What the file of Phasmophobia_Data says. Only reads.</summary>
        public static ProfileInfo Scan(string dataDir)
        {
            ProfileInfo r = new ProfileInfo();
            string path = Path.Combine(dataDir, FileName);
            if (!File.Exists(path)) { r.State = ProfileState.None; return r; }
            try
            {
                JsonNode root;
                bool cloud, vivox;
                JsonNode s = EnvValue(File.ReadAllBytes(path), out root, out cloud, out vivox);
                if (!cloud) { r.State = ProfileState.None; return r; }
                if (vivox) { r.State = ProfileState.None; r.Why = "сервисы Unity нужны голосу Vivox"; return r; }
                if (s == null) { r.State = ProfileState.Unknown; r.Why = "нет ключа " + EnvKey; return r; }
                if (s.Text == Production) r.State = ProfileState.Original;
                else if (s.Text == Offline) r.State = ProfileState.Fixed;
                else { r.State = ProfileState.Unknown; r.Why = EnvKey + " = «" + s.Text + "»"; }
            }
            catch (FormatException ex) { r.State = ProfileState.Unknown; r.Why = ex.Message; }
            return r;
        }

        /// <summary>The state of a launcher build; None for anything else (Steam's install is never looked at).</summary>
        public static ProfileInfo Detect(string buildDir)
        {
            if (!Builds.InBuildsFolder(buildDir)) return new ProfileInfo();
            ProfileInfo p = Scan(BuildPatch.DataDir(buildDir));
            if (p.Why != null) Log.Write("Профиль " + Path.GetFileName(buildDir) + ": " + Describe(p));
            return p;
        }

        public static string Describe(ProfileInfo p)
        {
            switch (p.State)
            {
                case ProfileState.None: return "облака Kinetic нет" + (p.Why != null ? " (" + p.Why + ")" : "");
                case ProfileState.Original: return "облако Kinetic";
                case ProfileState.Fixed: return "облако Kinetic отключено";
                default: return "устроено иначе: " + p.Why;
            }
        }

        /// <summary>The file with only the environment name's value replaced.</summary>
        public static byte[] Edited(byte[] original, string value)
        {
            JsonNode root;
            bool cloud, vivox;
            JsonNode s = EnvValue(original, out root, out cloud, out vivox);
            if (s == null) throw new FormatException("нет ключа " + EnvKey);
            byte[] nv = Encoding.ASCII.GetBytes(value);
            byte[] r = new byte[original.Length - (s.End - s.Start) + nv.Length];
            Buffer.BlockCopy(original, 0, r, 0, s.Start);
            Buffer.BlockCopy(nv, 0, r, s.Start, nv.Length);
            Buffer.BlockCopy(original, s.End, r, s.Start + nv.Length, original.Length - s.End);
            return r;
        }

        /// <summary>
        /// The copy is parsed again: the environment name is the new value, and every other value of the file is what it was
        /// (compared as parsed JSON, Keys and Values one by one); the bytes before and after the value are the original's.
        /// </summary>
        static void Verify(byte[] original, byte[] copy, string expect)
        {
            JsonNode ro, rc;
            bool c1, v1, c2, v2;
            JsonNode so = EnvValue(original, out ro, out c1, out v1), sc = EnvValue(copy, out rc, out c2, out v2);
            if (sc == null || sc.Text != expect) throw new IOException("в копии " + EnvKey + " не «" + expect + "»");
            int delta = copy.Length - original.Length;
            for (int i = 0; i < so.Start; i++) if (original[i] != copy[i]) throw new IOException("копия отличается до значения, байт " + i);
            for (int i = so.End; i < original.Length; i++) if (original[i] != copy[i + delta]) throw new IOException("копия отличается после значения, байт " + i);
            if (!SameExcept(ro, rc, so)) throw new IOException("в копии изменилось что-то кроме " + EnvKey);
        }

        static bool SameExcept(JsonNode a, JsonNode b, JsonNode skip)
        {
            if (a.Kind != b.Kind) return false;
            if (a == skip) return true;
            if (a.Kind == JsonNode.Type.Object)
            {
                if (a.Members.Count != b.Members.Count) return false;
                for (int i = 0; i < a.Members.Count; i++)
                    if (a.Members[i].Key != b.Members[i].Key || !SameExcept(a.Members[i].Value, b.Members[i].Value, skip)) return false;
                return true;
            }
            if (a.Kind == JsonNode.Type.Array)
            {
                if (a.Items.Count != b.Items.Count) return false;
                for (int i = 0; i < a.Items.Count; i++) if (!SameExcept(a.Items[i], b.Items[i], skip)) return false;
                return true;
            }
            return a.Text == b.Text;
        }

        /// <summary>«Отключить облако Kinetic». Throws InvalidOperationException with a message for the user when it refuses.</summary>
        public static ProfileInfo Fix(string buildDir, Func<string> blocked, Action<int, int> progress)
        {
            return BuildPatch.Exclusive(buildDir, blocked, delegate
            {
                string dataDir = BuildPatch.DataDir(buildDir);
                ProfileInfo p = Scan(dataDir);
                if (p.State == ProfileState.Unknown) throw new InvalidOperationException("Эта версия устроена иначе, файл не тронут: " + p.Why);
                if (p.State != ProfileState.Original) return p;
                BuildPatch.Change(buildDir, Kind, new List<string> { FileName },
                    delegate (string original, string copy) { BuildPatch.WriteCopy(copy, Edited(File.ReadAllBytes(original), Offline)); },
                    delegate (string original, string copy) { Verify(File.ReadAllBytes(original), File.ReadAllBytes(copy), Offline); },
                    progress);
                ProfileInfo after = Scan(dataDir);
                Log.Write("Профиль " + Path.GetFileName(buildDir) + ": облако Kinetic отключено → " + Describe(after));
                return after;
            });
        }

        /// <summary>«Вернуть как было»: the .orig-cloud must be the original (the same file with «production»), then BuildPatch.Undo.</summary>
        public static ProfileInfo Revert(string buildDir, Func<string> blocked, Action<int, int> progress)
        {
            return BuildPatch.Exclusive(buildDir, blocked, delegate
            {
                string dataDir = BuildPatch.DataDir(buildDir);
                string path = Path.Combine(dataDir, FileName), orig = path + Kind.OrigSuffix;
                if (Scan(dataDir).State != ProfileState.Fixed || !File.Exists(orig)) throw new InvalidOperationException("Оригинала (" + Path.GetFileName(orig) + ") рядом нет — вернуть нечего.");
                try { Verify(File.ReadAllBytes(orig), File.ReadAllBytes(path), Offline); }
                catch (Exception ex)
                {
                    if (!(ex is IOException || ex is FormatException)) throw;
                    throw new InvalidOperationException(Path.GetFileName(orig) + " не похож на оригинал этого файла (" + ex.Message + "). Файл не тронут.");
                }
                JsonNode root;
                bool cloud, vivox;
                JsonNode s = EnvValue(File.ReadAllBytes(orig), out root, out cloud, out vivox);
                if (s.Text != Production) throw new InvalidOperationException("В " + Path.GetFileName(orig) + " не «" + Production + "». Файл не тронут.");
                BuildPatch.Undo(buildDir, Kind, new List<string> { FileName }, progress);
                ProfileInfo after = Scan(dataDir);
                Log.Write("Профиль " + Path.GetFileName(buildDir) + ": облако Kinetic как было → " + Describe(after));
                return after;
            });
        }
    }
}
