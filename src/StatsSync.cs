using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;

namespace PhasmoLauncher
{
    /// <summary>
    /// Statistics shared by all versions (D and E): before a launch the counters of the main save go into the version's
    /// save (stats-start.txt keeps what was written); after the game what grew is added to the main save, after a backup,
    /// through the stats.ini journal (hash of the main save before and after), so a crash gives neither loss nor double count.
    /// Only statistics: level, experience, prestige, money and items never go back.
    /// </summary>
    public static class StatsSync
    {
        public const string StartFile = "stats-start.txt";
        public const string JournalFile = "stats.ini";

        /// <summary>Counters and dictionaries of one save, as numbers.</summary>
        public sealed class Snapshot
        {
            public readonly Dictionary<string, double> N = new Dictionary<string, double>(StringComparer.Ordinal);
            public readonly Dictionary<string, bool> Float = new Dictionary<string, bool>(StringComparer.Ordinal);
            public readonly Dictionary<string, List<KeyValuePair<string, long>>> D = new Dictionary<string, List<KeyValuePair<string, long>>>(StringComparer.Ordinal);
            public bool Empty { get { return N.Count == 0 && D.Count == 0; } }
            public int Count
            {
                get
                {
                    int n = N.Count;
                    foreach (List<KeyValuePair<string, long>> d in D.Values) n += d.Count;
                    return n;
                }
            }
        }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>The «Переносить статистику в актуальную версию» checkbox, off by default.</summary>
        public static bool Enabled(SaveLayout L)
        {
            return Ini.Load(Path.Combine(L.DataDir, "settings.ini")).Get("settings", "statsSync", "0") == "1";
        }

        static bool Takes(BuildFacts f) { return f != null && (f.Gen == SaveGen.D || f.Gen == SaveGen.E) && (f.Stats.Count > 0 || f.Dicts.Count > 0); }

        /// <summary>What the version knows of a save's statistics. filter: drop ghosts and maps the version doesn't have.</summary>
        static Snapshot Take(Es3Text t, BuildFacts f, GameVersion v, bool filter)
        {
            Snapshot s = new Snapshot();
            foreach (string k in f.Stats)
            {
                double val;
                bool isFloat;
                if (!t.GetNumber(k, out val, out isFloat)) continue;
                s.N[k] = val;
                s.Float[k] = isFloat;
            }
            foreach (string d in f.Dicts)
            {
                List<KeyValuePair<string, long>> items = t.GetDict(d);
                if (items == null) continue;
                if (filter)
                {
                    if (d == "playedMaps")
                        items = items.FindAll(delegate (KeyValuePair<string, long> m)
                        {
                            int n;
                            return int.TryParse(m.Key, NumberStyles.Integer, Inv, out n) && Catalog.KnowsMap(v, n);
                        });
                    else items = items.FindAll(delegate (KeyValuePair<string, long> g) { return f.GhostsKnown.Contains(g.Key); });
                }
                s.D[d] = items;
            }
            return s;
        }

        static Ini ToIni(Snapshot s)
        {
            Ini i = new Ini();
            foreach (KeyValuePair<string, double> n in s.N) i.Set(s.Float[n.Key] ? "float" : "int", n.Key, n.Value.ToString("R", Inv));
            foreach (KeyValuePair<string, List<KeyValuePair<string, long>>> d in s.D)
            {
                i.Set("dicts", d.Key, d.Value.Count);
                foreach (KeyValuePair<string, long> e in d.Value) i.Set("d:" + d.Key, e.Key, e.Value);
            }
            return i;
        }

        static Snapshot FromIni(Ini i)
        {
            Snapshot s = new Snapshot();
            foreach (string sec in new[] { "int", "float" })
                foreach (string k in i.Keys(sec))
                {
                    double v;
                    if (!double.TryParse(i.Get(sec, k), NumberStyles.Float, Inv, out v)) continue;
                    s.N[k] = v;
                    s.Float[k] = sec == "float";
                }
            foreach (string d in i.Keys("dicts"))
            {
                List<KeyValuePair<string, long>> items = new List<KeyValuePair<string, long>>();
                foreach (string k in i.Keys("d:" + d)) items.Add(new KeyValuePair<string, long>(k, i.GetLong("d:" + d, k, 0)));
                s.D[d] = items;
            }
            return s;
        }

        static string Hash(byte[] b)
        {
            using (SHA256 sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(b)).Replace("-", "");
        }

        // ------------------------------------------------------------ there

