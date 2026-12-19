using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using PhasmoLauncher;

/// <summary>
/// Launcher tests. Everything that changes a save works on a copy of the save folder in the work folder
/// and on the test key HKCU\Software\PhasmoLauncherTest. The real save and game key are only read (and the save not even that).
/// </summary>
static partial class Tests
{
    static string work;          // test work folder
    static string tablePath;     // "Версии и манифесты Phasmophobia.md"
    static string saveSource;    // save backup the copies are made from
    static int passed, failed;
    const string TestRegRoot = "Software\\PhasmoLauncherTest";

    sealed class Crash : Exception
    {
        public Crash(string point) : base("обрыв в точке " + point) { }
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--sleep") { Thread.Sleep(int.Parse(args[1], CultureInfo.InvariantCulture)); return 0; }   // stand-in for the shim process
        Console.OutputEncoding = Encoding.UTF8;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        string exeDir = AppDomain.CurrentDomain.BaseDirectory;
        string phasmo = Path.GetFullPath(Path.Combine(exeDir, "..\\..\\.."));
        work = Path.Combine(Path.GetTempPath(), "PhasmoLauncher-tests");
        tablePath = Path.Combine(phasmo, "Версии и манифесты Phasmophobia.md");
        saveSource = null;
        string screenshots = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--work" && i + 1 < args.Length) work = args[++i];
            else if (args[i] == "--table" && i + 1 < args.Length) tablePath = args[++i];
            else if (args[i] == "--save-source" && i + 1 < args.Length) saveSource = args[++i];
            else if (args[i] == "--screenshots" && i + 1 < args.Length) screenshots = args[++i];
            else if (args[i] == "--only" && i + 1 < args.Length) only = args[++i];
            else if (args[i] == "--voice-source" && i + 1 < args.Length) voiceSource = args[++i];
        }
        if (saveSource == null) saveSource = NewestBackup(Path.Combine(phasmo, "save-backups"));
        Console.WriteLine("Рабочая папка: " + work);
        Console.WriteLine("Таблица версий: " + tablePath);
        Console.WriteLine("Источник копий сейва: " + saveSource);
        Directory.CreateDirectory(work);
        // tests don't touch the Windows Recycle Bin: deleted saves are moved here
        recycleBin = Path.Combine(work, "recycle");
        if (Directory.Exists(recycleBin)) Directory.Delete(recycleBin, true);
        Slots.Recycle = FakeRecycle;
        SaveSwap.OnlyUnder = exeDir;   // the owner's real game doesn't count as "the game is running": only the stubs next to this exe

        Run("Каталог: все строки таблицы «Все версии»", TestCatalog);
        Run("VDF: libraryfolders, новый и старый формат", TestLibraryFolders);
        Run("VDF: cloudenabled меняется точечно (копия sharedconfig.vdf)", TestCloudEdit);
        Run("Steam на этом ПК (только чтение)", TestRealSteam);
        Run("Даты выхода: «15 авг» в списке, «Вышла 15 августа 2024» в панели", TestReleaseDates);
        Run("Свои «лучшие»: первый запуск, сохранение, пустой список", TestFavorites);
        Run("Steam: готовность после запуска по его логам", TestSteamReadyLogs);
        Run("Steam от имени администратора: запуск через оболочку и runas, отказ в UAC, «запустите Steam сами»", TestSteamStartElevation);
        Run("registry.txt: все типы значений туда и обратно, порча файла", TestRegFile);
        RunSaveTests();
        RunVoiceTests();
        RunProfileTests();
        Run("Сейв версии: туда и обратно, два сейва одной версии", TestRoundTrip);
        Run("Сейв версии: обрыв в каждой точке подмены (с настройками и пустой)", TestSwapInterrupts);
        Run("Сейв версии: обрыв в каждой точке возврата", TestReturnInterrupts);
        Run("Сейв версии: пустой, настройки появляются, когда их создаёт игра", TestEmptySlot);
        Run("Реестр: копия настроек игры (только чтение) через сейв туда и обратно", TestRealSettingsCopy);
        Run("Сейв: конфликты откладываются, ничего не теряется", TestConflicts);
        Run("Сейвы версии: создание, имена, выбор, удаление, отказы", TestSlotOps);
        Run("Сейвы версии: папки «дата время имя», переименование папки, обрывы", TestFolderNames);
        Run("Сейвы версии: корзина (тестовая), ссылки, без корзины", TestRecycle);
        Run("Переход со старой схемы: все случаи и обрыв на каждом шаге", TestMigration);
        Run("Бэкап только при изменении, без Player*.log, с .reg", TestBackups);
        Run("Junction: создать и удалить без вреда цели", TestJunction);
        Run("Загрузка: через junction до готовой сборки", TestDownloadFlow);
        Run("Загрузка: отказ Steam, остатки, занятая папка", TestDownloadEdgeCases);
        Run("Облако: когда возвращать после игры (чистая функция)", TestCloudBackDecide);
        Run("Удаление версии: все её сейвы в корзину, основной не тронут", TestDeleteVersion);
        Run("Удаление версии: проверки, ссылки не обходятся, exe последним", TestDeleteBuild);
        Run("Командная строка: кавычки аргументов", TestQuote);
        Run("Исходники и exe: нет RenameKey ни по имени, ни по EntryPoint", TestSources);
        Run("Сеанс «напрямую» целиком: PhasmoLauncher.exe --session, заглушка вместо игры", TestSessionEndToEnd);
        Run("Прослойка Steam целиком: --steam с запросом, без запроса, с просроченным", TestShimEndToEnd);
        Run("Возврат облака: замок занят с ожидания прослойки, старая версия в это время не запускается", TestCloudBackLock);
        Run("Карточка «Steam · текущая» без скачанных версий рисуется без исключений", TestCurrentRowCard);
        Run("Окно целиком (PhasmoLauncher.exe, изолированный профиль): чистый запуск, нет Steam, билд не из каталога, версии удалены", TestWindowStarts);
        if (screenshots != null)
            Run("Скриншоты всех экранов (окно вне экрана, DrawToBitmap)", delegate { Screenshots(screenshots); });

