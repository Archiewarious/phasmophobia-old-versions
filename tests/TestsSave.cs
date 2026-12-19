using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using PhasmoLauncher;

/// <summary>Save formats (SaveAdapter): encryption, point edits, Detect. Synthetic files, plus read-only real builds and the save backup.</summary>
static partial class Tests
{
    static void RunSaveTests()
    {
        Run("ES3: шифр туда и обратно, настоящий сейв из бэкапа читается", TestEs3);
        Run("saveData.txt: XOR туда и обратно, правка записи", TestXorSave);
        Run("ES3: точечные правки, словари, повторы ключа, вставка", TestEs3Text);
        Run("Поколение сейва: признаки, приоритет, кэш в build.ini", TestDetectSynthetic);
        Run("Поколение сейва на скачанных сборках (только чтение, копия метаданных)", TestDetectReal);
        Run("Запись сейва: без изменений не пишет, прежний файл в edit-backup, последние 10", TestSaveWrite);
        Run("Fit: престиж, уровень 0.9, призраки и карты, которых нет в версии", TestFit);
        Run("Fit: роль профиля (RoleIndex) больше, чем знает сборка, → 0; на сборках без проверенных пределов оформление профиля → по умолчанию", TestFitRole);
        Run("Новый сейв: «Мой сейв», шаблоны «666», «0 (бомж)», «Свой» для B–E; обрыв до переименования", TestCreateKind);
        Run("«Мой сейв»: заново из основного, итог игры в «+ прогресс», обрыв, основной не меняется", TestBeforeLaunch);
        Run("«Свой»: пределы уровня, престижа и денег", TestSaveEdit);
        Run("last-session.ini: запись и чтение", TestSessionRecord);
        Run("Сквозная статистика: туда и обратно, прибавка, бэкап основного", TestStatsRoundTrip);
        Run("Сквозная статистика: обрыв на журнале, после записи, чужая правка, выключено", TestStatsCrash);
        Run("Сквозная статистика: облачная копия вместо нашего сейва ничего не удваивает", TestStatsCloudCopy);
        Run("Настройки из актуальной: белый список, язык, поверх настроек сейва, выключено", TestSettingsCarry);
        Run("Лог игры: онлайн, комната, отказ сейва, облако, ошибки, видеокарта", TestGameLog);
        Run("Отчёт об ошибке: личные данные убраны, до 3500 знаков, архив", TestReport);
        Run("Резервные копии: цифры из zip, возврат, нынешний в копию, обрывы", TestRestore);
        Run("Обновление: версия из Location, хеш, замена exe и откат, без сети", TestUpdater);
        Run("Обновление по сети: GitHub-переадресации, переименованный репозиторий, запасной API, передача окна", TestUpdaterNet);
        Run("Онлайн на карточке: свой опыт, status.json, зашитое, самое свежее", TestOnline);
        Run("Одинаковые файлы: жёсткие ссылки, побайтное сравнение, свои байты, обрыв", TestDedup);
    }

    // ES3 text in the layout the game writes
    static string Es3Sample(params string[] entries)
    {
        StringBuilder sb = new StringBuilder("{\n");
        for (int i = 0; i < entries.Length; i++)
        {
            sb.Append(entries[i]);
            sb.Append(i + 1 < entries.Length ? ",\n" : "\n");
        }
        return sb.Append("}").ToString();
    }

    static string E(string key, string type, string value)
    {
        return "\t\"" + key + "\" : {\n\t\t\"__type\" : \"" + type + "\",\n\t\t\"value\" : " + value + "\n\t}";
    }

    const string DictSI = "System.Collections.Generic.Dictionary`2[[System.String, mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089],[System.Int32, mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089]],mscorlib";
    const string DictII = "System.Collections.Generic.Dictionary`2[[System.Int32, mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089],[System.Int32, mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089]],mscorlib";

    static string SampleE()
    {
        return Es3Sample(
            E("TripodInventory", "int", "4"),
            E("NewLevel", "int", "1695"),
            E("Prestige", "int", "24"),
            E("PrestigeIndex", "int", "19"),
            E("Experience", "int", "12338"),
            E("PlayersMoney", "int", "11562081"),
            E("diedAmount", "int", "4276"),
            E("distanceTravelled", "float", "5935318.5"),
            E("sanityGained", "float", "36034.418"),
            E("mostCommonGhosts", DictSI, "{\"Yokai\":674,\"Obambo\":29,\"Gallu\":31\n\t}"),
            E("ghostKills", DictSI, "{\"Yokai\":203,\"Obambo\":7\n\t}"),
            E("playedMaps", DictII, "{11:2449,0:5486,13:5,-1:3,42:35\n\t}"),
            E("PlayerOutfit", "PlayerOutfit,Assembly-CSharp", "{\n\t\t\t\"Prestige\" : 3\n\t\t}"),
            E("GhostType", "string", "\"Nested \\\"Prestige\\\"\""));
    }

    static void TestEs3()
    {
        string text = SampleE() + "\nкириллица ✓";
        byte[] enc = Es3.Encrypt(text);
        Check(enc.Length % 16 == 0 && enc.Length >= 32, "IV + блоки");
        Check(Es3.Decrypt(enc) == text, "туда и обратно");
        Check(!BytesEqual(Es3.Encrypt(text), enc), "каждый раз новый IV");
        bool bad = false;
        try { Es3.Decrypt(new byte[33]); } catch (InvalidDataException) { bad = true; }
        Check(bad, "мусор отвергается");
        bad = false;
        byte[] broken = (byte[])enc.Clone();
        broken[broken.Length - 1] ^= 0x55;
        try { string s = Es3.Decrypt(broken); bad = s != text; } catch (InvalidDataException) { bad = true; }
        Check(bad, "испорченный хвост не даёт тот же текст");

        string real = Path.Combine(saveSource, "SaveFile.txt");
        string plain = Es3.Decrypt(File.ReadAllBytes(real));
        SaveProgress p = SaveAdapter.Progress(SaveGen.E, plain);
        Info("бэкап сейва: " + p.Short() + ", " + plain.Length + " знаков");
        Check(plain.TrimStart().StartsWith("{") && p.Level > 0 && p.Prestige >= 0, "настоящий SaveFile.txt читается");
        Check(Es3.Decrypt(Es3.Encrypt(plain)) == plain, "и шифруется обратно без потерь");
    }

