using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace PhasmoLauncher
{
    /// <summary>What the main save (current version) holds from the years before prestige: myTotalExp and Level.</summary>
    public sealed class OldProgress
    {
        public long Exp;       // myTotalExp, or Level × 100
        public long Level;     // Level, or myTotalExp / 100
        public long Money;
        public List<KeyValuePair<string, long>> Items = new List<KeyValuePair<string, long>>();   // "Tripod" → count

        /// <summary>Level as a version of this generation shows it: B and C from experience, D from Level.</summary>
        public long LevelFor(SaveGen g) { return g == SaveGen.D ? Level : Exp / 100; }
    }

    public static class MainSave
    {
        public static string FilePath(SaveLayout L) { return Path.Combine(L.LiveDir, SaveAdapter.FileDE); }

        /// <summary>Decrypted main SaveFile.txt, or null if there is none.</summary>
        public static string Text(SaveLayout L)
        {
            string p = FilePath(L);
            return File.Exists(p) ? Es3.Decrypt(File.ReadAllBytes(p)) : null;
        }

        /// <summary>Old pre-prestige progress in the main save, or null: no such keys or level 1 (started playing with prestige).</summary>
        public static OldProgress Old(string mainText)
        {
            if (mainText == null) return null;
            Es3Text t = new Es3Text(mainText);
            long? exp = t.GetInt("myTotalExp"), level = t.GetInt(Catalog.LevelKeyD);
            long e = exp ?? 0, l = level ?? 0;
            if (e / 100 <= 1 && l <= 1) return null;
            OldProgress p = new OldProgress();
            p.Exp = exp.HasValue && e > 0 ? e : l * 100;
            p.Level = level.HasValue && l > 0 ? l : e / 100;
            p.Money = t.GetInt("PlayersMoney") ?? 0;
            foreach (string k in t.IntKeys("\\w+Inventory"))
                p.Items.Add(new KeyValuePair<string, long>(k, t.GetInt(k) ?? 0));
            return p;
        }
    }

    /// <summary>The three kinds of a new save (slot.ini from=…) besides plain copies.</summary>
    public static class SaveKinds
    {
        public const string Progress = "progress";    // «Мой прогресс»
        public const string Standard = "standard";    // «Стандартный 666»
        public const string NewGame = "newgame";      // «Новая игра (бомж)»

        public const int Std = 666;
        public const int StdMoney = 666666;

        public static string Title(string kind)
        {
            switch (kind)
            {
                case Progress: return "Мой прогресс";
                case Standard: return "Стандартный 666";
                case NewGame: return "Новая игра (бомж)";
            }
            return kind;
        }

        /// <summary>Kinds a version offers. 0.9+: only «Мой прогресс» (an empty save is replaced from the game's cloud, проверено на 0.10).</summary>
        public static List<string> Offered(SaveGen g, bool hasOld)
        {
            List<string> r = new List<string>();
            if (g == SaveGen.E) { r.Add(Progress); return r; }
            if (hasOld) r.Add(Progress);
            r.Add(Standard);
            r.Add(NewGame);
            return r;
        }

        /// <summary>The suggested choice on the first run: own progress if there is one, otherwise the standard save.</summary>
        public static string Suggested(SaveGen g, bool hasOld)
        {
            return g == SaveGen.E || hasOld ? Progress : Standard;
        }

        /// <summary>One line for the choice window and the card: "ур. 1781 · 11 562 081 $ · мои предметы".</summary>
        public static string Describe(string kind, SaveGen g, OldProgress old, SaveProgress main)
        {
            CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
            switch (kind)
            {
                case Progress:
                    if (g == SaveGen.E && main != null) return main.Short() + " · из актуальной перед каждым запуском";
                    if (old == null) return "";
                    return "ур. " + old.LevelFor(g).ToString("#,0", ru) + " · " + old.Money.ToString("#,0", ru) + " $ · мои предметы";
                case Standard: return "ур. 666 · 666 666 $ · по 666 предметов";
                case NewGame: return "ур. 1 · 0 $ · как у нового игрока";
            }
            return "";
        }

        /// <summary>
        /// Fills a new save's game folder (still in .new-&lt;id&gt;) for its kind. The game folder already holds a copy of
        /// the main save for «Мой прогресс», and is empty otherwise.
        /// </summary>
        public static void Fill(string gameDir, string kind, SaveGen g, BuildFacts f, OldProgress old)
        {
            if (CrashAt != null) CrashAt("fill");
            string file = SaveAdapter.FileOf(g);
            if (file == null) throw new InvalidOperationException("Не удалось определить формат сейва этой версии.");
            string path = Path.Combine(gameDir, file);
            if (kind == Progress)
            {
                if (g == SaveGen.E) return;                              // the copy itself; Fit cuts what the version doesn't know
                if (old == null) throw new InvalidOperationException("В основном сейве нет прогресса до престижей.");
                string text = File.Exists(path) ? SaveAdapter.Decode(g, File.ReadAllBytes(path)) : Empty(g);
                if (g == SaveGen.D)
                {
                    Es3Text t = new Es3Text(text);
                    SaveKinds.SetLevelD(t, old.Level);
                    text = t.Text;
                }
                else text = SetCommon(g, text, old.Exp, old.Money, old.Items, f);
                SaveAdapter.WriteFile(path, g, text, null);
                return;
            }
            if (kind == Standard)
            {
                List<KeyValuePair<string, long>> items = new List<KeyValuePair<string, long>>();
                foreach (string i in f.Inventory) items.Add(new KeyValuePair<string, long>(i, Std));
                string text = g == SaveGen.D && File.Exists(path) ? SaveAdapter.Decode(g, File.ReadAllBytes(path)) : Empty(g);
                if (g == SaveGen.D)
                {
                    Es3Text t = new Es3Text(text);
                    foreach (string k in t.IntKeys("\\w+Inventory")) t.SetInt(k, 0, false);   // items of newer versions in the copy
                    foreach (KeyValuePair<string, long> i in items) t.SetInt(i.Key, i.Value, true);
                    t.SetInt("Prestige", 0, true);
                    t.SetInt("Experience", 0, true);
                    t.SetInt("PlayersMoney", StdMoney, true);
                    SaveKinds.SetLevelD(t, Std);
                    text = t.Text;
                }
                else text = SetCommon(g, text, Std * 100L, StdMoney, items, f);
                SaveAdapter.WriteFile(path, g, text, null);
                return;
            }
            if (kind == NewGame && g == SaveGen.D)
            {
                // not an empty folder: since 0.8.0.0 the game has its own cloud backup and pulls it into an empty folder,
                // and into a file it fails to load (a file of a few keys, 12.12): a copy of the main save with the progress at zero
                Es3Text t = new Es3Text(File.Exists(path) ? SaveAdapter.Decode(g, File.ReadAllBytes(path)) : Empty(g));
                foreach (string k in t.IntKeys("\\w+Inventory")) t.SetInt(k, 0, false);
                t.SetInt("Prestige", 0, true);
                t.SetInt("PlayersMoney", 0, true);
                t.SetInt("Experience", 0, true);
                SaveKinds.SetLevelD(t, 1);
                SaveAdapter.WriteFile(path, g, t.Text, null);
            }
            // B and C «Новая игра»: an empty folder, the game creates its file with level 1
        }

        static string Empty(SaveGen g)
        {
            return g == SaveGen.B ? "{\"StringData\":[],\"IntData\":[],\"FloatData\":[],\"BoolData\":[]}" : "{\n}";
        }

        /// <summary>
        /// D level: Level, and myTotalExp (level × 100) if the save has it. 0.8.1.7 shows the larger of the two:
        /// a copy of the main save with Level 1 and myTotalExp 178140 showed level 1781 (12.12).
        /// </summary>
        public static void SetLevelD(Es3Text t, long level)
        {
            t.SetInt(Catalog.LevelKeyD, level, true);
            t.SetInt("myTotalExp", level * 100, false);
        }

        /// <summary>Test hook: called with "fill" before a new save is filled.</summary>
        public static Action<string> CrashAt;

        /// <summary>B and C: experience, money and the items the version knows (under the key spelling of the version).</summary>
        static string SetCommon(SaveGen g, string text, long exp, long money, List<KeyValuePair<string, long>> items, BuildFacts f)
        {
            if (g == SaveGen.B)
            {
                BText b = new BText(text);
                b.SetInt("myTotalExp", exp, true);
                b.SetInt("PlayersMoney", money, true);
                foreach (KeyValuePair<string, long> i in items)
                {
                    string key = KeyIn(f, i.Key);
                    if (key != null) b.SetInt(key, i.Value, true);
                }
                return b.Text;
            }
            Es3Text t = new Es3Text(text);
            foreach (KeyValuePair<string, long> i in items)
            {
                string key = KeyIn(f, i.Key);
                if (key != null) t.SetInt(key, i.Value, true);
            }
            t.SetInt("myTotalExp", exp, true);
            t.SetInt("PlayersMoney", money, true);
            return t.Text;
        }

        /// <summary>The version's own key for an item key of another version; null: the version has no such item.</summary>
        static string KeyIn(BuildFacts f, string key)
        {
            string item = Catalog.ItemOfKey(key);
            foreach (string k in f.Inventory) if (Catalog.ItemOfKey(k) == item) return k;
            return null;
        }
    }

    /// <summary>Fit: the version's save within the version's limits. Everything else stays as it is.</summary>
    public static class SaveFit
    {
        /// <summary>
        /// Brings the save in gameDir to what version v knows: prestige (0 before 0.9, 20 before 0.17), PrestigeIndex,
        /// level 999 in 0.9.x, and statistics without ghosts and maps the version doesn't have.
        /// Returns human-readable lines of what changed (empty: the file was not touched).
        /// </summary>
        public static List<string> Fit(string gameDir, GameVersion v, string buildDir, BuildFacts f, string editBackupDir)
        {
            List<string> said = new List<string>();
            if (f == null || (f.Gen != SaveGen.D && f.Gen != SaveGen.E)) return said;
            string path = Path.Combine(gameDir, SaveAdapter.FileDE);
            if (!File.Exists(path)) return said;
            Es3Text t = new Es3Text(Es3.Decrypt(File.ReadAllBytes(path)));
            CultureInfo inv = CultureInfo.InvariantCulture;

            int maxP = Catalog.MaxPrestige(v, f.Gen);
            long? p = t.GetInt("Prestige");
            if (p.HasValue && p.Value > maxP)
            {
                t.SetInt("Prestige", maxP, false);
                said.Add(maxP == 0 ? "Престиж " + p.Value.ToString(inv) + " → 0: в " + v.Name + " престижей ещё нет"
                                   : "Престиж " + p.Value.ToString(inv) + " → " + maxP.ToString(inv) + ": больше эта версия не знает");
            }
            if (f.Gen == SaveGen.E)
            {
                long np = t.GetInt("Prestige") ?? 0;
                long? pi = t.GetInt("PrestigeIndex");
                if (pi.HasValue && pi.Value > np) t.SetInt("PrestigeIndex", np, false);
                int maxL = Catalog.MaxLevel(v, f.Gen);
                long? lv = t.GetInt("NewLevel");
                if (lv.HasValue && lv.Value > maxL)
                {
                    t.SetInt("NewLevel", maxL, false);
                    if (Catalog.ZeroExpWhenLevelCut) t.SetInt("Experience", 0, false);
                    said.Add("Уровень " + lv.Value.ToString(inv) + " → " + maxL.ToString(inv) + ": больше эта версия не знает");
                }
            }

            // statistics: drop ghosts and maps the version doesn't have
            List<string> ghostNames = new List<string>();
            foreach (string d in Catalog.GhostDicts)
            {
                if (!f.Dicts.Contains(d)) continue;
                List<KeyValuePair<string, long>> items = t.GetDict(d);
                if (items != null) foreach (KeyValuePair<string, long> i in items) ghostNames.Add(i.Key);
            }
            SaveAdapter.CheckGhosts(buildDir, f, ghostNames);
            HashSet<string> goneGhosts = new HashSet<string>();
            foreach (string d in Catalog.GhostDicts)
            {
                if (!f.Dicts.Contains(d)) continue;
                List<KeyValuePair<string, long>> items = t.GetDict(d);
                if (items == null) continue;
                List<KeyValuePair<string, long>> keep = items.FindAll(delegate (KeyValuePair<string, long> i) { return f.GhostsKnown.Contains(i.Key); });
                foreach (KeyValuePair<string, long> i in items) if (!f.GhostsKnown.Contains(i.Key)) goneGhosts.Add(i.Key);
                if (keep.Count != items.Count) t.SetDict(d, keep);
            }
            int goneMaps = 0;
            if (f.Dicts.Contains("playedMaps"))
            {
                List<KeyValuePair<string, long>> maps = t.GetDict("playedMaps");
                if (maps != null)
                {
                    List<KeyValuePair<string, long>> keep = maps.FindAll(delegate (KeyValuePair<string, long> m) { return KnowsMap(v, m.Key); });
                    goneMaps = maps.Count - keep.Count;
                    if (goneMaps > 0) t.SetDict("playedMaps", keep);
                }
            }
            if (goneGhosts.Count > 0 || goneMaps > 0)
            {
                string what = goneGhosts.Count > 0 ? Plural(goneGhosts.Count, "призрак", "призрака", "призраков") : "";
                if (goneMaps > 0) what += (what.Length > 0 ? " и " : "") + Plural(goneMaps, "карта", "карты", "карт");
                said.Add("Статистика: убраны " + what + ", которых нет в " + v.Name);
            }

            SaveAdapter.WriteFile(path, f.Gen, t.Text, editBackupDir);
            return said;
        }

        static bool KnowsMap(GameVersion v, string key)
        {
            int n;
            return int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && Catalog.KnowsMap(v, n);
        }

        public static string Plural(long n, string one, string few, string many)
        {
            long m10 = n % 10, m100 = n % 100;
            string w = m10 == 1 && m100 != 11 ? one : m10 >= 2 && m10 <= 4 && (m100 < 12 || m100 > 14) ? few : many;
            return n.ToString(CultureInfo.InvariantCulture) + " " + w;
        }

        /// <summary>
        /// Right before the swap, under the session lock: «Мой прогресс» of 0.9+ takes the main SaveFile.txt again,
        /// then Fit. The main save is only read. Returns what changed, for the log and the window.
        /// </summary>
        public static List<string> BeforeLaunch(SaveLayout L, SaveSlot slot, GameVersion v, string buildDir)
        {
            List<string> said = new List<string>();
            BuildFacts f = SaveAdapter.Detect(buildDir);
            if (f == null || v == null) return said;
            Directory.CreateDirectory(slot.GameDir);
            if (slot.From == SaveKinds.Progress && f.Gen == SaveGen.E)
            {
                // fresh from the main save every time: SaveFile.txt and the game's own .bac; no edit-backup, it is rebuilt anyway
                foreach (string name in new[] { SaveAdapter.FileDE, SaveAdapter.FileDE + ".bac" })
                {
                    string src = Path.Combine(L.LiveDir, name), dst = Path.Combine(slot.GameDir, name);
                    if (!File.Exists(src)) continue;
                    FileUtil.AtomicWrite(dst, File.ReadAllBytes(src));
                }
                said.Add("«" + slot.Name + "» взят из актуальной версии");
            }
            said.AddRange(Fit(slot.GameDir, v, buildDir, f, Path.Combine(slot.Dir, "edit-backup")));
            try { StatsSync.Push(L, slot, v, buildDir, f); }
            catch (Exception ex)
            {
                // the game still starts; without stats-start.txt nothing goes back after it
                try { File.Delete(Path.Combine(slot.Dir, StatsSync.StartFile)); } catch (Exception) { }
                said.Add("Статистика из актуальной не перенесена: " + ex.Message);
            }
            foreach (string s in said) Log.Write("Перед запуском " + v.Name + ": " + s);
            return said;
        }
    }
}

