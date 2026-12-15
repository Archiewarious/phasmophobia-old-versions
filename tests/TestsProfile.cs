using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using PhasmoLauncher;

/// <summary>
/// Kinetic's cloud profile (ProfileFix): the JSON reader with byte positions, when the services file is changed and when not,
/// the edit byte for byte, the undo, a forged original, an interruption at every point, together with the voice fix.
/// Files are written by the test; Steam's install and the real builds are never changed.
/// </summary>
static partial class Tests
{
    static void RunProfileTests()
    {
        Run("Профиль: разбор JSON с позициями (экранирование, пробелы, BOM, ошибки)", TestJsonSpans);
        Run("Профиль: когда править и когда нет (Vivox, нет файла, нет ключа, другое значение, битый JSON)", TestProfileDetect);
        Run("Профиль: правка байт в байт, повтор, откат, подменённый оригинал, вместе с голосом", TestProfileFixRevert);
        Run("Профиль: обрыв в каждой точке правки и отката", TestProfileCrash);
    }

    const string EnvPlaceholder = "{ENV}";

    /// <summary>Shaped like 0.9.3.1's file: one line, environment-name last, cloud-environment before it.</summary>
    static string ProfileJson(string env, bool vivox = false, bool cloudsave = true)
    {
        return "{\"Keys\":[\"com.unity.services.core.version\"," + (cloudsave ? "\"com.unity.services.cloudsave.version\"," : "\"com.unity.services.wire.version\",") +
               (vivox ? "\"com.unity.services.vivox.version\"," : "") +
               "\"com.unity.services.core.all-package-names\",\"com.unity.services.core.cloud-environment\",\"com.unity.services.core.environment-name\"]," +
               "\"Values\":[{\"m_Value\":\"1.11.0\",\"m_IsReadOnly\":true},{\"m_Value\":\"2.0.1\",\"m_IsReadOnly\":true}," + (vivox ? "{\"m_Value\":\"16.10.0\",\"m_IsReadOnly\":true}," : "") +
               "{\"m_Value\":\"com.unity.services.core;com.unity.services.cloudsave\",\"m_IsReadOnly\":false},{\"m_Value\":\"production\",\"m_IsReadOnly\":false}," +
               "{\"m_Value\":\"" + env + "\",\"m_IsReadOnly\":false}]}";
    }

    /// <summary>Pretty-printed, keys in another order, escapes and non-ASCII around: the value is found by key, not by position.</summary>
    static string ProfileJsonPretty(string env)
    {
        return "{\r\n  \"Comment\": \"Привет \\\"мир\\\" \\u0041\\n\",\r\n  \"Keys\" : [ \"com.unity.services.core.environment-name\" , \"com.unity.services.cloudcode.version\",\r\n" +
               "    \"com.unity.services.core.cloud-environment\" ],\r\n  \"Values\": [\r\n    { \"m_IsReadOnly\": false, \"m_Value\": \"" + env + "\" },\r\n" +
               "    { \"m_Value\": \"2.4.0\", \"m_IsReadOnly\": true },\r\n    { \"m_Value\": \"production\", \"m_IsReadOnly\": false }\r\n  ],\r\n  \"n\": -1.5e3, \"ok\": true, \"no\": null\r\n}\r\n";
    }

    static readonly UTF8Encoding NoBom = new UTF8Encoding(false);

    static string ProfileBuild(string name, byte[] json)
    {
        string root = Path.Combine(work, "profile\\" + name);
        if (Directory.Exists(root)) Directory.Delete(root, true);
        string dir = Path.Combine(root, "PhasmoLauncher\\builds\\0.9.3.1");
        Directory.CreateDirectory(Path.Combine(dir, "Phasmophobia_Data\\StreamingAssets"));
        File.WriteAllText(Path.Combine(dir, "Phasmophobia.exe"), "stub");
        if (json != null) File.WriteAllBytes(ProfilePath(dir), json);
        return dir;
    }

    static string ProfilePath(string buildDir) { return Path.Combine(buildDir, "Phasmophobia_Data\\" + ProfileFix.FileName); }

    static byte[] Bom(byte[] b)
    {
        byte[] r = new byte[b.Length + 3];
        r[0] = 0xEF; r[1] = 0xBB; r[2] = 0xBF;
        Buffer.BlockCopy(b, 0, r, 3, b.Length);
        return r;
    }