    static bool BytesEqual(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    static void TestXorSave()
    {
        string empty = "{\"StringData\":[],\"IntData\":[],\"FloatData\":[],\"BoolData\":[]}";
        byte[] file = XorSave.Encode(empty);
        Check(XorSave.Decode(file) == empty, "пустой туда и обратно");
        Check(BytesEqual(XorSave.Encode(XorSave.Decode(file)), file), "файл байт в байт");
        byte[] bom = new byte[file.Length + 3];
        bom[0] = 0xEF; bom[1] = 0xBB; bom[2] = 0xBF;
        Buffer.BlockCopy(file, 0, bom, 3, file.Length);
        Check(XorSave.Decode(bom) == empty, "BOM не мешает");
        string uni = "{\"StringData\":[{\"k\":\"Имя ✓\"}],\"IntData\":[]}";
        Check(XorSave.Decode(XorSave.Encode(uni)) == uni, "не ASCII");

        // edits of an entry the game wrote; the entry layout itself is not assumed beyond "object with the key and one number"
        string filled = "{\"StringData\":[],\"IntData\":[{\"Key\":\"PlayersMoney\",\"Value\":120},{\"Key\":\"myTotalExp\",\"Value\":4500}],\"FloatData\":[]}";
        BText b = new BText(filled);
        Check(b.GetInt("myTotalExp") == 4500 && b.GetInt("PlayersMoney") == 120, "чтение");
        Check(b.SetInt("myTotalExp", 66600, false), "правка");
        Check(b.Text == filled.Replace("4500", "66600"), "остальное байт в байт");
        Check(!b.SetInt("Nope", 1, false), "нет записи — не добавляется без add");
        SaveProgress p = SaveAdapter.Progress(SaveGen.B, b.Text);
        Check(p.Level == 666 && p.Money == 120, "уровень = опыт / 100");
        // a new entry in the game's own layout, into an empty list and after others
        BText nb = new BText("{\"StringData\":[],\"IntData\":[],\"FloatData\":[],\"BoolData\":[]}");
        Check(nb.SetInt("myTotalExp", 66600, true) && nb.SetInt("CrucifixNnventory", 666, true), "новые записи");
        Check(nb.Text == "{\"StringData\":[],\"IntData\":[{\"Key\":\"myTotalExp\",\"Value\":66600},{\"Key\":\"CrucifixNnventory\",\"Value\":666}],\"FloatData\":[],\"BoolData\":[]}",
            "запись как у игры: " + nb.Text);
    }

    static void TestEs3Text()
    {
        string src = SampleE();
        Es3Text t = new Es3Text(src);
        Check(t.GetInt("Prestige") == 24, "Prestige верхнего уровня, вложенный и строка не мешают");
        Check(t.GetInt("NewLevel") == 1695 && t.GetInt("Nope") == null, "int и отсутствующий");
        double d; bool isFloat;
        Check(t.GetNumber("distanceTravelled", out d, out isFloat) && isFloat && d == 5935318.5, "float");
        Check(t.GetNumber("diedAmount", out d, out isFloat) && !isFloat && d == 4276, "int как число");

        Check(t.SetInt("Prestige", 20, false), "правка int");
        Check(t.Text == src.Replace("\"value\" : 24", "\"value\" : 20"), "изменилось только число");
        t.SetNumber("sanityGained", 36035.5);
        Check(t.GetNumber("sanityGained", out d, out isFloat) && d == 36035.5 && isFloat, "float остался float");
        t.SetNumber("diedAmount", 4277.4);
        Check(t.GetInt("diedAmount") == 4277, "int остался int");

        List<KeyValuePair<string, long>> g = t.GetDict("mostCommonGhosts");
        Check(g.Count == 3 && g[1].Key == "Obambo" && g[1].Value == 29, "словарь со строками");
        List<KeyValuePair<string, long>> m = t.GetDict("playedMaps");
        Check(m.Count == 5 && m[3].Key == "-1" && m[4].Value == 35, "словарь с числами");
        g.RemoveAt(1);
        t.SetDict("mostCommonGhosts", g);
        Check(t.Text.Contains("{\"Yokai\":674,\"Gallu\":31\n\t}"), "строковые ключи в кавычках, хвост на месте: " + t.Text);
        m.RemoveAt(4);
        t.SetDict("playedMaps", m);
        Check(t.Text.Contains("{11:2449,0:5486,13:5,-1:3\n\t}"), "числовые ключи без кавычек");
        t.SetDict("ghostKills", new List<KeyValuePair<string, long>>());
        Check(t.GetDict("ghostKills").Count == 0, "пустой словарь");

        Check(t.SetInt("LighterInventory", 666, true) && t.GetInt("LighterInventory") == 666, "вставка нового ключа");
        Check(t.IntKeys("\\w+Inventory").Count == 2, "*Inventory находятся");
        Es3Text empty = new Es3Text("{\n}");
        empty.SetInt("PlayersMoney", 5, true);
        empty.SetInt("myTotalExp", 6, true);
        Check(empty.GetInt("PlayersMoney") == 5 && empty.GetInt("myTotalExp") == 6, "вставка в пустой");
        Check(Es3.Decrypt(Es3.Encrypt(empty.Text)) == empty.Text, "и шифруется");

        Es3Text dup = new Es3Text(Es3Sample(E("Level", "int", "1"), E("Level", "int", "2")));
        bool refused = false;
        try { dup.SetInt("Level", 5, false); } catch (InvalidDataException) { refused = true; }
        Check(refused && dup.Text.Contains("\"value\" : 1"), "два одинаковых ключа: ничего не меняется");
        Es3Text big = new Es3Text(Es3Sample(E("PlayersMoney", "int", "1")));
        big.SetInt("PlayersMoney", 5000000000L, false);
        Check(big.GetInt("PlayersMoney") == int.MaxValue, "больше int не пишется");

        SaveProgress pc = SaveAdapter.Progress(SaveGen.C, Es3Sample(E("PlayersMoney", "int", "667338"), E("myTotalExp", "int", "66986")));
        Check(pc.Level == 669 && pc.Money == 667338 && pc.Prestige == -1, "C: уровень из опыта");
        SaveProgress pd = SaveAdapter.Progress(SaveGen.D, Es3Sample(E("Level", "int", "22222"), E("PlayersMoney", "int", "7")));
        Check(pd.Level == 22222 && pd.Prestige == -1, "D: Level");
        SaveProgress pe = SaveAdapter.Progress(SaveGen.E, SampleE());
        Check(pe.Level == 1695 && pe.Prestige == 24 && pe.Money == 11562081, "E: NewLevel, Prestige");
    }

    /// <summary>Fake build: &lt;work&gt;\PhasmoLauncher\builds\&lt;name&gt; with a code file holding the given strings.</summary>
    static string FakeBuild(string name, bool mono, string[] literals, string[] names)
    {
        string dir = Path.Combine(work, "PhasmoLauncher\\builds\\" + name);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        string code = mono ? Path.Combine(dir, "Phasmophobia_Data\\Managed\\Assembly-CSharp.dll")
                           : Path.Combine(dir, "Phasmophobia_Data\\il2cpp_data\\Metadata\\global-metadata.dat");
        Directory.CreateDirectory(Path.GetDirectoryName(code));
        using (MemoryStream ms = new MemoryStream())
        {
            ms.Write(new byte[] { 0xAF, 0x1B, 0xB1, 0xFA }, 0, 4);
            foreach (string l in literals)
            {
                // IL2CPP: literals back to back without separators; Mono: user strings in UTF-16
                byte[] b = mono ? Encoding.Unicode.GetBytes(l) : Encoding.UTF8.GetBytes(l);
                ms.Write(b, 0, b.Length);
            }
            foreach (string n in names)
            {
                byte[] b = Encoding.UTF8.GetBytes("\0" + n);
                ms.Write(b, 0, b.Length);
            }
            ms.WriteByte(0);
            File.WriteAllBytes(code, ms.ToArray());
        }
        File.WriteAllText(Path.Combine(dir, "Phasmophobia.exe"), "stub");
        Ini i = new Ini();
        i.Set("build", "version", name);
        i.Save(Path.Combine(dir, "build.ini"));
        return dir;
    }

    static void TestDetectSynthetic()
    {
        string b = FakeBuild("fake-B", true, new[] { "saveData.txt", "PlayersMoney" }, new[] { "Spirit" });
        string c = FakeBuild("fake-C", true, new[] { "saveData.txtSaveFile.es3myTotalExp", "TripodInventory" }, new[] { "Spirit" });
        string dd = FakeBuild("fake-D", false, new[] { "SaveFile.es3SaveFile.txtsaveData.txtLevel", "diedAmountphotosTaken", "playedMaps", "LighterInventory" },
                              new[] { "Spirit", "Yokai" });
        string e = FakeBuild("fake-E", false, new[] { "SaveFile.txtSaveFile.es3saveData.txtNewLevelPrestige", "videosTaken" }, new[] { "Obambo" });
        Check(SaveAdapter.Detect(b).Gen == SaveGen.B, "B (Mono, UTF-16)");
        Check(SaveAdapter.Detect(c).Gen == SaveGen.C, "C: новее B");
        BuildFacts fd = SaveAdapter.Detect(dd);
        Check(fd.Gen == SaveGen.D, "D: новее C и B");
        Check(fd.Stats.Count == 2 && fd.Stats.Contains("diedAmount") && fd.Dicts.Count == 1 && fd.Inventory.Count == 1 && fd.Inventory[0] == "LighterInventory",
              "счётчики, словари, предметы: " + string.Join(",", fd.Stats.ToArray()));
        Check(fd.GhostsKnown.Contains("Yokai") && fd.GhostsUnknown.Contains("Obambo"), "призраки по именам с нулями");
        Check(SaveAdapter.Detect(e).Gen == SaveGen.E, "E: NewLevel главнее всего");
        Check(SaveAdapter.Detect(Path.Combine(work, "nope")) == null, "нет кода — null");

        // the cache answers without the code file; a changed code file is read again
        Ini ini = Ini.Load(Path.Combine(dd, "build.ini"));
        Check(ini.Get("save", "gen") == "D" && ini.Get("build", "version") == "fake-D", "кэш в build.ini, [build] не тронут");
        string codeD = SaveAdapter.CodeFile(dd);
        DateTime t0 = File.GetLastWriteTimeUtc(codeD);
        byte[] keep = File.ReadAllBytes(codeD);
        File.WriteAllBytes(codeD, new byte[keep.Length]);    // same size, garbage
        File.SetLastWriteTimeUtc(codeD, t0);
        Check(SaveAdapter.Detect(dd).Gen == SaveGen.D, "из кэша, файл не читается");
        File.SetLastWriteTimeUtc(codeD, t0.AddMinutes(1));
        Check(SaveAdapter.Detect(dd).Gen == SaveGen.Unknown, "файл изменился — прочитан заново");
        File.WriteAllBytes(codeD, keep);

        // a ghost the launcher has never seen is checked once and cached
        BuildFacts fe = SaveAdapter.Detect(e);
        SaveAdapter.CheckGhosts(e, fe, new[] { "Obambo", "Zzzghost" });
        Check(fe.GhostsKnown.Contains("Obambo") && fe.GhostsUnknown.Contains("Zzzghost"), "новый призрак проверен");
        Check(SaveAdapter.Detect(e).GhostsUnknown.Contains("Zzzghost"), "и записан в кэш");

        // Steam's own game folder: answer, but write nothing there
        string steamLike = Path.Combine(work, "steamapps\\common\\Phasmophobia");
        if (Directory.Exists(steamLike)) Directory.Delete(steamLike, true);
        Directory.CreateDirectory(Path.GetDirectoryName(steamLike));
        Directory.Move(FakeBuild("fake-S", false, new[] { "NewLevel" }, new string[0]), steamLike);
        File.Delete(Path.Combine(steamLike, "build.ini"));
        Check(SaveAdapter.Detect(steamLike).Gen == SaveGen.E && !File.Exists(Path.Combine(steamLike, "build.ini")), "в папку Steam ничего не пишется");
    }

    static void TestDetectReal()
    {
        SteamEnv env = SteamEnv.Detect();
        List<KeyValuePair<string, string>> found = new List<KeyValuePair<string, string>>();
        foreach (BuildInfo bi in Builds.Scan(Builds.CandidateRoots(env, null))) found.Add(new KeyValuePair<string, string>(bi.Version, bi.Dir));
        if (env.GameDir != null) found.Add(new KeyValuePair<string, string>("steam-" + (env.InstalledVersion != null ? env.InstalledVersion.Name : "unknown"), env.GameDir));
        if (found.Count == 0) { Info("скачанных сборок нет — пропуск"); return; }
        foreach (KeyValuePair<string, string> b in found)
        {
            string code = SaveAdapter.CodeFile(b.Value);
            if (code == null) { Info(b.Key + ": нет файла с кодом"); continue; }
            // a copy of the code file only: the real build folder and its build.ini stay untouched
            string copy = FakeBuild("real-" + b.Key, code.EndsWith(".dll", StringComparison.OrdinalIgnoreCase), new string[0], new string[0]);
            File.Copy(code, SaveAdapter.CodeFile(copy), true);
            DateTime t = DateTime.Now;
            BuildFacts f = SaveAdapter.Detect(copy);
            Info(b.Key + ": поколение " + f.Gen + ", счётчиков " + f.Stats.Count + "/" + Catalog.StatCounters.Length + ", словарей " + f.Dicts.Count +
                 ", предметов " + f.Inventory.Count + ", незнакомые призраки: " + string.Join(",", new List<string>(f.GhostsUnknown).ToArray()) +
                 " (" + (int)(DateTime.Now - t).TotalMilliseconds + " мс)");
            if (b.Key == "0.8.1.7")
            {
                Check(f.Gen == SaveGen.D, "0.8.1.7 — D");
                Check(f.Inventory.Count == 22, "0.8.1.7: 22 предмета");
                Check(!f.Stats.Contains("videosTaken") && !f.Stats.Contains("soundsTaken") && f.Stats.Count == Catalog.StatCounters.Length - 2,
                      "0.8.1.7: все счётчики, кроме videosTaken и soundsTaken");
                Check(f.Dicts.Count == 3, "0.8.1.7: три словаря");
                string[] six = { "Obambo", "Gallu", "Dayan", "Aswang", "Kormos", "Deildegast" };
                Check(f.GhostsUnknown.Count == 6, "0.8.1.7: незнакомы ровно 6 призраков");
                foreach (string g in six) Check(f.GhostsUnknown.Contains(g), "0.8.1.7 не знает " + g);
            }
            if (b.Key.StartsWith("steam-0.2", StringComparison.Ordinal) || b.Key.StartsWith("0.10", StringComparison.Ordinal))
            {
                Check(f.Gen == SaveGen.E, b.Key + " — E");
                Check(f.GhostsUnknown.Count == 0 || b.Key.StartsWith("0.10", StringComparison.Ordinal), b.Key + " знает всех призраков");
            }
        }
    }

    static void TestSaveWrite()
    {
        string dir = Path.Combine(work, "write");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        string game = Path.Combine(dir, "game");
        string backup = Path.Combine(dir, "edit-backup");
        Directory.CreateDirectory(game);
        string f = Path.Combine(game, "SaveFile.txt");
        string text = SampleE();
        Check(SaveAdapter.WriteFile(f, SaveGen.E, text, backup), "новый файл записан");
        Check(!Directory.Exists(backup), "у нового файла нечего бэкапить");
        Check(!SaveAdapter.WriteFile(f, SaveGen.E, text, backup), "тот же текст — не пишется");
        Check(!Directory.Exists(backup), "и бэкапа нет");
        int clock = 0;
        EditBackups.Clock = delegate { return new DateTime(2026, 12, 12, 10, 0, 0).AddSeconds(clock++); };
        try
        {
            for (int i = 0; i < 12; i++)
            {
                Es3Text t = new Es3Text(SaveAdapter.ReadText(game, SaveGen.E));
                t.SetInt("PlayersMoney", 1000 + i, false);
                Check(SaveAdapter.WriteFile(f, SaveGen.E, t.Text, backup), "правка " + i);
            }
        }
        finally { EditBackups.Clock = delegate { return DateTime.Now; }; }
        string[] kept = Directory.GetFiles(backup);
        Array.Sort(kept, StringComparer.Ordinal);
        Check(kept.Length == EditBackups.Keep10, "хранятся последние 10");
        SaveProgress last = SaveAdapter.Progress(SaveGen.E, Es3.Decrypt(File.ReadAllBytes(kept[kept.Length - 1])));
        Check(last.Money == 1010, "последний бэкап — предыдущее состояние");
        Check(SaveAdapter.ReadProgress(game, SaveGen.E).Money == 1011, "в сейве последняя правка");
        Check(Directory.GetFiles(game).Length == 1, "временных файлов не осталось");
    }

    // ------------------------------------------------------------ phase 2: Fit, new saves, edit

    static readonly string[] FitLiterals =
    {
        "SaveFile.es3SaveFile.txtsaveData.txtLevel", "mostCommonGhostsghostKillsplayedMaps", "LighterInventoryTripodInventory", "diedAmount"
    };

    static string FitBuildD() { return FakeBuild("fit-D", false, FitLiterals, new[] { "Spirit", "Yokai" }); }
    static string FitBuildE() { return FakeBuild("fit-E", false, new[] { FitLiterals[0] + "NewLevelPrestige", FitLiterals[1], FitLiterals[2] }, new[] { "Spirit", "Yokai" }); }

    /// <summary>The main save of these tests: SampleE plus the old pre-prestige keys (level 87).</summary>
    static string MainWithOld()
    {
        return "{\n" + E("Level", "int", "87") + ",\n" + E("myTotalExp", "int", "8700") + ",\n" + E("LighterInventory", "int", "3") + ",\n" + SampleE().Substring(2);
    }

    /// <summary>Test layout with a synthetic main save (no real files at all).</summary>
    static SaveLayout SynthLayout(string name, string mainText)
    {
        string root = Path.Combine(work, "s" + (++layoutCounter));
        if (Directory.Exists(root)) Directory.Delete(root, true);
        SaveLayout l = new SaveLayout();
        l.LiveDir = Path.Combine(root, "L");
        l.DataDir = Path.Combine(root, "D");
        l.RegHive = Microsoft.Win32.Registry.CurrentUser;
        l.RegParent = TestRegRoot + "\\" + name + "\\Kinetic Games";
        l.RegName = "Phasmophobia";
        l.LockName = "PhasmoLauncherTest." + name;
        l.GameCheck = delegate { return false; };
        Guard(l);
        Directory.CreateDirectory(l.LiveDir);
        if (mainText != null) File.WriteAllBytes(Path.Combine(l.LiveDir, SaveAdapter.FileDE), Es3.Encrypt(mainText));
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(TestRegRoot + "\\" + name, false);
        FillTestKey(l);
        return l;
    }

    static Es3Text ReadEs3(string gameDir)
    {
        return new Es3Text(Es3.Decrypt(File.ReadAllBytes(Path.Combine(gameDir, SaveAdapter.FileDE))));
    }

    static string FitDir(string name, string text)
    {
        string game = Path.Combine(work, "fit\\" + name);
        if (Directory.Exists(game)) Directory.Delete(game, true);
        Directory.CreateDirectory(game);
        File.WriteAllBytes(Path.Combine(game, SaveAdapter.FileDE), Es3.Encrypt(text));
        return game;
    }

    /// <summary>
    /// RoleIndex 23 (a role of a newer version) makes 0.9.x throw NullReferenceException in ProfileCard.AssignPlayer: the lobby cards,
    /// the results and the ghost type don't load and the match can't be left. Roles: 0–8 in 0.9.0.0, 0–10 in 0.9.3.1 (the card's theme and
    /// badge are not touched there). On any other 0.9+ build the whole look of the profile (role, card theme, badge, colours) goes to 0.
    /// </summary>
    static void TestFitRole()
    {
        string be = FitBuildE();
        BuildFacts fe = SaveAdapter.Detect(be);
        // version, RoleIndex in the save → RoleIndex after
        object[][] cases =
        {
            new object[] { "0.9.0.0", 7, 7 }, new object[] { "0.9.0.0", 8, 8 }, new object[] { "0.9.0.0", 9, 0 }, new object[] { "0.9.0.0", 23, 0 }, new object[] { "0.9.0.0", 0, 0 },
            new object[] { "0.9.3.1", 7, 7 }, new object[] { "0.9.3.1", 10, 10 }, new object[] { "0.9.3.1", 11, 0 }, new object[] { "0.9.3.1", 23, 0 }, new object[] { "0.9.3.1", 0, 0 },
        };
        foreach (object[] c in cases)
        {
            string ver = (string)c[0];
            int before = (int)c[1], after = (int)c[2];
            string game = FitDir("role-" + ver + "-" + before, Es3Sample(E("NewLevel", "int", "50"), E("Prestige", "int", "5"), E("RoleIndex", "int", before.ToString(CultureInfo.InvariantCulture)),
                                                                          E("CardThemeIndex", "int", "80"), E("BadgeIndex", "int", "1")));
            string backup = Path.Combine(work, "fit\\role-backup-" + ver + "-" + before);
            if (Directory.Exists(backup)) Directory.Delete(backup, true);
            List<string> said = SaveFit.Fit(game, Catalog.Find(ver), be, fe, backup);
            Es3Text t = ReadEs3(game);
            string what = ver + ", RoleIndex " + before;
            Check(t.GetInt("RoleIndex") == after, what + " → " + after + " (стало " + t.GetInt("RoleIndex") + ")");
            Check(t.GetInt("CardThemeIndex") == 80 && t.GetInt("BadgeIndex") == 1 && t.GetInt("Prestige") == 5 && t.GetInt("NewLevel") == 50, what + ": тема карточки, значок, престиж и уровень не тронуты");
            if (before == after) Check(said.Count == 0 && !Directory.Exists(backup), what + ": менять нечего — файл не пишется");
            else
            {
                Check(said.Count == 1 && said[0].StartsWith("Роль профиля " + before + " → 0"), what + ": одно сообщение (" + string.Join(" | ", said.ToArray()) + ")");
                Check(Directory.GetFiles(backup).Length == 1, what + ": прежний файл в edit-backup");
            }
        }
        // builds without measured limits: role, card theme, badge and colours → 0, everything else stays
        foreach (string ver in new string[] { "0.9.6.1", "0.10.1.2" })
        {
            string game = FitDir("look-" + ver, Es3Sample(E("NewLevel", "int", "50"), E("Prestige", "int", "5"), E("RoleIndex", "int", "23"),
                                                           E("CardThemeIndex", "int", "80"), E("BadgeIndex", "int", "1"), E("LegacyAccent", "int", "7"),
                                                           E("LegacyBackground", "int", "6"), E("LegacyColor", "int", "0")));
            string backup = Path.Combine(work, "fit\\look-backup-" + ver);
            if (Directory.Exists(backup)) Directory.Delete(backup, true);
            List<string> said = SaveFit.Fit(game, Catalog.Find(ver), be, fe, backup);
            Es3Text t = ReadEs3(game);
            Check(t.GetInt("RoleIndex") == 0 && t.GetInt("CardThemeIndex") == 0 && t.GetInt("BadgeIndex") == 0 && t.GetInt("LegacyAccent") == 0
                  && t.GetInt("LegacyBackground") == 0 && t.GetInt("LegacyColor") == 0, ver + ": оформление профиля → 0");
            Check(t.GetInt("Prestige") == 5 && t.GetInt("NewLevel") == 50, ver + ": престиж и уровень не тронуты");
            Check(said.Count == 1 && said[0].StartsWith("Оформление профиля (RoleIndex, CardThemeIndex, BadgeIndex, LegacyAccent, LegacyBackground") && !said[0].Contains("LegacyColor"),
                  ver + ": одно сообщение, без ключа, который и так 0 (" + string.Join(" | ", said.ToArray()) + ")");
            Check(Directory.GetFiles(backup).Length == 1, ver + ": прежний файл в edit-backup");
            Check(SaveFit.Fit(game, Catalog.Find(ver), be, fe, null).Count == 0, ver + ": второй раз менять нечего");
        }
        // a save without RoleIndex stays as it is
        string g0 = FitDir("role-none", Es3Sample(E("NewLevel", "int", "50"), E("Prestige", "int", "5")));
        Check(SaveFit.Fit(g0, Catalog.Find("0.9.3.1"), be, fe, null).Count == 0 && ReadEs3(g0).GetInt("RoleIndex") == null, "без RoleIndex в сейве ничего не добавляется");
    }

    static void TestFit()
    {
        string be = FitBuildE();
        BuildFacts fe = SaveAdapter.Detect(be);
        Check(fe.Gen == SaveGen.E && fe.Dicts.Count == 3, "сборка E со словарями");
        GameVersion v09 = Catalog.Find("0.9.6.1");
        string game = FitDir("e09", SampleE());
        string backup = Path.Combine(work, "fit\\e09-backup");
        if (Directory.Exists(backup)) Directory.Delete(backup, true);
        List<string> said = SaveFit.Fit(game, v09, be, fe, backup);
        Info(string.Join(" | ", said.ToArray()));
        Es3Text t = ReadEs3(game);
        Check(t.GetInt("Prestige") == 20 && t.GetInt("PrestigeIndex") == 19, "0.9: престиж 24 → 20, индекс 19 остался");
        Check(t.GetInt("NewLevel") == 999 && t.GetInt("Experience") == 0, "0.9: уровень 1695 → 999, опыт 0");
        Check(t.GetInt("PlayersMoney") == 11562081 && t.GetInt("diedAmount") == 4276, "остальное не тронуто");
        List<KeyValuePair<string, long>> ghosts = t.GetDict("mostCommonGhosts");
        Check(ghosts.Count == 1 && ghosts[0].Key == "Yokai" && ghosts[0].Value == 674, "призраки: остался только Yokai");
        Check(t.GetDict("ghostKills").Count == 1, "ghostKills тоже");
        List<KeyValuePair<string, long>> maps = t.GetDict("playedMaps");
        Check(maps.Count == 2 && maps[0].Key == "11" && maps[1].Key == "0", "карты: 13, -1 и 42 убраны, 11 и 0 на месте");
        Check(said.Count == 3 && said[0].StartsWith("Престиж 24 → 20") && said[1].StartsWith("Уровень 1695 → 999")
              && said[2] == "Статистика: убраны 2 призрака и 3 карты, которых нет в 0.9.6.1", "сообщения");
        Check(Directory.GetFiles(backup).Length == 1, "прежний файл в edit-backup");
        Check(SaveFit.Fit(game, v09, be, fe, backup).Count == 0 && Directory.GetFiles(backup).Length == 1, "второй раз нечего менять — не пишет");

        GameVersion v21 = Catalog.Find("0.21.0.1");
        string g21 = FitDir("e21", SampleE());
        said = SaveFit.Fit(g21, v21, be, fe, null);
        Check(ReadEs3(g21).GetInt("Prestige") == 24 && ReadEs3(g21).GetInt("NewLevel") == 1695, "0.21: престиж и уровень не тронуты");
        Check(said.Count == 1 && said[0].StartsWith("Статистика"), "0.21: только статистика");

        string bd = FitBuildD();
        BuildFacts fd = SaveAdapter.Detect(bd);
        GameVersion v08 = Catalog.Find("0.8.1.7");
        string gd = FitDir("d08", Es3Sample(E("Level", "int", "87"), E("Prestige", "int", "3"), E("PlayersMoney", "int", "5"), E("Experience", "int", "12338")));
        said = SaveFit.Fit(gd, v08, bd, fd, null);
        Check(ReadEs3(gd).GetInt("Prestige") == 0 && ReadEs3(gd).GetInt("Level") == 87, "D: престиж 3 → 0, уровень тот же");
        // 13.12: Experience 12 338 from the main save became +123 levels in 0.8.1.7 after a game
        Check(ReadEs3(gd).GetInt("Experience") == 38, "D: опыт 12 338 → 38 (остаток внутри уровня), уровень не тронут");
        Check(said.Count == 2 && said[0] == "Престиж 3 → 0: в 0.8.1.7 престижей ещё нет"
              && said[1] == "Опыт внутри уровня 12338 → 38: иначе 0.8.1.7 добавила бы уровни", "D: сообщения: " + string.Join(" | ", said.ToArray()));
        string gd2 = FitDir("d08b", Es3Sample(E("Level", "int", "87"), E("Experience", "int", "42")));
        Check(SaveFit.Fit(gd2, v08, bd, fd, null).Count == 0 && ReadEs3(gd2).GetInt("Experience") == 42, "D: опыт 0–99 не трогается");
        Check(SaveFit.Plural(21, "карта", "карты", "карт") == "21 карта" && SaveFit.Plural(12, "карта", "карты", "карт") == "12 карт", "склонение");
    }

    static void TestCreateKind()
    {
        SaveLayout l = SynthLayout("kinds", MainWithOld());
        byte[] mainBefore = File.ReadAllBytes(MainSave.FilePath(l));
        string bd = FitBuildD();
        GameVersion v08 = Catalog.Find("0.8.1.7");

        SaveSlot p = Slots.CreateKind(l, v08, SaveKinds.Mine, bd, true);
        Check(p.Name == "Мой сейв" && p.IsMine, "«Мой сейв»: имя и from");
        Es3Text tp = ReadEs3(p.GameDir);
        Check(tp.GetInt("Level") == 87 && tp.GetInt("Prestige") == 0 && tp.GetInt("PlayersMoney") == 11562081, "D: уровень 87 из основного, престиж 0, деньги");
        Check(tp.GetInt("Experience") == 38 && new Es3Text(MainSave.Text(l)).GetInt("Experience") == 12338, "D «Мой сейв»: опыт 38, в основном 12 338 как был");
        Check(p.HasSettings, "настройки из основного ключа");
        Check(Slots.CreateKind(l, v08, SaveKinds.Mine, bd, false).Id == p.Id && Slots.List(l, v08.Name).Count == 1, "«Мой сейв» один на версию");
        bool refused = false;
        try { Slots.Delete(l, v08.Name, p.Id); } catch (InvalidOperationException) { refused = true; }
        bool refused2 = false;
        try { Slots.Rename(l, v08.Name, p.Id, "Другое"); } catch (InvalidOperationException) { refused2 = true; }
        bool refused3 = false;
        try { Slots.CreateCopy(l, v08.Name, p.Id, false); } catch (InvalidOperationException) { refused3 = true; }
        Check(refused && refused2 && refused3, "«Мой сейв» не удаляется, не переименовывается и не копируется руками");

        SaveSlot s = Slots.CreateKind(l, v08, SaveKinds.Standard, bd, false);
        Es3Text ts = ReadEs3(s.GameDir);
        Check(ts.GetInt("Level") == 666 && ts.GetInt("PlayersMoney") == 666666 && ts.GetInt("LighterInventory") == 666 && ts.GetInt("TripodInventory") == 666
              && ts.GetInt("Prestige") == 0 && s.Name == "666 (не бомж)", "«666 (не бомж)»");
        Check(!s.HasSettings, "без чужих настроек");
        // 13.12: a template save asked terms and language on its first launch: first-run answers go in, nothing else
        SetMain(l, "EULA_h1", 3);
        SetMain(l, "languageValue_h3", 9);
        SetMain(l, "sensitivityValue_h1", 7);
        SaveSlot fr = Slots.CreateKind(l, v08, SaveKinds.Standard, bd, false, null, "  ");
        RegData frs = fr.HasSettings ? RegFile.Load(fr.RegPath) : null;
        Check(frs != null && frs.Values.Count == 2 && frs.Values.Exists(delegate (RegValueRaw x) { return x.Name == "EULA_h1"; })
              && frs.Values.Exists(delegate (RegValueRaw x) { return x.Name == "languageValue_h3"; }), "новый сейв: условия и язык из основного, без остальных настроек");
        Check(fr.Name.StartsWith("666 (не бомж)"), "пустое имя — имя шаблона: " + fr.Name);
        SaveSlot named = Slots.CreateKind(l, v08, SaveKinds.NewGame, bd, false, null, "Бомж для друзей");
        Check(named.Name == "Бомж для друзей", "имя, заданное при создании");
        Slots.Delete(l, v08.Name, fr.Id);
        Slots.Delete(l, v08.Name, named.Id);
        GameVersion v063f = Catalog.Find("0.6.3.1");
        SaveSlot fr6 = Slots.CreateKind(l, v063f, SaveKinds.Standard, FakeBuild("fit-C0", true, new[] { "saveData.txt", "SaveFile.es3", "myTotalExp", "LighterInventory" }, new[] { "Spirit" }), false);
        RegData fr6s = RegFile.Load(fr6.RegPath);
        Check(fr6s.Values.Count == 1 && fr6s.Values[0].Name == "EULA_h1", "0.6.3.1: язык из основного не берётся (список не проверен)");
        RegValueRaw lang6 = new RegValueRaw();
        lang6.Key = ""; lang6.Name = "languageValue_h3"; lang6.Type = 4; lang6.Data = new byte[] { 2, 0, 0, 0 };
        fr6s.Values.Add(lang6);
        RegFile.Write(fr6s, fr6.RegPath, null);   // the game asked the language in that save
        RegData fr6b = RegFile.Load(Slots.CreateKind(l, v063f, SaveKinds.NewGame, FakeBuild("fit-C0", true, new[] { "saveData.txt", "SaveFile.es3", "myTotalExp", "LighterInventory" }, new[] { "Spirit" }), false).RegPath);
        Check(fr6b.Values.Exists(delegate (RegValueRaw x) { return x.Name == "languageValue_h3" && x.Data[0] == 2; }), "0.6.3.1: язык из сыгранного шаблона той же версии");
        using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(l.RegParent + "\\" + l.RegName))
        {
            k.DeleteValue("EULA_h1"); k.DeleteValue("languageValue_h3"); k.DeleteValue("sensitivityValue_h1");
        }

        SaveSlot n = Slots.CreateKind(l, v08, SaveKinds.NewGame, bd, false);
        Es3Text tn = ReadEs3(n.GameDir);
        Check(tn.GetInt("Level") == 1 && tn.GetInt("PlayersMoney") == 0 && tn.GetInt("Experience") == 0 && tn.GetInt("Prestige") == 0,
              "«0 (бомж)»: файл уровня 1, не пустая папка");
        // a file of a few keys made 0.8.1.7 take its cloud backup (12.12): D kinds are a copy of the main save
        Check(tn.Has("diedAmount") && ts.Has("diedAmount") && tn.GetInt("LighterInventory") == 0, "D: «бомж» и «666» — копия основного, предметы обнулены");
        // 0.8.1.7 shows the larger of Level and myTotalExp / 100 (12.12: a copy with myTotalExp 178140 showed 1781)
        Check(tn.GetInt("myTotalExp") == 100 && ts.GetInt("myTotalExp") == 66600, "D: myTotalExp вместе с уровнем");
        SaveSlot s2 = Slots.CreateKind(l, v08, SaveKinds.Standard, bd, false);
        Check(s2.Id != s.Id && s2.Name != s.Name, "второй «666» — своё имя: " + s2.Name);
        Check(Slots.List(l, v08.Name)[0].Id == p.Id, "«Мой сейв» первый в списке");

        // «Свой»: numbers by hand, within the version's limits; items of the main save
        SaveProgress num = new SaveProgress();
        num.Level = 123; num.Money = 4567;
        SaveSlot cu = Slots.CreateKind(l, v08, SaveKinds.Custom, bd, false, num);
        Es3Text tcu = ReadEs3(cu.GameDir);
        Check(cu.Name == "Свой" && tcu.GetInt("Level") == 123 && tcu.GetInt("myTotalExp") == 12300 && tcu.GetInt("PlayersMoney") == 4567
              && tcu.GetInt("LighterInventory") == 3 && tcu.GetInt("Prestige") == 0, "D «Свой»: 123, $4567, предметы из основного");
        num.Level = 0;
        bool bad = false;
        try { Slots.CreateKind(l, v08, SaveKinds.Custom, bd, false, num); } catch (ArgumentException) { bad = true; }
        Check(bad, "«Свой» с уровнем 0 не создаётся");

        // C: experience, money, the items the version knows
        string bc = FakeBuild("fit-C", true, new[] { "saveData.txt", "SaveFile.es3", "myTotalExp", "LighterInventory" }, new[] { "Spirit" });
        GameVersion v063 = Catalog.Find("0.6.3.1");
        SaveSlot pc = Slots.CreateKind(l, v063, SaveKinds.Mine, bc, false);
        Es3Text tc = new Es3Text(Es3.Decrypt(File.ReadAllBytes(Path.Combine(pc.GameDir, SaveAdapter.FileC))));
        Check(tc.GetInt("myTotalExp") == 8700 && tc.GetInt("PlayersMoney") == 11562081 && tc.GetInt("LighterInventory") == 3 && !tc.Has("TripodInventory"),
              "C: опыт, деньги и только знакомые предметы");
        SaveSlot nc = Slots.CreateKind(l, v063, SaveKinds.NewGame, bc, false);
        Check(Directory.GetFiles(nc.GameDir).Length == 0, "C «Новая игра»: пустая папка");

        // E templates: from a copy of the main save (an empty 0.9+ save is replaced from the cloud, 12.12)
        GameVersion v09 = Catalog.Find("0.9.6.1");
        SaveSlot se = Slots.CreateKind(l, v09, SaveKinds.Standard, FitBuildE(), false);
        Es3Text tse = ReadEs3(se.GameDir);
        Check(tse.GetInt("NewLevel") == 666 && tse.GetInt("Prestige") == 0 && tse.GetInt("PrestigeIndex") == 0 && tse.GetInt("PlayersMoney") == 666666
              && tse.GetInt("Experience") == 0 && tse.Has("diedAmount"), "E «666»: копия основного, престиж и индекс 0");
        SaveSlot ne = Slots.CreateKind(l, v09, SaveKinds.NewGame, FitBuildE(), false);
        Es3Text tne = ReadEs3(ne.GameDir);
        Check(tne.GetInt("NewLevel") == 1 && tne.GetInt("PlayersMoney") == 0 && tne.GetInt("TripodInventory") == 0 && tne.GetInt("Prestige") == 0, "E «0 (бомж)»");
        num.Level = 500; num.Prestige = 3; num.Money = 42;
        SaveSlot ce = Slots.CreateKind(l, v09, SaveKinds.Custom, FitBuildE(), false, num);
        Es3Text tce = ReadEs3(ce.GameDir);
        Check(tce.GetInt("NewLevel") == 500 && tce.GetInt("Prestige") == 3 && tce.GetInt("PrestigeIndex") == 3 && tce.GetInt("PlayersMoney") == 42
              && tce.GetInt("Experience") == 0 && tce.GetInt("TripodInventory") == 4, "E «Свой»: уровень, престиж и индекс, деньги, предметы на месте");
        bool threw;

        // B «Стандартный 666»: items under the game's own misspelled keys
        string bb = FakeBuild("fit-B", true, new[] { "saveData.txt", "PlayersMoney", "CrucifixNnventory", "SaltInventory" }, new[] { "Spirit" });
        GameVersion vb = Catalog.Find("2020-09");
        SaveSlot sb = Slots.CreateKind(l, vb, SaveKinds.Standard, bb, false);
        BText tb = new BText(XorSave.Decode(File.ReadAllBytes(Path.Combine(sb.GameDir, "saveData.txt"))));
        Check(tb.GetInt("myTotalExp") == 66600 && tb.GetInt("PlayersMoney") == 666666 && tb.GetInt("CrucifixNnventory") == 666
              && tb.GetInt("SaltInventory") == 666 && tb.GetInt("CrucifixInventory") == null, "B: 666, предметы с опечатками игры");

        // break before the rename: the save is filled inside prepare
        int before = Slots.List(l, vb.Name).Count;
        threw = false;
        SaveKinds.CrashAt = delegate (string at) { throw new IOException("обрыв: " + at); };
        try { Slots.CreateKind(l, vb, SaveKinds.Standard, bb, false); }
        catch (IOException) { threw = true; }
        finally { SaveKinds.CrashAt = null; }
        Check(threw, "обрыв при заполнении");
        Check(Slots.List(l, vb.Name).Count == before, "сейв не появился");
        Check(!Directory.Exists(l.VersionDir(vb.Name)) || Directory.GetDirectories(l.VersionDir(vb.Name), ".new-*").Length == 0, "и временной папки не осталось");

        Check(BytesEqual(mainBefore, File.ReadAllBytes(MainSave.FilePath(l))), "основной сейв не изменился");
    }

