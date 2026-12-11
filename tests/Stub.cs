using System;
using System.IO;
using System.Threading;

/// <summary>
/// Stand-in for Phasmophobia.exe in end-to-end session tests. No window.
/// Works only with the test folder from PHASMOLAUNCHER_TEST_ROOT; without it, touches nothing.
/// </summary>
static class Stub
{
    static void Main(string[] args)
    {
        string me = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        string root = Environment.GetEnvironmentVariable("PHASMOLAUNCHER_TEST_ROOT") ?? "";
        string live = root.Length > 0 ? Path.Combine(root, "L") : null;
        string report =
            "args=" + string.Join("|", args) + "\r\n" +
            "parked=" + (root.Length > 0 && Directory.Exists(Path.Combine(root, "D\\parked"))) + "\r\n" +
            "journal=" + (root.Length > 0 && File.Exists(Path.Combine(root, "D\\journal.ini"))) + "\r\n" +
            "liveSave=" + (live != null && File.Exists(Path.Combine(live, "SaveFile.txt"))) + "\r\n" +
            "appid=" + File.Exists(Path.Combine(me, "steam_appid.txt")) + "\r\n" +
            "cwd=" + Environment.CurrentDirectory + "\r\n";
        File.WriteAllText(Path.Combine(me, "report.txt"), report);
        if (live != null && Directory.Exists(live))
            File.WriteAllText(Path.Combine(live, "SaveFile.txt"), "сейв из заглушки " + Path.GetFileName(me));
        Thread.Sleep(1500);
    }
}