    static void TestJsonSpans()
    {
        byte[] b = NoBom.GetBytes(ProfileJsonPretty("production"));
        JsonNode root = JsonSpans.Parse(b);
        Check(root["Comment"].Text == "Привет \"мир\" A\n", "экранирование и не-ASCII: «" + root["Comment"].Text + "»");
        JsonNode v = root["Values"].Items[0]["m_Value"];
        Check(v.Text == "production" && NoBom.GetString(b, v.Start, v.End - v.Start) == "production", "позиция строки — байты между кавычками");
        Check(root["n"].Text == "-1.5e3" && root["ok"].Text == "true" && root["no"].Kind == JsonNode.Type.Null, "число, true, null");
        JsonNode s = JsonSpans.Parse(NoBom.GetBytes("\"\\ud83d\\ude00\""));
        Check(s.Text == "\U0001F600", "суррогатная пара из двух \\u");
        byte[] withBom = Bom(NoBom.GetBytes("{\"a\":\"b\"}"));
        JsonNode r2 = JsonSpans.Parse(withBom);
        Check(r2["a"].Start == 9, "BOM пропущен, позиции от начала файла");

        string[] bad =
        {
            "{\"a\":1,}", "{\"a\":\"b}", "{\"a\":\"\\x\"}", "{\"a\":\"\tb\"}", "{\"a\":1} x", "[1,2", "{a:1}", "", "{\"a\":01x}",
        };
        foreach (string t in bad)
        {
            bool threw = false;
            try { JsonSpans.Parse(NoBom.GetBytes(t)); } catch (FormatException) { threw = true; }
            Check(threw, "не JSON: " + t);
        }
        bool dup = false;
        try { JsonNode d = JsonSpans.Parse(NoBom.GetBytes("{\"a\":1,\"a\":2}")); JsonNode x = d["a"]; }
        catch (FormatException) { dup = true; }
        Check(dup, "ключ дважды — ошибка, а не выбор");
        bool utf = false;
        try { JsonSpans.Parse(new byte[] { (byte)'"', 0xC3, 0x28, (byte)'"' }); } catch (FormatException) { utf = true; }
        Check(utf, "битый UTF-8 — ошибка");
    }

    static void TestProfileDetect()
    {
        Func<string, byte[], ProfileState> state = delegate (string name, byte[] json) { return ProfileFix.Detect(ProfileBuild(name, json)).State; };
        Check(state("p-orig", NoBom.GetBytes(ProfileJson("production"))) == ProfileState.Original, "production: облако Kinetic");
        Check(state("p-fixed", NoBom.GetBytes(ProfileJson("phasmo-offline"))) == ProfileState.Fixed, "phasmo-offline: уже отключено (ручной фикс)");
        Check(state("p-pretty", NoBom.GetBytes(ProfileJsonPretty("production"))) == ProfileState.Original, "другой порядок и пробелы: по ключу");
        Check(state("p-bom", Bom(NoBom.GetBytes(ProfileJson("production")))) == ProfileState.Original, "с BOM");
        Check(state("p-nofile", null) == ProfileState.None, "файла нет: строки нет");
        Check(state("p-nocloud", NoBom.GetBytes(ProfileJson("production", cloudsave: false))) == ProfileState.None, "без cloudsave/cloudcode: строки нет");
        ProfileInfo vx = ProfileFix.Detect(ProfileBuild("p-vivox", NoBom.GetBytes(ProfileJson("production", vivox: true))));
        Check(vx.State == ProfileState.None && vx.Why != null, "есть Vivox: не трогаем (сервисы нужны голосу)");
        Check(state("p-other", NoBom.GetBytes(ProfileJson("staging"))) == ProfileState.Unknown, "другое значение: устроено иначе");
        Check(state("p-broken", NoBom.GetBytes(ProfileJson("production").Replace("]}", "]"))) == ProfileState.Unknown, "битый JSON: устроено иначе");
        Check(state("p-nokey", NoBom.GetBytes(ProfileJson("production").Replace("environment-name", "environment-nam"))) == ProfileState.Unknown, "нет ключа: устроено иначе");
        Check(state("p-len", NoBom.GetBytes(ProfileJson("production").Replace(",{\"m_Value\":\"2.0.1\",\"m_IsReadOnly\":true}", ""))) == ProfileState.Unknown, "Keys и Values разной длины");

        // Steam's own install: not looked at, not changed
        string steamLike = Path.Combine(work, "profile\\steamapps\\common\\Phasmophobia");
        Directory.CreateDirectory(Path.Combine(steamLike, "Phasmophobia_Data\\StreamingAssets"));
        File.WriteAllBytes(ProfilePath(steamLike), NoBom.GetBytes(ProfileJson("production")));
        File.WriteAllText(Path.Combine(steamLike, "Phasmophobia.exe"), "stub");
        Check(ProfileFix.Detect(steamLike).State == ProfileState.None, "установка Steam: ничего не смотрит");
        bool refused = false;
        try { ProfileFix.Fix(steamLike, null, null); } catch (InvalidOperationException) { refused = true; }
        Check(refused && File.ReadAllText(ProfilePath(steamLike)) == ProfileJson("production"), "установка Steam: Fix отказывает, файл не тронут");
    }