    static void TestBeforeLaunch()
    {
        SaveLayout l = SynthLayout("before", SampleE());
        string be = FitBuildE();
        GameVersion v09 = Catalog.Find("0.9.6.1");
        SaveSlot p = Slots.CreateKind(l, v09, SaveKinds.Mine, be, true);
        Check(ReadEs3(p.GameDir).GetInt("NewLevel") == 999, "создан уже с уровнем 999");

        // the main save moved on since: the next launch takes it again
        Es3Text m = new Es3Text(SampleE());
        m.SetInt("PlayersMoney", 5, false);
        File.WriteAllBytes(MainSave.FilePath(l), Es3.Encrypt(m.Text));
        File.WriteAllText(MainSave.FilePath(l) + ".bac", "bac");
        byte[] mainBefore = File.ReadAllBytes(MainSave.FilePath(l));
        List<string> said = SaveFit.BeforeLaunch(l, p, v09, be);
        Info(string.Join(" | ", said.ToArray()));
        Es3Text t = ReadEs3(p.GameDir);
        Check(t.GetInt("PlayersMoney") == 5 && t.GetInt("NewLevel") == 999 && t.GetInt("Prestige") == 20, "свежие деньги из основного, срезано по версии");
        Check(File.ReadAllText(Path.Combine(p.GameDir, SaveAdapter.FileDE + ".bac")) == "bac", ".bac игры тоже взят");
        Check(said.Contains("«Мой сейв» собран из основного сейва"), "сообщение");
        Check(BytesEqual(mainBefore, File.ReadAllBytes(MainSave.FilePath(l))), "основной сейв не изменился");
        Check(Ini.Load(p.IniPath).Get("mine", "pending", "") == "1", "перед игрой отмечено: ждём итог");

        // the game changed nothing: no copy
        Check(Slots.KeepMine(l, v09.Name, p.Id) == null && Slots.List(l, v09.Name).Count == 1 && Ini.Load(p.IniPath).Get("mine", "pending", "") == "",
              "игра ничего не поменяла — копии нет");

        // the game played: the result goes into «Мой сейв + прогресс», selected; «Мой сейв» is built again next time
        SaveFit.BeforeLaunch(l, p, v09, be);
        Es3Text g = ReadEs3(p.GameDir);
        g.SetInt("PlayersMoney", 777, false);
        File.WriteAllBytes(Path.Combine(p.GameDir, SaveAdapter.FileDE), Es3.Encrypt(g.Text));
        SaveSlot k = Slots.KeepMine(l, v09.Name, p.Id);
        Check(k != null && k.Name == "Мой сейв + прогресс" && k.From == SaveKinds.MinePlus && k.Source == "Мой сейв" && Slots.CurrentId(l, v09.Name) == k.Id,
              "итог игры — новый «Мой сейв + прогресс», он выбран");
        Check(ReadEs3(k.GameDir).GetInt("PlayersMoney") == 777 && k.HasSettings, "в нём прогресс игры и настройки");
        Check(Slots.KeepMine(l, v09.Name, p.Id) == null, "второй раз не копирует");
        SaveFit.BeforeLaunch(l, p, v09, be);
        Check(ReadEs3(p.GameDir).GetInt("PlayersMoney") == 5 && ReadEs3(k.GameDir).GetInt("PlayersMoney") == 777, "«Мой сейв» снова из основного, копия не тронута");

        // a broken session left the game in «Мой сейв»: the next launch saves it first
        g = ReadEs3(p.GameDir);
        g.SetInt("PlayersMoney", 888, false);
        File.WriteAllBytes(Path.Combine(p.GameDir, SaveAdapter.FileDE), Es3.Encrypt(g.Text));
        said = SaveFit.BeforeLaunch(l, p, v09, be);
        SaveSlot k2 = Slots.Current(l, v09.Name);
        Check(k2.Name == "Мой сейв + прогресс (2)" && ReadEs3(k2.GameDir).GetInt("PlayersMoney") == 888 && ReadEs3(p.GameDir).GetInt("PlayersMoney") == 5,
              "обрыв: игра сохранена в «" + k2.Name + "» до пересборки");
        // ...or the window's start does
        g = ReadEs3(p.GameDir);
        g.SetInt("PlayersMoney", 999, false);
        File.WriteAllBytes(Path.Combine(p.GameDir, SaveAdapter.FileDE), Es3.Encrypt(g.Text));
        Check(Slots.KeepAllMine(l) == 1 && ReadEs3(Slots.Current(l, v09.Name).GameDir).GetInt("PlayersMoney") == 999, "обрыв: при старте окна тоже");
        Check(BytesEqual(mainBefore, File.ReadAllBytes(MainSave.FilePath(l))), "основной сейв так и не изменился");

        // other saves are only fitted
        SaveSlot c = Slots.CreateCopy(l, v09.Name, k.Id, false);
        Es3Text ct = ReadEs3(c.GameDir);
        ct.SetInt("PlayersMoney", 77, false);
        File.WriteAllBytes(Path.Combine(c.GameDir, SaveAdapter.FileDE), Es3.Encrypt(ct.Text));
        SaveFit.BeforeLaunch(l, c, v09, be);
        Check(ReadEs3(c.GameDir).GetInt("PlayersMoney") == 77, "копия не берётся из основного");

        // D: «Мой сейв» from the main save's pre-prestige progress, again before every launch
        SaveLayout ld = SynthLayout("before-d", MainWithOld());
        string bd = FitBuildD();
        GameVersion v08 = Catalog.Find("0.8.1.7");
        SaveSlot md = Slots.CreateKind(ld, v08, SaveKinds.Mine, bd, true);
        Es3Text gd = ReadEs3(md.GameDir);
        gd.SetInt("Level", 5, false);
        File.WriteAllBytes(Path.Combine(md.GameDir, SaveAdapter.FileDE), Es3.Encrypt(gd.Text));
        SaveFit.BeforeLaunch(ld, md, v08, bd);
        Check(ReadEs3(md.GameDir).GetInt("Level") == 87 && ReadEs3(md.GameDir).GetInt("Prestige") == 0, "D: «Мой сейв» снова 87 из основного");

        // no own progress: no «Мой сейв», the first save is «0 (бомж)»
        Check(!SaveKinds.MineAvailable(SaveGen.D, SampleE()) && SaveKinds.MineAvailable(SaveGen.E, SampleE()) && !SaveKinds.MineAvailable(SaveGen.E, null)
              && SaveKinds.First(false) == SaveKinds.NewGame && SaveKinds.First(true) == SaveKinds.Mine, "когда «Мой сейв» есть и что вместо него");
    }

