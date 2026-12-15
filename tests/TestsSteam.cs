using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text;
using PhasmoLauncher;

/// <summary>
/// Starting steam.exe when it runs as administrator (a friend's report on 0.2.0: Steam was closed for the cloud and never came back).
/// The start goes through SteamEnv.Starter, replaced here: the real Steam and the Windows UAC prompt are never touched.
/// </summary>
static partial class Tests
{
    const int ElevationRequired = 740, Cancelled = 1223;

    static void TestSteamStartElevation()
    {
        Action<string, string, string> real = SteamEnv.Starter;
        List<string> calls = new List<string>();
        const string exe = "X:\\Steam\\steam.exe";
        try
        {
            // «run as administrator» on steam.exe: the shell asks for elevation, the second try with runas starts it
            SteamEnv.Starter = delegate (string e, string a, string verb)
            {
                calls.Add((verb ?? "open") + " " + (a ?? ""));
                if (verb == null) throw new Win32Exception(ElevationRequired);
            };
            SteamEnv.StartSteam(exe, null);
            Check(string.Join(",", calls.ToArray()) == "open ,runas ", "требуются права: второй запуск через runas (" + string.Join(",", calls.ToArray()) + ")");

            // the user says no in the UAC prompt: a message, not a stack trace
            calls.Clear();
            SteamEnv.Starter = delegate (string e, string a, string verb) { calls.Add(verb ?? "open"); throw new Win32Exception(verb == null ? ElevationRequired : Cancelled); };
            string msg = StartFails(exe, null);
            Check(msg != null && msg.Contains("разрешение Windows не дано") && msg.Contains("запустить Steam") && msg.Contains("без прав администратора"),
                  "отказ в UAC: понятный текст: " + msg);
            msg = StartFails(exe, "-shutdown");
            Check(msg != null && msg.Contains("закрыть Steam"), "отказ при закрытии: текст про закрытие: " + msg);

            // the shell itself shows UAC and it is refused at once: no second prompt
            calls.Clear();
            SteamEnv.Starter = delegate (string e, string a, string verb) { calls.Add(verb ?? "open"); throw new Win32Exception(Cancelled); };
            msg = StartFails(exe, null);
            Check(msg != null && msg.Contains("разрешение Windows не дано") && calls.Count == 1, "отказ в первом же UAC: второго запроса нет");

            // another error (no file): said as it is, no runas
            calls.Clear();
            SteamEnv.Starter = delegate (string e, string a, string verb) { calls.Add(verb ?? "open"); throw new Win32Exception(2); };
            msg = StartFails(exe, null);
            Check(msg != null && msg.StartsWith("Не получилось запустить Steam") && calls.Count == 1, "другая ошибка: как есть: " + msg);

            // the cloud with a restart, on a copy of sharedconfig.vdf and a made-up Steam folder
            string dir = Path.Combine(work, "steam-admin");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            SteamEnv env = new SteamEnv();
            env.SteamPath = dir;
            env.AccountId = 1;
            env.CloudConfigPath = Path.Combine(dir, "sharedconfig.vdf");
            string vdf = "\"UserRoamingConfigStore\"\n{\n\t\"Software\"\n\t{\n\t\t\"Valve\"\n\t\t{\n\t\t\t\"Steam\"\n\t\t\t{\n\t\t\t\t\"SurveyDate\"\t\t\"2026-07-04\"\n\t\t\t}\n\t\t}\n\t}\n}\n";
            File.WriteAllText(env.CloudConfigPath, vdf, new UTF8Encoding(false));
            List<string> progress = new List<string>();

            // Steam closed for the cloud, then refuses to start: Steam is down and the message says to start it by hand
            SteamStartException down = null;
            try { SteamEnv.SetCloudWithRestart(dir, false, delegate (string s) { progress.Add(s); }, env, delegate { return false; }); }
            catch (SteamStartException ex) { down = ex; }
            Check(down != null && down.SteamClosed && down.CloudWritten, "Steam закрыт и не поднялся: так и сказано (SteamClosed, CloudWritten)");
            Check(down.Message.StartsWith("Steam закрыт и сам не запустился") && down.Message.EndsWith("Запустите Steam сами."), "текст: " + down.Message);
            Check(Vdf.Parse(File.ReadAllText(env.CloudConfigPath, Encoding.UTF8)).Str(SteamEnv.CloudKeyPath) == "0", "облако в файле выключено до запуска Steam");
            Check(progress.Contains("Запускаю Steam…"), "прогресс дошёл до запуска");

            // -shutdown refused: Steam keeps running, nothing is written
            File.WriteAllText(env.CloudConfigPath, vdf, new UTF8Encoding(false));
            down = null;
            try { SteamEnv.SetCloudWithRestart(dir, false, delegate { }, env, delegate { return true; }); }
            catch (SteamStartException ex) { down = ex; }
            Check(down != null && !down.SteamClosed && down.Message.Contains("закрыть Steam"), "закрыть не дали: Steam работает дальше");
            Check(File.ReadAllText(env.CloudConfigPath, Encoding.UTF8) == vdf, "закрыть не дали: файл не тронут");

            // the write fails but Steam starts: the write error comes out, not a Steam one
            calls.Clear();
            SteamEnv.Starter = delegate (string e, string a, string verb) { calls.Add(verb ?? "open"); };
            File.Delete(env.CloudConfigPath);
            bool writeError = false;
            try { SteamEnv.SetCloudWithRestart(dir, true, delegate { }, env, delegate { return false; }); }
            catch (SteamStartException) { }
            catch (IOException ex) { writeError = ex.Message.StartsWith("Нет файла"); }
            Check(writeError && calls.Count == 1, "файл не записан, Steam всё равно запущен, ошибка — про файл");

            // all fine: one start, no runas
            File.WriteAllText(env.CloudConfigPath, vdf, new UTF8Encoding(false));
            calls.Clear();
            Check(SteamEnv.SetCloudWithRestart(dir, true, delegate { }, env, delegate { return false; }) != null && string.Join(",", calls.ToArray()) == "open",
                  "без прав администратора: один обычный запуск");
        }
        finally { SteamEnv.Starter = real; }
    }

    static string StartFails(string exe, string args)
    {
        try { SteamEnv.StartSteam(exe, args); return null; }
        catch (SteamStartException ex) { return ex.Message; }
    }
}