        CleanupRegistry();
        Console.WriteLine();
        Console.WriteLine("Итог: пройдено " + passed + ", упало " + failed);
        return failed == 0 ? 0 : 1;
    }

    static string only;          // --only <text>: run just the tests whose name contains it

    static void Run(string name, Action test)
    {
        if (only != null && name.IndexOf(only, StringComparison.OrdinalIgnoreCase) < 0) return;
        Console.WriteLine();
        Console.WriteLine("== " + name);
        try
        {
            test();
            passed++;
            Console.WriteLine("   OK");
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine("   УПАЛ: " + ex);
        }
    }

    static void Check(bool cond, string what)
    {
        if (!cond) throw new Exception("проверка не прошла: " + what);
    }

    static void Info(string s) { Console.WriteLine("   " + s); }

    static string NewestBackup(string dir)
    {
        // newest backup folder that has a save (some folders hold only .reg files)
        string[] d = Directory.GetDirectories(dir);
        Array.Sort(d, StringComparer.Ordinal);
        for (int i = d.Length - 1; i >= 0; i--)
            if (File.Exists(Path.Combine(d[i], "Phasmophobia\\SaveFile.txt"))) return Path.Combine(d[i], "Phasmophobia");
        throw new Exception("в " + dir + " нет бэкапа сейва");
    }

    // ------------------------------------------------------------------ catalog

    static void TestCatalog()
    {
        string[] lines = File.ReadAllLines(tablePath, Encoding.UTF8);
        int start = Array.FindIndex(lines, delegate (string l) { return l.StartsWith("## Все версии"); });
        Check(start >= 0, "в таблице есть раздел «Все версии»");
        List<string[]> rows = new List<string[]>();
        for (int i = start + 1; i < lines.Length; i++)
        {
            string l = lines[i].Trim();
            if (l.StartsWith("## ")) break;
            if (!l.StartsWith("|")) continue;
            string[] cells = l.Trim('|').Split('|');
            for (int k = 0; k < cells.Length; k++) cells[k] = cells[k].Trim().Trim('`');
            if (cells[0] == "Версия" || cells[0].StartsWith("---")) continue;
            rows.Add(cells);
        }
        Info("строк в таблице: " + rows.Count + ", версий в программе: " + Catalog.All.Count);
        Check(rows.Count == Catalog.All.Count, "число версий совпадает");
        HashSet<string> names = new HashSet<string>();
        for (int i = 0; i < rows.Count; i++)
        {
            string[] r = rows[i];
            GameVersion v = Catalog.All[i];
            string where = "строка " + (i + 1) + " (" + r[0] + ")";
            Check(r.Length == 6, where + ": 6 колонок");
            Check(v.Name == r[0], where + ": версия");
            Check(v.Description == r[1], where + ": описание");
            Check(v.Date == r[2], where + ": дата");
            Check(v.Build == r[3], where + ": build");
            Check(v.Manifest == r[4], where + ": manifest");
            Check(v.Command == r[5], where + ": команда");
            Check(v.SortDate != DateTime.MinValue, where + ": дата разбирается");
            Check(names.Add(v.Name), where + ": имя уникально");
        }
        Check(Catalog.FindByBuildId("27241650").Name == "0.21.0.1", "build 27241650 = 0.21.0.1");
        Info("«лучших» по умолчанию (★): " + Catalog.DefaultStars.Length);
    }

    // ------------------------------------------------------------------ VDF

    static void TestLibraryFolders()
    {
        string newFmt = "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"C:\\\\Program Files (x86)\\\\Steam\"\n\t\t\"apps\"\n\t\t{\n\t\t\t\"739630\"\t\t\"1\"\n\t\t}\n\t}\n" +
                        "\t\"1\"\n\t{\n\t\t\"path\"\t\t\"E:\\\\SteamLibrary\"\n\t\t\"label\"\t\t\"\"\n\t}\n}\n";
        List<string> a = SteamEnv.ParseLibraryFolders(newFmt);
        Check(a.Count == 2 && a[0] == "C:\\Program Files (x86)\\Steam" && a[1] == "E:\\SteamLibrary", "новый формат: " + string.Join("; ", a.ToArray()));

        string oldFmt = "\"LibraryFolders\"\n{\n\t\"TimeNextStatsReport\"\t\t\"1600000000\"\n\t\"ContentStatsID\"\t\t\"-123\"\n\t\"1\"\t\t\"D:\\\\Игры\\\\Steam Library\"\n\t\"2\"\t\t\"F:\\\\SteamLibrary\"\n}\n";
        List<string> b = SteamEnv.ParseLibraryFolders(oldFmt);
        Check(b.Count == 2 && b[0] == "D:\\Игры\\Steam Library" && b[1] == "F:\\SteamLibrary", "старый формат: " + string.Join("; ", b.ToArray()));

        VdfNode acf = Vdf.Parse("\"AppState\"\n{\n\t\"buildid\"\t\t\"27241650\"\n\t\"InstalledDepots\"\n\t{\n\t\t\"739631\"\n\t\t{\n\t\t\t\"manifest\"\t\t\"2706137229900248490\"\n\t\t}\n\t}\n}\n");
        Check(acf.Str("AppState", "InstalledDepots", "739631", "manifest") == "2706137229900248490", "appmanifest: manifest депо");
        Check(acf.Str("appstate", "BUILDID") == "27241650", "ключи без учёта регистра");
    }

    static void TestCloudEdit()
    {
        SteamEnv env = SteamEnv.Detect();
        string src = env.CloudConfigPath;
        if (src == null || !File.Exists(src)) { Info("sharedconfig.vdf не найден (Steam не установлен или не входил в аккаунт) — пропуск"); return; }
        string dir = Path.Combine(work, "vdf");
        Directory.CreateDirectory(dir);
        string copy = Path.Combine(dir, "sharedconfig.vdf");
        File.Copy(src, copy, true);   // work on a copy only
        string orig = File.ReadAllText(copy, Encoding.UTF8);
        string was = Vdf.Parse(orig).Str(SteamEnv.CloudKeyPath);
        if (was != "0" && was != "1") { Info("в sharedconfig.vdf нет записи облака игры (" + (was ?? "нет") + ") — пропуск"); return; }
        bool wasOn = was == "1";   // the real cloud setting may be on (restored after a game) or off

        // flip it and flip it back, so both writes, "0" and "1", are checked
        SteamEnv.WriteCloudEnabled(copy, !wasOn, Path.Combine(dir, "bak"));
        string flipped = File.ReadAllText(copy, Encoding.UTF8);
        Check(Vdf.Parse(flipped).Str(SteamEnv.CloudKeyPath) == (wasOn ? "0" : "1"), "после переключения = " + (wasOn ? "0" : "1"));
        SteamEnv.WriteCloudEnabled(copy, wasOn, Path.Combine(dir, "bak"));
        string back = File.ReadAllText(copy, Encoding.UTF8);
        Check(Vdf.Parse(back).Str(SteamEnv.CloudKeyPath) == was, "после возврата = " + was);
        int diff = DiffLines(orig, flipped);
        Check(diff == 1, "переключение меняет ровно одну строку (" + diff + ")");
        Check(back == orig, "возврат вернул файл байт в байт");
        Check(Directory.GetFiles(Path.Combine(dir, "bak")).Length >= 1, "старая копия файла сохранена");

        // a file where the game has no entry yet
        string bare = "\"UserRoamingConfigStore\"\n{\n\t\"Software\"\n\t{\n\t\t\"Valve\"\n\t\t{\n\t\t\t\"Steam\"\n\t\t\t{\n\t\t\t\t\"apps\"\n\t\t\t\t{\n\t\t\t\t\t\"10\"\n\t\t\t\t\t{\n\t\t\t\t\t\t\"cloudenabled\"\t\t\"1\"\n\t\t\t\t\t}\n\t\t\t\t}\n\t\t\t}\n\t\t}\n\t}\n}\n";
        string r1 = Vdf.SetValue(bare, SteamEnv.CloudKeyPath, "0");
        Check(Vdf.Parse(r1).Str(SteamEnv.CloudKeyPath) == "0", "дописан блок игры");
        Check(Vdf.Parse(r1).Str("UserRoamingConfigStore", "Software", "Valve", "Steam", "apps", "10", "cloudenabled") == "1", "соседняя игра не тронута");
        string noApps = "\"UserRoamingConfigStore\"\n{\n\t\"Software\"\n\t{\n\t\t\"Valve\"\n\t\t{\n\t\t\t\"Steam\"\n\t\t\t{\n\t\t\t\t\"SurveyDate\"\t\t\"2026-07-04\"\n\t\t\t}\n\t\t}\n\t}\n}\n";
        string r2 = Vdf.SetValue(noApps, SteamEnv.CloudKeyPath, "0");
        Check(Vdf.Parse(r2).Str(SteamEnv.CloudKeyPath) == "0", "дописаны apps и блок игры");
        Check(Vdf.Parse(r2).Str("UserRoamingConfigStore", "Software", "Valve", "Steam", "SurveyDate") == "2026-07-04", "остальное на месте");
    }

    static int DiffLines(string a, string b)
    {
        string[] x = a.Split('\n'), y = b.Split('\n');
        if (x.Length != y.Length) return -1;
        int n = 0;
        for (int i = 0; i < x.Length; i++) if (x[i] != y[i]) n++;
        return n;
    }

    static void TestReleaseDates()
    {
        Check(Catalog.DayMonthShort("15.08.2024") == "15 авг", "15.08.2024 → «15 авг»");
        Check(Catalog.DayMonthShort("01.05.2021") == "1 мая", "01.05.2021 → «1 мая»");
        Check(Catalog.DayMonthShort("09.2025") == "сен", "только месяц → «сен»");
        Check(Catalog.ReleasedText("15.08.2024") == "Вышла 15 августа 2024", "«Вышла 15 августа 2024»");
        Check(Catalog.ReleasedText("01.05.2021") == "Вышла 1 мая 2021", "«Вышла 1 мая 2021»");
        Check(Catalog.ReleasedText("09.2025") == "Вышла в сентябре 2025", "только месяц → «Вышла в сентябре 2025»");
        Check(Catalog.ReleasedText("?") == "" && Catalog.DayMonthShort("") == "", "нет даты — пусто");
        int noDay = 0;
        foreach (GameVersion v in Catalog.All)
        {
            Check(v.DayMonth.Length > 0 && v.Released.StartsWith("Вышла "), v.Name + ": дата словами");
            if (v.Date.Length != 10) noDay++;
        }
        Info("версий без точного дня: " + noDay);
        GameVersion a = Catalog.Find("0.14.x");
        Check(a.Date == "15.09.2025" && a.Build == "19945005", "0.14.x: 15.09.2025, build 19945005 (SteamDB patchnotes/19945005, манифест 257480710418602177)");
    }

    static void TestFavorites()
    {
        string dir = Path.Combine(work, "favorites");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "settings.ini");
        bool created;

        Ini s1 = Ini.Load(path);
        List<string> f1 = Favorites.Load(s1, out created);
        Check(created, "первый запуск: ключа нет");
        Check(string.Join(",", f1.ToArray()) == string.Join(",", Catalog.DefaultStars), "первый запуск: звёзды по умолчанию");
        foreach (string n in Catalog.DefaultStars) Check(Catalog.Find(n) != null, "звезда по умолчанию есть в каталоге: " + n);
        s1.Save(path);

        Ini s2 = Ini.Load(path);
        List<string> f2 = Favorites.Load(s2, out created);
        Check(!created && f2.Count == Catalog.DefaultStars.Length, "второй запуск: список прочитан, не создан заново");
        Check(!Favorites.Toggle(s2, f2, "0.6.3.1"), "снять звезду");
        Check(Favorites.Toggle(s2, f2, "0.9.6.1"), "поставить звезду");
        s2.Save(path);

        Ini s3 = Ini.Load(path);
        List<string> f3 = Favorites.Load(s3, out created);
        Check(!f3.Contains("0.6.3.1") && f3.Contains("0.9.6.1") && f3.Contains("0.8.1.7"), "после перезапуска — свой выбор");
        foreach (string n in f3.ToArray()) Favorites.Toggle(s3, f3, n);
        Check(f3.Count == 0, "сняты все звёзды");
        s3.Save(path);

        Ini s4 = Ini.Load(path);
        List<string> f4 = Favorites.Load(s4, out created);
        Check(!created && f4.Count == 0, "пустой список так и остаётся пустым, по умолчанию не заполняется");
        Check(File.ReadAllText(path, Encoding.UTF8).Contains("versions="), "в settings.ini: [favorites] versions=");
        Check(Favorites.Parse(" 0.8.1.7 ,, 0.8.1.7,0.11.x ").Count == 2, "пробелы, пустые и повторы отбрасываются");
    }

    /// <summary>Steam readiness after start, judged by its logs (lines taken from real Steam logs).</summary>
    static void TestSteamReadyLogs()
    {
        string conn = "[2026-12-11 05:15:54] [Logged Off, 4, 0] [U:1:12345678] LogOn() called; not connected yet, scheduling connection. Schedule init returned 1\n" +
                      "[2026-12-11 05:15:54] [Connected, 4, 7] [U:1:12345678] Logging on [U:1:12345678]\n";
        string logged = "[2026-12-11 05:15:55] [Logging On, 4, 7] [U:1:12345678] RecvMsgClientLogOnResponse() : [U:1:12345678] 'OK'\n" +
                        "[2026-12-11 05:15:55] [Logged On, 4, 7] [U:1:12345678] RecvMsgClientLogOnResponse() : processing complete\n";
        string console = "[2026-12-11 05:15:55] System startup time: 2.49 seconds\n";
        Check(!SteamEnv.ReadyByLogs("", "", TimeSpan.FromSeconds(5)), "ничего нового в логах — не готов");
        Check(!SteamEnv.ReadyByLogs(conn, console, TimeSpan.FromSeconds(5)), "подключается, ещё не вошёл — не готов");
        Check(SteamEnv.ReadyByLogs(conn + logged, console, TimeSpan.FromSeconds(2)), "вошёл в аккаунт — готов");
        Check(!SteamEnv.ReadyByLogs(conn, console, TimeSpan.FromSeconds(30)), "без входа: 30 с — ещё ждём");
        Check(SteamEnv.ReadyByLogs(conn, console, TimeSpan.FromSeconds(46)), "без входа (офлайн): клиент поднялся и прошло 45 с — готов");
        Check(!SteamEnv.ReadyByLogs(conn, "", TimeSpan.FromSeconds(120)), "клиент не поднялся — не готов и через 2 мин");

        // mark and "after the mark" reads on a fake Steam folder
        string steam = Path.Combine(work, "fake-steam");
        if (Directory.Exists(steam)) Directory.Delete(steam, true);
        string logs = Path.Combine(steam, "logs");
        Directory.CreateDirectory(logs);
        string cf = Path.Combine(logs, "connection_log.txt");
        File.WriteAllText(cf, "[2026-12-11 05:13:48] [Logged On, 4, 7] [U:1:12345678] RecvMsgClientLogOnResponse() : processing complete\n");   // previous run
        SteamStart mark = SteamEnv.MarkStart(steam);
        Check(mark.ConnectionLen > 0 && mark.ConsoleLen == 0, "отметка: длина лога, нет файла — 0");
        Check(!SteamEnv.ReadyByLogs(SteamEnv.ReadAfter(cf, mark.ConnectionLen), "", TimeSpan.FromSeconds(5)), "старый «Logged On» до отметки не считается");
        File.AppendAllText(cf, conn + logged);
        string after = SteamEnv.ReadAfter(cf, mark.ConnectionLen);
        Check(after == conn + logged, "после отметки читаются только новые строки");
        Check(SteamEnv.ReadyByLogs(after, "", TimeSpan.FromSeconds(3)), "новый вход после отметки — готов");
        File.WriteAllText(cf, logged);   // Steam restarted the log: the file is shorter than the mark
        Check(SteamEnv.ReadAfter(cf, mark.ConnectionLen + 100000) == logged, "лог начат заново — читается целиком");
        using (FileStream busy = new FileStream(cf, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))   // Steam keeps the file open
            Check(SteamEnv.ReadAfter(cf, 0) == logged, "открытый на запись лог читается");
        Check(SteamEnv.ReadAfter(Path.Combine(logs, "нет.txt"), 0) == "", "нет файла — пусто");
    }

    static void TestRealSteam()
    {
        SteamEnv env = SteamEnv.Detect();
        Info("Steam: " + env.SteamPath);
        Info("Библиотеки: " + string.Join("; ", env.Libraries.ToArray()));
        Info("Игра: " + env.GameDir + ", build " + env.GameBuildId + ", manifest " + env.GameManifest +
             " → версия " + (env.InstalledVersion != null ? env.InstalledVersion.Name : "?"));
        Info("Аккаунт: " + env.AccountId + " (" + env.AccountSource + ")");
        Info("Облако: " + (env.CloudEnabled == false ? "выключено" : env.CloudEnabled == true ? "включено" : "?") +
             (env.CloudExplicit ? "" : " (по умолчанию)") + ", файл " + env.CloudConfigPath);
        Info("Параметры запуска: " + (env.LaunchOptions ?? "(нет)") + ", через Steam настроен: " + env.SteamModeConfigured);
        SaveLayout real = SaveLayout.Real();
        Info("Папка сейва: " + real.LiveDir + (Directory.Exists(real.LiveDir) ? " (есть)" : " (нет)"));
        Info("Данные программы: " + real.DataDir);
        Info("Ключ настроек: " + real.RegFullName);
        // what this PC has is only looked at: the tests must pass wherever they run (no Steam, no game, a build the catalog doesn't know yet)
        if (env.SteamPath == null) { Info("Steam не установлен — пропуск"); return; }
        Check(File.Exists(env.SteamExe), "steam.exe на месте");
        Check(env.Libraries.Count >= 1, "есть библиотеки");
        if (env.GameInstalled && env.InstalledVersion == null)
            Info("ВНИМАНИЕ: build " + env.GameBuildId + " нет в каталоге — в списке будет строка «Steam · текущая»");
        if (env.AccountId != 0 && env.CloudConfigPath != null && File.Exists(env.CloudConfigPath))
            Check(env.CloudEnabled.HasValue, "состояние облака игры прочитано");   // on is fine too: the checkbox turns it back on after a game
    }

    // ------------------------------------------------------------------ saves

    static string sourceCopy;   // save copy with trimmed Player*.log, made once
    static int layoutCounter;
    static bool gameRunning;    // "is the game running" for the tests' SaveLayout.GameCheck
    static string recycleBin;   // test Recycle Bin: Slots.Recycle moves folders here, the Windows Recycle Bin is untouched
    static bool recycleWorks = true;
    static int recycled;
    static string lastRecycled;

    static bool FakeRecycle(string dir)
    {
        if (!recycleWorks) return false;
        Directory.CreateDirectory(recycleBin);
        string to = Path.Combine(recycleBin, (++recycled).ToString(CultureInfo.InvariantCulture) + " " + Path.GetFileName(dir));
        Directory.Move(dir, to);
        lastRecycled = to;
        return true;
    }

    static SaveLayout NewLayout(string name)
    {
        EnsureSource();
        // short names: the save has Unity folders with 96-char paths, and the .NET limit is 248
        string root = Path.Combine(work, "s" + (++layoutCounter));
        if (Directory.Exists(root)) Directory.Delete(root, true);
        SaveLayout l = new SaveLayout();
        l.LiveDir = Path.Combine(root, "L");
        l.DataDir = Path.Combine(root, "D");
        l.RegHive = Registry.CurrentUser;
        l.RegParent = TestRegRoot + "\\" + name + "\\Kinetic Games";
        l.RegName = "Phasmophobia";
        l.LockName = "PhasmoLauncherTest." + name;   // own lock: the test doesn't interfere with a real session, nor it with the test
        l.GameCheck = delegate { return gameRunning; };
        Guard(l);
        CopyAll(sourceCopy, l.LiveDir, false);
        // these tests check the swap itself: the save's settings byte for byte. Carrying settings from the main key (6д) has its own test.
        Directory.CreateDirectory(l.DataDir);
        File.WriteAllText(Path.Combine(l.DataDir, "settings.ini"), "[settings]\r\nsettingsFromMain=0\r\n");

        Registry.CurrentUser.DeleteSubKeyTree(TestRegRoot + "\\" + name, false);
        FillTestKey(l);
        return l;
    }

    static void FillTestKey(SaveLayout l)
    {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(l.RegParent + "\\" + l.RegName))
        {
            k.SetValue("Screenmanager Resolution Width_h182942802", 1920, RegistryValueKind.DWord);
            k.SetValue("unity.player_session_count_h922449978", Encoding.ASCII.GetBytes("57\0"), RegistryValueKind.Binary);
            k.SetValue("MasterVolume_h1234", 4602678819172646912L, RegistryValueKind.QWord);
            k.SetValue("Name \"кавычки\" \\ слэш", "строка", RegistryValueKind.String);
            using (RegistryKey s = k.CreateSubKey("Sub")) s.SetValue("x", 1, RegistryValueKind.DWord);
            // this is how Unity stores floats: 8-byte REG_DWORD (.NET reads it as Int64 and can't write it back)
            Native.RegSetRaw(k, "Sensitivity_h3209365410", 4, BitConverter.GetBytes(0.75d));
            // like the real key: hive flushed to disk, pages clean
            k.Flush();
        }
    }

    /// <summary>The test can't touch the real save, the game key or the real session lock.</summary>
    static void Guard(SaveLayout l)
    {
        string realLive = Path.Combine(Native.LocalLowPath(), "Kinetic Games\\Phasmophobia");
        string realData = Path.Combine(Native.LocalLowPath(), "PhasmoLauncher");
        if (FileUtil.SamePath(l.LiveDir, realLive) || FileUtil.SamePath(l.DataDir, realData)
            || !l.LiveDir.StartsWith(work, StringComparison.OrdinalIgnoreCase)
            || !l.DataDir.StartsWith(work, StringComparison.OrdinalIgnoreCase)
            || !l.RegParent.StartsWith(TestRegRoot + "\\", StringComparison.OrdinalIgnoreCase)
            || l.RegParent.IndexOf("Kinetic Games\\Phasmophobia", StringComparison.OrdinalIgnoreCase) >= 0
            || string.Equals(l.RegParent, "SOFTWARE\\Kinetic Games", StringComparison.OrdinalIgnoreCase)
            || !l.LockName.StartsWith("PhasmoLauncherTest.", StringComparison.Ordinal))
            throw new Exception("ЗАЩИТА: тест нацелен не на копию — остановлено");
    }

    static void EnsureSource()
    {
        if (sourceCopy != null) return;
        string dir = Path.Combine(work, "src");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        CopyAll(saveSource, dir, true);
        sourceCopy = dir;   // only after a successful copy, otherwise later tests would get an empty folder
    }

    static void CleanupRegistry()
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(TestRegRoot, false); } catch { }
    }

    static void CopyAll(string from, string to, bool shrinkLogs)
    {
        Directory.CreateDirectory(to);
        foreach (string f in Directory.GetFiles(from))
        {
            string dst = Path.Combine(to, Path.GetFileName(f));
            if (shrinkLogs && FileUtil.IsPlayerLog(Path.GetFileName(f)))
            {
                byte[] head = new byte[4096];
                int n;
                using (FileStream fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) n = fs.Read(head, 0, head.Length);
                using (FileStream o = File.Create(dst)) o.Write(head, 0, n);
            }
            else File.Copy(f, dst);
        }
        foreach (string d in Directory.GetDirectories(from)) CopyAll(d, Path.Combine(to, Path.GetFileName(d)), shrinkLogs);
    }

    static string Snap(string dir, bool skipLogs)
    {
        if (!Directory.Exists(dir)) return "<нет папки>";
        List<string> lines = new List<string>();
        using (SHA1 sha = SHA1.Create())
        {
            foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                if (skipLogs && FileUtil.IsPlayerLog(Path.GetFileName(f))) continue;
                lines.Add(f.Substring(dir.Length) + "|" + Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(f))));
            }
        }
        lines.Sort(StringComparer.Ordinal);
        return string.Join("\n", lines.ToArray());
    }

    static string SnapReg(SaveLayout l, string name)
    {
        using (RegistryKey k = l.RegHive.OpenSubKey(l.RegParent + "\\" + name))
        {
            if (k == null) return "<нет ключа>";
            string s = RegUtil.Export(k, "X");
            return s.Substring(s.IndexOf("[X]", StringComparison.Ordinal));
        }
    }

    static string SnapRegFull(SaveLayout l, string name)
    {
        using (RegistryKey k = l.RegHive.OpenSubKey(l.RegParent + "\\" + name))
            return k == null ? "<нет ключа>" : RegUtil.Export(k, "X");
    }

    static RegData ReadKey(SaveLayout l, string name)
    {
        using (RegistryKey k = l.RegHive.OpenSubKey(l.RegParent + "\\" + name))
            return k == null ? null : RegFile.Read(k);
    }

    static bool KeyExists(SaveLayout l, string name)
    {
        using (RegistryKey k = l.RegHive.OpenSubKey(l.RegParent + "\\" + name)) return k != null;
    }

    /// <summary>A version save's contents: game\ files and registry.txt bytes (slot.ini is excluded: it holds "played").</summary>
    static string SnapSlot(string dir)
    {
        string reg = Path.Combine(dir, RegFile.FileName);
        return Snap(Path.Combine(dir, "game"), false) + "\n#" + (File.Exists(reg) ? Convert.ToBase64String(File.ReadAllBytes(reg)) : "нет registry.txt");
    }

    static SaveSlot Slot(SaveLayout l, string version, string id)
    {
        SaveSlot s = Slots.Find(l, version, id);
        if (s == null) throw new Exception("нет сейва " + id + " у версии " + version);
        return s;
    }

    /// <summary>String value from the save's registry.txt (or null).</summary>
    static string RegValue(SaveSlot s, string name)
    {
        if (!s.HasSettings) return null;
        foreach (RegValueRaw v in RegFile.Load(s.RegPath).Values)
            if (v.Key.Length == 0 && v.Name == name) return Encoding.Unicode.GetString(v.Data).TrimEnd('\0');
        return null;
    }

    static string GameFile(SaveSlot s)
    {
        string f = Path.Combine(s.GameDir, "SaveFile.txt");
        return File.Exists(f) ? File.ReadAllText(f) : null;
    }

    static string TmpFiles(string dir)
    {
        if (!Directory.Exists(dir)) return "";
        List<string> r = new List<string>();
        foreach (string f in Directory.GetFiles(dir, "*.tmp", SearchOption.AllDirectories)) r.Add(f.Substring(dir.Length));
        return string.Join(", ", r.ToArray());
    }

    /// <summary>Main save and key as before the game, nothing left of the swap, no extra keys.</summary>
    static void AssertRestored(SaveLayout l, string origDir, string origReg, string ctx)
    {
        Check(Snap(l.LiveDir, false) == origDir, ctx + ": живая папка = основной сейв");
        Check(SnapReg(l, l.RegName) == origReg, ctx + ": живой ключ = основные настройки");
        Check(!Directory.Exists(l.ParkedDir), ctx + ": папки parked нет");
        Check(!KeyExists(l, l.RegParked), ctx + ": ключа [parked] нет");
        Check(!File.Exists(l.JournalPath), ctx + ": журнала нет");
        Check(!File.Exists(l.RegMovePath), ctx + ": незаконченного переноса ключа нет");
        Check(new SaveSwap(l).Leftover() == null, ctx + ": Leftover() пуст");
        string tmp = TmpFiles(l.DataDir);
        Check(tmp.Length == 0, ctx + ": файлов .tmp нет (" + tmp + ")");
        using (RegistryKey p = l.RegHive.OpenSubKey(l.RegParent))
            foreach (string n in p.GetSubKeyNames())
                Check(n == l.RegName, ctx + ": лишний ключ «" + n + "»");
    }

    static void GamePlays(SaveLayout l, string marker)
    {
        Directory.CreateDirectory(l.LiveDir);
        File.WriteAllText(Path.Combine(l.LiveDir, "SaveFile.txt"), "сейв старой версии " + marker);
        using (RegistryKey k = l.RegHive.CreateSubKey(l.RegParent + "\\" + l.RegName))
            k.SetValue("OldVersionSetting", marker, RegistryValueKind.String);
    }

    const string Ver = "0.16.1.2";

    // ------------------------------------------------------------------ registry.txt

    static void TestRegFile()
    {
        string root = TestRegRoot + "\\regfile";
        string dir = Path.Combine(work, "regfile");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        Registry.CurrentUser.DeleteSubKeyTree(root, false);
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(root + "\\A"))
        {
            Native.RegSetRaw(k, "dword8", 4, BitConverter.GetBytes(0.75d));
            Native.RegSetRaw(k, "sz-no-null", 1, Encoding.Unicode.GetBytes("abc"));
            Native.RegSetRaw(k, "sz-extra-nulls", 1, Encoding.Unicode.GetBytes("abc\0\0\0"));
            Native.RegSetRaw(k, "bin-empty", 3, new byte[0]);
            Native.RegSetRaw(k, "multi", 7, Encoding.Unicode.GetBytes("один\0two\0\0"));
            k.SetValue("expand", "%TEMP%\\x", RegistryValueKind.ExpandString);
            k.SetValue("qword", 0x0102030405060708L, RegistryValueKind.QWord);
            k.SetValue("", "значение по умолчанию");
            k.SetValue("имя\tс табуляцией\nпереводом строки \\ и слэшем", 7, RegistryValueKind.DWord);
            k.SetValue("возврат\rкаретки", "x");
            k.SetValue("Ünïcödé ✓ 幽霊", "призрак");
            using (RegistryKey s = k.CreateSubKey("Sub\\Глубже")) s.SetValue("x", 1, RegistryValueKind.DWord);
            k.CreateSubKey("Пустой подраздел").Close();
            k.Flush();
        }
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(root + "\\B"))
        {
            // like the real game key: 228 values, 11 of them 8-byte REG_DWORD (Unity floats)
            for (int i = 0; i < 228; i++)
            {
                string name = "Value" + i + "_h" + (1000000007L * i % 4294967291L);
                if (i < 11) Native.RegSetRaw(k, name, 4, BitConverter.GetBytes(i * 0.125d));
                else if (i % 3 == 0) k.SetValue(name, i, RegistryValueKind.DWord);
                else if (i % 3 == 1) k.SetValue(name, Encoding.ASCII.GetBytes("text " + i + "\0"), RegistryValueKind.Binary);
                else
                {
                    byte[] b = new byte[i % 17];
                    for (int j = 0; j < b.Length; j++) b[j] = (byte)(i * 31 + j);
                    k.SetValue(name, b, RegistryValueKind.Binary);
                }
            }
            k.Flush();
        }
        foreach (string name in new[] { "A", "B" })
        {
            RegData d;
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(root + "\\" + name)) d = RegFile.Read(k);
            string path = Path.Combine(dir, name + ".txt");
            RegFile.Write(d, path, null);
            Check(!File.Exists(path + ".tmp"), name + ": .tmp стал файлом");
            RegData d2 = RegFile.Load(path);
            Check(RegFile.Same(d, d2), name + ": прочитано то же, что записано");
            Check(new UTF8Encoding(false).GetString(File.ReadAllBytes(path)) == RegFile.Format(d2), name + ": текст устойчив (порядок, хеш)");
            using (RegistryKey c = Registry.CurrentUser.CreateSubKey(root + "\\" + name + "-copy"))
            {
                RegFile.Apply(d2, c, null);
                c.Flush();
                Check(RegFile.Same(RegFile.Read(c), d), name + ": из файла в реестр — байт в байт");
            }
            int eight = 0;
            foreach (RegValueRaw v in d.Values) if (v.Type == 4 && v.Data.Length == 8) eight++;
            Info(name + ": значений " + d.Values.Count + ", из них REG_DWORD по 8 байт — " + eight + ", подразделов " + (d.Keys.Count - 1) +
                 ", файл " + Fmt.Size(new FileInfo(path).Length));
            if (name == "B") Check(d.Values.Count == 228 && eight == 11, "B: 228 значений, 11 по 8 байт");
        }
        // value by value: each copied value has the source's type and bytes (RegQueryValueExW returns bytes as is)
        using (RegistryKey src = Registry.CurrentUser.OpenSubKey(root + "\\A"))
        using (RegistryKey c = Registry.CurrentUser.OpenSubKey(root + "\\A-copy"))
        {
            string[][] exact =
            {
                new[] { "dword8", "4", "8", "8-байтовый REG_DWORD" },
                // RegSetValueExW appends a NUL to a string without one (checked via NtQueryValueKey),
                // so the source stores it as 8 bytes too; without the NUL it can only be written bypassing Win32
                new[] { "sz-no-null", "1", "8", "REG_SZ, записанный без нуля" },
                new[] { "sz-extra-nulls", "1", "12", "REG_SZ с лишними нулями" },
                new[] { "bin-empty", "3", "0", "пустой REG_BINARY" },
                new[] { "multi", "7", Encoding.Unicode.GetByteCount("один\0two\0\0").ToString(CultureInfo.InvariantCulture), "REG_MULTI_SZ" },
                new[] { "expand", "2", null, "REG_EXPAND_SZ" },
                new[] { "qword", "11", "8", "REG_QWORD" },
            };
            foreach (string[] e in exact)
            {
                int ts, tc;
                byte[] a = Native.RegGetRaw(src, e[0], out ts), b = Native.RegGetRaw(c, e[0], out tc);
                Check(ts.ToString(CultureInfo.InvariantCulture) == e[1] && tc == ts && Convert.ToBase64String(a) == Convert.ToBase64String(b) &&
                      (e[2] == null || a.Length.ToString(CultureInfo.InvariantCulture) == e[2]), e[3] + ": тип и байты как у источника (" + a.Length + " → " + b.Length + ")");
            }
            Check((string)c.GetValue("", null) == "значение по умолчанию", "значение по умолчанию (пустое имя)");
            Check((int)c.GetValue("имя\tс табуляцией\nпереводом строки \\ и слэшем") == 7, "имя с табуляцией, переводом строки и слэшем");
            Check((string)c.GetValue("возврат\rкаретки") == "x" && (string)c.GetValue("Ünïcödé ✓ 幽霊") == "призрак", "\\r и не-ASCII в именах");
            using (RegistryKey s = c.OpenSubKey("Sub\\Глубже")) Check(s != null && (int)s.GetValue("x") == 1, "подразделы");
            using (RegistryKey s = c.OpenSubKey("Пустой подраздел")) Check(s != null, "пустой подраздел");
        }

        // a damaged file is not loaded
        string good = new UTF8Encoding(false).GetString(File.ReadAllBytes(Path.Combine(dir, "A.txt")));
        int endAt = good.LastIndexOf("end\t", StringComparison.Ordinal);
        int firstNl = good.IndexOf('\n');
        int li = good.IndexOf("\tdword8\t", StringComparison.Ordinal), le = good.IndexOf('\n', li);
        string[][] bad =
        {
            new[] { "пустой", "" },
            new[] { "нет последней строки", good.Substring(0, endAt) },
            new[] { "обрезан посередине", good.Substring(0, good.Length / 2) },
            new[] { "обрезан в последней строке", good.Substring(0, good.Length - 5) },
            new[] { "лишняя строка внутри", good.Insert(firstNl + 1, "v\t3\tлишнее\t00\n") },
            new[] { "лишняя строка после конца", good + "v\t3\tлишнее\t00\n" },
            new[] { "неверный хеш", good.Substring(0, good.Length - 2) + (good[good.Length - 2] == '0' ? "1" : "0") + "\n" },
            new[] { "изменён байт значения", good.Substring(0, le - 1) + (good[le - 1] == 'f' ? "e" : "f") + good.Substring(le) },
        };
        List<string> refused = new List<string>();
        foreach (string[] b in bad)
        {
            string p = Path.Combine(dir, "bad.txt");
            File.WriteAllBytes(p, new UTF8Encoding(false).GetBytes(b[1]));
            string why = null;
            try { RegFile.Load(p); }
            catch (InvalidDataException ex) { why = ex.Message; }
            Check(why != null, b[0] + ": файл не должен загружаться");
            refused.Add(b[0] + " («" + why.Split('(')[0].Replace("файл настроек повреждён: ", "").Trim() + "»)");
        }
        Info("не загружается: " + string.Join("; ", refused.ToArray()));
        Registry.CurrentUser.DeleteSubKeyTree(root, false);
    }

    // ------------------------------------------------------------------ session on a version save

    static void TestRoundTrip()
    {
        SaveLayout l = NewLayout("roundtrip");
        string orig = Snap(l.LiveDir, false), origReg = SnapReg(l, l.RegName);
        SaveSlot s1 = Slots.CreateEmpty(l, Ver, null, false);
        Check(s1.Name == "Сейв 1" && Slots.CurrentId(l, Ver) == s1.Id, "первый сейв — «Сейв 1», сразу выбран");
        SaveSwap s = new SaveSwap(l);

        s.SwapIn(Ver, s1.Id);
        Check(Snap(l.ParkedDir, false) == orig, "основной сейв лежит в parked целиком");
        Check(SnapReg(l, l.RegParked) == origReg, "основные настройки в ключе [parked]");
        Check(Directory.Exists(l.LiveDir) && Directory.GetFileSystemEntries(l.LiveDir).Length == 0, "у нового пустого сейва пустая папка");
        Check(!KeyExists(l, l.RegName), "настроек у него нет (игра создаст свои)");
        Check(!Directory.Exists(s1.GameDir), "game\\ сейва на месте игры, не копией");
        JournalInfo j = Journal.Read(l);
        Check(j != null && j.Version == Ver && j.Slot == s1.Id && j.Phase == "playing", "журнал: версия, сейв, этап playing");
        GamePlays(l, "A");
        Info("возврат: " + s.Recover());
        AssertRestored(l, orig, origReg, "после первой игры");
        SaveSlot a = Slot(l, Ver, s1.Id);
        Check(GameFile(a) == "сейв старой версии A", "прогресс записан в сейв");
        Check(RegValue(a, "OldVersionSetting") == "A", "настройки игры — в registry.txt сейва");
        Check(!string.IsNullOrEmpty(a.Played), "отмечено «играли»: " + a.When);

        s.SwapIn(Ver, s1.Id);
        Check(File.ReadAllText(Path.Combine(l.LiveDir, "SaveFile.txt")) == "сейв старой версии A", "второй раз игра получила этот сейв");
        using (RegistryKey k = l.RegHive.OpenSubKey(l.RegParent + "\\" + l.RegName))
            Check(k != null && (string)k.GetValue("OldVersionSetting") == "A", "и его настройки из registry.txt");
        GamePlays(l, "B");
        s.Recover();
        AssertRestored(l, orig, origReg, "после второй игры");
        a = Slot(l, Ver, s1.Id);
        Check(GameFile(a) == "сейв старой версии B" && RegValue(a, "OldVersionSetting") == "B", "сейв обновился");
        Check(s.Recover() == null, "повторное восстановление ничего не делает");

        // second save of the same version: its own progress, the first is untouched
        string firstSnap = SnapSlot(a.Dir);
        SaveSlot s2 = Slots.CreateEmpty(l, Ver, null, false);
        Check(s2.Name == "Сейв 2" && Slots.CurrentId(l, Ver) == s1.Id, "второй — «Сейв 2», выбранный прежний");
        s.SwapIn(Ver, s2.Id);
        GamePlays(l, "C");
        s.Recover();
        AssertRestored(l, orig, origReg, "после игры на втором сейве");
        Check(GameFile(Slot(l, Ver, s2.Id)) == "сейв старой версии C" && SnapSlot(a.Dir) == firstSnap, "у второго свой прогресс, первый не тронут");
    }

    static readonly Dictionary<string, string> TableRow = new Dictionary<string, string>
    {
        { "journal", "журнал записан, ничего не тронуто" }, { "backup", "бэкап основного сделан" },
        { "parked", "основной сейв в parked, сейв версии ещё в своей папке" }, { "live", "папки подменены, реестр ещё нет" },
        { "reg-parked-partial", "копия основных настроек в [parked] неполная" },
        { "reg-parked-copy", "основные настройки скопированы, исходный ключ не удалён" },
        { "reg-parked", "основные настройки в [parked], живого ключа нет" },
        { "loading", "этап loading, настройки сейва ещё не грузились" },
        { "load-partial", "настройки сейва загружены наполовину" },
        { "loaded", "настройки загружены, этап ещё loading" },
        { "playing", "этап playing: можно запускать игру" },
        { "ret-live", "сейв версии вернулся в свою папку, основной ещё в parked" },
        { "ret-parked", "папки на месте, реестр ещё нет" },
        { "ret-dump-tmp", "registry.txt.tmp записан, но не заменил файл" },
        { "ret-dump", "registry.txt заменён, живой ключ ещё есть" },
        { "ret-reg-live", "живой ключ удалён, основные настройки ещё в [parked]" },
        { "ret-reg-parked-partial", "копия основных настроек обратно неполная" },
        { "ret-reg-parked-copy", "основные настройки скопированы обратно, [parked] не удалён" },
        { "ret-reg-parked", "реестр вернулся, ещё не сброшен на диск" },
        { "ret-flushed", "реестр сброшен, журнал остался" },
        { "ret-played", "«играли» записано, журнал остался" },
    };

    static void TestSwapInterrupts()
    {
        foreach (bool withSettings in new[] { true, false })
        {
            foreach (string point in SaveSwap.SwapPoints)
            {
                SaveLayout l = NewLayout("swap-" + (withSettings ? "s-" : "e-") + point);
                string orig = Snap(l.LiveDir, false), origReg = SnapReg(l, l.RegName);
                SaveSwap s = new SaveSwap(l);
                // with settings: the save is a copy of the main one (7 values, a subkey, an 8-byte DWORD) after one game
                SaveSlot slot = withSettings ? Slots.CreateFromMain(l, Ver, null, true) : Slots.CreateEmpty(l, Ver, null, true);
                if (withSettings)
                {
                    s.SwapIn(Ver, slot.Id);
                    GamePlays(l, "до");
                    s.Recover();
                }
                string before = SnapSlot(slot.Dir);
                string p0 = point;
                bool hit = false;
                s.Step = delegate (string p) { if (p == p0) { hit = true; throw new Crash(p); } };
                try { s.SwapIn(Ver, slot.Id); }
                catch (Crash) { }
                // an empty save has nothing to load: no "load-partial" point, the swap runs to the end
                Check(hit || (!withSettings && point == "load-partial"), point + ": обрыв случился");
                s.Step = null;
                string r = s.Recover();
                if (withSettings) Info(point.PadRight(20) + " (" + TableRow[point] + ") → " + r);
                string ctx = point + (withSettings ? "" : ", пустой сейв");
                AssertRestored(l, orig, origReg, ctx);
                Check(s.Recover() == null, ctx + ": второе восстановление ничего не делает");
                Check(SnapSlot(slot.Dir) == before, ctx + ": сейв версии целиком «до» (game\\ и registry.txt байт в байт)");
            }
        }
    }

    static void TestReturnInterrupts()
    {
        foreach (string point in SaveSwap.ReturnPoints)
        {
            SaveLayout l = NewLayout("ret-" + point);
            string orig = Snap(l.LiveDir, false), origReg = SnapReg(l, l.RegName);
            SaveSwap s = new SaveSwap(l);
            SaveSlot slot = Slots.CreateFromMain(l, Ver, null, true);
            s.SwapIn(Ver, slot.Id);
            GamePlays(l, point);
            string played = Snap(l.LiveDir, false);
            RegData playedReg = ReadKey(l, l.RegName);
            string p0 = point;
            bool hit = false;
            s.Step = delegate (string p) { if (p == p0) { hit = true; throw new Crash(p); } };
            try { s.Recover(); }
            catch (Crash) { }
            Check(hit, point + ": обрыв случился");
            string state = (Directory.Exists(l.LiveDir) ? "живая папка есть" : "живой папки НЕТ") +
                           (Directory.Exists(l.ParkedDir) ? ", parked есть" : "") +
                           (File.Exists(l.JournalPath) ? ", журнал есть" : "") +
                           (File.Exists(slot.RegPath + ".tmp") ? ", registry.txt.tmp есть" : "");
            s.Step = null;
            string r = s.Recover();
            Info(point.PadRight(22) + " (" + TableRow[point] + "; " + state + ") → " + (r ?? "ничего"));
            AssertRestored(l, orig, origReg, point);
            Check(s.Recover() == null, point + ": второе восстановление ничего не делает");
            SaveSlot after = Slot(l, Ver, slot.Id);
            Check(Snap(after.GameDir, false) == played, point + ": game\\ сейва целиком «после игры»");
            Check(after.HasSettings && RegFile.Same(RegFile.Load(after.RegPath), playedReg), point + ": registry.txt = настройки после игры, байт в байт");
            Check(!string.IsNullOrEmpty(after.Played), point + ": отмечено «играли»");
        }
    }

    static void TestEmptySlot()
    {
        SaveLayout l = NewLayout("empty");
        string orig = Snap(l.LiveDir, false), origReg = SnapReg(l, l.RegName);
        SaveSlot e = Slots.CreateEmpty(l, Ver, null, true);
        Check(!e.HasSettings && Directory.GetFileSystemEntries(e.GameDir).Length == 0, "новый пустой: пустая game\\, без registry.txt");
        SaveSwap s = new SaveSwap(l);
        s.SwapIn(Ver, e.Id);
        Check(!KeyExists(l, l.RegName), "у игры нет настроек");
        s.Recover();
        AssertRestored(l, orig, origReg, "игра ничего не создала");
        Check(!Slot(l, Ver, e.Id).HasSettings, "настроек не было — registry.txt не появился");
        s.SwapIn(Ver, e.Id);
        GamePlays(l, "первые настройки");
        s.Recover();
        AssertRestored(l, orig, origReg, "игра создала ключ");
        SaveSlot after = Slot(l, Ver, e.Id);
        Check(RegValue(after, "OldVersionSetting") == "первые настройки" && GameFile(after) == "сейв старой версии первые настройки",
              "игра создала ключ — registry.txt появился, прогресс на месте");
    }

    /// <summary>
    /// Game settings from this process's registry (read-only) are copied
    /// into the test key and go through a save and back without loss.
    /// </summary>
    static void TestRealSettingsCopy()
    {
        SaveLayout real = SaveLayout.Real();
        string realPath = real.RegParent + "\\" + real.RegName;
        SaveLayout l = NewLayout("realcopy");
        string exportOrig;
        using (RegistryKey src = Registry.CurrentUser.OpenSubKey(realPath, false))
        {
            if (src == null) { Info("ключа " + realPath + " нет — пропуск"); return; }
            l.RegHive.DeleteSubKeyTree(l.RegParent + "\\" + l.RegName, false);
            using (RegistryKey dst = l.RegHive.CreateSubKey(l.RegParent + "\\" + l.RegName))
            {
                RegUtil.CopyTree(src, dst);
                dst.Flush();
            }
            exportOrig = RegUtil.Export(src, "X");
            Check(exportOrig == SnapRegFull(l, l.RegName), "копия настроек совпала");
        }
        string orig = Snap(l.LiveDir, false), origReg = SnapReg(l, l.RegName);
        RegData origData = ReadKey(l, l.RegName);
        SaveSlot slot = Slots.CreateFromMain(l, Ver, null, true);
        Check(RegFile.Same(RegFile.Load(slot.RegPath), origData), "«копия основного»: registry.txt = все значения, байт в байт");
        int eight = 0;
        foreach (RegValueRaw v in origData.Values) if (v.Type == 4 && v.Data.Length == 8) eight++;
        Info("значений: " + origData.Values.Count + ", из них REG_DWORD по 8 байт: " + eight + ", registry.txt " + Fmt.Size(new FileInfo(slot.RegPath).Length));
        SaveSwap s = new SaveSwap(l);
        s.SwapIn(Ver, slot.Id);
        Check(RegFile.Same(ReadKey(l, l.RegName), origData) && SnapReg(l, l.RegParked) == origReg, "игра получила точную копию, оригинал в [parked]");
        GamePlays(l, "real");
        s.Recover();
        AssertRestored(l, orig, origReg, "настройки игры");
        s.SwapIn(Ver, slot.Id);
        s.Recover();
        AssertRestored(l, orig, origReg, "настройки игры, второй раз");
        RegData after = RegFile.Load(Slot(l, Ver, slot.Id).RegPath);
        Check(after.Values.Count == origData.Values.Count + 1 && RegValue(Slot(l, Ver, slot.Id), "OldVersionSetting") == "real",
              "в сейве все прежние значения и одно новое от «игры»");
    }

    static void TestConflicts()
    {
        // a) during the game someone created the save's game\: fresh progress stays, the extra is set aside
        SaveLayout l = NewLayout("conflict");
        string orig = Snap(l.LiveDir, false), origReg = SnapReg(l, l.RegName);
        SaveSwap s = new SaveSwap(l);
        SaveSlot slot = Slots.CreateEmpty(l, Ver, null, true);
        s.SwapIn(Ver, slot.Id);
        GamePlays(l, "новый");
        Directory.CreateDirectory(slot.GameDir);
        File.WriteAllText(Path.Combine(slot.GameDir, "stale.txt"), "лишний");
        s.Recover();
        AssertRestored(l, orig, origReg, "конфликт");
        Check(GameFile(Slot(l, Ver, slot.Id)) == "сейв старой версии новый", "в сейве свежий прогресс");
        string[] aside = Directory.GetDirectories(slot.Dir, "game [конфликт *");
        Check(aside.Length == 1 && File.Exists(Path.Combine(aside[0], "stale.txt")), "лишнее отложено с пометкой «конфликт»");
        Info("а) отложено: " + Path.GetFileName(aside[0]));

        // b) journal lost, parked left: the main save is back, progress goes to the save of version "неизвестная"
        SaveLayout l2 = NewLayout("orphan");
        string orig2 = Snap(l2.LiveDir, false), origReg2 = SnapReg(l2, l2.RegName);
        SaveSwap s2 = new SaveSwap(l2);
        SaveSlot o = Slots.CreateEmpty(l2, Ver, null, true);
        s2.SwapIn(Ver, o.Id);
        GamePlays(l2, "x");
        File.Delete(l2.JournalPath);
        s2.Recover();
        AssertRestored(l2, orig2, origReg2, "без журнала");
        List<SaveSlot> lost = Slots.List(l2, "неизвестная");
        Check(lost.Count == 1 && GameFile(lost[0]) == "сейв старой версии x" && RegValue(lost[0], "OldVersionSetting") == "x",
              "прогресс не потерян: сейв версии «неизвестная»");
        Info("б) без журнала → «" + lost[0].Name + "» версии «неизвестная»");

        // c) save folder removed by hand mid-game: a new "Восстановлен ..." save, the selection unchanged
        SaveLayout l3 = NewLayout("gone");
        string orig3 = Snap(l3.LiveDir, false), origReg3 = SnapReg(l3, l3.RegName);
        SaveSwap s3 = new SaveSwap(l3);
        SaveSlot g1 = Slots.CreateEmpty(l3, Ver, null, true), g2 = Slots.CreateEmpty(l3, Ver, null, false);
        s3.SwapIn(Ver, g2.Id);
        GamePlays(l3, "y");
        Directory.Delete(g2.Dir, true);
        s3.Recover();
        AssertRestored(l3, orig3, origReg3, "папка сейва пропала");
        SaveSlot rest = null;
        foreach (SaveSlot x in Slots.List(l3, Ver)) if (x.From == "restored") rest = x;
        Check(rest != null && rest.Name.StartsWith("Восстановлен ") && GameFile(rest) == "сейв старой версии y" && RegValue(rest, "OldVersionSetting") == "y",
              "прогресс в новом сейве «Восстановлен …»");
        Check(Slots.CurrentId(l3, Ver) == g1.Id, "выбранный сейв не сменился");
        Info("в) пропавшая папка → «" + rest.Name + "», папка «" + rest.Id + "»");

        // d) session started by an older launcher: journal without save and phase, the version save is in the game's place
        SaveLayout l4 = NewLayout("oldjournal");
        string orig4 = Snap(l4.LiveDir, false), origReg4 = SnapReg(l4, l4.RegName);
        Directory.CreateDirectory(l4.DataDir);
        Directory.Move(l4.LiveDir, l4.ParkedDir);
        Directory.CreateDirectory(l4.LiveDir);
        File.WriteAllText(Path.Combine(l4.LiveDir, "SaveFile.txt"), "старая схема");
        using (RegistryKey p = l4.RegHive.OpenSubKey(l4.RegParent, true))
        {
            using (RegistryKey src = p.OpenSubKey(l4.RegName))
            using (RegistryKey dst = p.CreateSubKey(l4.RegParked))
                RegUtil.CopyTree(src, dst);
            p.DeleteSubKeyTree(l4.RegName);
            using (RegistryKey live = p.CreateSubKey(l4.RegName)) live.SetValue("OldVersionSetting", "старая схема");
            p.Flush();
        }
        Ini oj = new Ini();
        oj.Set("session", "version", "0.8.1.7");
        oj.Set("session", "time", Fmt.Now());
        oj.Save(l4.JournalPath);
        new SaveSwap(l4).Recover();
        AssertRestored(l4, orig4, origReg4, "журнал прошлой версии программы");
        List<SaveSlot> old = Slots.List(l4, "0.8.1.7");
        Check(old.Count == 1 && old[0].Name == "Сейв 1" && GameFile(old[0]) == "старая схема" && RegValue(old[0], "OldVersionSetting") == "старая схема",
              "сеанс прошлой версии программы вернулся в «Сейв 1» этой версии");

        // e) phase start, yet a live key exists: it is set aside as "конфликт", not deleted
        SaveLayout l5 = NewLayout("startkey");
        string orig5 = Snap(l5.LiveDir, false), origReg5 = SnapReg(l5, l5.RegName);
        SaveSwap s5 = new SaveSwap(l5);
        SaveSlot k5 = Slots.CreateEmpty(l5, Ver, null, true);
        s5.Step = delegate (string p) { if (p == "reg-parked") throw new Crash(p); };
        try { s5.SwapIn(Ver, k5.Id); }
        catch (Crash) { }
        s5.Step = null;
        using (RegistryKey live = l5.RegHive.CreateSubKey(l5.RegParent + "\\" + l5.RegName)) live.SetValue("x", "чужой");
        s5.Recover();
        Check(Snap(l5.LiveDir, false) == orig5 && SnapReg(l5, l5.RegName) == origReg5 && s5.Leftover() == null, "основной сейв и настройки вернулись");
        string conflictKey = null;
        using (RegistryKey p = l5.RegHive.OpenSubKey(l5.RegParent))
            foreach (string n in p.GetSubKeyNames()) if (n.Contains("конфликт")) conflictKey = n;
        Check(conflictKey != null, "чужой живой ключ отложен");
        using (RegistryKey k = l5.RegHive.OpenSubKey(l5.RegParent + "\\" + conflictKey)) Check((string)k.GetValue("x") == "чужой", "и цел");
        Check(Migration.Pending(l5).Count == 0 && Migration.Run(l5) == null && KeyExists(l5, conflictKey), "переход его не трогает (это не версия)");
        Info("д) отложен ключ «" + conflictKey + "»");

        // f) a second swap on top of the first is refused
        SaveLayout l6 = NewLayout("double");
        SaveSwap s6 = new SaveSwap(l6);
        SaveSlot d6 = Slots.CreateEmpty(l6, Ver, null, true);
        s6.SwapIn(Ver, d6.Id);
        bool refused = false;
        try { s6.SwapIn(Ver, d6.Id); }
        catch (InvalidOperationException) { refused = true; }
        Check(refused, "вторая подмена поверх первой отклонена");
        s6.Recover();

        // g) damaged registry.txt: the session doesn't start, nothing is touched
        SaveLayout l7 = NewLayout("badreg");
        string orig7 = Snap(l7.LiveDir, false), origReg7 = SnapReg(l7, l7.RegName);
        SaveSlot b7 = Slots.CreateFromMain(l7, Ver, null, true);
        File.AppendAllText(b7.RegPath, "мусор\n");
        bool stopped = false;
        try { new SaveSwap(l7).SwapIn(Ver, b7.Id); }
        catch (InvalidDataException) { stopped = true; }
        Check(stopped, "повреждённый registry.txt — сеанс не начат");
        AssertRestored(l7, orig7, origReg7, "повреждённый registry.txt");
    }

    // ------------------------------------------------------------------ save operations

    static void TestSlotOps()
    {
        SaveLayout l = NewLayout("ops");
        string orig = Snap(l.LiveDir, false), origReg = SnapReg(l, l.RegName);

        SaveSlot e = Slots.CreateEmpty(l, Ver, null, false);
        Check(e.Name == "Сейв 1" && e.From == "empty" && !e.HasSettings, "новый пустой — «Сейв 1»");
        Check(Slots.CurrentId(l, Ver) == e.Id && File.Exists(l.VersionIniPath(Ver)), "первый сейв сразу выбран (version.ini)");
        SaveSlot m = Slots.CreateFromMain(l, Ver, null, false);
        Check(m.Name == "Сейв 2" && m.From == "main", "копия основного — «Сейв 2»");
        Check(Snap(m.GameDir, false) == Snap(l.LiveDir, true), "копия основного: все файлы, кроме Player*.log");
        Check(RegFile.Same(RegFile.Load(m.RegPath), ReadKey(l, l.RegName)), "и все значения основного ключа");
        AssertRestored(l, orig, origReg, "копия основного ничего не меняет");
        long bytes = 0;
        foreach (string f in Directory.GetFiles(m.Dir, "*", SearchOption.AllDirectories)) bytes += new FileInfo(f).Length;
        Info("копия основного сейва (тестового): " + Fmt.Size(bytes));
        Check(Slots.CurrentId(l, Ver) == e.Id, "выбор не сменился");
        SaveSlot c = Slots.CreateCopy(l, Ver, m.Id, true);
        Check(c.Name == "Копия «Сейв 2»" && c.From == "copy" && c.Source == "Сейв 2", "копия сейва — «Копия «Сейв 2»»");
        Check(SnapSlot(c.Dir) == SnapSlot(m.Dir), "копия совпадает с источником");
        Check(Slots.CurrentId(l, Ver) == c.Id, "с select — копия выбрана");
        SaveSlot c2 = Slots.CreateCopy(l, Ver, m.Id, false);
        Check(c2.Name == "Копия «Сейв 2» (2)", "имя уже есть → « (2)»: " + c2.Name);

        // names (the folder is renamed with the save, so the id comes from the result)
        e = Slots.Rename(l, Ver, e.Id, "  Мой \"лучший\"\t  сейв \n");
        Check(e.Name == "Мой \"лучший\" сейв", "пробелы и управляющие символы убраны, кавычки можно");
        m = Slots.Rename(l, Ver, m.Id, "мой \"ЛУЧШИЙ\" сейв");
        Check(m.Name == "мой \"ЛУЧШИЙ\" сейв (2)", "такое имя уже есть (без учёта регистра) → « (2)»");
        e = Slots.Rename(l, Ver, e.Id, new string('я', 60));
        Check(e.Name == new string('я', Slots.NameMax), "длинное имя обрезано до " + Slots.NameMax);
        e = Slots.Rename(l, Ver, e.Id, new string('я', Slots.NameMax - 1) + "\U0001F47B");
        Check(e.Name == new string('я', Slots.NameMax - 1), "эмодзи на границе не разрезается пополам");
        e = Slots.Rename(l, Ver, e.Id, "Кошмар \U0001F47B ☆ 幽霊");
        Check(e.Name == "Кошмар \U0001F47B ☆ 幽霊" && e.Id.EndsWith(" Кошмар \U0001F47B ☆ 幽霊"), "Юникод, и в имени папки");
        bool empty = false;
        try { Slots.Rename(l, Ver, e.Id, " \t "); }
        catch (ArgumentException) { empty = true; }
        Check(empty && Slot(l, Ver, e.Id).Name == "Кошмар \U0001F47B ☆ 幽霊", "пустое имя не принимается");
        string sameId = e.Id;
        e = Slots.Rename(l, Ver, e.Id, "Кошмар \U0001F47B ☆ 幽霊");
        Check(e.Name == "Кошмар \U0001F47B ☆ 幽霊" && e.Id == sameId, "то же имя у того же сейва — не « (2)», папка на месте");

        // selection and deletion
        Slots.Select(l, Ver, m.Id);
        Check(Slots.CurrentId(l, Ver) == m.Id, "выбор записан");
        bool refusedCur = false;
        try { Slots.Delete(l, Ver, m.Id); }
        catch (InvalidOperationException) { refusedCur = true; }
        Check(refusedCur && Slots.Find(l, Ver, m.Id) != null, "выбранный сейв удалить нельзя");
        Check(Slots.Delete(l, Ver, c2.Id) == c2.Name && Slots.Find(l, Ver, c2.Id) == null, "невыбранный удалён");
        Check(Slots.Delete(l, Ver, c.Id) == c.Name, "ещё один удалён");
        Check(Slots.Delete(l, Ver, "20000101-000000") == null, "удалять несуществующий — нечего");

        // "Сейв N" numbering after deletions and renames
        SaveSlot n1 = Slots.CreateEmpty(l, Ver, null, false);
        Check(n1.Name == "Сейв 1", "«Сейв k» не осталось — снова «Сейв 1»");
        n1 = Slots.Rename(l, Ver, n1.Id, "Сейв 7");
        SaveSlot n8 = Slots.CreateEmpty(l, Ver, null, false);
        Check(n8.Name == "Сейв 8", "после «Сейв 7» — «Сейв 8»");

        // crash before the final rename: the list is unchanged, .new-* is removed on the next start
        string listBefore = Snap(l.SavesDir, false);
        Slots.Step = delegate (string p) { if (p == "new-built") throw new Crash(p); };
        try { Slots.CreateFromMain(l, Ver, null, true); }
        catch (Crash) { }
        finally { Slots.Step = null; }
        int listed = Slots.List(l, Ver).Count;
        Check(Directory.GetDirectories(l.VersionDir(Ver), ".new-*").Length == 1, "обрыв: осталась только временная .new-*");
        Check(listed == 4 && Slots.CurrentId(l, Ver) == m.Id, "обрыв: список и выбор прежние");
        string migrated;
        Session.RecoverIfIdle(l, out migrated);
        Check(Directory.GetDirectories(l.VersionDir(Ver), ".new-*").Length == 0 && Snap(l.SavesDir, false) == listBefore, "следующий запуск убрал .new-*");

        // refusals: any swap leftover, the lock held by another thread, a running game; nothing changes
        string keepId = m.Id, otherId = e.Id;
        KeyValuePair<string, Action>[] ops =
        {
            new KeyValuePair<string, Action>("новый пустой", delegate { Slots.CreateEmpty(l, Ver, null, false); }),
            new KeyValuePair<string, Action>("копия основного", delegate { Slots.CreateFromMain(l, Ver, null, false); }),
            new KeyValuePair<string, Action>("копия сейва", delegate { Slots.CreateCopy(l, Ver, keepId, false); }),
            new KeyValuePair<string, Action>("переименование", delegate { Slots.Rename(l, Ver, keepId, "Другое имя"); }),
            new KeyValuePair<string, Action>("выбор", delegate { Slots.Select(l, Ver, otherId); }),
            new KeyValuePair<string, Action>("удаление", delegate { Slots.Delete(l, Ver, otherId); }),
            new KeyValuePair<string, Action>("удаление версии", delegate { Slots.DeleteVersion(l, Ver); }),
        };
        string[] causes = { "журнал сеанса", "папка parked", "regmove.ini", "ключ [parked]", "мьютекс у другого потока", "игра запущена" };
        string saves = Snap(l.SavesDir, false);
        foreach (string cause in causes)
        {
            ManualResetEvent held = new ManualResetEvent(false), release = new ManualResetEvent(false);
            Thread holder = null;
            switch (cause)
            {
                case "журнал сеанса": Journal.Write(l, Ver, keepId, "playing"); break;
                case "папка parked": Directory.CreateDirectory(l.ParkedDir); break;
                case "regmove.ini": File.WriteAllText(l.RegMovePath, "[transfer]\r\n"); break;
                case "ключ [parked]": l.RegHive.CreateSubKey(l.RegParent + "\\" + l.RegParked).Close(); break;
                case "мьютекс у другого потока":
                    string lockName = l.LockName;
                    holder = new Thread(delegate ()
                    {
                        using (Mutex mx = new Mutex(false, lockName))
                        {
                            mx.WaitOne();
                            held.Set();
                            release.WaitOne();
                            mx.ReleaseMutex();
                        }
                    });
                    holder.Start();
                    held.WaitOne();
                    break;
                case "игра запущена": gameRunning = true; break;
            }
            try
            {
                foreach (KeyValuePair<string, Action> op in ops)
                {
                    bool no = false;
                    try { op.Value(); }
                    catch (InvalidOperationException) { no = true; }
                    Check(no, cause + ": «" + op.Key + "» должно отказать");
                }
                Check(Snap(l.SavesDir, false) == saves, cause + ": в сейвах ничего не изменилось");
            }
            finally
            {
                gameRunning = false;
                if (holder != null) { release.Set(); holder.Join(); }
                if (File.Exists(l.JournalPath)) File.Delete(l.JournalPath);
                if (Directory.Exists(l.ParkedDir)) Directory.Delete(l.ParkedDir);
                if (File.Exists(l.RegMovePath)) File.Delete(l.RegMovePath);
                l.RegHive.DeleteSubKeyTree(l.RegParent + "\\" + l.RegParked, false);
            }
        }
        Info("все 7 операций отказывают при: " + string.Join(", ", causes));
        AssertRestored(l, orig, origReg, "после всех операций");
    }

    static void TestFolderNames()
    {
        SaveLayout l = NewLayout("folders");
        DateTime at = new DateTime(2026, 12, 11, 5, 16, 42);
        Slots.Clock = delegate { return at; };
        try
        {
            SaveSlot a = Slots.CreateEmpty(l, Ver, null, true);
            Check(a.Id == "2026-12-11 05-16 Сейв 1" && a.Created == "2026-12-11 05:16", "папка «дата время имя»: " + a.Id);
            SaveSlot b = Slots.CreateEmpty(l, Ver, "Кровавая луна: 2/3?", false);
            Check(b.Id == "2026-12-11 05-16 Кровавая луна_ 2_3_" && b.Name == "Кровавая луна: 2/3?", "запрещённые в Windows символы в папке — «_», полное имя в slot.ini: " + b.Id);
            SaveSlot c = Slots.CreateEmpty(l, Ver, "Перед кошмаром...", false);
            Check(c.Id == "2026-12-11 05-16 Перед кошмаром___" && c.Name == "Перед кошмаром...", "точки в конце — «_»: " + c.Id);
            SaveSlot d = Slots.CreateEmpty(l, Ver, "Кровавая луна* 2_3|", false);
            Check(d.Id == "2026-12-11 05-16 Кровавая луна_ 2_3_ (2)", "такая папка уже есть — « (2)»: " + d.Id);
            Check(Slots.List(l, Ver).Count == 4 && Slots.CurrentId(l, Ver) == a.Id, "все в списке, выбран первый");

            // rename: the folder follows (the date in the name is the creation date), the selection follows it
            at = at.AddHours(1);
            SaveSlot a2 = Slots.Rename(l, Ver, a.Id, "Новое: имя.");
            Check(a2.Id == "2026-12-11 05-16 Новое_ имя_" && a2.Name == "Новое: имя." && !Directory.Exists(a.Dir), "переименование переносит папку: " + a2.Id);
            Check(Slots.CurrentId(l, Ver) == a2.Id && !File.ReadAllText(l.VersionIniPath(Ver)).Contains("previous"), "выбор за ней, в version.ini только current");
            SaveSlot a3 = Slots.Rename(l, Ver, a2.Id, "НОВОЕ: ИМЯ.");
            Check(a3.Id == a2.Id && a3.Name == "НОВОЕ: ИМЯ.", "отличие только в регистре — папка остаётся, имя новое");
            SaveSlot c2 = Slots.Rename(l, Ver, c.Id, "Перед кошмаром???");
            Check(c2.Id == c.Id && c2.Name == "Перед кошмаром???", "новое имя даёт ту же папку — она не двигается: " + c2.Id);

            // crash midway through renaming the selected save: the selection is kept, the save is listed once
            File.WriteAllText(Path.Combine(a3.GameDir, "SaveFile.txt"), "метка");
            string cur = a3.Id;
            foreach (string point in new[] { "ren-ini", "ren-current", "ren-moved" })
            {
                string p0 = point;
                bool hit = false;
                Slots.Step = delegate (string p) { if (p == p0) { hit = true; throw new Crash(p); } };
                try { Slots.Rename(l, Ver, cur, "Обрыв " + point); }
                catch (Crash) { }
                finally { Slots.Step = null; }
                Check(hit, point + ": обрыв случился");
                SaveSlot now = Slots.Current(l, Ver);
                Check(now != null && GameFile(now) == "метка" && Slots.List(l, Ver).Count == 4, point + ": выбран тот же сейв, в списке 4");
                Info(point.PadRight(12) + "→ выбран «" + now.Name + "», папка «" + now.Id + "»");
                cur = now.Id;
            }
            SaveSlot fin = Slots.Rename(l, Ver, cur, "После обрывов");
            Check(Slots.CurrentId(l, Ver) == fin.Id && fin.Id == "2026-12-11 05-16 После обрывов" && !File.ReadAllText(l.VersionIniPath(Ver)).Contains("previous"),
                  "следующее переименование доводит всё: " + fin.Id);
            List<string> ids = new List<string>();
            foreach (SaveSlot x in Slots.List(l, Ver)) ids.Add(x.Id);
            Info("папки: " + string.Join(" | ", ids.ToArray()));
        }
        finally { Slots.Clock = delegate { return DateTime.Now; }; }
    }

    static void TestRecycle()
    {
        SaveLayout l = NewLayout("recycle");
        SaveSlot a = Slots.CreateEmpty(l, Ver, null, true);
        SaveSlot b = Slots.CreateFromMain(l, Ver, "В корзину", false);
        string snapB = SnapSlot(b.Dir);
        Slots.Delete(l, Ver, b.Id);
        Check(Slots.Find(l, Ver, b.Id) == null && !Directory.Exists(b.Dir), "сейв ушёл из списка");
        Check(lastRecycled != null && SnapSlot(lastRecycled) == snapB && File.Exists(Path.Combine(lastRecycled, "slot.ini")), "в корзине папка сейва целиком");

        Directory.Move(lastRecycled, b.Dir);   // "Restore" from the Recycle Bin
        SaveSlot back = Slots.Find(l, Ver, b.Id);
        Check(back != null && back.Name == "В корзину" && SnapSlot(back.Dir) == snapB, "возвращённый из корзины снова в списке");

        // a link inside the folder: refused before the Recycle Bin, nothing deleted, the link target intact
        string outside = Path.Combine(work, "recycle-outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "important.txt"), "не трогать");
        string link = Path.Combine(back.GameDir, "link");
        Native.CreateJunction(link, outside);
        try
        {
            string before = lastRecycled;
            bool no = false;
            try { Slots.Delete(l, Ver, b.Id); }
            catch (IOException) { no = true; }
            Check(no && Directory.Exists(b.Dir) && lastRecycled == before && File.Exists(Path.Combine(outside, "important.txt")),
                  "ссылка внутри — отказ, в корзину ничего не ушло");
        }
        finally { Native.DeleteJunction(link); }

        // no Recycle Bin (turned off, or none on the drive): permanent deletion with checks
        recycleWorks = false;
        try
        {
            Check(Slots.Delete(l, Ver, b.Id) == "В корзину" && !Directory.Exists(b.Dir), "без корзины — удалён навсегда");
            Check(Slots.Find(l, Ver, a.Id) != null && File.Exists(Path.Combine(outside, "important.txt")), "остальное на месте");
        }
        finally { recycleWorks = true; }

        // the real Recycle Bin (SHFileOperationW) is not called in tests: the struct layout is checked instead
        Type t64 = typeof(Native).GetNestedType("FileOp64", BindingFlags.NonPublic);
        Check(t64 != null, "структура SHFILEOPSTRUCTW есть");
        if (IntPtr.Size == 8)
        {
            Check(Marshal.SizeOf(t64) == 56 && (int)Marshal.OffsetOf(t64, "fFlags") == 32 && (int)Marshal.OffsetOf(t64, "fAnyOperationsAborted") == 36 &&
                  (int)Marshal.OffsetOf(t64, "lpszProgressTitle") == 48, "SHFILEOPSTRUCTW x64: 56 байт, fFlags +32, fAnyOperationsAborted +36");
            Info("SHFILEOPSTRUCTW x64: " + Marshal.SizeOf(t64) + " байт, как в shellapi.h");
        }
    }

    // ------------------------------------------------------------------ migration from the old layout

    static void LegacyDir(SaveLayout l, string v, string marker)
    {
        string d = l.VersionDir(v);
        Directory.CreateDirectory(Path.Combine(d, "Sub"));
        File.WriteAllText(Path.Combine(d, "SaveFile.txt"), "старая схема " + marker);
        File.WriteAllBytes(Path.Combine(d, "Sub\\data.bin"), new byte[] { 1, 2, 3, (byte)marker.Length });
        File.WriteAllText(Path.Combine(d, "Player.log"), "лог игры");
        // "played" after migration comes from the latest file of the old folder
        File.SetLastWriteTime(Path.Combine(d, "Sub\\data.bin"), new DateTime(2026, 12, 10, 20, 0, 0));
        File.SetLastWriteTime(Path.Combine(d, "Player.log"), new DateTime(2026, 12, 10, 21, 0, 0));
        File.SetLastWriteTime(Path.Combine(d, "SaveFile.txt"), new DateTime(2026, 12, 10, 21, 30, 0));
    }

    static void LegacyKey(SaveLayout l, string v, string marker)
    {
        using (RegistryKey k = l.RegHive.CreateSubKey(l.RegParent + "\\" + l.RegVersion(v)))
        {
            k.SetValue("OldVersionSetting", marker, RegistryValueKind.String);
            Native.RegSetRaw(k, "Sensitivity_h3209365410", 4, BitConverter.GetBytes(0.5d));
            k.SetValue("unity.player_session_count_h922449978", Encoding.ASCII.GetBytes("3\0"), RegistryValueKind.Binary);
            using (RegistryKey s = k.CreateSubKey("Sub")) s.SetValue("x", 2, RegistryValueKind.DWord);
            k.Flush();
        }
    }

    /// <summary>Set-aside "конфликт" items: a folder and two kinds of keys. Migration leaves them alone.</summary>
    static string Conflicts(SaveLayout l, bool create)
    {
        string dir = Path.Combine(l.SavesDir, "0.8.1.7 [конфликт 2026-12-10 10-00-00]");
        string k1 = l.RegName + " [PhasmoLauncher конфликт 2026-12-10 10-00-00]", k2 = l.RegVersion("0.8.1.7") + " [конфликт 2026-12-10 10-00-00]";
        if (create)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "SaveFile.txt"), "отложенный");
            foreach (string k in new[] { k1, k2 })
                using (RegistryKey key = l.RegHive.CreateSubKey(l.RegParent + "\\" + k)) key.SetValue("x", "отложенный");
        }
        return Snap(dir, false) + "\n" + SnapRegFull(l, k1) + "\n" + SnapRegFull(l, k2);
    }

    /// <summary>Result of migrating a version: one selected "Сейв 1" with the old files and settings, no old-layout key.</summary>
    static void AssertMigrated(SaveLayout l, string v, string dirSnap, RegData key, string ctx)
    {
        List<SaveSlot> all = Slots.List(l, v);
        Check(all.Count == 1 && all[0].Name == "Сейв 1" && all[0].From == "migrated", ctx + ": у " + v + " один «Сейв 1»");
        SaveSlot s = all[0];
        Check(Regex.IsMatch(s.Id, @"^\d{4}-\d\d-\d\d \d\d-\d\d Сейв 1$"), ctx + ": " + v + ": папка «дата время Сейв 1»: " + s.Id);
        Check(Slots.CurrentId(l, v) == s.Id && File.Exists(l.VersionIniPath(v)), ctx + ": " + v + ": он выбран");
        Check(Snap(s.GameDir, false) == (dirSnap ?? ""), ctx + ": " + v + ": файлы game\\ совпадают со старыми по хешам");
        if (key != null) Check(s.HasSettings && RegFile.Same(RegFile.Load(s.RegPath), key), ctx + ": " + v + ": registry.txt = значения старого ключа");
        else Check(!s.HasSettings, ctx + ": " + v + ": ключа не было — registry.txt нет");
        if (dirSnap != null) Check(s.Played == "2026-12-10 21:30", ctx + ": " + v + ": «играли» — по времени старых файлов (" + s.Played + ")");
        Check(!KeyExists(l, l.RegVersion(v)), ctx + ": " + v + ": ключ старой схемы удалён");
        Check(!Directory.Exists(Path.Combine(l.SavesDir, ".old-" + v)) && !Directory.Exists(Path.Combine(l.SavesDir, ".new-" + v)), ctx + ": " + v + ": временных папок нет");
    }

    static void CheckMigrationZip(SaveLayout l, Dictionary<string, string> dirs, Dictionary<string, RegData> keys, string ctx)
    {
        string[] zips = Directory.GetFiles(l.MigrationBackupsDir, "*.zip");
        Check(zips.Length == 1 && Directory.GetFiles(l.MigrationBackupsDir, "*.tmp").Length == 0, ctx + ": один zip в «переход», без .tmp");
        using (ZipArchive za = ZipFile.OpenRead(zips[0]))
        {
            foreach (string v in dirs.Keys)
                Check(za.GetEntry("saves/" + v + "/SaveFile.txt") != null && za.GetEntry("saves/" + v + "/Sub/data.bin") != null, ctx + ": в zip файлы " + v);
            foreach (ZipArchiveEntry e in za.Entries) Check(!FileUtil.IsPlayerLog(e.Name), ctx + ": в zip нет Player*.log");
            foreach (KeyValuePair<string, RegData> k in keys)
            {
                ZipArchiveEntry reg = za.GetEntry(k.Key + ".reg"), raw = za.GetEntry(k.Key + "." + RegFile.FileName);
                Check(reg != null && raw != null, ctx + ": в zip .reg и сырые байты ключа " + k.Key);
                using (StreamReader sr = new StreamReader(reg.Open(), Encoding.Unicode))
                    Check(sr.ReadToEnd().StartsWith("Windows Registry Editor Version 5.00"), ctx + ": " + k.Key + ".reg — формат regedit");
                using (StreamReader sr = new StreamReader(raw.Open(), new UTF8Encoding(false)))
                    Check(RegFile.Same(RegFile.Parse(sr.ReadToEnd()), k.Value), ctx + ": сырые байты ключа " + k.Key + " в zip совпадают");
            }
            if (ctx == "две версии") Info("zip перехода: " + za.Entries.Count + " файлов, " + Fmt.Size(new FileInfo(zips[0]).Length));
        }
    }

    static void TestMigration()
    {
        string[] versions = { "0.8.1.7", "0.9.6.1", "2020-09" };
        string[] cases = { "папка и ключ", "только папка", "только ключ", "ничего", "две версии" };
        for (int ci = 0; ci < cases.Length; ci++)
        {
            string c = cases[ci];
            SaveLayout l = NewLayout("mig" + ci);
            string orig = Snap(l.LiveDir, false), origReg = SnapReg(l, l.RegName);
            if (c == "папка и ключ" || c == "две версии") { LegacyDir(l, "0.8.1.7", "a"); LegacyKey(l, "0.8.1.7", "a"); }
            if (c == "только папка") LegacyDir(l, "0.9.6.1", "b");
            if (c == "только ключ") LegacyKey(l, "2020-09", "c");
            if (c == "две версии") { LegacyDir(l, "2020-09", "d"); LegacyKey(l, "2020-09", "d"); }
            string conflicts = Conflicts(l, true);
            Dictionary<string, string> dirs = new Dictionary<string, string>();
            Dictionary<string, RegData> keys = new Dictionary<string, RegData>();
            foreach (string v in versions)
            {
                if (Directory.Exists(l.VersionDir(v))) dirs[v] = Snap(l.VersionDir(v), false);
                RegData k = ReadKey(l, l.RegVersion(v));
                if (k != null) keys[v] = k;
            }
            string r = Migration.Run(l);
            Info(c + ": " + (r ?? "нечего переносить"));
            if (c == "ничего") Check(r == null && !Directory.Exists(l.MigrationBackupsDir), "ничего: ни перехода, ни бэкапа");
            else
            {
                Check(r != null, c + ": переход был");
                foreach (string v in versions)
                    if (dirs.ContainsKey(v) || keys.ContainsKey(v))
                        AssertMigrated(l, v, dirs.ContainsKey(v) ? dirs[v] : null, keys.ContainsKey(v) ? keys[v] : null, c);
                CheckMigrationZip(l, dirs, keys, c);
            }
            Check(Migration.Run(l) == null && Migration.Pending(l).Count == 0, c + ": второй запуск ничего не делает");
            Check(Conflicts(l, false) == conflicts, c + ": папки и ключи «конфликт» не тронуты");
            Check(Snap(l.LiveDir, false) == orig && SnapReg(l, l.RegName) == origReg && !File.Exists(l.MigratePath), c + ": основной сейв не тронут, migrate.ini нет");
        }

        // crash at every stage: the next start reaches the same result; the key is deleted only after the compare
        foreach (string point in new[] { "mig-zip", "mig-old", "mig-new", "mig-game", "mig-final", "mig-verified" })
        {
            SaveLayout l = NewLayout("migcrash-" + point);
            LegacyDir(l, "0.8.1.7", "a");
            LegacyKey(l, "0.8.1.7", "a");
            LegacyKey(l, "2020-09", "c");
            string dirA = Snap(l.VersionDir("0.8.1.7"), false);
            RegData keyA = ReadKey(l, l.RegVersion("0.8.1.7")), keyC = ReadKey(l, l.RegVersion("2020-09"));
            string p0 = point;
            bool hit = false;
            Migration.Step = delegate (string p) { if (p == p0) { hit = true; throw new Crash(p); } };
            try { Migration.Run(l); }
            catch (Crash) { }
            finally { Migration.Step = null; }
            Check(hit, point + ": обрыв случился");
            Check(KeyExists(l, l.RegVersion("0.8.1.7")), point + ": до удаления после сверки ключ на месте");
            string state = (Directory.Exists(l.VersionDir("0.8.1.7")) ? (Slots.IsNewFormat(l.VersionDir("0.8.1.7")) ? "папка уже новая" : "папка старая") : "папки нет") +
                           (Directory.Exists(Path.Combine(l.SavesDir, ".old-0.8.1.7")) ? ", .old есть" : "") +
                           (Directory.Exists(Path.Combine(l.SavesDir, ".new-0.8.1.7")) ? ", .new есть" : "");
            string r = Migration.Run(l);
            Info(point.PadRight(13) + " (" + state + ") → " + (r ?? "ничего"));
            AssertMigrated(l, "0.8.1.7", dirA, keyA, point);
            AssertMigrated(l, "2020-09", null, keyC, point);
            Check(Migration.Run(l) == null && !File.Exists(l.MigratePath), point + ": третий запуск ничего не делает, migrate.ini нет");
        }

        // the key changed between copy and compare: the key stays, and the result says so
        SaveLayout lm = NewLayout("migdiff");
        LegacyKey(lm, "0.8.1.7", "a");
        Migration.Step = delegate (string p) { if (p == "mig-final") throw new Crash(p); };
        try { Migration.Run(lm); }
        catch (Crash) { }
        finally { Migration.Step = null; }
        using (RegistryKey k = lm.RegHive.OpenSubKey(lm.RegParent + "\\" + lm.RegVersion("0.8.1.7"), true)) k.SetValue("изменилось", 1);
        string rm = Migration.Run(lm);
        Check(KeyExists(lm, lm.RegVersion("0.8.1.7")) && rm != null && rm.Contains("не совпали"), "не совпало при сверке — ключ оставлен: " + rm);
        Check(Migration.Run(lm) == null, "и больше его не трогают");

        // the swap is not cleaned up yet, so the migration waits
        SaveLayout lj = NewLayout("migjournal");
        LegacyDir(lj, "0.8.1.7", "a");
        Journal.Write(lj, "0.8.1.7", "", "playing");
        Check(Migration.Run(lj) == null && !Slots.IsNewFormat(lj.VersionDir("0.8.1.7")), "пока есть журнал сеанса, перехода нет");
        File.Delete(lj.JournalPath);
    }

    static void TestBackups()
    {
        SaveLayout l = NewLayout("backups");
        l.BackupsKeep = 3;
        SaveSlot slot = Slots.CreateEmpty(l, Ver, null, true);
        SaveSwap s = new SaveSwap(l);
        s.SwapIn(Ver, slot.Id); s.Recover();
        Check(Zips(l).Length == 1, "первый запуск — бэкап");
        s.SwapIn(Ver, slot.Id); s.Recover();
        Check(Zips(l).Length == 1, "сейв не менялся — бэкапа нет");

        string zip = Zips(l)[0];
        using (ZipArchive za = ZipFile.OpenRead(zip))
        {
            bool save = false, reg = false, log = false;
            foreach (ZipArchiveEntry e in za.Entries)
            {
                if (e.FullName == "Phasmophobia/SaveFile.txt") save = true;
                if (e.FullName == "settings.reg") reg = true;
                if (FileUtil.IsPlayerLog(e.Name)) log = true;
            }
            Check(save, "в zip есть SaveFile.txt");
            Check(reg, "в zip есть settings.reg");
            Check(!log, "в zip нет Player*.log");
            ZipArchiveEntry r = za.GetEntry("settings.reg");
            using (StreamReader sr = new StreamReader(r.Open(), Encoding.Unicode))
            {
                string text = sr.ReadToEnd();
                Check(text.StartsWith("Windows Registry Editor Version 5.00"), "settings.reg — формат regedit");
                Check(text.Contains("\"Screenmanager Resolution Width_h182942802\"=dword:00000780"), "DWORD в .reg");
                Check(text.Contains("=hex:35,37,00"), "BINARY в .reg");
                Check(text.Contains("\"Sensitivity_h3209365410\"=hex(4):00,00,00,00,00,00,e8,3f"), "8-байтовый REG_DWORD Unity в .reg как у regedit");
                Check(text.Contains("\"Name \\\"кавычки\\\" \\\\ слэш\"=\"строка\""), "экранирование имён");
            }
            Info(Path.GetFileName(zip) + ": " + za.Entries.Count + " файлов, " + Fmt.Size(new FileInfo(zip).Length));
        }

        for (int i = 0; i < 4; i++)
        {
            File.AppendAllText(Path.Combine(l.LiveDir, "SaveFile.txt"), " изменение " + i);
            s.SwapIn(Ver, slot.Id); s.Recover();
        }
        Check(Zips(l).Length == 3, "хранится не больше BackupsKeep (3)");
        Check(!File.Exists(Path.Combine(l.LiveDir, "PhasmoLauncher.txt")), "в папку сейва игры ничего не положено");
    }

    static string[] Zips(SaveLayout l)
    {
        return Directory.Exists(l.BackupsDir) ? Directory.GetFiles(l.BackupsDir, "*.zip") : new string[0];
    }

    // ------------------------------------------------------------------ junction and download

    static void TestJunction()
    {
        string root = Path.Combine(work, "junction");
        if (Directory.Exists(root)) Directory.Delete(root, true);
        string target = Path.Combine(root, "target");
        Directory.CreateDirectory(Path.Combine(target, "sub"));
        File.WriteAllText(Path.Combine(target, "a.txt"), "a");
        File.WriteAllText(Path.Combine(target, "sub\\b.txt"), "b");
        string link = Path.Combine(root, "Steam\\steamapps\\content\\app_739630");
        Directory.CreateDirectory(Path.GetDirectoryName(link));

        Native.CreateJunction(link, target);
        Check(Native.IsReparsePoint(link), "ссылка создана");
        Check(FileUtil.SamePath(Native.JunctionTarget(link), target), "ссылка ведёт в цель: " + Native.JunctionTarget(link));
        File.WriteAllText(Path.Combine(link, "через-ссылку.txt"), "c");
        Check(File.Exists(Path.Combine(target, "через-ссылку.txt")), "запись через ссылку попала в цель");

        Native.DeleteJunction(link);
        Check(!Directory.Exists(link), "ссылка удалена");
        Check(File.ReadAllText(Path.Combine(target, "a.txt")) == "a" && File.ReadAllText(Path.Combine(target, "sub\\b.txt")) == "b"
              && File.Exists(Path.Combine(target, "через-ссылку.txt")), "все файлы цели на месте");

        bool refused = false;
        try { Native.DeleteJunction(target); }
        catch (IOException) { refused = true; }
        Check(refused && File.Exists(Path.Combine(target, "a.txt")), "обычную папку DeleteJunction не трогает");
        Check(!Native.RemoveEmptyDirectory(target) && Directory.Exists(target), "непустую папку RemoveEmptyDirectory не удаляет");

        bool exists = false;
        Directory.CreateDirectory(link);
        try { Native.CreateJunction(link, target); }
        catch (IOException) { exists = true; }
        Check(exists, "поверх существующей папки ссылка не создаётся");
    }

    static string FakeSteam(string name, out string root)
    {
        string baseDir = Path.Combine(work, name);
        if (Directory.Exists(baseDir))
        {
            string c = Path.Combine(baseDir, "Steam\\steamapps\\content\\app_739630");
            if (Native.IsReparsePoint(c)) Native.DeleteJunction(c);
            Directory.Delete(baseDir, true);
        }
        string steam = Path.Combine(baseDir, "Steam");
        Directory.CreateDirectory(Path.Combine(steam, "steamapps\\content\\app_739630"));   // empty, as on a fresh PC
        Directory.CreateDirectory(Path.Combine(steam, "logs"));
        File.WriteAllText(Path.Combine(steam, Downloader.ConsoleLog),
            "[2026-12-11 01:21:50] Downloading depot 228988 (5 files, 21 MB) ... \n" +
            "[2026-12-11 01:22:18] Depot download complete : \"C:\\x\\depot_739631\" (manifest 4519709448788802870) \n");
        File.WriteAllText(Path.Combine(steam, Downloader.ContentLog),
            "[2026-12-11 01:21:50] AppID 739630 update started : download 0/1, store 0/0, reuse 0/0, delta 0/0, stage 0/999 \n");
        root = Path.Combine(baseDir, "E\\PhasmoLauncher");
        return steam;
    }

    static void Append(string file, string line)
    {
        File.AppendAllText(file, "[2026-12-11 21:40:00] " + line + " \n");
    }

    static void TestDownloadFlow()
    {
        string root;
        string steam = FakeSteam("download", out root);
        GameVersion v = Catalog.Find(Ver);
        DownloadJob job;
        string msg;
        Downloader.Check c = Downloader.Prepare(steam, v, root, true, out job, out msg);
        Check(c == Downloader.Check.Ok, "подготовка: " + c + " " + msg);
        string startIni = Path.Combine(work, "download\\download-start.ini");
        job.Save(startIni);   // as the window does: right after preparing, with log offsets at the start of the download
        string content = job.ContentDir;
        Check(Native.IsReparsePoint(content) && FileUtil.SamePath(Native.JunctionTarget(content), job.DownloadDir), "content\\app_739630 → _download на выбранном диске");
        Check(File.Exists(Path.Combine(root, "library.ini")), "метка library.ini");

        Downloader.Poll(job, false);
        Check(job.State == DownloadState.Waiting, "старые строки лога не считаются (" + job.State + ")");

        // "Steam" writes through the link
        string depotViaLink = Path.Combine(content, "depot_739631");
        Directory.CreateDirectory(Path.Combine(depotViaLink, "Phasmophobia_Data"));
        File.WriteAllBytes(Path.Combine(depotViaLink, "Phasmophobia.exe"), new byte[5000]);
        File.WriteAllBytes(Path.Combine(depotViaLink, "Phasmophobia_Data\\data.unity3d"), new byte[7345]);
        File.WriteAllText(Path.Combine(content, "state_739630_739631.patch"), "x");
        Append(Path.Combine(steam, Downloader.ContentLog), "AppID 739630 update started : download 0/9000, store 0/0, reuse 0/0, delta 0/0, stage 0/12345");
        Append(Path.Combine(steam, Downloader.ConsoleLog), "Downloading depot 739631 (2 files, 0 MB) ...");
        Downloader.Poll(job, false);
        Check(job.State == DownloadState.Running, "загрузка идёт");
        Check(job.Total == 12345, "общий размер из content_log: " + job.Total);
        Check(job.OnDisk == 12345, "размер папки: " + job.OnDisk);
        Check(job.StateFileSeen, "state_*.patch замечен");
        Check(File.Exists(Path.Combine(job.DownloadDir, "depot_739631\\Phasmophobia.exe")), "файлы легли на выбранный диск");
        Check(!Directory.Exists(Path.Combine(steam, "steamapps\\content\\depot_739631")), "на диске Steam файлов нет");
        Info("прогресс: " + Fmt.Size(job.OnDisk) + " из " + Fmt.Size(job.Total) + " " + Downloader.Percent(job));

        // window closed mid-download and reopened: percentages are picked up from download.ini
        DownloadJob reopened = DownloadJob.Load(startIni);
        Downloader.Poll(reopened, false);
        Check(reopened.State == DownloadState.Running && reopened.Total == 12345 && Downloader.Percent(reopened).Length > 0,
              "после нового открытия окна: " + reopened.State + ", " + Downloader.Percent(reopened));

        // window closed and reopened: the download continues from download.ini
        string ini = Path.Combine(work, "download\\download.ini");
        job.Save(ini);
        DownloadJob again = DownloadJob.Load(ini);
        Check(again != null && again.Junction && again.Manifest == v.Manifest, "download.ini читается");

        File.Delete(Path.Combine(content, "state_739630_739631.patch"));
        Append(Path.Combine(steam, Downloader.ConsoleLog), "Depot download complete : \"" + content + "\\depot_739631\" (manifest " + v.Manifest + ")");
        Downloader.Poll(again, false);
        Check(again.State == DownloadState.Completed, "строка «Depot download complete» увидена: " + again.State);
        string dst = Downloader.Complete(again, TimeSpan.FromSeconds(2));
        Check(FileUtil.SamePath(dst, Path.Combine(root, "builds\\" + Ver)), "сборка в builds\\" + Ver);
        Check(File.Exists(Path.Combine(dst, "Phasmophobia.exe")), "exe на месте");
        Check(File.ReadAllText(Path.Combine(dst, "steam_appid.txt")) == "739630", "steam_appid.txt");
        Check(Ini.Load(Path.Combine(dst, "build.ini")).Get("build", "manifest") == v.Manifest, "build.ini");
        Check(!Directory.Exists(content), "junction убран");
        List<BuildInfo> found = Builds.Scan(new string[] { root });
        Check(found.Count == 1 && found[0].Version == Ver && found[0].Size == 12345, "сборка находится поиском, размер из build.ini");
    }

    static void TestDownloadEdgeCases()
    {
        string root;
        string steam = FakeSteam("download2", out root);
        GameVersion v = Catalog.Find("0.8.1.7");
        DownloadJob job;
        string msg;
        Check(Downloader.Prepare(steam, v, root, true, out job, out msg) == Downloader.Check.Ok, "подготовка");
        Append(Path.Combine(steam, Downloader.ConsoleLog), "Depot download failed : manifest request code 0 — Access Denied");
        Downloader.Poll(job, false);
        Check(job.State == DownloadState.Denied, "отказ Steam распознан: " + job.Message);
        Downloader.RemoveJunction(job);
        Check(!Directory.Exists(job.ContentDir), "junction убран после отказа");

        // partial download from last time
        Directory.CreateDirectory(Path.Combine(root, "_download\\depot_739631"));
        File.WriteAllText(Path.Combine(root, "_download\\depot_739631\\partial.bin"), "x");
        Check(Downloader.Prepare(steam, v, root, true, out job, out msg) == Downloader.Check.Leftover, "остатки прошлой загрузки замечены");
        Check(!Native.IsReparsePoint(Path.Combine(steam, "steamapps\\content\\app_739630")), "ссылка при этом не создана");

        // foreign files in content\app_739630
        string content = Path.Combine(steam, "steamapps\\content\\app_739630");
        Directory.CreateDirectory(content);
        File.WriteAllText(Path.Combine(content, "чужое.txt"), "x");
        Check(Downloader.Prepare(steam, v, root, true, out job, out msg) == Downloader.Check.Busy, "занятая папка Steam не трогается");
        Check(File.Exists(Path.Combine(content, "чужое.txt")), "чужой файл на месте");

        // an old junction from an interrupted download is removed, its target intact
        File.Delete(Path.Combine(content, "чужое.txt"));
        Directory.Delete(Path.Combine(root, "_download\\depot_739631"), true);
        Native.RemoveEmptyDirectory(content);
        string old = Path.Combine(work, "download2\\old-target");
        Directory.CreateDirectory(old);
        File.WriteAllText(Path.Combine(old, "keep.txt"), "keep");
        Native.CreateJunction(content, old);
        Check(Downloader.Prepare(steam, v, root, false, out job, out msg) == Downloader.Check.Ok, "загрузка на диск Steam");
        Check(!Native.IsReparsePoint(content) && File.Exists(Path.Combine(old, "keep.txt")), "старая ссылка убрана, её цель цела");
        Check(FileUtil.SamePath(job.DepotDir, Path.Combine(content, "depot_739631")), "без junction Steam качает в свою папку");
    }

    // ------------------------------------------------------------------ end-to-end session (stub instead of the game)

    static string StubDir(string name) { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name); }

    /// <summary>Test folder for the real PhasmoLauncher.exe: its SaveLayout.Real() points here via the environment variable.</summary>
    static SaveLayout SessionRoot(string name)
    {
        EnsureSource();
        string root = Path.Combine(work, name);
        if (Directory.Exists(root)) Directory.Delete(root, true);
        SaveLayout l = new SaveLayout();
        l.LiveDir = Path.Combine(root, "L");
        l.DataDir = Path.Combine(root, "D");
        l.RegHive = Registry.CurrentUser;
        l.RegParent = TestRegRoot + "\\session\\Kinetic Games";   // as in SaveLayout.Real() with PHASMOLAUNCHER_TEST_ROOT
        l.RegName = "Phasmophobia";
        l.LockName = "PhasmoLauncherTest.Session";                  // as Session.MutexName with PHASMOLAUNCHER_TEST_ROOT
        l.GameCheck = delegate { return gameRunning; };
        Guard(l);
        CopyAll(sourceCopy, l.LiveDir, false);
        Directory.CreateDirectory(l.DataDir);   // settings byte for byte, as in NewLayout
        File.WriteAllText(Path.Combine(l.DataDir, "settings.ini"), "[settings]\r\nsettingsFromMain=0\r\n");
        Registry.CurrentUser.DeleteSubKeyTree(TestRegRoot + "\\session", false);
        FillTestKey(l);
        ClearReports();
        return l;
    }

    static void ClearReports()
    {
        foreach (string s in new[] { "stub-old", "stub-cur" })
            foreach (string f in new[] { "report.txt", "steam_appid.txt" })
                if (File.Exists(Path.Combine(StubDir(s), f))) File.Delete(Path.Combine(StubDir(s), f));
    }

    static System.Diagnostics.Process StartLauncher(SaveLayout l, params string[] args)
    {
        string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PhasmoLauncher.exe");
        System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo(exe, Fmt.JoinArgs(args, 0));
        psi.UseShellExecute = false;
        psi.EnvironmentVariables[SaveLayout.TestRootVariable] = Path.GetDirectoryName(l.LiveDir);
        psi.EnvironmentVariables[SteamEnv.TestCloudVariable] = "0";   // cloud "off" regardless of the real setting
        return System.Diagnostics.Process.Start(psi);
    }

    static int RunLauncher(SaveLayout l, params string[] args)
    {
        using (System.Diagnostics.Process p = StartLauncher(l, args))
        {
            if (!p.WaitForExit(90000)) { p.Kill(); throw new Exception("PhasmoLauncher.exe не завершился за 90 с"); }
            return p.ExitCode;
        }
    }

    static Dictionary<string, string> Report(string stub)
    {
        string f = Path.Combine(StubDir(stub), "report.txt");
        if (!File.Exists(f)) return null;
        Dictionary<string, string> r = new Dictionary<string, string>();
        foreach (string line in File.ReadAllLines(f))
        {
            int eq = line.IndexOf('=');
            if (eq > 0) r[line.Substring(0, eq)] = line.Substring(eq + 1);
        }
        return r;
    }

    static string LogOf(SaveLayout l)
    {
        string f = Path.Combine(l.DataDir, "log.txt");
        return File.Exists(f) ? File.ReadAllText(f) : "(лога нет)";
    }

    static bool SkipWithoutSteam()
    {
        if (!SteamEnv.SteamReady()) { Info("Steam не запущен — пропуск (сеанс открыл бы Steam сам)"); return true; }
        return false;
    }

    static void TestSessionEndToEnd()
    {
        if (SkipWithoutSteam()) return;
        SaveLayout l = SessionRoot("e1");
        string orig = Snap(l.LiveDir, false), origReg = SnapReg(l, l.RegName);
        // old-layout save: the session migrates it first
        LegacyDir(l, "0.9.6.1", "e2e");
        LegacyKey(l, "0.9.6.1", "e2e");
        string legacyDir = Snap(l.VersionDir("0.9.6.1"), false);
        RegData legacyKey = ReadKey(l, l.RegVersion("0.9.6.1"));
        RegData mainReg = ReadKey(l, l.RegName);

        // the version has no saves and the window asked for a copy of the main one, so "Сейв 1" is a copy
        int code = RunLauncher(l, "--session", Ver, "--build", StubDir("stub-old"), "--save", "copy");
        string log = LogOf(l);
        Check(code == 0, "код выхода " + code + "\n" + log);
        Dictionary<string, string> rep = Report("stub-old");
        Check(rep != null, "«игра» запускалась");
        Check(rep["parked"] == "True" && rep["journal"] == "True", "во время игры основной сейв в parked, журнал записан");
        Check(rep["liveSave"] == "True", "игра видела копию основного сейва");
        Check(rep["appid"] == "True", "рядом с exe был steam_appid.txt");
        Check(FileUtil.SamePath(rep["cwd"], StubDir("stub-old")), "рабочая папка — папка сборки");
        AssertRestored(l, orig, origReg, "после сеанса");
        List<SaveSlot> slots = Slots.List(l, Ver);
        Check(slots.Count == 1 && slots[0].Name == "Сейв 1" && slots[0].From == "main", "появился «Сейв 1» — копия основного");
        SaveSlot first = slots[0];
        Check(GameFile(first) == "сейв из заглушки stub-old" && !string.IsNullOrEmpty(first.Played), "прогресс записан в «Сейв 1», отмечено «играли»");
        Check(RegFile.Same(RegFile.Load(first.RegPath), mainReg), "настройки «Сейв 1» — копия основных (заглушка их не меняет)");
        AssertMigrated(l, "0.9.6.1", legacyDir, legacyKey, "сеанс");
        Check(Zips(l).Length == 1 && Directory.GetFiles(l.MigrationBackupsDir, "*.zip").Length == 1, "бэкап перед игрой и zip перехода");
        foreach (string line in log.Split('\n')) if (line.Trim().Length > 0) Info("лог: " + line.Trim());

        // --slot: another save of this version (empty); the selection doesn't change
        SaveSlot second = Slots.CreateEmpty(l, Ver, "Второй", false);
        ClearReports();
        code = RunLauncher(l, "--session", Ver, "--build", StubDir("stub-old"), "--slot", second.Id);
        rep = Report("stub-old");
        Check(code == 0 && rep != null && rep["liveSave"] == "False", "--slot: игра получила пустой «Второй»\n" + LogOf(l));
        AssertRestored(l, orig, origReg, "после сеанса на «Второй»");
        Check(GameFile(Slot(l, Ver, second.Id)) == "сейв из заглушки stub-old" && !Slot(l, Ver, second.Id).HasSettings, "прогресс во «Втором», настроек игра не создавала");
        Check(Slots.CurrentId(l, Ver) == first.Id, "выбранным остался «Сейв 1»");

        // without --slot: the selected one
        File.WriteAllText(Path.Combine(first.GameDir, "SaveFile.txt"), "метка выбранного");
        ClearReports();
        code = RunLauncher(l, "--session", Ver, "--build", StubDir("stub-old"));
        rep = Report("stub-old");
        Check(code == 0 && rep != null && rep["liveSave"] == "True", "без --slot игра получила выбранный «Сейв 1»");
        Check(GameFile(Slot(l, Ver, first.Id)) == "сейв из заглушки stub-old", "и прогресс записан в него");

        // nonexistent --slot: code 12, the game didn't start, nothing touched
        string saves = Snap(l.SavesDir, false);
        ClearReports();
        code = RunLauncher(l, "--session", Ver, "--build", StubDir("stub-old"), "--slot", "19990101-000000");
        Check(code == 12 && Report("stub-old") == null, "нет такого сейва: код 12, игра не запускалась (код " + code + ")");
        AssertRestored(l, orig, origReg, "после отказа");
        Check(Snap(l.SavesDir, false) == saves, "сейвы версии не тронуты");
        Check(LogOf(l).Contains("19990101-000000"), "причина в логе");

        // cloud restore checkbox: Steam is not touched in tests, the decision goes to cloud-back.ini
        code = RunLauncher(l, "--session", Ver, "--build", StubDir("stub-old"), "--cloud-back");
        Check(code == 0, "с --cloud-back: код выхода " + code + "\n" + LogOf(l));
        CloudBackStatus cb = CloudBack.Read(l.DataDir);
        Check(cb != null && cb.State == "test" && cb.Version == Ver, "после чистого возврата облако пора включать: " + (cb == null ? "нет cloud-back.ini" : cb.State + " " + cb.Text));
        Check(LogOf(l).Contains("Steam не трогаю"), "Steam в проверке не трогался");
        AssertRestored(l, orig, origReg, "после сеанса с галочкой");

        // a download is running: the cloud is not turned on, the reason is recorded
        Ini dl = new Ini();
        dl.Set("download", "version", "0.8.1.7");
        dl.Set("download", "root", Path.Combine(work, "nowhere"));
        dl.Set("download", "steam", Path.Combine(work, "nowhere"));
        dl.Save(Path.Combine(l.DataDir, "download.ini"));
        code = RunLauncher(l, "--session", Ver, "--build", StubDir("stub-old"), "--cloud-back");
        File.Delete(Path.Combine(l.DataDir, "download.ini"));
        cb = CloudBack.Read(l.DataDir);
        Check(code == 0 && cb != null && cb.State == "skipped" && cb.Text.Contains("0.8.1.7"), "при загрузке облако не включается: " + (cb == null ? "?" : cb.State + " — " + cb.Text));
    }

    static void TestShimEndToEnd()
    {
        if (SkipWithoutSteam()) return;
        SaveLayout l = SessionRoot("e2");
        string orig = Snap(l.LiveDir, false), origReg = SnapReg(l, l.RegName);
        string current = Path.Combine(StubDir("stub-cur"), "Phasmophobia.exe");

        // the window asked for an old version, Steam ran the shim with the current version's command
        PlayRequest r = new PlayRequest();
        r.Version = Ver;
        r.Build = StubDir("stub-old");
        r.CreatedUtc = DateTime.UtcNow;
        Directory.CreateDirectory(l.DataDir);
        r.Save(l.DataDir);
        int code = RunLauncher(l, "--steam", current, "-screen-mode", "x y");
        Check(code == 0, "код выхода " + code + "\n" + LogOf(l));
        Dictionary<string, string> old = Report("stub-old");
        Check(old != null && Report("stub-cur") == null, "запущена старая сборка, а не текущая");
        Check(old["args"] == "-screen-mode|x y", "аргументы Steam переданы старой сборке: " + old["args"]);
        Check(old["parked"] == "True" && old["liveSave"] == "False", "у версии новый пустой «Сейв 1», основной в parked");
        Check(!File.Exists(PlayRequest.PathIn(l.DataDir)), "запрос использован и удалён");
        AssertRestored(l, orig, origReg, "после старой версии");
        SaveSlot first = Slots.Current(l, Ver);
        Check(first != null && first.Name == "Сейв 1" && GameFile(first) == "сейв из заглушки stub-old", "прогресс в «Сейв 1»");

        // request with a save: that save is played, not the selected one
        SaveSlot second = Slots.CreateEmpty(l, Ver, "Второй", false);
        ClearReports();
        r.Slot = second.Id;
        r.CreatedUtc = DateTime.UtcNow;
        r.Save(l.DataDir);
        code = RunLauncher(l, "--steam", current);
        old = Report("stub-old");
        Check(code == 0 && old != null && old["liveSave"] == "False", "slot= в запросе: игра получила пустой «Второй»\n" + LogOf(l));
        Check(GameFile(Slot(l, Ver, second.Id)) == "сейв из заглушки stub-old" && Slots.CurrentId(l, Ver) == first.Id, "прогресс во «Втором», выбранный прежний");
        AssertRestored(l, orig, origReg, "после «Второго»");
        r.Slot = null;

        // plain Play in Steam: no request, so the current version runs and the save is not swapped
        ClearReports();
        code = RunLauncher(l, "--steam", current);
        Dictionary<string, string> cur = Report("stub-cur");
        Check(code == 0 && cur != null && Report("stub-old") == null, "без запроса запущена текущая версия");
        Check(cur["parked"] == "False" && cur["journal"] == "False", "сейв при этом не подменялся");

        // an expired request (older than 2 minutes) is ignored
        ClearReports();
        r.CreatedUtc = DateTime.UtcNow.AddMinutes(-3);
        r.Save(l.DataDir);
        code = RunLauncher(l, "--steam", current);
        Check(code == 0 && Report("stub-cur") != null && Report("stub-old") == null, "просроченный запрос не сработал");

        // cloud restore checkbox via Steam: the shim starts --cloud-back, which waits for the shim to exit
        ClearReports();
        orig = Snap(l.LiveDir, false);       // the current-version stub above did change the live save
        origReg = SnapReg(l, l.RegName);
        r.CreatedUtc = DateTime.UtcNow;
        r.CloudBack = true;
        r.Save(l.DataDir);
        code = RunLauncher(l, "--steam", current);
        Check(code == 0 && Report("stub-old") != null, "старая версия запущена через прослойку");
        CloudBackStatus cb = null;
        DateTime until = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < until)
        {
            cb = CloudBack.Read(l.DataDir);
            if (cb != null && cb.Final && !Locks.Busy(TestCloudBackMutex)) break;
            Thread.Sleep(200);
        }
        Check(cb != null && cb.State == "test", "после прослойки облако пора включать (Steam не тронут): " + (cb == null ? "нет cloud-back.ini\n" + LogOf(l) : cb.State + " " + cb.Text));
        AssertRestored(l, orig, origReg, "после старой версии с галочкой");
    }

    // CloudBack.MutexName as seen by a launcher started with PHASMOLAUNCHER_TEST_ROOT
    const string TestCloudBackMutex = "PhasmoLauncherTest.CloudBack";

    static void TestCloudBackLock()
    {
        SaveLayout l = SessionRoot("e3");
        string orig = Snap(l.LiveDir, false), origReg = SnapReg(l, l.RegName);

        // while the cloud is being turned back on, the shim refuses an old version
        PlayRequest r = new PlayRequest();
        r.Version = Ver;
        r.Build = StubDir("stub-old");
        r.CreatedUtc = DateTime.UtcNow;
        Directory.CreateDirectory(l.DataDir);
        r.Save(l.DataDir);
        int code;
        using (Mutex m = new Mutex(false, TestCloudBackMutex))
        {
            m.WaitOne();
            try { code = RunLauncher(l, "--steam", Path.Combine(StubDir("stub-cur"), "Phasmophobia.exe")); }
            finally { m.ReleaseMutex(); }
        }
        Check(code == 8 && Report("stub-old") == null && Report("stub-cur") == null, "прослойка отказала с кодом 8, игра не запускалась (код " + code + ")\n" + LogOf(l));
        AssertRestored(l, orig, origReg, "после отказа прослойки");

        // the helper takes the lock at once, not after the shim exits and Steam settles
        DateTime start = DateTime.UtcNow;
        System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tests.exe"), "--sleep 4000");
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        using (System.Diagnostics.Process shim = System.Diagnostics.Process.Start(psi))
        using (System.Diagnostics.Process helper = StartLauncher(l, "--cloud-back", Ver, "--ok", "1", "--after", shim.Id.ToString(CultureInfo.InvariantCulture)))
        {
            bool held = false;
            DateTime until = DateTime.UtcNow.AddSeconds(3);
            while (!held && DateTime.UtcNow < until)
            {
                held = Locks.Busy(TestCloudBackMutex);
                if (!held) Thread.Sleep(50);
            }
            Check(held && !shim.HasExited, "замок возврата облака занят, пока прослойка ещё работает");
            Check(helper.WaitForExit(30000), "помощник завершился");
        }
        CloudBackStatus cb = CloudBack.Read(l.DataDir);
        Check(cb != null && cb.Final && cb.Utc >= start, "помощник дошёл до решения: " + (cb == null ? "нет cloud-back.ini\n" + LogOf(l) : cb.State + " " + cb.Text));
        Check(!Locks.Busy(TestCloudBackMutex), "замок отпущен");
    }

    // ------------------------------------------------------------------ cloud after the game, version deletion

    static CloudBackFacts Facts(Action<CloudBackFacts> change)
    {
        CloudBackFacts f = new CloudBackFacts();
        f.Wanted = true;
        f.SessionOk = true;
        f.CloudEnabled = false;
        f.SteamFound = true;
        f.ConfigFound = true;
        if (change != null) change(f);
        return f;
    }

    static void Decides(Action<CloudBackFacts> change, bool expect, string reasonPart, string what)
    {
        string why;
        bool got = CloudBack.Decide(Facts(change), out why);
        bool ok = got == expect && (reasonPart == null ? why == null : why != null && why.Contains(reasonPart));
        Check(ok, what + " → " + (got ? "включать" : "нет") + (why != null ? " (" + why + ")" : ""));
    }

    static void TestCloudBackDecide()
    {
        Decides(null, true, null, "чистый возврат, облако выключено");
        Decides(delegate (CloudBackFacts f) { f.CloudEnabled = null; }, true, null, "состояние облака не прочитано, файл есть");
        Decides(delegate (CloudBackFacts f) { f.Wanted = false; }, false, null, "галочки нет — молча ничего");
        Decides(delegate (CloudBackFacts f) { f.CloudEnabled = true; }, false, null, "облако уже включено — молча ничего");
        Decides(delegate (CloudBackFacts f) { f.SessionOk = false; }, false, "ошибкой", "сеанс с ошибкой");
        Decides(delegate (CloudBackFacts f) { f.Leftover = "журнал сеанса"; }, false, "журнал сеанса", "от подмены что-то осталось");
        Decides(delegate (CloudBackFacts f) { f.GameRunning = true; }, false, "запущена", "Phasmophobia.exe ещё жива");
        Decides(delegate (CloudBackFacts f) { f.Download = "0.8.1.7"; }, false, "0.8.1.7", "идёт загрузка");
        Decides(delegate (CloudBackFacts f) { f.SteamFound = false; }, false, "Steam", "Steam не найден");
        Decides(delegate (CloudBackFacts f) { f.ConfigFound = false; }, false, "sharedconfig", "нет sharedconfig.vdf");
        Decides(delegate (CloudBackFacts f) { f.SessionOk = false; f.GameRunning = true; f.Download = "x"; }, false, "ошибкой", "несколько причин — первая, про сейв");
        Decides(delegate (CloudBackFacts f) { f.Wanted = false; f.GameRunning = true; }, false, null, "без галочки причины не важны");
    }

    static void TestDeleteVersion()
    {
        SaveLayout l = NewLayout("delsave");
        string orig = Snap(l.LiveDir, false), origReg = SnapReg(l, l.RegName);
        SaveSwap s = new SaveSwap(l);
        SaveSlot a = Slots.CreateFromMain(l, Ver, null, true);
        Slots.CreateEmpty(l, Ver, "Второй", false);
        SaveSlot other = Slots.CreateEmpty(l, "0.8.1.7", null, true);
        s.SwapIn(Ver, a.Id);
        bool refused = false;
        try { Slots.DeleteVersion(l, Ver); }
        catch (InvalidOperationException) { refused = true; }
        Check(refused, "пока сейв подменён, сейвы версии не удаляются");
        GamePlays(l, "A");
        s.Recover();
        s.SwapIn("0.8.1.7", other.Id);
        GamePlays(l, "B");
        s.Recover();
        string vdir = Snap(l.VersionDir(Ver), false), otherSnap = Snap(l.VersionDir("0.8.1.7"), false);

        string r = Slots.DeleteVersion(l, Ver);
        Info("удалено: " + r);
        Check(r == "сейвы" && !Directory.Exists(l.VersionDir(Ver)), "папка saves\\" + Ver + " удалена");
        Check(lastRecycled != null && Snap(lastRecycled, false) == vdir, "в корзине вся папка версии: оба сейва и version.ini");
        Check(Snap(l.VersionDir("0.8.1.7"), false) == otherSnap, "сейв другой версии на месте");
        AssertRestored(l, orig, origReg, "основной сейв и настройки не тронуты");
        Check(Slots.DeleteVersion(l, Ver) == null, "повторно удалять нечего");

        // an old-layout key without a folder (migration would skip it if the version already had saves) is deleted too
        LegacyKey(l, "0.9.6.1", "x");
        Check(Slots.DeleteVersion(l, "0.9.6.1") == "настройки старой схемы в реестре" && !KeyExists(l, l.RegVersion("0.9.6.1")), "ключ старой схемы удалён");
        foreach (string bad in new[] { "", "..", "..\\saves", "a/b", "." })
        {
            bool no = false;
            try { Slots.DeleteVersion(l, bad); }
            catch (ArgumentException) { no = true; }
            Check(no, "имя «" + bad + "» отвергается");
        }
        Check(Directory.Exists(l.SavesDir) && Directory.Exists(l.VersionDir("0.8.1.7")), "папка saves цела");
    }

    // ------------------------------------------------------------------ sources and exe

    /// <summary>
    /// The launcher never calls RegRenameKey or NtRenameKey/ZwRenameKey (they caused BSOD 0x3B): not by method name,
    /// not via a DllImport EntryPoint, not via GetProcAddress. Both the built exe and the sources are checked.
    /// </summary>
    static void TestSources()
    {
        Assembly asm = typeof(SaveSwap).Assembly;
        List<string> imports = new List<string>();
        foreach (Type t in asm.GetTypes())
        {
            foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if ((m.Attributes & MethodAttributes.PinvokeImpl) == 0) continue;
                DllImportAttribute di = (DllImportAttribute)Attribute.GetCustomAttribute(m, typeof(DllImportAttribute));
                Check(di != null, "у " + t.Name + "." + m.Name + " читается DllImport");
                string entry = string.IsNullOrEmpty(di.EntryPoint) ? m.Name : di.EntryPoint;
                imports.Add(Path.GetFileNameWithoutExtension(di.Value).ToLowerInvariant() + "!" + entry);
                Check(entry.IndexOf("RenameKey", StringComparison.OrdinalIgnoreCase) < 0 && m.Name.IndexOf("RenameKey", StringComparison.OrdinalIgnoreCase) < 0,
                      "вызов " + di.Value + "!" + entry + " (метод " + t.Name + "." + m.Name + ") запрещён");
            }
        }
        imports.Sort(StringComparer.OrdinalIgnoreCase);
        Check(imports.Count >= 10, "найдены все P/Invoke (" + imports.Count + ")");
        Info("P/Invoke в exe (" + imports.Count + "): " + string.Join(", ", imports.ToArray()));

        byte[] exe = File.ReadAllBytes(asm.Location);
        Check(IndexOf(exe, Encoding.ASCII.GetBytes("RenameKey")) < 0 && IndexOf(exe, Encoding.Unicode.GetBytes("RenameKey")) < 0,
              "в байтах " + Path.GetFileName(asm.Location) + " нет «RenameKey» (ни ASCII, ни UTF-16)");
        foreach (string bad in new[] { "GetProcAddress", "GetDelegateForFunctionPointer", "LoadLibrary" })
            Check(IndexOf(exe, Encoding.ASCII.GetBytes(bad)) < 0, "в exe нет " + bad + " (вызова функции по адресу в обход DllImport)");

        string src = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..\\..\\src"));
        int files = 0, comments = 0;
        foreach (string f in Directory.GetFiles(src, "*.cs"))
        {
            files++;
            string[] lines = File.ReadAllLines(f);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                foreach (string bad in new[] { "GetProcAddress", "GetDelegateForFunctionPointer", "LoadLibrary" })
                    Check(line.IndexOf(bad, StringComparison.Ordinal) < 0, Path.GetFileName(f) + ":" + (i + 1) + ": " + bad);
                int at = line.IndexOf("RenameKey", StringComparison.OrdinalIgnoreCase);
                if (at < 0) continue;
                int c = line.IndexOf("//", StringComparison.Ordinal);
                Check(c >= 0 && c < at, Path.GetFileName(f) + ":" + (i + 1) + ": «RenameKey» не в комментарии: " + line.Trim());
                comments++;
            }
        }
        Check(files >= 10, "исходники найдены: " + src);
        Info("исходников " + files + ", «RenameKey» только в комментариях (" + comments + " строки)");
    }

    static int IndexOf(byte[] hay, byte[] needle)
    {
        for (int i = 0; i + needle.Length <= hay.Length; i++)
        {
            int j = 0;
            while (j < needle.Length && hay[i + j] == needle[j]) j++;
            if (j == needle.Length) return i;
        }
        return -1;
    }

    static void TestDeleteBuild()
    {
        string top = Path.Combine(work, "del");
        string root = Path.Combine(top, "PhasmoLauncher");
        string dir = Path.Combine(root, "builds\\" + Ver);
        string link = Path.Combine(dir, "Phasmophobia_Data\\link"), linked = Path.Combine(root, "builds\\0.8.1.7");
        foreach (string j in new[] { link, linked }) if (Native.IsReparsePoint(j)) Native.DeleteJunction(j);   // leftovers of a previous run
        if (Directory.Exists(top)) Directory.Delete(top, true);

        Directory.CreateDirectory(Path.Combine(dir, "Phasmophobia_Data\\Managed"));
        File.WriteAllBytes(Path.Combine(dir, "Phasmophobia.exe"), new byte[3000]);
        File.WriteAllBytes(Path.Combine(dir, "Phasmophobia_Data\\data.unity3d"), new byte[7000]);
        string ro = Path.Combine(dir, "Phasmophobia_Data\\Managed\\a.dll");
        File.WriteAllBytes(ro, new byte[500]);
        File.SetAttributes(ro, FileAttributes.ReadOnly);
        File.WriteAllText(Path.Combine(dir, "build.ini"), "x");

        Check(Builds.InBuildsFolder(dir), "путь внутри PhasmoLauncher\\builds");
        Check(!Builds.InBuildsFolder(root) && !Builds.InBuildsFolder(Path.Combine(root, "builds")), "сами PhasmoLauncher и builds — нельзя");
        Check(!Builds.InBuildsFolder(Path.Combine(top, "x\\builds\\" + Ver)), "builds не внутри PhasmoLauncher — нельзя");
        Check(!Builds.InBuildsFolder(Path.Combine(dir, "Phasmophobia_Data")), "вложенная папка сборки — нельзя");

        // a link inside: refused, nothing deleted, the target untouched
        string outside = Path.Combine(top, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "important.txt"), "не трогать");
        Native.CreateJunction(link, outside);
        TreePlan plan;
        string why = Builds.PlanDelete(dir, out plan);
        Check(why != null && why.Contains("ссылка"), "ссылка внутри — отказ: " + why);
        Native.DeleteJunction(link);
        Check(File.Exists(Path.Combine(dir, "Phasmophobia.exe")) && File.Exists(Path.Combine(outside, "important.txt")), "при отказе ничего не удалено, цель ссылки цела");

        // the version folder itself is a link
        Native.CreateJunction(linked, outside);
        Check(Builds.PlanDelete(linked, out plan) != null, "папка версии-ссылка — отказ");
        Native.DeleteJunction(linked);

        string noexe = Path.Combine(root, "builds\\0.9.0.0");
        Directory.CreateDirectory(noexe);
        File.WriteAllText(Path.Combine(noexe, "a.txt"), "a");
        Check(Builds.PlanDelete(noexe, out plan) != null && File.Exists(Path.Combine(noexe, "a.txt")), "без Phasmophobia.exe — отказ");
        Check(Builds.PlanDelete(outside, out plan) != null, "папка вне builds — отказ");

        why = Builds.PlanDelete(dir, out plan);
        Check(why == null, "обычная сборка — можно" + (why == null ? "" : ": " + why));
        Check(plan.Bytes == 3000 + 7000 + 500 + 1, "размер по описи: " + plan.Bytes);
        string exe = Path.Combine(dir, "Phasmophobia.exe");
        bool exeEarly = false;
        long last = 0;
        int calls = 0;
        Builds.Delete(plan, delegate (long n)
        {
            calls++;
            if (n < plan.Bytes && !File.Exists(exe)) exeEarly = true;
            last = n;
        });
        Check(!exeEarly, "Phasmophobia.exe удалён последним");
        Check(last == plan.Bytes && calls == plan.Files.Count, "прогресс дошёл до конца: " + last + " из " + plan.Bytes);
        Check(!Directory.Exists(dir), "папка версии удалена целиком (и файл только для чтения)");
        Check(File.Exists(Path.Combine(noexe, "a.txt")) && File.Exists(Path.Combine(outside, "important.txt")), "соседние папки на месте");
        Check(Builds.Scan(new[] { root }).Count == 0, "поиск сборку больше не находит");
    }

    static void TestQuote()
    {
        Check(Fmt.QuoteArg("C:\\Program Files (x86)\\Steam\\steamapps\\common\\Phasmophobia\\Phasmophobia.exe")
              == "\"C:\\Program Files (x86)\\Steam\\steamapps\\common\\Phasmophobia\\Phasmophobia.exe\"", "путь с пробелами");
        Check(Fmt.QuoteArg("-force") == "-force", "простой аргумент");
        Check(Fmt.QuoteArg("E:\\Игры\\") == "E:\\Игры\\", "без пробелов — как есть");
        Check(Fmt.QuoteArg("E:\\a b\\") == "\"E:\\a b\\\\\"", "слэш перед закрывающей кавычкой удваивается");
        Check(Fmt.QuoteArg("a\"b") == "\"a\\\"b\"", "кавычка внутри");
    }

    // ------------------------------------------------------------------ screenshots

    sealed class PreviewForm : MainForm
    {
        public PreviewForm() : base(true) { }
        protected override bool ShowWithoutActivation { get { return true; } }
    }

    /// <summary>
    /// The real PhasmoLauncher.exe window (the one built from these sources, next to Tests.exe) on a throwaway profile:
    /// PHASMOLAUNCHER_TEST_ROOT gives it its own data, save and registry folders, its own window lock, no real disks or Steam libraries,
    /// and PHASMOLAUNCHER_TEST_STEAM says what Steam looks like. The window stays open a few seconds; an exception while painting
    /// ends up in log.txt as «Необработанная ошибка» (in test mode Fatal shows no dialog).
    /// </summary>
    static void TestWindowStarts()
    {
        string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PhasmoLauncher.exe");
        string top = Path.Combine(work, "window");
        if (Directory.Exists(top)) Directory.Delete(top, true);
        string disk = Path.Combine(top, "disk", "PhasmoLauncher");   // a builds folder with no versions left in it
        Directory.CreateDirectory(Path.Combine(disk, "builds"));
        const string done = "[ui]\r\nwizardDone=1\r\n";
        string[][] cases =
        {
            // name, Steam, settings.ini
            new[] { "первый запуск (мастер)", "", "" },
            new[] { "Steam не установлен", "none", done },
            new[] { "билд Steam не из каталога, скачанных версий нет", "unknown", done },
            new[] { "версии удалены, сейвы и избранное остались", "unknown", done + "[favorites]\r\nversions=0.6.3.1,0.8.1.7\r\n[settings]\r\ncustomRoots=" + disk + "\r\n" },
        };
        for (int i = 0; i < cases.Length; i++)
        {
            string root = Path.Combine(top, "p" + i.ToString(CultureInfo.InvariantCulture));
            Directory.CreateDirectory(Path.Combine(root, "D", "saves", "0.8.1.7"));
            Directory.CreateDirectory(Path.Combine(root, "L"));
            if (cases[i][2].Length > 0) File.WriteAllText(Path.Combine(root, "D", "settings.ini"), cases[i][2]);
            System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo(exe);
            psi.UseShellExecute = false;
            psi.EnvironmentVariables[SaveLayout.TestRootVariable] = root;
            psi.EnvironmentVariables[SteamEnv.TestCloudVariable] = "0";
            if (cases[i][1].Length > 0) psi.EnvironmentVariables[SteamEnv.TestSteamVariable] = cases[i][1];
            using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi))
            {
                try
                {
                    Thread.Sleep(5000);
                    Check(!p.HasExited, cases[i][0] + ": окно открылось и не закрылось само (код " + (p.HasExited ? p.ExitCode.ToString(CultureInfo.InvariantCulture) : "-") + ")");
                    string log = LogOf(new SaveLayout { DataDir = Path.Combine(root, "D") });
                    Check(log.IndexOf("Необработанная ошибка", StringComparison.Ordinal) < 0, cases[i][0] + ": в логе нет необработанной ошибки\n" + log);
                    Info("ок: " + cases[i][0]);
                }
                finally
                {
                    if (!p.HasExited)
                    {
                        p.CloseMainWindow();
                        if (!p.WaitForExit(3000)) p.Kill();
                    }
                }
            }
        }
    }

    /// <summary>
    /// 0.3.0 and 0.2.0 threw NullReferenceException while painting the «Steam · текущая» card (a Steam build missing from the catalog,
    /// selected by default when no version is downloaded): WinForms puts a red cross over the window and Fatal shows a dialog on every repaint.
    /// An exception in OnPaint goes to Application.ThreadException, so it is caught there.
    /// </summary>
    static void TestCurrentRowCard()
    {
        List<Exception> thrown = new List<Exception>();
        ThreadExceptionEventHandler h = delegate (object s, ThreadExceptionEventArgs e) { thrown.Add(e.Exception); };
        Application.ThreadException += h;
        try
        {
            using (PreviewForm f = new PreviewForm())
            {
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new Point(-20000, -20000);
                f.ShowInTaskbar = false;
                f.Show();
                DateTime until = DateTime.UtcNow.AddSeconds(20);
                while (!f.ScanFinished && DateTime.UtcNow < until) { Application.DoEvents(); Thread.Sleep(30); }
                Check(f.ScanFinished, "поиск дисков и сборок закончился");
                foreach (string screen in new[] { "steam-current", "steam-current-default" })
                {
                    f.Preview(screen, null);
                    Check(f.CurrentRowSelected, screen + ": выбрана строка «Steam · текущая»");
                    for (int i = 0; i < 5; i++) { Application.DoEvents(); Thread.Sleep(10); }
                    f.Snapshot().Dispose();
                    for (int i = 0; i < 5; i++) { Application.DoEvents(); Thread.Sleep(10); }
                    Check(thrown.Count == 0, screen + ": карточка нарисована без исключения" + (thrown.Count > 0 ? " (" + thrown[0] + ")" : ""));
                }
                f.Close();
            }
        }
        finally { Application.ThreadException -= h; }
    }

    // screen, version, file
    static readonly string[][] Screens =
    {
        new[] { "wizard-1", null, "1-проверка" },
        new[] { "wizard-2", null, "2-диск" },
        new[] { "library", "0.8.1.7", "4-библиотека" },
        new[] { "library-hover", "0.9.6.1", "4-библиотека-звезда-при-наведении" },
        new[] { "library-stars", "0.10.1.2", "4-библиотека-лучшие" },
        new[] { "library", "0.21.0.1", "4-библиотека-текущая" },
        new[] { "download-1", "0.10.1.2", "5-загрузка-1-команда" },
        new[] { "download-2", "0.10.1.2", "5-загрузка-2-качает" },
        new[] { "download-3", "0.8.1.7", "5-загрузка-3-готово" },
        new[] { "library", "0.8.1.7", "6-игра-2-скачана" },
        new[] { "playing", "0.8.1.7", "6-игра-3-идёт" },
        new[] { "played", "0.8.1.7", "6-игра-4-закрыта" },
        new[] { "edit", "0.8.1.7", "6-игра-8-создать-сохранение" },
        new[] { "edit-custom", "0.8.1.7", "6-игра-8-создать-свой" },
        new[] { "played-problem", "0.8.1.7", "6-игра-4-закрыта-вылетела" },
        new[] { "report", "0.8.1.7", "6-игра-9-отчёт-об-ошибке" },
        new[] { "backups", "0.8.1.7", "7-настройки-резервные-копии" },
        new[] { "saves", "0.8.1.7", "6-игра-6-сейвы-версии" },
        new[] { "saves-rename", "0.8.1.7", "6-игра-7-сейвы-переименование" },
        new[] { "settings", "0.8.1.7", "7-настройки" },
        new[] { "settings-end", "0.8.1.7", "7-настройки-низ" },
        new[] { "play-cloudback", "0.8.1.7", "6-игра-2-галочка-облака" },
        new[] { "play-cloud-on", "0.8.1.7", "6-игра-2-облако-включено" },
        new[] { "play-cloud-off", "0.8.1.7", "6-игра-2-выключаю-облако" },
        new[] { "play-cloud-failed", "0.8.1.7", "6-игра-2-облако-не-выключилось" },
        new[] { "settings-cloud-on", "0.8.1.7", "7-настройки-облако-включено" },
        new[] { "played-cloud", "0.8.1.7", "6-игра-5-облако-вернулось" },
        new[] { "delete-ask", "0.8.1.7", "9-удаление-1-вопрос" },
        new[] { "delete-ask-saves", "0.8.1.7", "9-удаление-1-вопрос-с-сейвами" },
        new[] { "deleting", "0.8.1.7", "9-удаление-2-идёт" },
        new[] { "deleted", "0.8.1.7", "9-удаление-3-готово" },
        new[] { "voice-original", "0.9.3.1", "10-голос-1-сервер-kinetic" },
        new[] { "voice-busy", "0.9.3.1", "10-голос-2-исправляю" },
        new[] { "voice-fixed", "0.9.3.1", "10-голос-3-исправлено" },
        new[] { "voice-unknown", "0.9.3.1", "10-голос-4-устроено-иначе" },
        new[] { "voice-played", "0.9.3.1", "10-голос-5-после-игры" },
        new[] { "fixes-original", "0.9.3.1", "10-голос-6-и-профиль" },
        new[] { "fixes-fixed", "0.9.3.1", "10-голос-7-и-профиль-исправлено" },
        new[] { "steam-current", null, "4-библиотека-steam-неизвестная-сборка" },
    };

    static void Screenshots(string dir)
    {
        Directory.CreateDirectory(dir);
        using (PreviewForm f = new PreviewForm())
        {
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(-20000, -20000);   // off-screen, so the window never shows up
            f.ShowInTaskbar = false;
            f.Show();
            DateTime until = DateTime.UtcNow.AddSeconds(20);
            while (!f.ScanFinished && DateTime.UtcNow < until) { Application.DoEvents(); Thread.Sleep(30); }
            Check(f.ScanFinished, "поиск дисков и сборок закончился");
            foreach (string[] s in Screens)
            {
                f.Preview(s[0], s[1]);
                for (int i = 0; i < 5; i++) { Application.DoEvents(); Thread.Sleep(10); }
                f.Snapshot().Dispose();   // the first paint places the rename field (BeginInvoke)
                for (int i = 0; i < 5; i++) { Application.DoEvents(); Thread.Sleep(10); }
                string png = Path.Combine(dir, s[2] + ".png");
                using (Bitmap b = f.Snapshot()) b.Save(png, ImageFormat.Png);
                Info("сохранён " + png);
            }
            f.Close();
        }
        // dark question dialog (Ask), using the cloud-off prompt as an example
        string ask = Path.Combine(dir, "8-вопрос.png");
        using (Bitmap b = Ask.Snapshot(
            "Программа закроет Steam, выключит облако для Phasmophobia в его настройках и запустит Steam снова.\n\n" +
            "Steam запускается 1–2 минуты. Другие игры и загрузки в Steam на это время остановятся.",
            "Выключить облако", "Отмена"))
            b.Save(ask, ImageFormat.Png);
        Info("сохранён " + ask);
    }
}