    static void TestSaveEdit()
    {
        GameVersion v08 = Catalog.Find("0.8.1.7"), v09 = Catalog.Find("0.9.6.1");
        Check(SaveEdit.Check(v09, SaveGen.E, 1000, 0, 0) != null && SaveEdit.Check(v09, SaveGen.E, 999, 21, 0) != null
              && SaveEdit.Check(v09, SaveGen.E, 999, 20, 0) == null && SaveEdit.Check(v08, SaveGen.D, 0, 0, 0) != null, "пределы");
    }

    static void TestSessionRecord()
    {
        SaveLayout l = SynthLayout("record", null);
        SessionRecord r = SessionRecord.Begin(l, "0.8.1.7", "id-1");
        r.SlotName = "Мой прогресс";
        r.Fit.Add("Престиж 3 → 0: в 0.8.1.7 престижей ещё нет");
        r.Extra["k"] = "v";
        r.ExitCode = 0;
        r.End("ok", null);
        SessionRecord b = SessionRecord.Load(l);
        Check(b != null && b.Version == "0.8.1.7" && b.Slot == "id-1" && b.SlotName == "Мой прогресс" && b.Result == "ok"
              && b.Fit.Count == 1 && b.Fit[0] == r.Fit[0] && b.Extra["k"] == "v" && b.ExitCode == 0 && b.Ended >= b.Started, "всё прочитано");
    }

