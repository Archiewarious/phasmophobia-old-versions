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

        /// <summary>Text, or null when the file is missing, damaged or locked: templates and the first-run choice don't need it.</summary>
        public static string TextOrNull(SaveLayout L)
        {
            try { return Text(L); }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is System.Security.Cryptography.CryptographicException)) throw;
                Log.Write("Основной сейв не прочитан: " + ex.Message);
                return null;
            }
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

    /// <summary>Kinds of a version's save (slot.ini from=…) besides plain copies; 6л of the save architecture (13.12).</summary>
    public static class SaveKinds
    {
        public const string Mine = "mine";            // «Мой сейв»: built from the fresh main save before every launch, keeps nothing
        public const string MinePlus = "mineplus";    // «Мой сейв + прогресс»: what a game on «Мой сейв» left
        public const string Progress = "progress";    // «Мой прогресс» before 13.12: an ordinary save now
        public const string Standard = "standard";    // template «666 (не бомж)»
        public const string NewGame = "newgame";      // template «0 (бомж)»
        public const string Custom = "custom";        // template «Свой»: level, prestige, money by hand

        public const int Std = 666;
        public const int StdMoney = 666666;

        /// <summary>Templates of «Создать сохранение», in the window's order.</summary>
        public static readonly string[] Templates = { Standard, NewGame, Custom };

        public static string Title(string kind)
        {
            switch (kind)
            {
                case Mine: return "Мой сейв";
                case MinePlus: return "Мой сейв + прогресс";
                case Progress: return "Мой прогресс";
                case Standard: return "666 (не бомж)";
                case NewGame: return "0 (бомж)";
                case Custom: return "Свой";
            }
            return kind;
        }

        /// <summary>Whether «Мой сейв» can be built: 0.9+ from any main save, older versions from its pre-prestige progress.</summary>
        public static bool MineAvailable(SaveGen g, string mainText)
        {
            if (mainText == null || g == SaveGen.Unknown) return false;
            return g == SaveGen.E || MainSave.Old(mainText) != null;
        }

        /// <summary>The save of a version's first run: «Мой сейв» if it can be built, otherwise «0 (бомж)».</summary>
        public static string First(bool mineAvailable) { return mineAvailable ? Mine : NewGame; }

        /// <summary>One line for the create window and the card: "ур. 1781 · 11 562 081 $ · мои предметы".</summary>
        public static string Describe(string kind, SaveGen g, OldProgress old, SaveProgress main)
        {
            CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
            switch (kind)
            {
                case Mine:
                    if (g == SaveGen.E && main != null) return main.Short() + " · из основного перед каждым запуском";
                    if (old == null) return "";
                    return "ур. " + old.LevelFor(g).ToString("#,0", ru) + " · " + old.Money.ToString("#,0", ru) + " $ · мои предметы";
                case Standard: return "ур. 666 · 666 666 $ · по 666 предметов";
                case NewGame: return "ур. 1 · 0 $ · без предметов, как у нового игрока";
                case Custom: return "свои уровень и деньги, предметы из основного";
            }
            return "";
        }

        /// <summary>
        /// Fills a save's game folder for its kind (a new one still in .new-&lt;id&gt;, or «Мой сейв» before a launch).
        /// The folder holds a copy of the main save for «Мой сейв», for D and E templates (0.8+ pulls its cloud backup into
        /// an empty folder or a file it fails to load, 12.12) and is empty for B and C templates.
        /// numbers: for «Свой» only.
        /// </summary>
        public static void Fill(string gameDir, string kind, SaveGen g, BuildFacts f, OldProgress old, SaveProgress numbers)
        {
            if (CrashAt != null) CrashAt("fill");
            string file = SaveAdapter.FileOf(g);
            if (file == null) throw new InvalidOperationException("Не удалось определить формат сейва этой версии.");
            string path = Path.Combine(gameDir, file);
            if (kind == Mine)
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
            if (kind == NewGame && (g == SaveGen.B || g == SaveGen.C)) return;   // an empty folder: the game creates its file with level 1
            long level, prestige = 0, money;
            List<KeyValuePair<string, long>> items = null;   // null: keep the items of the copy
            if (kind == Standard)
            {
                level = Std;
                money = StdMoney;
                items = new List<KeyValuePair<string, long>>();
                foreach (string i in f.Inventory) items.Add(new KeyValuePair<string, long>(i, Std));
                if (items.Count == 0 && File.Exists(path) && g != SaveGen.B)   // E: the build's items aren't listed, take the copy's
                    foreach (string k in new Es3Text(SaveAdapter.Decode(g, File.ReadAllBytes(path))).IntKeys("\\w+Inventory"))
                        items.Add(new KeyValuePair<string, long>(k, Std));
            }
            else if (kind == NewGame)
            {
                level = 1;
                money = 0;
                items = new List<KeyValuePair<string, long>>();
            }
            else if (kind == Custom)
            {
                if (numbers == null) throw new ArgumentException("Для «Свой» нужны уровень и деньги.");
                level = numbers.Level;
                prestige = g == SaveGen.E ? Math.Max(0, numbers.Prestige) : 0;
                money = numbers.Money;
                if (g == SaveGen.B || g == SaveGen.C || g == SaveGen.D) items = old != null ? old.Items : new List<KeyValuePair<string, long>>();
            }
            else throw new InvalidOperationException("Неизвестный вид сейва: " + kind);

            if (g == SaveGen.B || g == SaveGen.C)
            {
                SaveAdapter.WriteFile(path, g, SetCommon(g, Empty(g), level * 100, money, items, f), null);
                return;
            }
            Es3Text e = new Es3Text(File.Exists(path) ? SaveAdapter.Decode(g, File.ReadAllBytes(path)) : Empty(g));
            if (items != null)
            {
                foreach (string k in e.IntKeys("\\w+Inventory")) e.SetInt(k, 0, false);   // items of other versions in the copy
                foreach (KeyValuePair<string, long> i in items)
                {
                    string key = g == SaveGen.D ? KeyIn(f, i.Key) : i.Key;
                    if (key != null) e.SetInt(key, i.Value, true);
                }
            }
            e.SetInt("Experience", 0, true);
            e.SetInt("PlayersMoney", money, true);
            if (g == SaveGen.D)
            {
                e.SetInt("Prestige", 0, true);
                SaveKinds.SetLevelD(e, level);
            }
            else
            {
                e.SetInt("NewLevel", level, true);
                e.SetInt("Prestige", prestige, true);
                long? pi = e.GetInt("PrestigeIndex");
                if (pi.HasValue && pi.Value > prestige) e.SetInt("PrestigeIndex", prestige, false);
            }
            SaveAdapter.WriteFile(path, g, e.Text, null);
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
            if (f.Gen == SaveGen.D)
            {
                // 0.7–0.8: Experience is the progress inside the level, 100 per level. A copy of the main save keeps
                // the current version's value there (12 338 on 13.12.2026), and after a game 0.8.1.7 turned it into
                // +123 levels (22 222 → 22 345). The remainder is what the level-up itself would leave: the level stays as it was.
                long? ex = t.GetInt("Experience");
                if (ex.HasValue && (ex.Value < 0 || ex.Value > 99))
                {
                    long rest = ex.Value < 0 ? 0 : ex.Value % 100;
                    t.SetInt("Experience", rest, false);
                    said.Add("Опыт внутри уровня " + ex.Value.ToString(inv) + " → " + rest.ToString(inv) + ": иначе " + v.Name + " добавила бы уровни");
                }
            }
            if (f.Gen == SaveGen.E)
            {
                long np = t.GetInt("Prestige") ?? 0;
                long? pi = t.GetInt("PrestigeIndex");
                if (pi.HasValue && pi.Value > np) t.SetInt("PrestigeIndex", np, false);
                if (Catalog.ProfileLimitsKnown(v))
                {
                    // a role the build doesn't have (RoleIndex 23 from a newer version): the game can't draw the profile card and throws
                    // NullReferenceException (the lobby cards, the results and the ghost type don't load, the match can't be left). The default role is 0.
                    long? role = t.GetInt("RoleIndex");
                    int maxR = Catalog.MaxRole(v);
                    if (role.HasValue && role.Value > maxR)
                    {
                        t.SetInt("RoleIndex", 0, false);
                        said.Add("Роль профиля " + role.Value.ToString(inv) + " → 0: в " + v.Name + " роли только 0–" + maxR.ToString(inv) + ", иначе карточки и итоги не загрузятся");
                    }
                }
                else
                {
                    // no measured limits for this build: the look of the profile (role, card theme, badge, colours) goes back to the default,
                    // since a save from a newer version can hold an index this build doesn't have
                    List<string> reset = new List<string>();
                    foreach (string k in Catalog.ProfileLookKeys)
                    {
                        long? x = t.GetInt(k);
                        if (x.HasValue && x.Value != 0) { t.SetInt(k, 0, false); reset.Add(k); }
                    }
                    if (reset.Count > 0)
                        said.Add("Оформление профиля (" + string.Join(", ", reset.ToArray()) + ") → по умолчанию: у " + v.Name + " нет проверенных пределов, иначе карточки и итоги могут не загрузиться");
                }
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
        /// Right before the swap, under the session lock: «Мой сейв» is built again from the fresh main save
        /// (a game left there by a crash goes into «Мой сейв + прогресс» first), then Fit. The main save is only read.
        /// Returns what changed, for the log and the window.
        /// </summary>
        public static List<string> BeforeLaunch(SaveLayout L, SaveSlot slot, GameVersion v, string buildDir)
        {
            List<string> said = new List<string>();
            BuildFacts f = SaveAdapter.Detect(buildDir);
            if (f == null || v == null) return said;
            Directory.CreateDirectory(slot.GameDir);
            if (slot.From == SaveKinds.Mine)
            {
                SaveSlot kept = Slots.KeepMine(L, slot.Version, slot.Id);
                if (kept != null) said.Add("прошлая игра на «" + slot.Name + "» сохранена в «" + kept.Name + "»");
                RebuildMine(L, slot, f);
                said.Add("«" + slot.Name + "» собран из основного сейва");
            }
            said.AddRange(Fit(slot.GameDir, v, buildDir, f, Path.Combine(slot.Dir, "edit-backup")));
            try { StatsSync.Push(L, slot, v, buildDir, f); }
            catch (Exception ex)
            {
                // the game still starts; without stats-start.txt nothing goes back after it
                try { File.Delete(Path.Combine(slot.Dir, StatsSync.StartFile)); } catch (Exception) { }
                said.Add("Статистика из актуальной не перенесена: " + ex.Message);
            }
            if (slot.From == SaveKinds.Mine) Slots.MarkMinePending(slot, SaveAdapter.FileOf(f.Gen));
            foreach (string s in said) Log.Write("Перед запуском " + v.Name + ": " + s);
            return said;
        }

        /// <summary>
        /// «Мой сейв»: the version's save file (and the game's .bac) from the main save's folder, or removed if it has none,
        /// then the progress for B–D (E is the copy itself). Throws if there is nothing to build from.
        /// </summary>
        public static void RebuildMine(SaveLayout L, SaveSlot slot, BuildFacts f)
        {
            string file = SaveAdapter.FileOf(f.Gen);
            string mainText = MainSave.Text(L);
            if (!SaveKinds.MineAvailable(f.Gen, mainText))
                throw new InvalidOperationException(mainText == null ? "Основного сейва нет: «Мой сейв» собрать не из чего."
                                                                       : "В основном сейве нет прогресса до престижей: «Мой сейв» собрать не из чего.");
            foreach (string name in new[] { file, file + ".bac" })
            {
                string src = Path.Combine(L.LiveDir, name), dst = Path.Combine(slot.GameDir, name);
                if (File.Exists(src)) FileUtil.AtomicWrite(dst, File.ReadAllBytes(src));
                else if (File.Exists(dst)) File.Delete(dst);
            }
            SaveKinds.Fill(slot.GameDir, SaveKinds.Mine, f.Gen, f, f.Gen == SaveGen.E ? null : MainSave.Old(mainText), null);
        }
    }
}

namespace PhasmoLauncher
{
    /// <summary>Limits of the «Свой» template: level, prestige and money a version accepts.</summary>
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
    }
}