    static void TestProfileFixRevert()
    {
        BuildPatch.MutexName = "PhasmoLauncherTest.Voice";
        var cases = new List<KeyValuePair<string, Func<string, byte[]>>>
        {
            new KeyValuePair<string, Func<string, byte[]>>("одна строка", delegate (string e) { return NoBom.GetBytes(ProfileJson(e)); }),
            new KeyValuePair<string, Func<string, byte[]>>("с отступами", delegate (string e) { return NoBom.GetBytes(ProfileJsonPretty(e)); }),
            new KeyValuePair<string, Func<string, byte[]>>("с BOM", delegate (string e) { return Bom(NoBom.GetBytes(ProfileJson(e))); }),
        };
        int n = 0;
        foreach (var cs in cases)
        {
            byte[] orig = cs.Value("production"), fixd = cs.Value("phasmo-offline");
            string dir = ProfileBuild("fix-" + (n++), orig), path = ProfilePath(dir);
            Check(ProfileFix.Fix(dir, null, null).State == ProfileState.Fixed, cs.Key + ": отключено");
            Check(SameBytes(File.ReadAllBytes(path), fixd), cs.Key + ": файл байт в байт как ожидалось (cloud-environment не тронут)");
            Check(SameBytes(File.ReadAllBytes(path + ".orig-cloud"), orig), cs.Key + ": оригинал рядом как .orig-cloud");
            DateTime t = File.GetLastWriteTimeUtc(path);
            Check(ProfileFix.Fix(dir, null, null).State == ProfileState.Fixed && File.GetLastWriteTimeUtc(path) == t, cs.Key + ": повтор ничего не делает");
            Check(ProfileFix.Revert(dir, null, null).State == ProfileState.Original, cs.Key + ": откат");
            Check(SameBytes(File.ReadAllBytes(path), orig) && !File.Exists(path + ".orig-cloud"), cs.Key + ": откат байт в байт, .orig-cloud убран");
            bool again = false;
            try { ProfileFix.Revert(dir, null, null); } catch (InvalidOperationException) { again = true; }
            Check(again, cs.Key + ": второй откат — нечего возвращать");
        }

        // the original set aside must be this file's original: one with another cloud-environment is not put back
        string fd = ProfileBuild("fix-forged", NoBom.GetBytes(ProfileJson("production")));
        ProfileFix.Fix(fd, null, null);
        string fp = ProfilePath(fd);
        File.WriteAllBytes(fp + ".orig-cloud", NoBom.GetBytes(ProfileJson("production").Replace("{\"m_Value\":\"production\",\"m_IsReadOnly\":false},{", "{\"m_Value\":\"staging\",\"m_IsReadOnly\":false},{")));
        bool refused = false;
        try { ProfileFix.Revert(fd, null, null); } catch (InvalidOperationException) { refused = true; }
        Check(refused && File.ReadAllText(fp) == ProfileJson("phasmo-offline"), "подменённый оригинал: откат отказывает, файл не тронут");

        // unknown layout: nothing is touched
        string ud = ProfileBuild("fix-unknown", NoBom.GetBytes(ProfileJson("staging")));
        refused = false;
        try { ProfileFix.Fix(ud, null, null); } catch (InvalidOperationException) { refused = true; }
        Check(refused && File.ReadAllText(ProfilePath(ud)) == ProfileJson("staging") && !File.Exists(ProfilePath(ud) + ".orig-cloud"), "устроено иначе: ничего не изменено");

        // together with the voice fix in one build: independent, one lock, both journals recovered
        VoiceBuild vb = MakeVoiceBuild("with-profile", 22, false);
        Directory.CreateDirectory(Path.Combine(vb.Data, "StreamingAssets"));
        File.WriteAllBytes(Path.Combine(vb.Data, ProfileFix.FileName), NoBom.GetBytes(ProfileJson("production")));
        Check(VoiceFix.Fix(vb.Dir, null, null).State == VoiceState.Fixed && ProfileFix.Fix(vb.Dir, null, null).State == ProfileState.Fixed, "голос и профиль исправлены в одной версии");
        Check(ProfileFix.Revert(vb.Dir, null, null).State == ProfileState.Original && VoiceFix.Detect(vb.Dir).State == VoiceState.Fixed, "откат профиля не трогает голос");
        CheckAll(vb, true, "голос после отката профиля");
        Check(BuildPatch.IsOwnFile("x.json.orig-cloud") && BuildPatch.IsOwnFile("x.json.cloud-tmp") && BuildPatch.IsOwnFile("level1.orig-voice") && !BuildPatch.IsOwnFile("level1"),
              "одинаковые файлы обходят .orig-cloud и .orig-voice");
    }