    // ------------------------------------------------------------ phase 3: statistics both ways

    static string StatsBuildD()
    {
        return FakeBuild("stats-D", false, new[] { FitLiterals[0], FitLiterals[1], FitLiterals[2], "diedAmountdistanceTravelled" }, new[] { "Spirit", "Yokai" });
    }

    /// <summary>What a game session would do to the version's save.</summary>
    static void PlayInSlot(SaveSlot s, Action<Es3Text> change)
    {
        string p = Path.Combine(s.GameDir, SaveAdapter.FileDE);
        Es3Text t = new Es3Text(Es3.Decrypt(File.ReadAllBytes(p)));
        change(t);
        File.WriteAllBytes(p, Es3.Encrypt(t.Text));
    }

    static long DictVal(List<KeyValuePair<string, long>> d, string key)
    {
        foreach (KeyValuePair<string, long> e in d) if (e.Key == key) return e.Value;
        return -1;
    }

    static void TestStatsRoundTrip()
    {
        SaveLayout l = StatsOn(SynthLayout("stats", SampleE()));
        string bd = StatsBuildD();
        GameVersion v = Catalog.Find("0.8.1.7");
        SaveSlot s = Slots.CreateKind(l, v, SaveKinds.Standard, bd, true);
        PlayInSlot(s, delegate (Es3Text x) { x.SetInt("diedAmount", 1, false); });   // D starts from a copy of the main save

        SaveFit.BeforeLaunch(l, s, v, bd);
        Es3Text t = ReadEs3(s.GameDir);
        double dist;
        bool isFloat;
        Check(t.GetInt("diedAmount") == 4276 && t.GetNumber("distanceTravelled", out dist, out isFloat) && isFloat && dist == 5935318.5, "туда: счётчики из основного, дробные дробными");
        Check(t.GetInt("Level") == 666 && t.GetInt("PlayersMoney") == 666666, "прогресс версии не тронут");
        List<KeyValuePair<string, long>> g = t.GetDict("mostCommonGhosts");
        Check(g.Count == 1 && g[0].Key == "Yokai" && g[0].Value == 674, "туда: только знакомые призраки");
        Check(t.GetDict("playedMaps").Count == 2, "туда: только знакомые карты");
        Check(File.Exists(Path.Combine(s.Dir, StatsSync.StartFile)), "stats-start.txt рядом с slot.ini");

        PlayInSlot(s, delegate (Es3Text x)
        {
            x.SetInt("diedAmount", 4280, false);
            double d0; bool f0;
            x.GetNumber("distanceTravelled", out d0, out f0);
            x.SetNumber("distanceTravelled", d0 + 100.5);
            x.SetDict("mostCommonGhosts", new List<KeyValuePair<string, long>> { new KeyValuePair<string, long>("Yokai", 676), new KeyValuePair<string, long>("Spirit", 1) });
            x.SetDict("ghostKills", new List<KeyValuePair<string, long>> { new KeyValuePair<string, long>("Yokai", 100) });   // went down: skipped
            List<KeyValuePair<string, long>> m = x.GetDict("playedMaps");
            m[0] = new KeyValuePair<string, long>(m[0].Key, m[0].Value + 1);
            x.SetDict("playedMaps", m);
        });
        string line = StatsSync.Pull(l, s, v, bd);
        Info(line);
        Es3Text main = new Es3Text(MainSave.Text(l));
        Check(main.GetInt("diedAmount") == 4280, "обратно: смерти 4276 → 4280");
        main.GetNumber("distanceTravelled", out dist, out isFloat);
        Check(isFloat && Math.Abs(dist - 5935419) < 1, "обратно: дробный счётчик прибавлен: " + dist);
        List<KeyValuePair<string, long>> mg = main.GetDict("mostCommonGhosts");
        Check(DictVal(mg, "Yokai") == 676 && DictVal(mg, "Spirit") == 1 && DictVal(mg, "Obambo") == 29 && DictVal(mg, "Gallu") == 31,
              "призраки: прибавка, новый добавлен, незнакомые версии остались");
        Check(DictVal(main.GetDict("ghostKills"), "Yokai") == 203, "уменьшившийся счётчик пропущен");
        List<KeyValuePair<string, long>> mm = main.GetDict("playedMaps");
        Check(DictVal(mm, "11") == 2450 && DictVal(mm, "13") == 5 && DictVal(mm, "42") == 35, "карты: прибавка, чужие на месте");
        Check(main.GetInt("PlayersMoney") == 11562081 && main.GetInt("NewLevel") == 1695 && main.GetInt("Prestige") == 24, "прогресс основного не тронут");
        Check(line != null && line.StartsWith("Статистика из 0.8.1.7 добавлена"), "строка для окна");
        Check(!File.Exists(Path.Combine(s.Dir, StatsSync.StartFile)) && !File.Exists(Path.Combine(l.DataDir, StatsSync.JournalFile)), "stats-start и журнал убраны");
        string[] zips = Directory.GetFiles(l.BackupsDir, "*перед статистикой из 0.8.1.7*.zip");
        Check(zips.Length == 1, "резервная копия основного перед правкой");

        byte[] mainNow = File.ReadAllBytes(MainSave.FilePath(l));
        Check(StatsSync.Pull(l, s, v, bd) == null && BytesEqual(mainNow, File.ReadAllBytes(MainSave.FilePath(l))), "второй раз та же разница не прибавляется");

        SaveFit.BeforeLaunch(l, s, v, bd);
        Check(ReadEs3(s.GameDir).GetInt("diedAmount") == 4280, "следующий запуск видит 4280");
        Check(StatsSync.Pull(l, s, v, bd) == null && BytesEqual(mainNow, File.ReadAllBytes(MainSave.FilePath(l))), "зашёл и вышел — основной не тронут");
        Check(!File.Exists(Path.Combine(s.Dir, StatsSync.StartFile)), "stats-start убран и тут");
    }

    /// <summary>
    /// 12.12 on 0.8.1.7 the game rejected the save and took its cloud backup (the whole current save). The unknown ghosts and
    /// maps there, absent from stats-start, were added to the main save in full and doubled it.
    /// </summary>
    static void TestStatsCloudCopy()
    {
        string bd = StatsBuildD();
        GameVersion v = Catalog.Find("0.8.1.7");
        Action<Es3Text> cloud = delegate (Es3Text x)
        {
            x.SetDict("mostCommonGhosts", new List<KeyValuePair<string, long>> {
                new KeyValuePair<string, long>("Yokai", 675), new KeyValuePair<string, long>("Obambo", 29), new KeyValuePair<string, long>("Gallu", 31) });
            x.SetDict("playedMaps", new List<KeyValuePair<string, long>> {
                new KeyValuePair<string, long>("11", 2449), new KeyValuePair<string, long>("0", 5486), new KeyValuePair<string, long>("13", 5),
                new KeyValuePair<string, long>("-1", 3), new KeyValuePair<string, long>("42", 35) });
        };

        // no revert in the log: only what the version knows can grow
        SaveLayout l = StatsOn(SynthLayout("stats-cloud", SampleE()));
        SaveSlot s = Slots.CreateKind(l, v, SaveKinds.Standard, bd, true);
        SaveFit.BeforeLaunch(l, s, v, bd);
        PlayInSlot(s, cloud);
        StatsSync.Pull(l, s, v, bd);
        Es3Text m = new Es3Text(MainSave.Text(l));
        List<KeyValuePair<string, long>> g = m.GetDict("mostCommonGhosts"), mp = m.GetDict("playedMaps");
        Check(DictVal(g, "Yokai") == 675 && DictVal(g, "Obambo") == 29 && DictVal(g, "Gallu") == 31, "незнакомые призраки не удвоились: " + Dump(g));
        Check(DictVal(mp, "13") == 5 && DictVal(mp, "-1") == 3 && DictVal(mp, "42") == 35, "незнакомые карты не удвоились: " + Dump(mp));

        // the log says the game took its cloud backup: nothing goes into the main save
        SaveLayout l2 = StatsOn(SynthLayout("stats-cloud-log", SampleE()));
        SaveSlot s2 = Slots.CreateKind(l2, v, SaveKinds.Standard, bd, true);
        SaveFit.BeforeLaunch(l2, s2, v, bd);
        PlayInSlot(s2, cloud);
        File.WriteAllText(Path.Combine(s2.GameDir, "Player.log"), "Loaded Level: Main Menu\nSuccessfully reverted to backup\n");
        byte[] mainBefore = File.ReadAllBytes(MainSave.FilePath(l2));
        string line = StatsSync.Pull(l2, s2, v, bd);
        Check(BytesEqual(mainBefore, File.ReadAllBytes(MainSave.FilePath(l2))), "из облака: основной сейв не тронут");
        Check(line != null && line.Contains("не перенесена") && !File.Exists(Path.Combine(s2.Dir, StatsSync.StartFile)), "строка и stats-start убран: " + line);
    }

    static string Dump(List<KeyValuePair<string, long>> d)
    {
        List<string> r = new List<string>();
        foreach (KeyValuePair<string, long> e in d) r.Add(e.Key + "=" + e.Value);
        return string.Join(",", r.ToArray());
    }

    /// <summary>The statistics checkbox on (it is off by default).</summary>
    static SaveLayout StatsOn(SaveLayout l)
    {
        Directory.CreateDirectory(l.DataDir);
        File.WriteAllText(Path.Combine(l.DataDir, "settings.ini"), "[settings]\r\nstatsSync=1\r\n");
        return l;
    }