        /// <summary>
        /// Before a launch, after Fit: the main save's counters (those the version knows) over the version's own,
        /// and stats-start.txt next to slot.ini. The main save is only read.
        /// </summary>
        public static void Push(SaveLayout L, SaveSlot slot, GameVersion v, string buildDir, BuildFacts f)
        {
            string start = Path.Combine(slot.Dir, StartFile);
            if (File.Exists(start)) File.Delete(start);   // left from a session that never came back: that difference is lost, not counted twice
            if (!Takes(f) || !Enabled(L)) return;
            string mainText = MainSave.Text(L);
            if (mainText == null) return;
            Es3Text main = new Es3Text(mainText);
            List<string> names = new List<string>();
            foreach (string d in Catalog.GhostDicts)
            {
                List<KeyValuePair<string, long>> items = f.Dicts.Contains(d) ? main.GetDict(d) : null;
                if (items != null) foreach (KeyValuePair<string, long> i in items) names.Add(i.Key);
            }
            SaveAdapter.CheckGhosts(buildDir, f, names);
            Snapshot s = Take(main, f, v, true);
            if (s.Empty) return;

            string path = Path.Combine(slot.GameDir, SaveAdapter.FileDE);
            Es3Text t = new Es3Text(File.Exists(path) ? Es3.Decrypt(File.ReadAllBytes(path)) : "{\n}");
            foreach (KeyValuePair<string, double> n in s.N)
                if (!t.SetNumber(n.Key, n.Value)) t.InsertNumber(n.Key, s.Float[n.Key], n.Value);
            foreach (KeyValuePair<string, List<KeyValuePair<string, long>>> d in s.D)
                if (!t.SetDict(d.Key, d.Value)) t.InsertDict(d.Key, main.TypeOf(d.Key), d.Value);
            Directory.CreateDirectory(slot.GameDir);
            SaveAdapter.WriteFile(path, f.Gen, t.Text, null);
            // what the version starts with, read back from what was written (types of the version's own file)
            ToIni(Take(t, f, v, false)).Save(start);
            Log.Write("Статистика в «" + slot.Name + "» " + v.Name + ": " + s.Count + " значений из основного сейва");
        }

        // ------------------------------------------------------------ back

        /// <summary>
        /// After the game, with the main save back in place: what grew in the version's save since stats-start.txt is added
        /// to the main save. Returns a line for the window, or null if nothing was added.
        /// </summary>
        public static string Pull(SaveLayout L, SaveSlot slot, GameVersion v, string buildDir)
        {
            string done = Recover(L);
            string start = Path.Combine(slot.Dir, StartFile);
            if (!File.Exists(start)) return done;
            if (!Enabled(L)) { File.Delete(start); return done; }
            BuildFacts f = SaveAdapter.Detect(buildDir);
            string path = Path.Combine(slot.GameDir, SaveAdapter.FileDE);
            if (!Takes(f) || !File.Exists(path) || !File.Exists(MainSave.FilePath(L))) { File.Delete(start); return done; }

            // the game threw our file away and took its cloud backup: the counters there are not this session's game
            string log = Path.Combine(slot.GameDir, "Player.log");
            if (File.Exists(log) && GameLog.Analyze(File.ReadAllText(log)).FromCloud)
            {
                File.Delete(start);
                Log.Write("Статистика " + v.Name + " не перенесена: игра взяла сейв из облака");
                string skip = "Статистика из " + v.Name + " не перенесена: игра взяла сейв из облака";
                return done == null ? skip : done + ". " + skip;
            }
            Snapshot s0 = FromIni(Ini.Load(start));
            // filtered like the start: ghosts and maps the version doesn't know are never "new" (a cloud copy has them all)
            Snapshot s1 = Take(new Es3Text(Es3.Decrypt(File.ReadAllBytes(path))), f, v, true);
            Snapshot diff = Diff(s0, s1);
            if (diff.Empty)
            {
                File.Delete(start);
                Log.Write("Статистика " + v.Name + " не изменилась: основной сейв не тронут");
                return done;
            }
            string line = Apply(L, v.Name, start, diff);
            return done == null ? line : done + ". " + line;
        }

