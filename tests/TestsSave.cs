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
        if (Catalog.BIntEntry == null)
        {
            bool refused = false;
            try { b.SetInt("Nope", 1, true); } catch (NotSupportedException) { refused = true; }
            Check(refused, "новые записи не пишутся, пока формат не проверен");
        }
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
        Check(fd.Stats.Count == 2 && fd.Stats.Contains("diedAmount") && fd.Dicts.Count == 1 && fd.Inventory.Count == 1 && fd.Inventory[0] == "Lighter",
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
        if (env.GameDir != null) found.Add(new KeyValuePair<string, string>("steam-" + (env.InstalledVersion != null ? env.InstalledVersion.Name : "?"), env.GameDir));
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
}