    static void TestStatsCrash()
    {
        string bd = StatsBuildD();
        GameVersion v = Catalog.Find("0.8.1.7");
        foreach (string point in new[] { "stats-journal", "stats-written", "foreign" })
        {
            SaveLayout l = StatsOn(SynthLayout("stats-" + point, SampleE()));
            SaveSlot s = Slots.CreateKind(l, v, SaveKinds.Standard, bd, true);
            SaveFit.BeforeLaunch(l, s, v, bd);
            PlayInSlot(s, delegate (Es3Text x) { x.SetInt("diedAmount", 4277, false); });
            string at = point == "foreign" ? "stats-journal" : point;
            StatsSync.CrashAt = delegate (string p) { if (p == at) throw new IOException("обрыв " + p); };
            bool threw = false;
            try { StatsSync.Pull(l, s, v, bd); }
            catch (IOException) { threw = true; }
            finally { StatsSync.CrashAt = null; }
            Check(threw && File.Exists(Path.Combine(l.DataDir, StatsSync.JournalFile)), point + ": журнал остался");
            long expect = point == "stats-journal" || point == "stats-written" ? 4277 : 1;
            if (point == "foreign")
            {
                Es3Text m = new Es3Text(MainSave.Text(l));
                m.SetInt("diedAmount", 1, false);
                File.WriteAllBytes(MainSave.FilePath(l), Es3.Encrypt(m.Text));
            }
            string said = StatsSync.Recover(l);
            Check(new Es3Text(MainSave.Text(l)).GetInt("diedAmount") == expect, point + ": в основном " + expect + " — ни потери, ни двойного счёта");
            Check(!File.Exists(Path.Combine(l.DataDir, StatsSync.JournalFile)) && !File.Exists(Path.Combine(s.Dir, StatsSync.StartFile)), point + ": журнал и stats-start убраны");
            Check(point == "foreign" ? said != null && said.Contains("не перенесена") : point == "stats-written" ? said == null : said != null, point + ": " + said);
            Check(StatsSync.Recover(l) == null && new Es3Text(MainSave.Text(l)).GetInt("diedAmount") == expect, point + ": повтор ничего не меняет");
        }

        // the checkbox off (the default: no settings.ini): nothing goes there or back
        SaveLayout lo = SynthLayout("stats-off", SampleE());
        SaveSlot so = Slots.CreateKind(lo, v, SaveKinds.Standard, bd, true);
        PlayInSlot(so, delegate (Es3Text x) { x.SetInt("diedAmount", 1, false); });
        SaveFit.BeforeLaunch(lo, so, v, bd);
        Check(ReadEs3(so.GameDir).GetInt("diedAmount") == 1 && !File.Exists(Path.Combine(so.Dir, StatsSync.StartFile)), "выключено: ничего не переносится");
    }

    // ------------------------------------------------------------ phase 4: settings from the current version