        /// <summary>Only what grew: a counter that went down or disappeared is skipped.</summary>
        public static Snapshot Diff(Snapshot before, Snapshot now)
        {
            Snapshot d = new Snapshot();
            foreach (KeyValuePair<string, double> n in now.N)
            {
                double b;
                if (!before.N.TryGetValue(n.Key, out b)) continue;
                if (n.Value - b > 0)
                {
                    d.N[n.Key] = n.Value - b;
                    d.Float[n.Key] = now.Float[n.Key];
                }
            }
            foreach (KeyValuePair<string, List<KeyValuePair<string, long>>> dict in now.D)
            {
                Dictionary<string, long> was = new Dictionary<string, long>(StringComparer.Ordinal);
                List<KeyValuePair<string, long>> b;
                if (before.D.TryGetValue(dict.Key, out b)) foreach (KeyValuePair<string, long> e in b) was[e.Key] = e.Value;
                List<KeyValuePair<string, long>> grew = new List<KeyValuePair<string, long>>();
                foreach (KeyValuePair<string, long> e in dict.Value)
                {
                    long w;
                    was.TryGetValue(e.Key, out w);
                    if (e.Value - w > 0) grew.Add(new KeyValuePair<string, long>(e.Key, e.Value - w));
                }
                if (grew.Count > 0) d.D[dict.Key] = grew;
            }
            return d;
        }

        /// <summary>Adds the difference to the main save: backup, journal, .tmp, flush, check, swap.</summary>
        static string Apply(SaveLayout L, string version, string startFile, Snapshot diff)
        {
            string main = MainSave.FilePath(L);
            byte[] before = File.ReadAllBytes(main);
            Es3Text t = new Es3Text(Es3.Decrypt(before));
            int added = 0;
            foreach (KeyValuePair<string, double> n in diff.N)
            {
                double val;
                bool isFloat;
                if (t.GetNumber(n.Key, out val, out isFloat)) { t.SetNumber(n.Key, val + n.Value); added++; }
                else { t.InsertNumber(n.Key, diff.Float[n.Key], n.Value); added++; }
            }
            foreach (KeyValuePair<string, List<KeyValuePair<string, long>>> d in diff.D)
            {
                List<KeyValuePair<string, long>> items = t.GetDict(d.Key);
                if (items == null) { Log.Write("Статистика: в основном сейве нет " + d.Key + ", пропущено"); continue; }
                foreach (KeyValuePair<string, long> e in d.Value)
                {
                    int i = items.FindIndex(delegate (KeyValuePair<string, long> x) { return x.Key == e.Key; });
                    if (i >= 0) items[i] = new KeyValuePair<string, long>(e.Key, items[i].Value + e.Value);
                    else items.Add(e);
                    added++;
                }
                t.SetDict(d.Key, items);
            }
            byte[] after = Es3.Encrypt(t.Text);

            Backups.MaybeBackup(L, "перед статистикой из " + version);
            Ini j = ToIni(diff);
            j.Set("stats", "version", version);
            j.Set("stats", "before", Hash(before));
            j.Set("stats", "after", Hash(after));
            j.Set("stats", "start", startFile ?? "");
            Directory.CreateDirectory(L.DataDir);
            string journal = Path.Combine(L.DataDir, JournalFile);
            j.Save(journal);
            Point("stats-journal");
            SaveAdapter.WriteBytes(main, SaveGen.E, after, t.Text);
            Point("stats-written");
            if (!string.IsNullOrEmpty(startFile) && File.Exists(startFile)) File.Delete(startFile);
            File.Delete(journal);
            string line = "Статистика из " + version + " добавлена в актуальную версию (" + SaveFit.Plural(added, "значение", "значения", "значений") + ")";
            Log.Write(line);
            return line;
        }

        /// <summary>
        /// Finishes an interrupted transfer: the main save already has it (hash "after") — clean up; still as before — add again;
        /// changed by someone else — do nothing and say so. null: nothing to say.
        /// </summary>
        public static string Recover(SaveLayout L)
        {
            string journal = Path.Combine(L.DataDir, JournalFile);
            if (!File.Exists(journal)) return null;
            Ini j = Ini.Load(journal);
            string version = j.Get("stats", "version", "?");
            string start = j.Get("stats", "start", "");
            string main = MainSave.FilePath(L);
            string h = File.Exists(main) ? Hash(File.ReadAllBytes(main)) : "";
            if (h == j.Get("stats", "after"))
            {
                if (start.Length > 0 && File.Exists(start)) File.Delete(start);
                File.Delete(journal);
                Log.Write("Статистика из " + version + ": перенос уже был закончен");
                return null;
            }
            if (h == j.Get("stats", "before"))
            {
                Log.Write("Статистика из " + version + ": перенос прервался, повторяю");
                return Apply(L, version, start.Length > 0 ? start : null, FromIni(j));
            }
            if (start.Length > 0 && File.Exists(start)) File.Delete(start);
            File.Delete(journal);
            string line = "Статистика из " + version + " не перенесена: основной сейв изменился, пока перенос был прерван";
            Log.Write(line);
            return line;
        }

        /// <summary>Test hook: throws at a named point to simulate a crash.</summary>
        public static Action<string> CrashAt;
        static void Point(string name) { if (CrashAt != null) CrashAt(name); }
    }
}
