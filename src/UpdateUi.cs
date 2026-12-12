using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace PhasmoLauncher
{
    /// <summary>The background check at start (release tag and status.json), «Доступна X — Обновить», the card's fact lines.</summary>
    public partial class MainForm
    {
        string updateVersion;          // newer release, or null
        bool updating;
        Dictionary<string, OnlineInfo> onlineRepo = new Dictionary<string, OnlineInfo>(StringComparer.OrdinalIgnoreCase);
        Ini onlineOwn = new Ini();

        void StartNetCheck()
        {
            ReloadOnline();
            if (readOnly) return;
            Updater.CleanupOld(Application.ExecutablePath);
            string dataDir = layout.DataDir;
            Thread t = new Thread(delegate ()
            {
                string latest = Updater.LatestVersion(Updater.LatestUrl, Updater.TimeoutMs);
                string json = OnlineStatus.Fetch(dataDir, Updater.TimeoutMs);
                try
                {
                    BeginInvoke(new MethodInvoker(delegate
                    {
                        if (latest != null && Updater.Newer(latest, AppVersion))
                        {
                            updateVersion = latest;
                            Log.Write("Доступна версия " + latest);
                        }
                        if (json != null) onlineRepo = OnlineStatus.Parse(json);
                        Invalidate();
                    }));
                }
                catch (InvalidOperationException) { }   // the window is already closed
            });
            t.IsBackground = true;
            t.Priority = ThreadPriority.BelowNormal;
            t.Start();
        }

        void ReloadOnline()
        {
            if (readOnly) return;
            onlineOwn = Ini.Load(Path.Combine(layout.DataDir, OnlineStatus.OwnFile));
            onlineRepo = OnlineStatus.Cached(layout.DataDir);
        }

        void DoUpdate()
        {
            if (readOnly || updating || updateVersion == null) return;
            if (sessionVersion != null || Session.IsRunning()) { Ask.Info(this, "Сейчас идёт игра: обновить программу можно после неё."); return; }
            if (deleting != null) { Ask.Info(this, "Сейчас удаляется версия: обновить программу можно после этого."); return; }
            string exe = Application.ExecutablePath;
            if (!Updater.CanWrite(exe))
            {
                if (Ask.Show(this, "В папку программы нельзя писать, поэтому обновиться само не получится. Открыть страницу релиза, чтобы скачать " + updateVersion + " вручную?",
                             "Открыть", "Отмена") == 0)
                    SteamEnv.OpenUrl(Updater.LatestUrl);
                return;
            }
            if (Ask.Show(this, "Скачать версию " + updateVersion + " с GitHub и перезапустить программу?\n\nФайл сверяется с контрольной суммой релиза. Сейвы и настройки не меняются.",
                         "Обновить", "Отмена") != 0) return;
            updating = true;
            Invalidate();
            Thread t = new Thread(delegate ()
            {
                string error = null;
                try { Updater.Download(exe, Updater.ExeUrl, Updater.ShaUrl, 15000); }
                catch (Exception ex) { error = ex.Message; Log.Write("Обновление: " + ex); }
                try { BeginInvoke(new MethodInvoker(delegate { UpdateDone(exe, error); })); }
                catch (InvalidOperationException) { }
            });
            t.IsBackground = true;
            t.Start();
        }

        void UpdateDone(string exe, string error)
        {
            updating = false;
            if (error != null)
            {
                Invalidate();
                Ask.Info(this, "Обновить не получилось: " + error);
                return;
            }
            try
            {
                using (Process.Start(new ProcessStartInfo(exe, Updater.UpdatedArg))) { }
            }
            catch (Exception ex)
            {
                Log.Write("Новый exe не запустился: " + ex.Message);
                try { Updater.Rollback(exe); } catch (Exception ex2) { Log.Write("Откат обновления: " + ex2.Message); }
                Ask.Info(this, "Новая версия не запустилась, вернул прежнюю: " + ex.Message);
                return;
            }
            Close();
        }

        // ------------------------------------------------------------ card facts (6ж)

        /// <summary>"Прокачка", "Сейв", "Онлайн" for an old version; a value may be null (the row is skipped).</summary>
        string[] CardFacts(GameVersion v, SaveSlot cs, bool downloaded)
        {
            SaveGen g = GenOf(v);
            CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
            string level;
            switch (g)
            {
                case SaveGen.B:
                case SaveGen.C: level = "старая, без престижа: опыт и деньги"; break;
                case SaveGen.D: level = "уровни без престижа"; break;
                case SaveGen.E:
                    level = "с престижем до " + Catalog.MaxPrestige(v, g).ToString(CultureInfo.InvariantCulture) +
                            ", уровень до " + Catalog.MaxLevel(v, g).ToString("#,0", ru);
                    break;
                default: level = null; break;
            }
            string save;
            if (cs != null)
            {
                string n = SlotNumbers(v, cs);
                save = "«" + cs.Name + "»" + (n.Length > 0 ? " · " + n : "");
            }
            else if (downloaded && g != SaveGen.Unknown)
            {
                bool hasOld = g != SaveGen.E && MainOld() != null;
                string kind = SaveKinds.Suggested(g, hasOld);
                string d = SaveKinds.Describe(kind, g, MainOld(), MainProgress());
                save = SaveKinds.Title(kind).ToLowerInvariant() + (d.Length > 0 ? " · " + d : "");
            }
            else save = g == SaveGen.E ? "мой прогресс из актуальной" : "выберете при первом запуске";
            string online = OnlineStatus.Line(OnlineStatus.Best(v.Name, onlineOwn, onlineRepo));
            return new[] { level, save, online };
        }
    }
}

namespace PhasmoLauncher
{
    public partial class MainForm
    {
        bool dedupRunning, dedupRecount;

        bool DedupWanted { get { return Dedup.Enabled(settings); } }

        void ToggleDedup()
        {
            settings.Set("settings", "dedup", DedupWanted ? "0" : "1");
            SaveSettings();
            if (DedupWanted) StartDedup();
            Invalidate();
        }

        /// <summary>After a scan: identical files of the launcher's builds become hard links, in the background (6з).</summary>
        void StartDedup()
        {
            if (readOnly || dedupRunning || !DedupWanted || builds == null || builds.Count < 2 && !dedupRecount) return;
            List<BuildInfo> list = new List<BuildInfo>(builds);
            string busyJob = job != null ? job.Version : null, busyDel = deleting;
            bool recount = dedupRecount;
            dedupRecount = false;
            dedupRunning = true;
            Thread t = new Thread(delegate ()
            {
                int n = 0;
                try
                {
                    n = Dedup.PassAll(list,
                        delegate (string v) { return v == busyJob || v == busyDel; },
                        delegate { return Session.IsRunning() || !DedupWanted; }, recount);
                }
                catch (Exception ex) { Log.Write("Одинаковые файлы: " + ex); }
                try
                {
                    BeginInvoke(new MethodInvoker(delegate
                    {
                        dedupRunning = false;
                        if (n > 0 || recount) ScanAsync();   // own sizes changed
                    }));
                }
                catch (InvalidOperationException) { }
            });
            t.IsBackground = true;
            t.Priority = ThreadPriority.Lowest;
            t.Start();
        }
    }
}