    static void TestProfileCrash()
    {
        BuildPatch.MutexName = "PhasmoLauncherTest.Voice";
        byte[] orig = NoBom.GetBytes(ProfileJson("production")), fixd = NoBom.GetBytes(ProfileJson("phasmo-offline"));
        string f = ProfileFix.FileName;
        string[] fixPoints = { "fix-journal", "fix-copy:" + f, "fix-verified:" + f, "fix-orig:" + f, "fix-done:" + f };
        string[] revPoints = { "revert-journal", "revert-del:" + f, "revert-orig:" + f };
        int n = 0;
        foreach (string point in fixPoints)
        {
            string dir = ProfileBuild("crash-" + (n++), orig), path = ProfilePath(dir), p = point;
            BuildPatch.CrashAt = delegate (string at) { if (at == p) throw new Crash(at); };
            bool crashed = false;
            try { ProfileFix.Fix(dir, null, null); } catch (Crash) { crashed = true; }
            finally { BuildPatch.CrashAt = null; }
            Check(crashed && File.Exists(Path.Combine(dir, "cloud.ini")), p + ": обрыв, журнал cloud.ini");
            Check(BuildPatch.BeforeLaunch(dir) == null, p + ": перед запуском доделано");
            byte[] now = File.ReadAllBytes(path);
            Check(SameBytes(now, orig) || SameBytes(now, fixd), p + ": файл целиком исходный или исправленный");
            Check(!File.Exists(path + ".cloud-tmp") && !File.Exists(Path.Combine(dir, "cloud.ini")), p + ": копия и журнал убраны");
            Check(ProfileFix.Fix(dir, null, null).State == ProfileState.Fixed && SameBytes(File.ReadAllBytes(path), fixd), p + ": правка доходит до конца");
        }
        foreach (string point in revPoints)
        {
            string dir = ProfileBuild("crash-" + (n++), orig), path = ProfilePath(dir), p = point;
            ProfileFix.Fix(dir, null, null);
            BuildPatch.CrashAt = delegate (string at) { if (at == p) throw new Crash(at); };
            bool crashed = false;
            try { ProfileFix.Revert(dir, null, null); } catch (Crash) { crashed = true; }
            finally { BuildPatch.CrashAt = null; }
            Check(crashed, p + ": обрыв");
            BuildPatch.Recover(dir);
            byte[] now = File.ReadAllBytes(path);
            Check(SameBytes(now, orig) || SameBytes(now, fixd), p + ": файл целиком исходный или исправленный");
            Check(!File.Exists(path + ".cloud-del"), p + ": .cloud-del убран");
            if (File.Exists(path + ".orig-cloud")) ProfileFix.Revert(dir, null, null);
            Check(SameBytes(File.ReadAllBytes(path), orig) && !File.Exists(path + ".orig-cloud"), p + ": откат доходит до конца");
        }
    }
}