namespace PhasmoLauncher
{
    /// <summary>«Изменить»: level, prestige and money of a version's save, within the version's limits.</summary>
    public static class SaveEdit
    {
        /// <summary>Highest values the edit window accepts for a version.</summary>
        public static void Limits(GameVersion v, SaveGen g, out long maxLevel, out long maxPrestige)
        {
            maxLevel = g == SaveGen.E ? Catalog.MaxLevel(v, g) : g == SaveGen.D ? int.MaxValue : int.MaxValue / 100;
            maxPrestige = Catalog.MaxPrestige(v, g);
        }

        /// <summary>null: the values fit; otherwise what is wrong.</summary>
        public static string Check(GameVersion v, SaveGen g, long level, long prestige, long money)
        {
            long maxL, maxP;
            Limits(v, g, out maxL, out maxP);
            if (level < 1 || level > maxL) return "Уровень: от 1 до " + maxL.ToString("#,0", CultureInfo.GetCultureInfo("ru-RU")) + ".";
            if (g == SaveGen.E && (prestige < 0 || prestige > maxP)) return "Престиж: от 0 до " + maxP.ToString(CultureInfo.InvariantCulture) + ".";
            if (money < 0 || money > int.MaxValue) return "Деньги: от 0 до " + int.MaxValue.ToString("#,0", CultureInfo.GetCultureInfo("ru-RU")) + ".";
            return null;
        }