    static object LiveValue(SaveLayout l, string name)
    {
        using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(l.RegParent + "\\" + l.RegName))
            return k == null ? null : k.GetValue(name);
    }

    static void SetMain(SaveLayout l, string name, int value)
    {
        using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(l.RegParent + "\\" + l.RegName))
            k.SetValue(name, value, Microsoft.Win32.RegistryValueKind.DWord);
    }

    static void TestSettingsCarry()
    {
        Check(SettingsCarry.Carries("sensitivityValue_h3311", false) && SettingsCarry.Carries("Screenmanager Resolution Width_h182942802", false)
              && SettingsCarry.Carries("Screenmanager Native RefreshRate Numerator_h1", false), "белый список");
        Check(!SettingsCarry.Carries("resolutionValue_h1", true) && !SettingsCarry.Carries("UserID_h1", true) && !SettingsCarry.Carries("EULA_h1", true)
              && !SettingsCarry.Carries("unity.player_session_count_h922449978", true) && !SettingsCarry.Carries("ControlOverrides_h1", true), "чёрный список");
        Check(!SettingsCarry.Carries("languageValue_h5", false) && SettingsCarry.Carries("languageValue_h5", true), "язык — только где проверено");
        Check(SettingsCarry.LanguageFor("0.8.1.7") && SettingsCarry.LanguageFor("0.21.0.1") && !SettingsCarry.LanguageFor("0.6.3.1") && !SettingsCarry.LanguageFor("2020-09"),
              "язык: 0.8+ да, 0.6.3.1 и 2020-09 нет");

        // a save without settings in 0.6.3.1: the white list of the main key, no language
        SaveLayout l = SynthLayout("carry", SampleE());
        SetMain(l, "sensitivityValue_h1", 42);
        SetMain(l, "resolutionValue_h2", 5);
        SetMain(l, "languageValue_h3", 9);
        SaveSlot e = Slots.CreateEmpty(l, "0.6.3.1", "Сейв 1", true);
        SaveSwap swap = new SaveSwap(l);
        swap.SwapIn("0.6.3.1", e.Id);
        Check(Convert.ToInt32(LiveValue(l, "sensitivityValue_h1")) == 42 && Convert.ToInt32(LiveValue(l, "Screenmanager Resolution Width_h182942802")) == 1920,
              "чувствительность и разрешение из актуальной");
        Check(LiveValue(l, "resolutionValue_h2") == null && LiveValue(l, "languageValue_h3") == null && LiveValue(l, "unity.player_session_count_h922449978") == null,
              "номер разрешения, язык (0.6.3.1) и unity.* не взяты");
        swap.Recover();
        Check(Convert.ToInt32(LiveValue(l, "resolutionValue_h2")) == 5 && Convert.ToInt32(LiveValue(l, "languageValue_h3")) == 9, "основной ключ вернулся целиком");
        RegData saved = RegFile.Load(Slots.Find(l, "0.6.3.1", e.Id).RegPath);
        Check(saved.Values.Exists(delegate (RegValueRaw v) { return v.Name == "sensitivityValue_h1"; }), "после игры настройки остались и в сейве");

        // a save with its own settings in 0.8.1.7: carried ones on top, graphics its own, language carried
        SaveSlot c = Slots.CreateEmpty(l, "0.8.1.7", "Сейв 1", true);
        RegData own = new RegData();
        own.Keys.Add("");
        foreach (KeyValuePair<string, int> kv in new[] { new KeyValuePair<string, int>("sensitivityValue_h1", 7), new KeyValuePair<string, int>("resolutionValue_h2", 101) })
        {
            RegValueRaw v = new RegValueRaw();
            v.Key = "";
            v.Name = kv.Key;
            v.Type = 4;
            v.Data = BitConverter.GetBytes(kv.Value);
            own.Values.Add(v);
        }
        RegFile.Write(own, c.RegPath, null);
        swap.SwapIn("0.8.1.7", c.Id);
        Check(Convert.ToInt32(LiveValue(l, "sensitivityValue_h1")) == 42 && Convert.ToInt32(LiveValue(l, "resolutionValue_h2")) == 101
              && Convert.ToInt32(LiveValue(l, "languageValue_h3")) == 9, "поверх своих: чувствительность из актуальной, графика своя, язык взят");
        swap.Recover();

        // the checkbox off: only the save's own settings
        Directory.CreateDirectory(l.DataDir);
        Ini st = Ini.Load(Path.Combine(l.DataDir, "settings.ini"));
        st.Set("settings", "settingsFromMain", "0");
        st.Save(Path.Combine(l.DataDir, "settings.ini"));
        RegFile.Write(own, c.RegPath, null);   // after the last game its settings were saved with the carried values
        swap.SwapIn("0.8.1.7", c.Id);
        Check(Convert.ToInt32(LiveValue(l, "sensitivityValue_h1")) == 7 && LiveValue(l, "languageValue_h3") == null, "выключено: только свои настройки сейва");
        swap.Recover();
        Check(Convert.ToInt32(LiveValue(l, "sensitivityValue_h1")) == 42, "основной на месте");
    }

    // ------------------------------------------------------------ phase 5: game log and the error report

    const string LogOld =
        "Initialize engine version: 2019.4.4f1\n" +
        "Direct3D:\n    Version:  Direct3D 11.0 [level 11.1]\n    Renderer: Radeon RX 580 Series (ID=0x67df)\n" +
        "Found best region: 'eu' ping: 48\n" +
        "OnConnectedToMaster\n" +
        "Room Created\n" +
        "ServerManager:SetPlayerInformation\nServerManager:SetPlayerInformation\n" +
        "NullReferenceException: Object reference not set to an instance of an object\n  at PrestigeScreen.Load () [0x00000] in <abc>:0\n  at MainManager.Start () [0x00000] in <abc>:0\n  at X.Y ()\n\n" +
        "NullReferenceException: Object reference not set to an instance of an object\n  at PrestigeScreen.Load () [0x00000] in <abc>:0\n  at MainManager.Start () [0x00000] in <abc>:0\n\n" +
        "Uploading Crash Report\n" +
        "System.IndexOutOfRangeException: Index was outside the bounds of the array.\n  at ഫപവശ.ഫ ()\n";

    static void TestGameLog()
    {
        GameLogResult r = GameLog.Analyze(LogOld);
        Check(r.Connected && r.Region == "eu" && r.OwnRoom && r.PlayerInfo == 2 && !r.Offline, "сервер, регион, комната, игроки");
        Check(r.Gpu == "Radeon RX 580 Series (ID=0x67df)", "видеокарта: " + r.Gpu);
        Check(r.ErrorCount == 3 && r.Errors.Count == 2 && r.Errors[0].EndsWith("(×2)") && r.Errors[0].Contains("PrestigeScreen.Load") && !r.Errors[0].Contains("X.Y"),
              "ошибки: повторы склеены, две строки стека: " + string.Join(" / ", r.Errors.ToArray()));
        Check(r.Errors[1].StartsWith("System.IndexOutOfRangeException"), "исключение с пространством имён");
        Check(r.Rejected == null && !r.FromCloud && GameLog.Problem(r, false, 0) == null, "Uploading Crash Report — не падение, проблем нет");
        Check(r.OnlineText() == "подключился к серверу (eu), своя комната, игроки в комнате: 2 раз", r.OnlineText());

        GameLogResult h = GameLog.Analyze("x\r\n[Hacked Level] HACKER DETECTED: level 1695 prestige 24\r\nRevertToCloudBackup\r\nEnterOfflineRoom\r\n");
        Check(h.Rejected != null && h.Rejected.Contains("HACKER DETECTED") && h.FromCloud && h.Offline, "отказ сейва, облако, офлайн (CRLF)");
        Check(GameLog.Problem(h, false, 0).StartsWith("Игра не приняла сейв"), "строка про отказ");
        Check(GameLog.Problem(h, true, 0) == "Игра вылетела" && GameLog.Problem(GameLog.Analyze(""), false, 3).Contains("код 3")
              && GameLog.Problem(null, false, int.MinValue) == null, "падение, код выхода, без лога");
        Check(GameLog.Analyze("ничего").OnlineText() == "", "без признаков — не определено");

        string crashes = Path.Combine(work, "crashes");
        if (Directory.Exists(crashes)) Directory.Delete(crashes, true);
        DateTime from = DateTime.UtcNow;
        Check(GameLog.FindCrash(crashes, from, from) == null, "нет папки падений");
        Directory.CreateDirectory(Path.Combine(crashes, "Crash_old"));
        Directory.SetCreationTimeUtc(Path.Combine(crashes, "Crash_old"), from.AddHours(-1));
        Check(GameLog.FindCrash(crashes, from, DateTime.UtcNow) == null, "старое падение не считается");
        Directory.CreateDirectory(Path.Combine(crashes, "Crash_new"));
        Check(GameLog.FindCrash(crashes, from, DateTime.UtcNow).EndsWith("Crash_new"), "падение в сеансе найдено");
    }

    static void TestReport()
    {
        string s = PhasmoLauncher.Report.Scrub("C:\\Users\\Ivan\\AppData\\LocalLow x C:/Users/Ivan/y Ivan ivanov IVAN 76561198012345678 UnityID: 7f3a-11 player_id\":\"abc123\" " +
                                "session_token=tok9 ip 85.12.33.4 версия 0.8.1.7 и 0.21.0.1 ПК DESKTOP-Q1 Steam\\userdata\\55219999\\7", "C:\\Users\\Ivan", "Ivan", "DESKTOP-Q1");
        Info(s);
        Check(!s.Contains("Ivan\\") && s.Contains("%USERPROFILE%\\AppData") && s.Contains("%USERPROFILE%/y"), "путь профиля");
        Check(!s.Contains(" Ivan ") && s.Contains("%USERNAME% ivanov") && !s.Contains("IVAN"), "имя пользователя словом, не частью слова");
        Check(!s.Contains("76561198012345678") && !s.Contains("7f3a-11") && !s.Contains("abc123") && !s.Contains("tok9") && !s.Contains("85.12.33.4"),
              "Steam ID, UnityID, player_id, токен, IP");
        Check(!s.Contains("55219999") && s.Contains("userdata\\<SteamID>\\7"), "номер аккаунта в Steam\\userdata");
        Check(s.Contains("0.8.1.7") && s.Contains("0.21.0.1") && s.Contains("%COMPUTERNAME%"), "версии игры остались, имя ПК убрано");

        List<string> slice = PhasmoLauncher.Report.LogSlice("2026-12-12 10:00:00 [окно] a\n2026-12-12 12:00:00 [сеанс] b\n  продолжение\n2026-12-12 14:00:00 [окно] c\n",
                                             new DateTime(2026, 12, 12, 11, 59, 0), new DateTime(2026, 12, 12, 12, 5, 0));
        Check(slice.Count == 2 && slice[0].EndsWith("b") && slice[1].Contains("продолжение"), "кусок журнала за сеанс");

        // a session with a huge log: the text still fits one message; the archive has everything, scrubbed
        SaveLayout l = SynthLayout("report", SampleE());
        SaveSlot slot = Slots.CreateEmpty(l, "0.8.1.7", "Сейв 1", true);
        Directory.CreateDirectory(slot.GameDir);
        StringBuilder big = new StringBuilder(LogOld);
        for (int i = 0; i < 300; i++) big.Append("Error" + i + "Exception: " + Environment.UserName + " в C:\\Users\\" + Environment.UserName + "\\x\n  at A" + i + " ()\n\n");
        File.WriteAllText(Path.Combine(slot.GameDir, "Player.log"), big.ToString());
        File.WriteAllBytes(Path.Combine(slot.GameDir, SaveAdapter.FileDE), Es3.Encrypt(SampleE()));
        SessionRecord rec = SessionRecord.Begin(l, "0.8.1.7", slot.Id);
        rec.SlotName = slot.Name;
        rec.Extra["gen"] = "D";
        rec.Extra["before"] = "уровень 5";
        rec.Extra["after"] = "уровень 6";
        rec.ExitCode = -1;
        rec.End("ok", null);
        File.WriteAllText(Path.Combine(l.DataDir, "log.txt"), "журнал лаунчера C:\\Users\\" + Environment.UserName + "\\x\n");
        string text = PhasmoLauncher.Report.Text(l, rec);
        Info(text.Substring(0, Math.Min(400, text.Length)).Replace("\n", " ⏎ "));
        Check(text.Length <= PhasmoLauncher.Report.MaxText, "текст до 3500 знаков: " + text.Length);
        Check(text.StartsWith("Отчёт об ошибке · лаунчер ") && text.Contains("Версия 0.8.1.7 (поколение D)") && text.Contains("Radeon RX 580")
              && text.Contains("код выхода -1") && text.Contains("PrestigeScreen"), "шапка, видеокарта, код, ошибки");
        Check(text.Contains("Сейв: ") && text.Contains("до игры: уровень 5") && text.Contains("после: уровень 6") && text.Contains("Галочки: "), "вид сейва, прогресс до и после, галочки");
        Check(Environment.UserName.Length < 3 || !text.Contains("\\" + Environment.UserName + "\\"), "в тексте нет имени пользователя");

        string zip = PhasmoLauncher.Report.Zip(l, rec, text, false);
        using (System.IO.Compression.ZipArchive za = System.IO.Compression.ZipFile.OpenRead(zip))
        {
            List<string> names = new List<string>();
            foreach (System.IO.Compression.ZipArchiveEntry e in za.Entries) names.Add(e.FullName);
            Check(names.Contains("отчёт.txt") && names.Contains("Player.log") && names.Contains("slot.ini") && names.Contains("last-session.ini"), "в архиве: " + string.Join(", ", names.ToArray()));
            Check(names.Contains("лаунчер-log-полный.txt") && !names.Exists(delegate (string n) { return n.EndsWith(".dmp"); }), "полный журнал лаунчера есть, дампов нет");
            using (StreamReader rd = new StreamReader(za.GetEntry("лаунчер-log-полный.txt").Open()))
            {
                string lg = rd.ReadToEnd();
                Check(Environment.UserName.Length < 3 || lg.IndexOf("\\" + Environment.UserName + "\\", StringComparison.OrdinalIgnoreCase) < 0, "журнал лаунчера вычищен");
            }
            Check(!names.Exists(delegate (string n) { return n.StartsWith("сейв/"); }), "сейв не приложен по умолчанию");
            using (StreamReader rd = new StreamReader(za.GetEntry("Player.log").Open()))
            {
                string pl = rd.ReadToEnd();
                Check(Environment.UserName.Length < 3 || pl.IndexOf("\\" + Environment.UserName + "\\", StringComparison.OrdinalIgnoreCase) < 0, "Player.log в архиве вычищен");
            }
        }
        string zip2 = PhasmoLauncher.Report.Zip(l, rec, text, true);
        using (System.IO.Compression.ZipArchive za = System.IO.Compression.ZipFile.OpenRead(zip2))
            Check(za.GetEntry("сейв/SaveFile.txt") != null && zip2 != zip, "«Приложить сейв» кладёт файл сейва");
    }

    // ------------------------------------------------------------ phase 6: backups of the main save

    static void SetMainMoney(SaveLayout l, long money)
    {
        Es3Text m = new Es3Text(SampleE());
        m.SetInt("PlayersMoney", money, false);
        File.WriteAllBytes(MainSave.FilePath(l), Es3.Encrypt(m.Text));
    }

    static long MainMoney(SaveLayout l) { return new Es3Text(MainSave.Text(l)).GetInt("PlayersMoney") ?? -1; }

    static void TestRestore()
    {
        foreach (string crash in new[] { "", "restore-journal", "restore-replaced" })
        {
            SaveLayout l = SynthLayout("restore" + crash, null);
            SetMainMoney(l, 100);
            File.WriteAllText(Path.Combine(l.LiveDir, "Player.log"), "лог");
            string z100 = Backups.MaybeBackup(l, "перед 0.8.1.7");
            SetMainMoney(l, 200);
            File.SetLastWriteTimeUtc(MainSave.FilePath(l), DateTime.UtcNow.AddMinutes(1));   // the signature must change
            List<BackupInfo> list = Restore.List(l);
            Check(list.Count == 1 && list[0].Why == "перед 0.8.1.7" && list[0].Progress != null && list[0].Progress.Money == 100 && list[0].Progress.Level == 1695,
                  "цифры из SaveFile.txt внутри zip");

            if (crash.Length > 0) Restore.CrashAt = delegate (string p) { if (p == crash) throw new IOException("обрыв " + p); };
            bool threw = false;
            try { Restore.Run(l, z100); }
            catch (IOException) { threw = true; }
            finally { Restore.CrashAt = null; }
            Check(threw == (crash.Length > 0), crash + ": обрыв сработал");
            if (crash.Length > 0)
            {
                Check(File.Exists(Path.Combine(l.DataDir, Restore.JournalName)), crash + ": журнал остался");
                Restore.Recover(l);
            }
            Check(MainMoney(l) == 100, (crash.Length > 0 ? crash + ": " : "") + "сейв из копии на месте");
            Check(!File.Exists(Path.Combine(l.DataDir, Restore.JournalName)) && Directory.GetDirectories(l.DataDir, ".restore-*").Length == 0, "журнал и временная папка убраны");
            string[] replaced = Directory.GetDirectories(Path.Combine(l.DataDir, "replaced"));
            Check(replaced.Length == 1 && new Es3Text(Es3.Decrypt(File.ReadAllBytes(Path.Combine(replaced[0], SaveAdapter.FileDE)))).GetInt("PlayersMoney") == 200,
                  "прежняя папка лежит в replaced, ничего не удалено");
            List<BackupInfo> after = Restore.List(l);
            Check(after.Exists(delegate (BackupInfo b) { return b.Why == "перед возвратом" && b.Progress != null && b.Progress.Money == 200; }),
                  "нынешний сейв сохранён в копию «перед возвратом»");
        }

        // an unpacked copy without the journal: the save was not touched, the copy goes
        SaveLayout l2 = SynthLayout("restore-left", null);
        SetMainMoney(l2, 5);
        Directory.CreateDirectory(Path.Combine(l2.DataDir, ".restore-x"));
        Restore.Recover(l2);
        Check(!Directory.Exists(Path.Combine(l2.DataDir, ".restore-x")) && MainMoney(l2) == 5, "недоделанная распаковка убрана, сейв не тронут");

        // while the game runs nothing is returned
        SaveLayout l3 = SynthLayout("restore-game", null);
        SetMainMoney(l3, 7);
        string z = Backups.MaybeBackup(l3, "перед 0.8.1.7");
        l3.GameCheck = delegate { return true; };
        bool refused = false;
        try { Restore.Run(l3, z); }
        catch (InvalidOperationException) { refused = true; }
        Check(refused, "при запущенной игре отказ");
    }

    // ------------------------------------------------------------ phase 7: updates and online status

    static void TestUpdater()
    {
        Check(Updater.TagFromLocation("https://github.com/x/y/releases/tag/v0.2.1") == "0.2.1" && Updater.TagFromLocation("https://github.com/x/y/releases") == null
              && Updater.TagFromLocation(null) == null && Updater.TagFromLocation("https://github.com/x/y/releases/tag/beta") == null, "версия из Location");
        Check(Updater.Newer("0.2.1", "0.2.0") && Updater.Newer("0.10.0", "0.9.9") && !Updater.Newer("0.2.0", "0.2.0") && !Updater.Newer("0.1.9", "0.2")
              && !Updater.Newer("мусор", "0.2.0") && Updater.Newer("v0.2.0.1", "0.2.0"), "сравнение версий");

        string dir = Path.Combine(work, "update");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        string exe = Path.Combine(dir, "PhasmoLauncher.exe");
        File.WriteAllText(exe, "старый");
        byte[] neu = Encoding.UTF8.GetBytes("новый");
        string sha = Updater.Sha256(neu) + "  PhasmoLauncher.exe\n";
        bool threw = false;
        try { Updater.Install(exe, neu, new string('0', 64)); }
        catch (IOException) { threw = true; }
        Check(threw && File.ReadAllText(exe) == "старый" && !File.Exists(Updater.NewPath(exe)) && !File.Exists(Updater.OldPath(exe)), "неверный хеш: ничего не заменено");

        Updater.Install(exe, neu, sha.ToUpperInvariant());
        Check(File.ReadAllText(exe) == "новый" && File.ReadAllText(Updater.OldPath(exe)) == "старый", "замена: новый на месте, прежний в .old");
        Updater.Rollback(exe);
        Check(File.ReadAllText(exe) == "старый" && !File.Exists(Updater.OldPath(exe)), "откат: прежний вернулся");

        Updater.Install(exe, neu, sha);
        File.WriteAllText(Updater.NewPath(exe), "остаток");
        Updater.CleanupOld(exe);
        Check(File.ReadAllText(exe) == "новый" && !File.Exists(Updater.OldPath(exe)) && !File.Exists(Updater.NewPath(exe)), "при старте .old и .new убраны");
        File.Move(exe, Updater.OldPath(exe));
        Updater.CleanupOld(exe);
        Check(File.ReadAllText(exe) == "новый", "нет exe — .old возвращается");

        DateTime t0 = DateTime.UtcNow;
        Check(Updater.LatestVersion("http://127.0.0.1:9/releases/latest", "http://127.0.0.1:9/api", 1000) == null && (DateTime.UtcNow - t0).TotalSeconds < 5, "нет сети — null, быстро");
    }

    /// <summary>A tiny HTTP server on 127.0.0.1 that answers like GitHub: path → (code, Location, body). Not HttpListener: that needs admin rights.</summary>
    sealed class FakeHttp : IDisposable
    {
        readonly System.Net.Sockets.TcpListener l;
        public readonly string Base;
        public readonly List<string> Log = new List<string>();
        public Func<string, object[]> Route;   // path → { int code, string location, byte[] body }

        public FakeHttp()
        {
            l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            l.Start();
            Base = "http://127.0.0.1:" + ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
            System.Threading.Thread t = new System.Threading.Thread(Loop);
            t.IsBackground = true;
            t.Start();
        }

        void Loop()
        {
            while (true)
            {
                System.Net.Sockets.TcpClient c;
                try { c = l.AcceptTcpClient(); } catch (Exception) { return; }
                try
                {
                    using (c)
                    using (System.Net.Sockets.NetworkStream ns = c.GetStream())
                    {
                        StreamReader rd = new StreamReader(ns, Encoding.ASCII);
                        string first = rd.ReadLine();
                        string line;
                        while (!string.IsNullOrEmpty(line = rd.ReadLine())) { }
                        string[] parts = first.Split(' ');
                        lock (Log) Log.Add(parts[0] + " " + parts[1]);
                        object[] r = Route(parts[1]) ?? new object[] { 404, null, null };
                        byte[] body = (byte[])r[2] ?? new byte[0];
                        string head = "HTTP/1.1 " + r[0] + " X\r\n" + (r[1] != null ? "Location: " + r[1] + "\r\n" : "") +
                                      "Content-Length: " + body.Length + "\r\nConnection: close\r\n\r\n";
                        byte[] hb = Encoding.ASCII.GetBytes(head);
                        ns.Write(hb, 0, hb.Length);
                        if (parts[0] != "HEAD") ns.Write(body, 0, body.Length);
                    }
                }
                catch (Exception) { }
            }
        }

        public void Dispose() { l.Stop(); }
    }

    static void TestUpdaterNet()
    {
        byte[] exeBytes = File.ReadAllBytes(System.Reflection.Assembly.GetExecutingAssembly().Location);
        string sha = Updater.Sha256(exeBytes) + "  PhasmoLauncher.exe\r\n";
        using (FakeHttp h = new FakeHttp())
        {
            string api = "{\"url\":\"x\",\"tag_name\": \"v0.3.1\",\"name\":\"v0.3.1\"}";
            bool headOk = true;
            h.Route = delegate (string path)
            {
                // like GitHub today: latest → 302 to the tag; files → 302 to another host (here: another path)
                if (path == "/me/repo/releases/latest") return headOk ? new object[] { 302, h.Base + "/me/repo/releases/tag/v0.3.0", null } : new object[] { 200, null, Encoding.UTF8.GetBytes("<html>") };
                // the repository was renamed: the old address answers 301 to the new one
                if (path == "/me/old/releases/latest") return new object[] { 301, "/me/repo/releases/latest", null };
                if (path == "/me/repo/releases/latest/download/PhasmoLauncher.exe") return new object[] { 302, h.Base + "/objects/1?sig=x", null };
                if (path == "/objects/1?sig=x") return new object[] { 200, null, exeBytes };
                if (path == "/me/repo/releases/latest/download/PhasmoLauncher.exe.sha256") return new object[] { 302, h.Base + "/objects/2", null };
                if (path == "/objects/2") return new object[] { 200, null, Encoding.ASCII.GetBytes(sha) };
                if (path == "/objects/bad") return new object[] { 200, null, Encoding.ASCII.GetBytes(new string('a', 64)) };
                if (path == "/api") return new object[] { 200, null, Encoding.UTF8.GetBytes(api) };
                return null;
            };
            string L = h.Base + "/me/repo/releases/latest", A = h.Base + "/api";
            Check(Updater.LatestVersion(L, A, 3000) == "0.3.0" && !h.Log.Contains("GET /api"), "версия из переадресации, API не спрашивался");
            Check(Updater.LatestVersion(h.Base + "/me/old/releases/latest", A, 3000) == "0.3.0", "репозиторий переименован: по двум переадресациям");
            headOk = false;
            Check(Updater.LatestVersion(L, A, 3000) == "0.3.1", "GitHub перестал отдавать Location: версия из API");
            Check(Updater.LatestVersion(L, h.Base + "/nothing", 3000) == null, "ни Location, ни API: null");
            Check(Updater.Newer(Updater.LatestVersion(L, A, 3000), "0.2.0") && !Updater.Newer("0.2.0", "0.2.0"), "0.3.1 новее 0.2.0");

            string dir = Path.Combine(work, "update-net");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            string exe = Path.Combine(dir, "PhasmoLauncher.exe");
            File.WriteAllText(exe, "старый");
            bool threw = false;
            try { Updater.Download(exe, L + "/download/PhasmoLauncher.exe", h.Base + "/objects/bad", 3000); }
            catch (IOException) { threw = true; }
            Check(threw && File.ReadAllText(exe) == "старый", "чужая контрольная сумма: ничего не заменено");
            Updater.Download(exe, L + "/download/PhasmoLauncher.exe", L + "/download/PhasmoLauncher.exe.sha256", 3000);
            Check(Updater.Sha256(File.ReadAllBytes(exe)) == Updater.Sha256(exeBytes) && File.ReadAllText(Updater.OldPath(exe)) == "старый",
                  "скачан через переадресацию на другой адрес, сверен, поставлен на место");
        }

        // handing the window over: the old window still holds the mutex while the new exe starts
        string name = Program.WindowMutex + ".test." + Guid.NewGuid().ToString("N");
        System.Threading.ManualResetEvent held = new System.Threading.ManualResetEvent(false);
        System.Threading.Thread old = new System.Threading.Thread(delegate ()
        {
            using (System.Threading.Mutex m = new System.Threading.Mutex(true, name))
            {
                held.Set();
                System.Threading.Thread.Sleep(700);   // the old window closes; the process exits without ReleaseMutex
            }
        });
        old.Start();
        held.WaitOne();
        bool firstNow;
        using (System.Threading.Mutex m2 = new System.Threading.Mutex(true, name, out firstNow))
        {
            DateTime t0 = DateTime.UtcNow;
            bool got = !firstNow && Program.WaitWindowLock(m2, 20000);
            Check(got && (DateTime.UtcNow - t0).TotalMilliseconds > 300, "новый exe дождался, пока закроется прежнее окно");
        }
        old.Join();
        using (System.Threading.Mutex m3 = new System.Threading.Mutex(true, name + "2"))
        {
            System.Threading.Thread other = new System.Threading.Thread(delegate ()
            {
                bool f;
                using (System.Threading.Mutex m4 = new System.Threading.Mutex(true, name + "2", out f))
                    Check(!f && !Program.WaitWindowLock(m4, 300), "окно не закрылось — через время сдаётся, а не висит");
            });
            other.Start();
            other.Join();
        }
    }

    static void TestOnline()
    {
        string json = "{\"updated\":\"2026-12-20\",\"versions\":{" +
                      "\"0.8.1.7\":{\"online\":\"down\",\"checked\":\"2026-12-20\",\"note\":\"серверы закрыты\\nдля старых\",\"extra\":[1,2]}," +
                      "\"0.9.6.1\":{\"online\":\"works\",\"checked\":\"2026-12-01\",\"note\":\"" + new string('x', 300) + "\"}," +
                      "\"0.6.3.1\":{\"online\":\"maybe\",\"checked\":\"2026-12-20\"}," +
                      "\"2020-09\":{\"online\":\"works\",\"checked\":\"вчера\"}}}";
        Dictionary<string, OnlineInfo> repo = OnlineStatus.Parse(json);
        Check(repo.Count == 2 && repo["0.8.1.7"].State == "down" && repo["0.8.1.7"].Text == "серверы закрыты для старых", "разбор, лишние поля и плохие записи пропущены");
        Check(repo["0.9.6.1"].Text.Length <= OnlineStatus.MaxNote + 1, "примечание обрезано");
        Check(OnlineStatus.Parse("{не json").Count == 0 && OnlineStatus.Parse(null).Count == 0 && OnlineStatus.Parse("[1]").Count == 0, "сломанный файл — пусто");

        string data = Path.Combine(work, "online");
        if (Directory.Exists(data)) Directory.Delete(data, true);
        Directory.CreateDirectory(data);
        GameLogResult people = GameLog.Analyze(LogOld);
        OnlineStatus.RecordOwn(data, "0.6.3.1", people, new DateTime(2026, 12, 25));
        OnlineStatus.RecordOwn(data, "0.10.1.2", GameLog.Analyze("ничего"), new DateTime(2026, 12, 25));
        Ini own = Ini.Load(Path.Combine(data, OnlineStatus.OwnFile));
        Check(own.Get("0.6.3.1", "result") == "people" && own.Get("0.10.1.2", "result") == null, "свой опыт: с людьми; без признаков не пишется");

        Check(OnlineStatus.Line(OnlineStatus.Best("0.8.1.7", own, repo)) == "не работает · серверы закрыты для старых 20.12.2026", "свежий status.json главнее зашитого");
        Check(OnlineStatus.Line(OnlineStatus.Best("0.6.3.1", own, repo)) == "работает · играли с людьми 25.12.2026", "свой опыт свежее зашитого");
        Check(OnlineStatus.Line(OnlineStatus.Best("0.10.1.2", own, repo)) == "работает · лобби создаётся 11.12.2026", "зашитое, если больше ничего нет");
        Check(OnlineStatus.Best("0.11.x", own, repo) == null, "ничего не известно — строки нет");
    }

    // ------------------------------------------------------------ phase 8: identical files once

    static string DedupBuild(string name, Dictionary<string, string> files)
    {
        string dir = Path.Combine(work, "PhasmoLauncher\\builds\\" + name);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        foreach (KeyValuePair<string, string> f in files)
        {
            string p = Path.Combine(dir, f.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            File.WriteAllText(p, f.Value);
        }
        File.WriteAllText(Path.Combine(dir, "Phasmophobia.exe"), "stub " + name);
        return dir;
    }

    static bool SameFile(string a, string b)
    {
        uint v1, v2, l1, l2;
        ulong i1, i2;
        return Native.FileId(a, out v1, out i1, out l1) && Native.FileId(b, out v2, out i2, out l2) && v1 == v2 && i1 == i2;
    }

    static void TestDedup()
    {
        string big = new string('м', 300000);
        Dictionary<string, string> fa = new Dictionary<string, string>();
        fa["StreamingAssets\\LanguageModels\\sv.bin"] = big;
        fa["Phasmophobia_Data\\data.unity3d"] = big + "A";
        fa["Phasmophobia_Data\\same-size.dat"] = "1234567890";
        fa["only-a.txt"] = "a";
        Dictionary<string, string> fb = new Dictionary<string, string>();
        fb["StreamingAssets\\LanguageModels\\sv.bin"] = big;
        fb["Phasmophobia_Data\\data.unity3d"] = big + "B";      // same size, last byte differs
        fb["Phasmophobia_Data\\same-size.dat"] = "1234567899";
        fb["only-b.txt"] = "b";
        string a = DedupBuild("dd-a", fa), b = DedupBuild("dd-b", fb);
        File.WriteAllText(Path.Combine(b, "x.dat" + Dedup.TmpSuffix), "остаток обрыва");

        Dedup.Result r = Dedup.Run(b, new[] { a }, null);
        string sa = Path.Combine(a, "StreamingAssets\\LanguageModels\\sv.bin"), sb = Path.Combine(b, "StreamingAssets\\LanguageModels\\sv.bin");
        Check(r.Linked == 1 && SameFile(sa, sb), "одинаковый файл стал одной записью на диске: " + r.Linked);
        Check(File.ReadAllText(sb) == big, "содержимое то же");
        Check(!SameFile(Path.Combine(a, "Phasmophobia_Data\\data.unity3d"), Path.Combine(b, "Phasmophobia_Data\\data.unity3d"))
              && File.ReadAllText(Path.Combine(b, "Phasmophobia_Data\\data.unity3d")).EndsWith("B"), "отличие в последнем байте — не связан");
        Check(File.ReadAllText(Path.Combine(b, "Phasmophobia_Data\\same-size.dat")) == "1234567899", "тот же размер, другое содержимое — не тронут");
        Check(!File.Exists(Path.Combine(b, "x.dat" + Dedup.TmpSuffix)), "остаток .link-tmp убран");
        long bytes = Encoding.UTF8.GetByteCount(big);
        Check(Dedup.OwnBytes(b) == new DirectoryInfo(b).GetFiles("*", SearchOption.AllDirectories).Sum(bytes), "свои байты: без общего файла");

        Dedup.Result again = Dedup.Run(b, new[] { a }, null);
        Check(again.Linked == 0 && again.Shared == 1, "второй проход: уже общий, ничего не делает");

        // deleting one build leaves the file with the other: the shared file is not counted as freed
        TreePlan plan;
        Check(FileUtil.PlanTree(a, out plan) == null && plan.OwnBytes == plan.Bytes - bytes, "удаление освободит только свои файлы");

        // a pass over the list writes done and own sizes to build.ini
        List<BuildInfo> list = new List<BuildInfo>();
        foreach (string d in new[] { a, b })
        {
            BuildInfo bi = new BuildInfo();
            bi.Dir = d;
            bi.Version = Path.GetFileName(d);
            list.Add(bi);
        }
        Dedup.PassAll(list, delegate (string v) { return false; }, delegate { return false; }, false);
        Ini ia = Ini.Load(Path.Combine(a, "build.ini")), ib = Ini.Load(Path.Combine(b, "build.ini"));
        Check(ia.Get("dedup", "done") == "1" && ib.Get("dedup", "done") == "1" && ia.GetLong("dedup", "own", -1) == Dedup.OwnBytes(a), "build.ini: done и свои байты");
        Check(Builds.InBuildsFolder(a), "сборки теста в папке builds");
    }
}

static class TestExt
{
    public static long Sum(this FileInfo[] files, long minus)
    {
        long s = 0;
        foreach (FileInfo f in files) s += f.Length;
        return s - minus;
    }
}
