using System;
using System.Collections.Generic;
using System.Globalization;

namespace PhasmoLauncher
{
    /// <summary>One Phasmophobia build from depot 739631.</summary>
    public sealed class GameVersion
    {
        public string Name;
        public string Date;        // as in the table: dd.MM.yyyy or MM.yyyy
        public string Build;       // as in the table: 27241650, ~20876084 or ?
        public string Manifest;
        public string Description;
        public DateTime SortDate;

        public int Year { get { return SortDate.Year; } }

        /// <summary>"15 авг": for a list row (the year is shown in the group header).</summary>
        public string DayMonth { get { return Catalog.DayMonthShort(Date); } }

        /// <summary>"Вышла 15 августа 2024": for the side panel.</summary>
        public string Released { get { return Catalog.ReleasedText(Date); } }

        public string Command
        {
            get { return "download_depot " + Catalog.AppId + " " + Catalog.DepotId + " " + Manifest; }
        }

        /// <summary>Builds before 29.10.2020 are solo only.</summary>
        public bool SoloOnly { get { return SortDate < new DateTime(2020, 10, 29); } }

        /// <summary>Before 0.6.2.0 (10.06.2022) voice works only through Windows speech recognition.</summary>
        public bool WindowsVoiceOnly { get { return SortDate < new DateTime(2022, 6, 10); } }

        /// <summary>Estimated download size, bytes.</summary>
        public long SpaceEstimate
        {
            get
            {
                const long GB = 1024L * 1024 * 1024;
                if (SortDate >= new DateTime(2026, 11, 24)) return 50 * GB;   // 0.20 and newer
                if (SortDate.Year >= 2023) return 35 * GB;
                return 15 * GB;
            }
        }

        public override string ToString() { return Name; }
    }

    public static class Catalog
    {
        public const string AppId = "739630";
        public const string DepotId = "739631";

        // Default stars for a new user: four picks plus the starred rows of the "main versions" table.
        // After that everyone keeps their own list (Favorites, settings.ini).
        public static readonly string[] DefaultStars = { "0.6.3.1", "0.8.1.7", "0.10.1.2", "0.11.x", "0.16.1.2", "0.19.1.x" };

        static readonly string[] MonShort = { "янв", "фев", "мар", "апр", "мая", "июн", "июл", "авг", "сен", "окт", "ноя", "дек" };
        static readonly string[] MonGen = { "января", "февраля", "марта", "апреля", "мая", "июня", "июля", "августа", "сентября", "октября", "ноября", "декабря" };
        static readonly string[] MonIn = { "январе", "феврале", "марте", "апреле", "мае", "июне", "июле", "августе", "сентябре", "октябре", "ноябре", "декабре" };

