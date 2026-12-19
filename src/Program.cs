using System;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("PhasmoLauncher")]
[assembly: System.Reflection.AssemblyDescription("Старые версии Phasmophobia со своим сейвом для каждой версии")]
[assembly: System.Reflection.AssemblyVersion("0.3.1.0")]
[assembly: System.Reflection.AssemblyFileVersion("0.3.1.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("0.3.1")]
[assembly: System.Reflection.AssemblyProduct("Phasmophobia Old Versions Launcher")]
[assembly: System.Reflection.AssemblyCopyright("Copyright (c) 2026 archiewarious, MIT License")]

namespace PhasmoLauncher
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate (object s, ThreadExceptionEventArgs e) { Fatal(e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate (object s, UnhandledExceptionEventArgs e)
            {
                Fatal(e.ExceptionObject as Exception);
            };

            // Steam shim: Steam runs "PhasmoLauncher.exe --steam <game command>"
            if (args.Length > 0 && args[0] == "--steam") return Session.RunSteamShim(args);
            // direct session, started by the window
            if (args.Length > 0 && args[0] == "--session") return Session.RunDirect(args);
            // cloud restore after the Steam shim, started by the shim
            if (args.Length > 0 && args[0] == "--cloud-back") return Session.RunCloudBack(args);

            // window: single instance
            bool first;
            using (Mutex single = new Mutex(true, SaveLayout.IsTest ? WindowMutex + ".Test" : WindowMutex, out first))
            {
                // after an update the previous window is still closing: wait for it instead of bringing it forward
                if (!first && Array.IndexOf(args, Updater.UpdatedArg) >= 0) first = WaitWindowLock(single, 20000);
                if (!first)
                {
                    IntPtr h = Native.FindWindow(null, MainForm.AppTitle);
                    if (h != IntPtr.Zero)
                    {
                        if (Native.IsIconic(h)) Native.ShowWindow(h, 9 /* SW_RESTORE */);
                        Native.SetForegroundWindow(h);
                    }
                    return 0;
                }
                Application.Run(new MainForm());
                GC.KeepAlive(single);
            }
            return 0;
        }

        public const string WindowMutex = "PhasmoLauncher.Window";

        /// <summary>Takes the window mutex once its owner releases it or exits (abandoned counts as taken).</summary>
        public static bool WaitWindowLock(Mutex m, int timeoutMs)
        {
            try { return m.WaitOne(timeoutMs); }
            catch (AbandonedMutexException) { return true; }
        }

        static void Fatal(Exception ex)
        {
            Log.Write("Необработанная ошибка: " + ex);
            if (SaveLayout.IsTest) return;
            try
            {
                MessageBox.Show("Ошибка: " + (ex == null ? "?" : ex.Message) + "\n\nПодробности в log.txt.",
                    MainForm.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch { }
        }
    }
}