        /// <summary>
        /// Never changes the save itself: the numbers go into a new copy «Копия «X»», which becomes the selected save
        /// (the owner's rule, 13.12: an edit must not overwrite a save). The same numbers change nothing.
        /// Returns the id of the save that has the numbers.
        /// </summary>
        public static string Apply(SaveLayout L, GameVersion v, string buildDir, string slotId, long level, long prestige, long money)
        {
            BuildFacts f = SaveAdapter.Detect(buildDir);
            if (f == null || f.Gen == SaveGen.Unknown) throw new IOException("Не удалось определить формат сейва версии " + v.Name + ".");
            string why = Check(v, f.Gen, level, prestige, money);
            if (why != null) throw new ArgumentException(why);
            return Slots.Exclusive(L, delegate
            {
                SaveSlot s = Slots.Find(L, v.Name, slotId);
                if (s == null) throw new IOException("Сейва больше нет.");
                string path = Path.Combine(s.GameDir, SaveAdapter.FileOf(f.Gen));
                string text = Compose(path, f.Gen, level, prestige, money);
                if (File.Exists(path) && Decoded(path, f.Gen) == text) return s.Id;   // the same numbers: nothing to do
                // the original stays as it was: the numbers go into a new copy, which becomes the selected save
                SaveSlot copy = Slots.CreateCopy(L, v.Name, s.Id, true);
                Log.Write("Изменить «" + s.Name + "»: новые цифры записаны в копию «" + copy.Name + "», оригинал не тронут");
                Write(copy, f, level, prestige, money);
                return copy.Id;
            });
        }