        /// <summary>Date from the table: day (0 if only the month is known), month, year. false: can't parse.</summary>
        static bool SplitDate(string s, out int day, out int month, out int year)
        {
            DateTime d;
            day = month = year = 0;
            if (DateTime.TryParseExact(s, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) { day = d.Day; month = d.Month; year = d.Year; return true; }
            if (DateTime.TryParseExact(s, "MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) { month = d.Month; year = d.Year; return true; }
            return false;
        }

        /// <summary>"15 авг", "1 мая"; month only: "сен"; unparsable: empty.</summary>
        public static string DayMonthShort(string date)
        {
            int d, m, y;
            if (!SplitDate(date, out d, out m, out y)) return "";
            return d > 0 ? d.ToString(CultureInfo.InvariantCulture) + " " + MonShort[m - 1] : MonShort[m - 1];
        }

        /// <summary>"Вышла 15 августа 2024"; month only: "Вышла в сентябре 2025"; unparsable: empty.</summary>
        public static string ReleasedText(string date)
        {
            int d, m, y;
            if (!SplitDate(date, out d, out m, out y)) return "";
            string ys = y.ToString(CultureInfo.InvariantCulture);
            return d > 0 ? "Вышла " + d.ToString(CultureInfo.InvariantCulture) + " " + MonGen[m - 1] + " " + ys : "Вышла в " + MonIn[m - 1] + " " + ys;
        }

        static List<GameVersion> all;

        /// <summary>All versions, newest first (table order).</summary>
        public static List<GameVersion> All
        {
            get
            {
                if (all == null) all = Build();
                return all;
            }
        }

        public static GameVersion Find(string name)
        {
            foreach (GameVersion v in All)
                if (string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)) return v;
            return null;
        }

        public static GameVersion FindByBuildId(string buildId)
        {
            if (string.IsNullOrEmpty(buildId)) return null;
            foreach (GameVersion v in All)
                if (v.Build == buildId) return v;
            return null;
        }

        public static GameVersion FindByManifest(string manifest)
        {
            if (string.IsNullOrEmpty(manifest)) return null;
            foreach (GameVersion v in All)
                if (v.Manifest == manifest) return v;
            return null;
        }

        public static DateTime ParseDate(string s)
        {
            DateTime d;
            if (DateTime.TryParseExact(s, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return d;
            if (DateTime.TryParseExact(s, "MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return d;
            return DateTime.MinValue;
        }

        // ------------------------------------------------------------ saves (ARCHITECTURE.md, "Save formats")
        // Values marked "не проверено" come from patch notes or reasoning, not from a game run: each is one line to fix.

        static readonly DateTime FirstD = new DateTime(2022, 9, 27);    // 0.7.0.0: SaveFile.txt with Level (by the file 0.8.1.7 writes)
        static readonly DateTime FirstE = new DateTime(2023, 8, 17);    // 0.9.0.0: NewLevel, prestige
        static readonly DateTime FirstLevel9999 = new DateTime(2024, 6, 25);   // 0.10.0.0 Eventide: level up to 9999 per prestige
        static readonly DateTime FirstPrestige4000 = new DateTime(2026, 5, 5); // 0.17.0.0: prestige up to 4000

        /// <summary>Generation by date, for versions not downloaded (no code to read). Unknown before 0.7: the B/C border is found only by Detect.</summary>
        public static SaveGen GenGuess(GameVersion v)
        {
            if (v.SortDate >= FirstE) return SaveGen.E;
            if (v.SortDate >= FirstD) return SaveGen.D;
            if (v.Name == "0.6.3.1") return SaveGen.C;   // проверено 11.12.2026
            if (v.Name == "2020-09") return SaveGen.B;   // проверено 11.12.2026
            return SaveGen.Unknown;
        }

        /// <summary>Highest prestige the version accepts. 0: no prestige (0.7–0.8 read Prestige and fail on 20, проверено 12.12.2026).</summary>
        public static int MaxPrestige(GameVersion v, SaveGen g)
        {
            if (g != SaveGen.E) return 0;
            if (v.SortDate >= FirstPrestige4000) return 4000;
            return 20;                                    // 0.10 проверено 11.12.2026, 0.9 по патчноутам
        }

        /// <summary>
        /// Highest RoleIndex (profile role) a 0.9+ build knows: 8 in 0.9.0.0, 10 in 0.9.3.1 (проверено по отчёту 15.12.2026: RoleIndex 23 из
        /// сейва новой версии даёт NullReferenceException в ProfileCard.AssignPlayer). For builds with no table 0: the default role is always valid.
        /// </summary>
        public static int MaxRole(GameVersion v)
        {
            if (v == null) return 0;
            if (v.Name == "0.9.0.0") return 8;
            if (v.Name == "0.9.3.1") return 10;
            return 0;
        }

        /// <summary>
        /// Builds whose profile limits are measured (RoleIndex above; ProfileTheme, PrestigeBadge, BadgeSlot and ProfileCustomiser are the same
        /// in both, checked 19.12.2026). On any other 0.9+ build Fit puts the profile look (role, card theme, badge, colours) back to the default.
        /// </summary>
        public static bool ProfileLimitsKnown(GameVersion v)
        {
            return v != null && (v.Name == "0.9.0.0" || v.Name == "0.9.3.1");
        }

        /// <summary>The profile look keys of the save: indexes into lists inside the game. An index the build doesn't have breaks the profile card.</summary>
        public static readonly string[] ProfileLookKeys = { "RoleIndex", "CardThemeIndex", "BadgeIndex", "LegacyAccent", "LegacyBackground", "LegacyColor" };

        /// <summary>Highest level per prestige: 999 in 0.9.x (не проверено на сборке), 9999 from 0.10.</summary>
        public static int MaxLevel(GameVersion v, SaveGen g)
        {
            if (g != SaveGen.E) return int.MaxValue;     // before prestige there was no cap (people played at 91 919)
            return v.SortDate >= FirstLevel9999 ? 9999 : 999;
        }

        /// <summary>When 0.9.x level is cut to 999, Experience becomes 0: at the cap 0.9 stops gaining experience. Не проверено.</summary>
        public const bool ZeroExpWhenLevelCut = true;

        /// <summary>
        /// Key with the level that a D-generation version reads. 0.8.1.7: Level (проверено 12.12.2026); 0.7.x: не проверено.
        /// B and C keep experience in myTotalExp (level × 100).
        /// </summary>
        public const string LevelKeyD = "Level";

        /// <summary>Statistics counters (the stats block of the save). The launcher exchanges only those a version's code knows.</summary>
        public static readonly string[] StatCounters =
        {
            "totalHuntTime", "amountOfGhostHunts", "timeInFavouriteRoom", "roomChanged", "abilitiesUsed", "amountOfGhostEvents",
            "fuseboxToggles", "lightsSwitched", "objectsUsed", "doorsMoved", "amountOfGhostInteractions", "ghostDistanceTravelled",
            "revivedAmount", "ghostsRepelled", "photosTaken", "videosTaken", "soundsTaken", "amountOfCursedHuntsTriggered",
            "amountOfCursedPossessionsUsed", "objectivesCompleted", "ghostsMisidentifiedAmount", "ghostsIdentifiedAmount",
            "itemsLost", "itemsBought", "moneySpent", "moneyEarned", "diedAmount", "timeSpentBeingChased", "timeSpentInGhostsRoom",
            "timeSpentInTruck", "timeSpentInLight", "timeSpentInDark", "timeSpentInvestigating", "phrasesRecognized",
            "sanityGained", "sanityLost", "distanceTravelled", "amountOfBonesCollected",
        };

        /// <summary>Statistics dictionaries. Ghost dictionaries are keyed by name, playedMaps by map number.</summary>
        public static readonly string[] StatDicts = { "mostCommonGhosts", "ghostKills", "playedMaps" };
        public static readonly string[] GhostDicts = { "mostCommonGhosts", "ghostKills" };

        /// <summary>Ghost names seen in saves. Whether a build knows one is read from its code ("\0Name\0"), new names are checked as they appear.</summary>
        public static readonly string[] KnownGhostNames =
        {
            "Spirit", "Wraith", "Phantom", "Poltergeist", "Banshee", "Jinn", "Mare", "Revenant", "Shade", "Demon", "Yurei", "Oni",
            "Yokai", "Hantu", "Goryo", "Myling", "Onryo", "TheTwins", "Raiju", "Obake", "Mimic", "Moroi", "Deogen", "Thaye",
            "Obambo", "Gallu", "Dayan", "Aswang", "Kormos", "Deildegast",
        };

        /// <summary>
        /// Items for "Стандартный 666": every name whose "&lt;name&gt;Inventory" string (or its misspelling below) is in
        /// the version's code gets 666. 0.8.1.7 knows exactly the first 22 (проверено по сборке).
        /// </summary>
        public static readonly string[] InventoryItems =
        {
            "EMFReader", "Flashlight", "Camera", "Lighter", "Candle", "UVFlashlight", "Crucifix", "DSLRCamera", "EVPRecorder",
            "Salt", "Sage", "Tripod", "StrongFlashlight", "MotionSensor", "SoundSensor", "Thermometer", "SanityPills",
            "GhostWritingBook", "ParabolicMicrophone", "Glowstick", "HeadMountedCamera", "DOTSProjector",
            "SanityMedication", "PhotoCamera", "Repellent", "Igniter", "HeadGear", "Firelight", "VideoCamera", "UVLight",
            "SpiritBox", "SoundRecorder", "DowsingRods", "IRLightSensor",
        };

        /// <summary>Item keys the game itself misspelled (2020-09, проверено по сейву).</summary>
        public static readonly string[][] InventoryTypos =
        {
            new[] { "Crucifix", "CrucifixNnventory" },
            new[] { "DSLRCamera", "DSLRDameraInventory" },
        };

        /// <summary>The item a save key stands for: "TripodInventory" → "Tripod", "CrucifixNnventory" → "Crucifix".</summary>
        public static string ItemOfKey(string key)
        {
            foreach (string[] t in InventoryTypos) if (t[1] == key) return t[0];
            return key.EndsWith("Inventory", StringComparison.Ordinal) ? key.Substring(0, key.Length - "Inventory".Length) : key;
        }

        /// <summary>
        /// playedMaps: map number → first version that has it. From the LevelType enum: 0.8.1.7 has 0–11, 0.21.0.1 has 0–14
        /// (12 PointHope, 13 NellsDiner, 14 TestLevel). Numbers not listed (15, 42) match no enum and count as unknown
        /// to every old version. Negative numbers are always dropped.
        /// </summary>
        public static readonly KeyValuePair<int, string>[] MapsSince =
        {
            new KeyValuePair<int, string>(0, "0.7.0.0"), new KeyValuePair<int, string>(1, "0.7.0.0"),
            new KeyValuePair<int, string>(2, "0.7.0.0"), new KeyValuePair<int, string>(3, "0.7.0.0"),
            new KeyValuePair<int, string>(4, "0.7.0.0"), new KeyValuePair<int, string>(5, "0.7.0.0"),
            new KeyValuePair<int, string>(6, "0.7.0.0"), new KeyValuePair<int, string>(7, "0.7.0.0"),
            new KeyValuePair<int, string>(8, "0.7.0.0"), new KeyValuePair<int, string>(9, "0.7.0.0"),
            new KeyValuePair<int, string>(10, "0.7.0.0"),
            new KeyValuePair<int, string>(11, "0.7.0.0"),   // Camp Woodwind; 0.7.x не проверено, 0.8.1.7 проверено
            new KeyValuePair<int, string>(12, "0.10.0.0"),  // Point Hope, по патчноуту Eventide
            new KeyValuePair<int, string>(13, "0.15.0.0"),  // Nell's Diner, по патчноуту; не проверено
            new KeyValuePair<int, string>(14, "0.21.0.0"),  // TestLevel в 0.21; раньше не проверено
        };

        /// <summary>
        /// One int entry of saveData.txt (generation B) for string.Format({0} key, {1} value): as the game writes it
        /// (разобрано по сейву 2020-09; принимает ли игра дописанные записи, проверяется с игрой).
        /// </summary>
        public static readonly string BIntEntry = "{{\"Key\":\"{0}\",\"Value\":{1}}}";

        public static bool KnowsMap(GameVersion v, int map)
        {
            if (map < 0) return false;
            foreach (KeyValuePair<int, string> m in MapsSince)
            {
                if (m.Key != map) continue;
                GameVersion since = Find(m.Value);
                return since != null && v.SortDate >= since.SortDate;
            }
            return false;
        }

        static GameVersion V(string name, string date, string build, string manifest, string description)
        {
            GameVersion v = new GameVersion();
            v.Name = name;
            v.Date = date;
            v.Build = build;
            v.Manifest = manifest;
            v.Description = description;
            v.SortDate = ParseDate(date);
            return v;
        }

        static List<GameVersion> Build()
        {
            // Generated from the "Все версии" table in "Версии и манифесты Phasmophobia.md".
            // tests\Tests.cs checks this list against the table row by row.
            return new List<GameVersion>
            {
                V("0.21.0.1", "09.12.2026", "27241650", "2706137229900248490",
                  "Текущая. Unity 6, переделанный 42 Edgefield Road, обновлённые персонажи и много новой косметики, зимний ивент Winter's Jest 2026"),
                V("0.21.0.0", "08.12.2026", "27202339", "6702854680663389495",
                  "Первая сборка декабрьского обновления: переделка 42 Edgefield Road (новые подвал и кухня), визуальное обновление персонажей, Winter's Jest 2026"),
                V("0.20.0.x", "26.11.2026", "26953584", "2708481286080433354",
                  "Resonance с фиксом чёрного экрана. Unity 6, новое освещение, Dowsing Rods для поиска кости, голосовые команды призраку, карта звуков в фургоне"),
                V("0.20.0.0", "24.11.2026", "26876946", "8819136039337573407",
                  "Первая сборка Resonance: Unity 6, пресеты качества, тени Extreme, Dowsing Rods. На старых видеокартах чёрный экран при включённой Eye Adaptation"),
                V("0.19.1.x", "08.10.2026", "25811160", "1855905389992980327",
                  "Последняя до Unity 6. Всё содержимое 2026 года до Resonance: новые персонажи, переделанные Willow и Tanglewood, Restricted-карты, Crimson Eye 2026"),
                V("0.19.1.0", "07.10.2026", "25728494", "61974996667968026",
                  "Подготовка к Crimson Eye 2026, появился переключатель сезонных ивентов (ивентовые карты можно выключить)"),
                V("0.19.0.2", "16.09.2026", "25327237", "4491859809819227821",
                  "QoL 2 с хотфиксами: Restricted-варианты Prison, школы и Point Hope, в журнале виден выбор команды, в Custom можно задать тип призрака"),
                V("0.19.0.0", "25.08.2026", "24925894", "570071836422739540",
                  "Первая сборка QoL 2: Restricted-карты Prison, школы и Point Hope, пометки дубликатов на камерах, мёртвые игроки выглядят мёртвыми. Кость иногда недоступна"),
                V("0.18.0.1", "28.07.2026", "24434979", "7870805701761767016",
                  "Переделка 13 Willow Street с хотфиксом: новая раскладка слотов 1–4, призрак Deildegast"),
                V("0.18.0.0", "21.07.2026", "24297525", "6098938504830970865",
                  "Переделка 13 Willow Street, призрак Deildegast, клавиши 1–4 для снаряжения и H для часов, отдельное фото EMF 5"),
                V("0.17.1.5", "03.06.2026", "23542454", "4999359286321001032",
                  "Последняя до переделки Willow: новые персонажи после исправлений, призраки Aswang и Kormos, прежнее ускорение призрака возвращено"),
                V("0.17.0.0", "05.05.2026", "23090020", "5165184769889817355",
                  "Player Character Update: 12 новых персонажей, косметика, часы с рассудком, анимации, физика дверей, без «комнаты смерти». Сырой релиз, за него извинялись"),
                V("0.16.1.2", "13.04.2026", "22728546", "4519709448788802870",
                  "Последняя со старыми моделями персонажей и «комнатой смерти», до анимаций 0.17. Есть Nell's Diner и переделанный Tanglewood, весенний ивент Cursed Hollow 2026"),
                V("0.16.0.0", "03.03.2026", "22159589", "1979679807443248579",
                  "Переделанный 6 Tanglewood Drive (новые кухня и подвал). Старые персонажи, без весеннего ивента"),
                V("0.15.1.0", "16.12.2025", "21167753", "8376121478362084327",
                  "Зимний ивент 2025 (Krampus), призраки Dayan, Gallu и Obambo. Последняя со старым Tanglewood, Nell's Diner с 5 уровня"),
                V("0.15.0.x", "20.11.2025", "~20876084", "7761683679658853534",
                  "Nell's Diner с хотфиксом вылета"),
                V("0.15.0.0", "11.11.2025", "20693025", "777329430978501310",
                  "Новая карта Nell's Diner: маленькая закусочная, 14 комнат, есть холодильная камера"),
                V("0.14.2.1", "16.10.2025", "20413900", "223872754331219671",
                  "Хэллоуин 2025 (Crimson Eye) с хотфиксом. Последняя без Nell's Diner"),
                V("0.14.2.0", "13.10.2025", "20288393", "6570476970093491141",
                  "Crimson Eye 2025: кровавая луна на ивентовых картах, лунные алтари, улучшаемый трофей"),
                V("0.14.x", "15.09.2025", "19945005", "257480710418602177",
                  "Пятилетие игры (0.14.1.0): праздничный декор лобби, в ту неделю двойные опыт и деньги"),
                V("0.14.0.0", "12.08.2025", "19551376", "1944139597024982814",
                  "Переделка Grafton Farmhouse: появился чердак, в дырах стен и крыши видна погода, манекены, с которыми играет призрак"),
                V("0.13.1.1", "12.07.2025", "19200490", "2474426265434908391",
                  "Последняя со старым Grafton. Chronicle с доработками: фото, видео и звуки как улики"),
                V("0.13.0.0", "24.06.2025", "18962199", "7300074804110441828",
                  "Chronicle: новая система улик на фото, видео и звуке, прибор Sound Recorder, запись с камер прямо из фургона, новые условия идеальной игры"),
                V("0.12.1.2", "09.05.2025", "18392128", "5175881086456704659",
                  "Последняя до Chronicle: старая система фото и звёзд, без Sound Recorder. Переделанный Bleasdale, старый Grafton"),
                V("0.12.1.0", "17.04.2025", "18132252", "4289475147673857081",
                  "Первый весенний ивент Cursed Hollow (2025). На картах ивента бывают баги освещения"),
                V("0.12.0.2", "13.03.2025", "17685444", "4039482359974354177",
                  "Переделанный Bleasdale с хотфиксом"),
                V("0.12.0.1", "10.03.2025", "17646651", "590261942632765183",
                  "Переделка Bleasdale Farmhouse (теперь средняя карта), призраки зажигают камины и свечи, выше производительность"),
                V("0.11.x", "20.02.2025", "17425732", "3975087730772523979",
                  "Последняя со старым Bleasdale (0.11.1.2). Есть Point Hope, кровавая луна, новая физика дверей, голосовой чат Vivox, кроссплей с PS5 и Xbox"),
                V("0.11.1.1", "23.12.2024", "16837229", "1663524797603322012",
                  "🎄 Первый Winter's Jest (2024) с хотфиксом и таблицей лидеров. Уже есть кровавая луна"),
                V("0.11.0.0", "28.10.2024", "16198474", "5287343648429818456",
                  "🎃 Crimson Eye 2024: первая кровавая луна, новая физика игрока и дверей, доска ивентов, выход на PS5 и Xbox с кроссплеем"),
                V("0.10.1.2", "15.08.2024", "15386746", "3082546128045298405",
                  "Последняя до кровавой луны и новой физики дверей: очень плавное движение. По опыту игроков: высокий FPS, старые хитбоксы, багоюз с дверьми, лёгкие мансы. Vivox, удаление фото, есть Point Hope"),
                V("0.10.0.0", "25.06.2024", "14820930", "9188677674178976271",
                  "Eventide: маяк Point Hope, прокачка примерно на 10% быстрее, уровни до 9999, заметная оптимизация. Голосовой чат ещё Photon Voice"),
                V("0.9.6.1", "10.04.2024", "?", "5285268423811734292",
                  "Последняя до Eventide: новая прокачка есть, Point Hope ещё нет. Переделанные освещение, Maple Lodge и магазин"),
                V("0.9.3.1", "25.12.2023", "13041446", "4106539545855964956",
                  "🎄 Holiday 2023 с хотфиксом. Ascension: престиж, тиры предметов, переделанный Maple Lodge"),
                V("0.9.1.0", "26.10.2023", "12463974", "2038494409730876959",
                  "🎃 Halloween 2023 и новая планировка Maple Lodge с двумя лагерями. Ascension, новая прокачка"),
                V("0.9.0.0", "17.08.2023", "11963328", "3959888931030048199",
                  "Ascension: сброс уровней, престиж, 3 тира у предметов, расходники, новый DOTS и обучение. Игроки отмечают новые голоса spirit box"),
                V("0.8.1.7", "16.05.2023", "11243443", "1809511660669526693",
                  "Последняя со СТАРОЙ прокачкой: уровни без престижа, предметы без тиров, по словам игроков старые голоса spirit box. Sunny Meadows, Monkey Paw, Insanity, Challenge Mode, погода"),
                V("0.8.1.4", "04.04.2023", "10904801", "7627601751026136250",
                  "🐣 Easter 2023: собрать яйца на карте. Старая прокачка, Monkey Paw, Insanity"),
                V("0.8.0.0", "14.12.2022", "10139210", "3724181323701910294",
                  "🎄 Tempest и Holiday 2022: новый рендер и погода, вернулся туман, бонус за верно названного призрака. Старая прокачка"),
                V("0.7.1.0", "07.10.2022", "9674771", "172090830046104056",
                  "🎃 Halloween 2022: конфеты, тыквы и фото призрака ради трофея. Apocalypse, Sunny Meadows, старая прокачка"),
                V("0.7.0.3", "05.10.2022", "9661381", "1888313598701247224",
                  "Apocalypse Challenge с трофеями, хэллоуинский декор лобби, исправлена утечка памяти"),
                V("0.7.0.0", "27.09.2022", "9599143", "8150465863577195548",
                  "Apocalypse: Sunny Meadows вместо старого Asylum (есть малый Restricted), Camp Woodwind, новое лобби, Custom Difficulty"),
                V("0.6.3.1", "16.07.2022", "9133776", "5466015679443468050",
                  "Последняя со СТАРЫМ Asylum и старым лобби-домом. Новый фургон, Deogen, Moroi, Thaye, своё распознавание голоса (работает на Win11). Старая прокачка"),
                V("0.5.2.0", "10.02.2022", "8180877", "3688969080780143769",
                  "Проклятые предметы (Ouija, таро, кукла вуду, зеркало, музыкальная шкатулка, круг призыва), Mimic, ребаланс призраков. Старые фургон и VR, голос только через Windows"),
                V("0.5.1.2", "20.01.2022", "8047676", "3093250432330223724",
                  "Cursed Possessions с хотфиксами: у каждого проклятого предмета одно постоянное место на карте. Mimic"),
                V("0.4.1.0", "02.11.2021", "7645420", "4461829338815692774",
                  "🎃 Nightmare (2 улики), Maple Lodge Campsite, погода, Onryo, Twins, Raiju, Obake. На Nightmare всегда есть Ouija, хэллоуинский декор. Голос только через Windows"),
                V("0.4.0.1", "25.10.2021", "7598188", "5119178702543197978",
                  "🎃 Первые дни Nightmare: Maple Lodge, погода, переделанные сложности, новые призраки выпадают чаще"),
                V("0.3.0", "26.08.2021", "7256372", "7225216050170498046",
                  "Exposition: спринт, DOTS как седьмая улика, Goryo и Myling, всё снаряжение с новым видом, включённая электроника выдаёт вас на охоте"),
                V("0.2.11.0", "21.07.2021", "7062992", "6092585561508991135",
                  "Классика 2021: 6 улик, нет спринта. Есть Willow Street, Prison, Yokai, Hantu. Голосовой чат Dissonance, голос только через Windows"),
                V("Prison", "11.12.2020", "5955822", "6670187091170116752",
                  "Обновление с картой Prison, она всегда есть на доске контрактов. Голосовой чат ещё Photon Voice"),
                V("2020-11", "09.11.2020", "5801522", "257572815972847564",
                  "Классика 2020: оригинальные дома, школа и старый Asylum, 12 призраков, 6 улик. Без спринта и офлайн-режима, голос только через Windows"),
                V("2020-10", "29.10.2020", "5755255", "331554245455913537",
                  "🎃 Первые хэллоуинские украшения (2020) и переход на новый сетевой код PUN2, который чинил вылеты и голосовой чат. Ранняя классика"),
                V("2020-09", "30.09.2020", "5618475", "2393199652183266332",
                  "Самая ранняя сборка, через две недели после релиза. 12 призраков, крестик на два раза. Онлайн не работает, только одиночная игра"),
            };
        }
    }
}