        static string Decoded(string path, SaveGen g)
        {
            try { return SaveAdapter.Decode(g, File.ReadAllBytes(path)); }
            catch (InvalidDataException) { return null; }
        }

        /// <summary>The save's text with the new numbers (the file as it is, or an empty save).</summary>
        static string Compose(string path, SaveGen g, long level, long prestige, long money)
        {
            string text = File.Exists(path) ? SaveAdapter.Decode(g, File.ReadAllBytes(path)) : (g == SaveGen.B ? "{\"StringData\":[],\"IntData\":[],\"FloatData\":[],\"BoolData\":[]}" : "{\n}");
            if (g == SaveGen.B)
            {
                BText b = new BText(text);
                b.SetInt("myTotalExp", level * 100, true);
                b.SetInt("PlayersMoney", money, true);
                text = b.Text;
            }
            else
            {
                Es3Text t = new Es3Text(text);
                switch (g)
                {
                    case SaveGen.C:
                        t.SetInt("myTotalExp", level * 100, true);
                        break;
                    case SaveGen.D:
                        SaveKinds.SetLevelD(t, level);
                        break;
                    default:
                        long old = t.GetInt("NewLevel") ?? 0;
                        t.SetInt("NewLevel", level, true);
                        if (old != level) t.SetInt("Experience", 0, false);   // experience belongs to the old level
                        t.SetInt("Prestige", prestige, true);
                        long? pi = t.GetInt("PrestigeIndex");
                        if (pi.HasValue && pi.Value > prestige) t.SetInt("PrestigeIndex", prestige, false);
                        break;
                }
                t.SetInt("PlayersMoney", money, true);
                text = t.Text;
            }
            return text;
        }

        static void Write(SaveSlot s, BuildFacts f, long level, long prestige, long money)
        {
            SaveGen g = f.Gen;
            string path = Path.Combine(s.GameDir, SaveAdapter.FileOf(g));
            string text = Compose(path, g, level, prestige, money);
            Directory.CreateDirectory(s.GameDir);
            if (SaveAdapter.WriteFile(path, g, text, Path.Combine(s.Dir, "edit-backup")))
                Log.Write("Сейв «" + s.Name + "» изменён: ур. " + level + (g == SaveGen.E ? ", престиж " + prestige : "") + ", деньги " + money);
        }
    }
}
