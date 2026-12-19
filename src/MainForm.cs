using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;

namespace PhasmoLauncher
{
    /// <summary>
    /// Main window: first-run wizard and version library.
    /// The window draws itself (Screens.cs); this file has the frame, mouse, keys and calls into the core.
    /// </summary>
    public partial class MainForm : Form
    {
        public const string AppTitle = "Phasmophobia — старые версии";
        const float TitleH = 44, StatusH = 36;
        const string CurrentRow = "#steam";   // current Steam build that is not in the catalog

        readonly bool readOnly;      // preview mode: writes and starts nothing (for screenshots)
        readonly float k;            // Windows scale: 1 = 100%
        SteamEnv env;
        SaveLayout layout;
        Ini settings;
        List<string> favorites;      // starred versions (Favorites, [favorites] in settings.ini)
        string settingsPath;
        List<DiskChoice> disks = new List<DiskChoice>();
        List<DiskChoice> customDisks = new List<DiskChoice>();
        Dictionary<string, long> diskTotals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        List<BuildInfo> builds = new List<BuildInfo>();
        bool scanning = true;
        DownloadJob job;
        volatile bool pollStop;
        string sessionVersion;
        string sessionSlot;          // the version's save being played (folder)
        bool probeOk;
        bool cloudBusy;
        bool cloudEnabling;          // cloudBusy: the cloud is being turned on (button in settings), otherwise off
        string cloudProgress;
        string cloudError, cloudErrorVersion;              // the cloud wasn't turned off before the game: the reason is shown on the version screen
        bool steamOpen;

        // screen
        bool wizard;
        int wizStep = 1;
        bool wizSingle;              // opened for a single step (drive, from settings or before a download)
        string wizRoot;              // folder chosen on step 2

        int filter;                  // 0: all, 1: starred, 2: downloaded
        string selName;              // selected version or CurrentRow
        float listScroll, listContentH;
        RectangleF listView;
        readonly List<string> order = new List<string>();   // visible list rows, for the arrow keys
        string doneVersion;          // this version's session has just ended
        string doneSlot;             // ...on this save (folder)
        bool doneKept;               // ...a new «Мой сейв + прогресс» made from the game on «Мой сейв»
        string finishedVersion, finishedDir;                // a download has just finished

        enum Over { None, SaveChoice, Settings, Delete, Saves, Edit, Report, Backups }
        Over modal;
        GameVersion pending;         // version we're asking "which save to start from" for

        // version saves: read from disk once, reset after changes, a session, or coming back to the window
        readonly Dictionary<string, List<SaveSlot>> slotCache = new Dictionary<string, List<SaveSlot>>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> slotCurrent = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool previewSlots;           // preview mode: saves are injected (Preview), the disk is not read

        // "Сейвы этой версии" dialog
        GameVersion slotsVersion;
        string slotsPick;            // checked save: written to version.ini on "Готово" or "Играть на этом сейве"
        string slotsRename;          // save whose name is being edited
        string slotsError;
        int slotsFirst;              // first visible list row
        RectangleF slotsView, slotsEditRect;
        TextBox slotsEdit;

        // cloud restore after the game (checkbox on the version card)
        GameVersion cloudThen;       // the cloud is being turned off for this version, then the game starts at once
        string cloudThenSlot;        // save to play afterwards
        bool sessionCloudBack;       // the session was started with the checkbox on
        bool doneCloudBack;          // the finished session had the checkbox on
        DateTime sessionStartUtc;
        CloudBackStatus cloudBack;   // latest state from cloud-back.ini for this session
        bool cloudBackRunning;
        DateTime cloudWatchUntil;
        System.Windows.Forms.Timer cloudTimer;

        // version deletion
        GameVersion delVersion;      // "Удалить X?" dialog
        bool delSave;                // "Удалить и сейв этой версии" checkbox
        string deleting;             // version being deleted right now
        long delDone, delTotal;      // bytes (written by a background thread)
        string deletedVersion, deletedText;

        string notice;
        bool noticeWarn;

        // mouse
        sealed class Hot
        {
            public RectangleF R;
            public string Id;
            public Action Click;
        }
        readonly List<Hot> hots = new List<Hot>();
        string hoverId, pressId;
        bool dragThumb;
        float dragY0, dragScroll0;
        RectangleF thumb;
        RectangleF blinkRect;

        TextBox search;
        System.Windows.Forms.Timer blinkTimer, statusTimer;
        float blinkPhase;

        public MainForm() : this(false) { }

        public MainForm(bool readOnly)
        {
            this.readOnly = readOnly;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            Text = AppTitle;
            // taskbar icon: the same as the exe's (app.ico, embedded at build time)
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            BackColor = Th.Bg;
            ForeColor = Th.Text;
            Font = new Font("Segoe UI", 9F);
            KeyPreview = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            StartPosition = FormStartPosition.CenterScreen;
            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            Size size = new Size(Math.Min(S(1120), wa.Width * 94 / 100), Math.Min(S(720), wa.Height * 94 / 100));
            MinimumSize = new Size(Math.Min(S(960), size.Width), Math.Min(S(660), size.Height));
            ClientSize = size;

            layout = SaveLayout.Real();
            if (!readOnly) Log.Open(layout.DataDir);
            settingsPath = Path.Combine(layout.DataDir, "settings.ini");
            settings = Ini.Load(settingsPath);
            bool favCreated;
            favorites = Favorites.Load(settings, out favCreated);
            if (favCreated) SaveSettings();   // first run: default stars are saved, after that only the user's choice counts
            int keep;
            if (int.TryParse(settings.Get("settings", "backups", "10"), out keep) && keep > 0) layout.BackupsKeep = keep;

            env = SteamEnv.Detect();
            steamOpen = SteamEnv.SteamRunning();
            int start = WizardStart();
            wizard = start > 0;
            wizStep = Math.Max(1, start);
            wizRoot = settings.Get("settings", "downloadRoot");

            search = new TextBox();
            search.BorderStyle = BorderStyle.None;
            search.BackColor = Th.Card;
            search.ForeColor = Th.Text;
            search.Font = Th.F(Face.Body, 14 * k, 400);
            search.TextChanged += delegate { listScroll = 0; Invalidate(); };
            search.HandleCreated += delegate { Native.SendMessage(search.Handle, Native.EM_SETCUEBANNER, (IntPtr)1, "0.10, Willow, кровавая луна…"); };
            Controls.Add(search);
            PlaceSearch();
            SelectDefault();
        }

        int S(float px) { return (int)Math.Round(px * k); }

        /// <summary>Wizard step to start from; 0: no wizard needed.</summary>
        int WizardStart()
        {
            if (env.SteamPath == null || !env.GameInstalled) return 1;
            if (settings.Get("ui", "wizardDone", "") != "1") return 1;
            return 0;
        }

        // ------------------------------------------------------------ window frame

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style |= 0x00020000 | 0x00080000;   // WS_MINIMIZEBOX | WS_SYSMENU: minimize from the taskbar
                cp.ClassStyle |= 0x00020000;           // CS_DROPSHADOW: shadow without the system frame
                return cp;
            }
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int round = 2;                                       // DWMWCP_ROUND (Windows 11)
                DwmSetWindowAttribute(Handle, 33, ref round, 4);
                int border = Th.Line.R | (Th.Line.G << 8) | (Th.Line.B << 16);
                DwmSetWindowAttribute(Handle, 34, ref border, 4);    // thin border color
            }
            catch (Exception) { }   // Windows 10: square corners
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x84, WM_NCLBUTTONDBLCLK = 0xA3;
            if (m.Msg == WM_NCLBUTTONDBLCLK) return;   // double click on the title bar doesn't maximize
            if (m.Msg == WM_NCHITTEST)
            {
                base.WndProc(ref m);
                long lp = m.LParam.ToInt64();
                Point p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                int grip = S(6);
                if (WindowState == FormWindowState.Normal)
                {
                    bool l = p.X < grip, r = p.X >= ClientSize.Width - grip, t = p.Y < grip, b = p.Y >= ClientSize.Height - grip;
                    int ht = t && l ? 13 : t && r ? 14 : b && l ? 16 : b && r ? 17 : l ? 10 : r ? 11 : t ? 12 : b ? 15 : 0;
                    if (ht != 0) { m.Result = (IntPtr)ht; return; }
                }
                if (p.Y < S(TitleH) && HotAt(new PointF(p.X / k, p.Y / k)) == null && modal == Over.None)
                    m.Result = (IntPtr)2;   // HTCAPTION: drag the window by the title bar
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            PlaceSearch();
            Invalidate();
        }

        void PlaceSearch()
        {
            if (search == null) return;
            bool on = !wizard && modal == Over.None;
            if (on)
            {
                int h = search.PreferredHeight;
                search.SetBounds(S(60), S(TitleH + 20 + 21) - h / 2, S(310), h);
            }
            if (search.Visible != on) search.Visible = on;
            PlaceSlotsEdit();
            PlaceEditBoxes();
            PlaceReportBox();
        }

        // ------------------------------------------------------------ mouse and keys

        void AddHot(RectangleF r, string id, Action click)
        {
            Hot h = new Hot();
            h.R = r;
            h.Id = id;
            h.Click = click;
            hots.Add(h);
        }

        bool Hover(string id) { return id != null && id == hoverId; }

        Hot HotAt(PointF p)
        {
            for (int i = hots.Count - 1; i >= 0; i--)
                if (hots[i].R.Contains(p)) return hots[i];
            return null;
        }

        PointF Design(Point p) { return new PointF(p.X / k, p.Y / k); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            PointF p = Design(e.Location);
            if (dragThumb)
            {
                float track = listView.Height - thumb.Height;
                if (track > 0) SetScroll(dragScroll0 + (p.Y - dragY0) * (listContentH - listView.Height) / track);
                return;
            }
            Hot h = HotAt(p);
            string id = h == null ? null : h.Id;
            Cursor = h != null && h.Click != null ? Cursors.Hand : Cursors.Default;
            if (id != hoverId) { hoverId = id; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverId != null) { hoverId = null; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (slotsRename != null) CommitRename();   // click outside the name field
            PointF p = Design(e.Location);
            if (!wizard && modal == Over.None && thumb.Height > 0 && thumb.Contains(p))
            {
                dragThumb = true;
                dragY0 = p.Y;
                dragScroll0 = listScroll;
                return;
            }
            Hot h = HotAt(p);
            pressId = h == null ? null : h.Id;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragThumb) { dragThumb = false; return; }
            Hot h = HotAt(Design(e.Location));
            string pressed = pressId;
            pressId = null;
            if (h != null && h.Id == pressed && h.Click != null) h.Click();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            Hot h = HotAt(Design(e.Location));
            if (h != null && h.Id.StartsWith("row:") && modal == Over.None) DefaultAction();
            else if (h != null && h.Id.StartsWith("slot:row:") && modal == Over.Saves) BeginRename(h.Id.Substring(9));
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (modal == Over.Saves && slotsView.Contains(Design(e.Location)))
            {
                if (slotsRename != null) CommitRename();
                slotsFirst = Math.Max(0, slotsFirst - Math.Sign(e.Delta));   // the top is limited by drawing
                Invalidate();
                return;
            }
            if (modal == Over.Settings && !wizard)
            {
                settingsScroll -= e.Delta / 120f * 64;   // limited by drawing
                Invalidate();
                return;
            }
            if (wizard || modal != Over.None) return;
            if (listView.Contains(Design(e.Location))) SetScroll(listScroll - e.Delta / 120f * 64);
        }

        void SetScroll(float v)
        {
            float max = Math.Max(0, listContentH - listView.Height);
            v = Math.Max(0, Math.Min(max, v));
            if (Math.Abs(v - listScroll) < 0.01f) return;
            listScroll = v;
            Invalidate();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled) return;
            if (modal != Over.None)
            {
                if (modal == Over.Saves && slotsRename != null)
                {
                    // save name field: Enter saves, Esc cancels (no system beep)
                    if (e.KeyCode == Keys.Enter) { CommitRename(); e.Handled = true; e.SuppressKeyPress = true; }
                    else if (e.KeyCode == Keys.Escape) { CancelRename(); e.Handled = true; e.SuppressKeyPress = true; }
                    return;
                }
                if (e.KeyCode == Keys.Escape) { CloseModal(); e.Handled = true; }
                return;
            }
            if (wizard)
            {
                if (e.KeyCode == Keys.Enter && WizardCanNext()) { WizardNext(); e.Handled = true; }
                return;
            }
            if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)
            {
                int i = order.IndexOf(selName);
                i = e.KeyCode == Keys.Up ? Math.Max(0, i - 1) : Math.Min(order.Count - 1, i + 1);
                if (i >= 0 && i < order.Count) Select(order[i], true);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Enter)
            {
                DefaultAction();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Escape && search.Text.Length > 0)
            {
                search.Text = "";
                e.Handled = true;
            }
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            // typing goes straight to the search box
            if (!wizard && modal == Over.None && !search.Focused && !char.IsControl(e.KeyChar))
            {
                search.Focus();
                search.AppendText(e.KeyChar.ToString());
                e.Handled = true;
            }
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            // back from Steam: re-read the cloud setting and the rest
            if (!readOnly && !cloudBusy) RefreshEnv();
        }

        // ------------------------------------------------------------ startup and background

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (!readOnly)
            {
                try
                {
                    string migrated;
                    string r = Session.RecoverIfIdle(layout, out migrated);
                    if (r != null) ShowNotice("Программа вернула ваш сейв после прошлого сеанса: " + r + ".", false);
                    else if (migrated != null)
                        ShowNotice(char.ToUpper(migrated[0]) + migrated.Substring(1) + ". Копия прежнего — в папке бэкапов, «переход».", false);
                }
                catch (Exception ex)
                {
                    Log.Write("Восстановление при старте: " + ex);
                    ShowNotice("Не удалось вернуть сейв после прошлого сеанса: " + ex.Message + " Подробности в log.txt.", true);
                }
                if (Session.IsRunning())
                {
                    JournalInfo j = Journal.Read(layout);
                    SessionStarted(j == null ? null : j.Version, j == null ? null : j.Slot);
                }
                if (CloudBack.IsRunning())
                {
                    sessionStartUtc = DateTime.UtcNow.AddMinutes(-10);
                    StartCloudWatch();
                }
                UpdateShimCopy();
                job = DownloadJob.Load(DownloadIni);
                if (job != null)
                {
                    StartPolling();
                    if (sessionVersion == null) Select(job.Version, true);
                }
                steamOpen = SteamEnv.SteamRunning();

                statusTimer = new System.Windows.Forms.Timer();
                statusTimer.Interval = 5000;
                statusTimer.Tick += delegate
                {
                    bool open = SteamEnv.SteamRunning();
                    if (open != steamOpen) { steamOpen = open; Invalidate(); }
                    // the cloud is being restored by a session not started from this window (or started before it opened)
                    if ((cloudTimer == null || !cloudTimer.Enabled) && CloudBack.IsRunning())
                    {
                        sessionStartUtc = DateTime.UtcNow.AddMinutes(-10);
                        StartCloudWatch();
                    }
                };
                statusTimer.Start();
            }
            blinkTimer = new System.Windows.Forms.Timer();
            blinkTimer.Interval = 80;
            blinkTimer.Tick += delegate
            {
                blinkPhase = (blinkPhase + 0.08f / 1.6f) % 1f;
                if (blinkRect.Width > 0) Invalidate(Scaled(blinkRect));
            };
            if (!readOnly && sessionVersion != null) blinkTimer.Start();
            ScanAsync();
            StartNetCheck();
        }

        Rectangle Scaled(RectangleF r)
        {
            return Rectangle.FromLTRB((int)Math.Floor(r.Left * k) - 1, (int)Math.Floor(r.Top * k) - 1,
                                      (int)Math.Ceiling(r.Right * k) + 1, (int)Math.Ceiling(r.Bottom * k) + 1);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            pollStop = true;
            if (blinkTimer != null) blinkTimer.Stop();
            if (cloudTimer != null) cloudTimer.Stop();
            if (statusTimer != null) statusTimer.Stop();
            base.OnFormClosed(e);
        }

        string DownloadIni { get { return Path.Combine(layout.DataDir, "download.ini"); } }

        void ScanAsync()
        {
            scanning = true;
            SteamEnv e = env;
            List<string> extra = CustomRoots();
            Thread t = new Thread(delegate ()
            {
                List<DiskChoice> d = Builds.ListDisks(e);
                List<DiskChoice> custom = new List<DiskChoice>();
                foreach (string root in extra)
                {
                    bool dup = false;
                    foreach (DiskChoice x in d) if (FileUtil.SamePath(x.Root, root)) dup = true;
                    if (!dup) custom.Add(Builds.CustomDisk(root));
                }
                Dictionary<string, long> totals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                foreach (DiskChoice x in d)
                {
                    try { totals[x.Drive] = new DriveInfo(x.Drive).TotalSize; }
                    catch (Exception) { }
                }
                foreach (DiskChoice x in custom)
                {
                    try { if (!totals.ContainsKey(x.Drive)) totals[x.Drive] = new DriveInfo(x.Drive).TotalSize; }
                    catch (Exception) { }
                }
                List<BuildInfo> b = Builds.Scan(Builds.CandidateRoots(e, extra));
                Dictionary<string, BuildFacts> bf = DetectAll(b);
                Dictionary<string, ProfileInfo> pf;
                Dictionary<string, VoiceInfo> vf = FixesAll(b, out pf);
                foreach (BuildInfo x in b)
                {
                    // builds moved by hand have no build.ini: compute the size ourselves (read-only)
                    if (x.Size < 0)
                    {
                        try { x.Size = FileUtil.DirSize(x.Dir); }
                        catch (Exception) { }
                    }
                }
                try
                {
                    BeginInvoke(new MethodInvoker(delegate
                    {
                        disks = d;
                        customDisks = custom;
                        diskTotals = totals;
                        builds = b;
                        foreach (KeyValuePair<string, BuildFacts> x in bf) facts[x.Key] = x.Value;
                        if (!readOnly) { voices = vf; profiles = pf; }
                        scanning = false;
                        VoiceAfterScan();
                        OfferFixes();
                        StartDedup();
                        if (wizRoot == null && Builds.DefaultDisk(disks) != null) wizRoot = Builds.DefaultDisk(disks).Root;
                        if (selName == null) SelectDefault();
                        Invalidate();
                    }));
                }
                catch (InvalidOperationException) { }
            });
            t.IsBackground = true;
            t.Start();
        }

        /// <summary>For screenshots: waits for the background drive and build scan.</summary>
        public bool ScanFinished { get { return !scanning; } }
        public bool CurrentRowSelected { get { return selName == CurrentRow; } }   // tests

        List<string> CustomRoots()
        {
            List<string> r = new List<string>();
            foreach (string s in settings.Get("settings", "customRoots", "").Split(';'))
                if (s.Trim().Length > 0) r.Add(s.Trim());
            return r;
        }

        /// <summary>Drives and custom folders available for downloads.</summary>
        List<DiskChoice> DiskCards()
        {
            List<DiskChoice> r = new List<DiskChoice>(disks);
            r.AddRange(customDisks);
            return r;
        }

        /// <summary>Where to download: the choice from settings or the default drive.</summary>
        string SelectedRoot
        {
            get
            {
                string saved = settings.Get("settings", "downloadRoot");
                if (!string.IsNullOrEmpty(saved)) return saved;
                DiskChoice def = Builds.DefaultDisk(disks);
                return def == null ? null : def.Root;
            }
        }

        string PickFolder()
        {
            using (FolderBrowserDialog f = new FolderBrowserDialog())
            {
                f.Description = "Папка для версий. Внутри появится подпапка PhasmoLauncher.";
                if (f.ShowDialog(this) != DialogResult.OK) return null;
                string root = Path.Combine(f.SelectedPath, Builds.FolderName);
                try
                {
                    DriveInfo d = new DriveInfo(Path.GetPathRoot(root));
                    if (d.DriveType != DriveType.Fixed || (d.DriveFormat != "NTFS" && d.DriveFormat != "ReFS"))
                    {
                        Ask.Info(this, "Нужен локальный диск NTFS: сетевые диски не подходят, а FAT32 не держит файлы больше 4 ГБ.");
                        return null;
                    }
                }
                catch (Exception ex)
                {
                    Ask.Info(this, "Не удалось проверить диск: " + ex.Message);
                    return null;
                }
                return root;
            }
        }

        void OtherFolder()
        {
            string root = PickFolder();
            if (root == null) return;
            List<string> roots = CustomRoots();
            bool dup = false;
            foreach (string r in roots) if (FileUtil.SamePath(r, root)) dup = true;
            if (!dup) roots.Add(root);
            settings.Set("settings", "customRoots", string.Join(";", roots.ToArray()));
            SaveSettings();
            wizRoot = root;
            ScanAsync();
            Invalidate();
        }

        void SaveSettings()
        {
            if (readOnly) return;
            try { settings.Save(settingsPath); }
            catch (Exception ex) { Log.Write("settings.ini: " + ex.Message); }
        }

        void RefreshEnv()
        {
            env = SteamEnv.Detect();
            if (!readOnly) steamOpen = SteamEnv.SteamRunning();
            ResetSlots();   // a save may have been restored from the Recycle Bin or deleted by hand
            Invalidate();
        }

        void ShowNotice(string text, bool warn)
        {
            notice = text;
            noticeWarn = warn;
            Invalidate();
        }

        // ------------------------------------------------------------ wizard

        void OpenWizard(int step, bool single)
        {
            modal = Over.None;
            wizard = true;
            wizStep = step;
            wizSingle = single;
            if (step == 2) wizRoot = SelectedRoot;
            PlaceSearch();
            Invalidate();
        }

        bool WizardCanNext()
        {
            if (wizStep == 1) return env.SteamPath != null;
            return wizRoot != null;
        }

        void WizardNext()
        {
            if (!WizardCanNext()) return;
            if (wizStep == 2)
            {
                settings.Set("settings", "downloadRoot", wizRoot);
                settings.Set("ui", "wizardDone", "1");
                SaveSettings();
                CloseWizard();
                return;
            }
            if (wizSingle) { CloseWizard(); return; }
            wizStep++;
            if (wizRoot == null) wizRoot = SelectedRoot;
            Invalidate();
        }

        void WizardBack()
        {
            if (wizSingle || wizStep == 1) { if (wizSingle) CloseWizard(); return; }
            wizStep--;
            Invalidate();
        }

        void CloseWizard()
        {
            wizard = false;
            wizSingle = false;
            PlaceSearch();
            Invalidate();
        }

        // ------------------------------------------------------------ list

        BuildInfo BuildFor(GameVersion v)
        {
            if (v == null) return null;
            foreach (BuildInfo b in builds)
                if (string.Equals(b.Version, v.Name, StringComparison.OrdinalIgnoreCase)) return b;
            return null;
        }

        bool IsInstalled(GameVersion v)
        {
            GameVersion iv = env.InstalledVersion;
            return v != null && iv != null && iv.Name == v.Name;
        }

        /// <summary>Whether the list has a "Steam · текущая" row (a Steam build not in the catalog).</summary>
        bool HasUnknownCurrent { get { return env.GameInstalled && env.InstalledVersion == null; } }

        GameVersion Selected { get { return selName == null || selName == CurrentRow ? null : Catalog.Find(selName); } }

        void Select(string name, bool scrollTo)
        {
            if (name != selName)
            {
                if (finishedVersion != null && name != finishedVersion) finishedVersion = finishedDir = null;
                if (doneVersion != null && name != doneVersion) doneVersion = null;
                if (deletedVersion != null && name != deletedVersion) deletedVersion = deletedText = null;
            }
            selName = name;
            if (scrollTo) scrollPending = true;
            Invalidate();
        }

        bool scrollPending;

        void SelectDefault()
        {
            if (sessionVersion != null) { Select(sessionVersion, true); return; }
            if (job != null) { Select(job.Version, true); return; }
            foreach (GameVersion v in Catalog.All)
                if (!IsInstalled(v) && BuildFor(v) != null) { Select(v.Name, true); return; }
            if (scanning) return;   // downloaded builds are still being scanned; select once they are found
            if (env.InstalledVersion != null) Select(env.InstalledVersion.Name, true);
            else if (HasUnknownCurrent) Select(CurrentRow, true);
            else Select(Catalog.All[0].Name, true);
        }

        static bool Matches(GameVersion v, string q)
        {
            StringComparison c = StringComparison.OrdinalIgnoreCase;
            string text = v.Name + " " + v.Date + " " + v.Description;
            foreach (string word in q.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string w = word;
                // "кровавая луна" matches "кровавой луны": word endings are dropped for letter-only words
                bool letters = true;
                foreach (char ch in w) if (!char.IsLetter(ch)) letters = false;
                if (letters && w.Length >= 4) w = w.Substring(0, Math.Max(3, w.Length - 2));
                if (text.IndexOf(w, c) < 0) return false;
            }
            return true;
        }

        void DefaultAction()
        {
            if (wizard || modal != Over.None) return;
            if (selName == CurrentRow) { PlayCurrent(); return; }
            GameVersion v = Selected;
            if (v == null) return;
            if (deletedVersion == v.Name) { deletedVersion = null; DownloadVersion(v); }
            else if (IsInstalled(v)) PlayCurrent();
            else if (BuildFor(v) != null) PlayVersion(v);
            else if (job == null) DownloadVersion(v);
        }

        void OpenVersionFolder(GameVersion v)
        {
            if (v == null || IsInstalled(v)) { OpenPath(env.GameDir, true); return; }
            BuildInfo b = BuildFor(v);
            if (b != null) OpenPath(b.Dir, true);
        }

        // ------------------------------------------------------------ cloud

        /// <summary>Settings button: turn the game's cloud off or on by hand (asks first).</summary>
        void ToggleCloud()
        {
            if (env.CloudEnabled == null) { RefreshEnv(); return; }
            SetCloud(env.CloudEnabled == false, true, null, null);
        }

        /// <summary>
        /// Closes Steam, sets cloudenabled = 0/1, starts Steam. With then, the cloud is turned off before playing this version:
        /// no question; then waits until Steam signs in (SteamEnv.WaitReady) and starts the game at once.
        /// On failure the reason is shown on the version screen and the game doesn't start.
        /// </summary>
        void SetCloud(bool enable, bool ask, GameVersion then, string thenSlot)
        {
            if (cloudBusy) return;
            if (then != null)
            {
                // show the version card: it has the cloud-off status line (not "Игра закрыта" or download step 3)
                if (doneVersion == then.Name) doneVersion = null;
                if (finishedVersion == then.Name) finishedVersion = finishedDir = null;
                cloudError = cloudErrorVersion = null;
            }
            string refuse = job != null || sessionVersion != null || deleting != null ? "пока идёт загрузка, удаление или игра, Steam перезапускать нельзя."
                : CloudBack.IsRunning() ? "Steam ещё перезапускается после прошлой игры. Подождите 1–2 минуты."
                : env.SteamPath == null || env.CloudConfigPath == null ? "не найден аккаунт Steam. Запустите Steam, войдите в аккаунт и попробуйте снова."
                : null;
            if (refuse != null)
            {
                if (then != null) { cloudError = "Облако Steam не выключено: " + refuse; cloudErrorVersion = then.Name; Invalidate(); }
                else Ask.Info(this, char.ToUpper(refuse[0]) + refuse.Substring(1));
                return;
            }
            if (ask)
            {
                int a = Ask.Show(this,
                    "Программа закроет Steam, " + (enable ? "включит" : "выключит") + " облако для Phasmophobia в его настройках и запустит Steam снова.\n\n" +
                    "Steam запускается 1–2 минуты. Другие игры и загрузки в Steam на это время остановятся.",
                    enable ? "Включить облако" : "Выключить облако", "Отмена");
                if (a != 0) return;
            }

            cloudThen = then;
            cloudThenSlot = thenSlot;
            cloudEnabling = enable;
            cloudBusy = true;
            cloudProgress = "Закрываю Steam…";
            if (then != null) Log.Write("Играть " + then.Name + ": облако включено — выключаю (Steam перезапустится)");
            Invalidate();
            string dataDir = layout.DataDir;
            bool wait = then != null;
            Thread t = new Thread(delegate ()
            {
                string error = null;
                SteamStartException down = null;   // Steam was closed and didn't start again
                Action<string> progress = delegate (string s)
                {
                    try { BeginInvoke(new MethodInvoker(delegate { cloudProgress = s; Invalidate(); })); }
                    catch (InvalidOperationException) { }
                };
                try
                {
                    SteamStart started = SteamEnv.SetCloudWithRestart(dataDir, enable, progress);
                    if (wait)
                    {
                        progress("Жду, пока Steam войдёт в аккаунт…");
                        string why;
                        if (!SteamEnv.WaitReady(started, 180, out why)) error = why;
                    }
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    Log.Write("Облако: " + ex);
                    down = ex as SteamStartException;
                    if (down != null && !down.SteamClosed) down = null;
                }
                try
                {
                    BeginInvoke(new MethodInvoker(delegate
                    {
                        cloudBusy = false;
                        cloudProgress = null;
                        GameVersion next = cloudThen;
                        string slot = cloudThenSlot;
                        cloudThen = null;
                        RefreshEnv();
                        if (error == null && env.CloudEnabled != enable)
                            error = "после перезапуска Steam облако всё ещё " + (enable ? "выключено" : "включено") + ".";
                        if (down != null)
                        {
                            // Steam is closed now: say so plainly, the user has to start it
                            string state = down.CloudWritten ? " Облако Steam для Phasmophobia уже " + (enable ? "включено" : "выключено") + "." : "";
                            if (next != null)
                            {
                                cloudError = down.Message + state + " Когда Steam запустится, нажмите «Играть» ещё раз.";
                                cloudErrorVersion = next.Name;
                                Log.Write("Играть " + next.Name + ": " + cloudError);
                            }
                            else Ask.Info(this, down.Message + state);
                        }
                        else if (error != null)
                        {
                            if (next != null)
                            {
                                cloudError = "Облако Steam не выключено, игра не запущена: " + error.TrimEnd('.') + ". " +
                                             "Можно выключить вручную: Steam → Библиотека → Phasmophobia → Свойства → Общие → Steam Cloud.";
                                cloudErrorVersion = next.Name;
                                Log.Write("Играть " + next.Name + ": " + cloudError);
                            }
                            else Ask.Info(this, "Не получилось: " + error);
                        }
                        else if (next != null) Launch(next, slot);
                        Invalidate();
                    }));
                }
                catch (InvalidOperationException) { }
            });
            t.IsBackground = true;
            t.Start();
        }

        bool CloudBackWanted { get { return settings.Get("settings", "cloudBack", "0") == "1"; } }
        bool StatsSyncWanted { get { return settings.Get("settings", "statsSync", "0") == "1"; } }
        bool SettingsFromMainWanted { get { return settings.Get("settings", "settingsFromMain", "1") != "0"; } }

        /// <summary>A settings checkbox: saved at once.</summary>
        void Flip(string key, bool now)
        {
            settings.Set("settings", key, now ? "0" : "1");
            SaveSettings();
            Invalidate();
        }

        void ToggleSettingsFromMain() { Flip("settingsFromMain", SettingsFromMainWanted); }

        void ToggleStatsSync() { Flip("statsSync", StatsSyncWanted); }

        bool IsFav(GameVersion v) { return v != null && favorites.Contains(v.Name); }

        /// <summary>Star in a list row, or the star button in the right pane.</summary>
        void ToggleFav(string version)
        {
            bool on = Favorites.Toggle(settings, favorites, version);
            SaveSettings();
            Log.Write((on ? "В лучшие: " : "Из лучших: ") + version);
            Invalidate();
        }

        void ToggleCloudBack() { Flip("cloudBack", CloudBackWanted); }

        void StartCloudWatch()
        {
            cloudWatchUntil = DateTime.UtcNow.AddSeconds(30);
            if (cloudTimer == null)
            {
                cloudTimer = new System.Windows.Forms.Timer();
                cloudTimer.Interval = 1000;
                cloudTimer.Tick += delegate { CloudTick(); };
            }
            cloudTimer.Start();
            CloudTick();
        }

        /// <summary>Once a second while a session restores the cloud: read cloud-back.ini.</summary>
        void CloudTick()
        {
            cloudBackRunning = CloudBack.IsRunning();
            CloudBackStatus s = CloudBack.Read(layout.DataDir);
            if (s != null && s.Utc >= sessionStartUtc) cloudBack = s;
            bool settled = cloudBack != null && cloudBack.Final;
            if (!cloudBackRunning && (settled || DateTime.UtcNow > cloudWatchUntil))
            {
                cloudTimer.Stop();
                RefreshEnv();
            }
            Invalidate();
        }

        // ------------------------------------------------------------ launch via Steam (optional)

        bool SteamModeWanted { get { return settings.Get("settings", "launch", "direct") == "steam"; } }

        bool SteamModeActive
        {
            get { return SteamModeWanted && env.GameInstalled && (env.SteamModeConfigured || probeOk); }
        }

        void EnableSteamMode()
        {
            if (!env.GameInstalled) { Ask.Info(this, "Запуск через Steam работает, только когда игра установлена в Steam."); return; }
            if (!env.SteamModeConfigured && !SetupSteamMode()) return;
            settings.Set("settings", "launch", "steam");
            SaveSettings();
            RefreshEnv();
        }

        void DisableSteamMode()
        {
            settings.Set("settings", "launch", "direct");
            SaveSettings();
            RefreshEnv();
            UnsetHelp();
        }

        bool SetupSteamMode()
        {
            try
            {
                CopySelfTo(env.ShimExe);
            }
            catch (Exception ex)
            {
                Ask.Info(this, "Не удалось положить копию программы в папку Steam:\n" + ex.Message);
                return false;
            }
            CopyText(env.ShimLaunchOptions);
            Ask.Info(this,
                "Строка скопирована в буфер обмена:\n\n" + env.ShimLaunchOptions + "\n\n" +
                "В Steam: Phasmophobia → Свойства → Общие → «Параметры запуска» → вставить (Ctrl+V) и закрыть окно свойств.\n\n" +
                "Потом нажмите «Проверить»: Steam на секунду покажет «в игре», а сама игра не запустится.");
            RefreshEnv();
            return true;
        }

        void ProbeSteamMode()
        {
            if (sessionVersion != null || SaveSwap.GameRunning()) { Ask.Info(this, "Сейчас идёт игра."); return; }
            RefreshEnv();
            string warn = env.SteamModeConfigured ? ""
                : "\n\nВ настройках Steam строки пока не видно (Steam мог ещё не записать её на диск). Если строку не вставили, Steam просто запустит текущую версию игры.";
            int a = Ask.Show(this, "Программа попросит Steam запустить Phasmophobia. Если строка в параметрах запуска есть, Steam на секунду покажет «в игре», а игра не запустится." + warn,
                "Проверить", "Отмена");
            if (a != 0) return;
            try
            {
                if (env.ShimExe != null && !File.Exists(env.ShimExe)) CopySelfTo(env.ShimExe);
                string probe = Session.ProbePath(layout.DataDir);
                if (File.Exists(probe)) File.Delete(probe);
                PlayRequest r = new PlayRequest();
                r.Action = "probe";
                r.CreatedUtc = DateTime.UtcNow;
                r.Save(layout.DataDir);
                SteamEnv.OpenUrl("steam://rungameid/" + Catalog.AppId);
            }
            catch (Exception ex) { Ask.Info(this, "Не получилось: " + ex.Message); return; }

            DateTime until = DateTime.UtcNow.AddSeconds(60);
            System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
            timer.Interval = 1000;
            timer.Tick += delegate
            {
                string probe = Session.ProbePath(layout.DataDir);
                if (File.Exists(probe))
                {
                    timer.Stop();
                    probeOk = true;
                    RefreshEnv();
                    ShowNotice("Запуск через Steam работает: Steam запустил программу (" + Ini.Load(probe).Get("probe", "time", "") + ").", false);
                }
                else if (DateTime.UtcNow > until)
                {
                    timer.Stop();
                    string req = PlayRequest.PathIn(layout.DataDir);
                    if (File.Exists(req)) File.Delete(req);
                    Ask.Info(this, "Steam не запустил программу за минуту. Проверьте строку в параметрах запуска Phasmophobia.");
                }
            };
            timer.Start();
        }

        void UnsetHelp()
        {
            Ask.Info(this,
                "Старые версии запускаются напрямую.\n\n" +
                "Строку в параметрах запуска Steam можно оставить: она только проверяет сейв перед обычной игрой. " +
                "Чтобы убрать её: Steam → Phasmophobia → Свойства → Общие → «Параметры запуска» → стереть строку.\n\n" +
                "Важно: если удалить папку " + Path.GetDirectoryName(env.ShimExe ?? "") +
                ", Steam не запустит игру, пока строку не очистить.");
        }

        void CopySelfTo(string target)
        {
            string self = Application.ExecutablePath;
            if (FileUtil.SamePath(self, target)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            string tmp = target + ".new";
            File.Copy(self, tmp, true);
            if (File.Exists(target)) File.Replace(tmp, target, null);
            else File.Move(tmp, target);
            Log.Write("Копия программы обновлена: " + target);
        }

        /// <summary>The window updates the copy in the Steam folder itself when no session is running.</summary>
        void UpdateShimCopy()
        {
            if (env.ShimExe == null || !env.SteamModeConfigured || sessionVersion != null || Session.IsRunning()) return;
            try
            {
                string self = Application.ExecutablePath;
                if (FileUtil.SamePath(self, env.ShimExe)) return;
                if (File.Exists(env.ShimExe) && SameBytes(self, env.ShimExe)) return;
                CopySelfTo(env.ShimExe);
            }
            catch (Exception ex) { Log.Write("Копия программы в папке Steam: " + ex.Message); }
        }

        static bool SameBytes(string a, string b)
        {
            if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
            using (SHA1 sha = SHA1.Create())
                return Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(a))) == Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(b)));
        }

        // ------------------------------------------------------------ game

        void PlayCurrent()
        {
            if (sessionVersion != null || Session.IsRunning()) { Ask.Info(this, "Сейчас идёт игра в старую версию."); return; }
            if (readOnly) return;
            SteamEnv.OpenUrl("steam://rungameid/" + Catalog.AppId);
        }

        void PlayVersion(GameVersion v)
        {
            if (readOnly || v == null) return;
            if (updating) { Ask.Info(this, "Идёт обновление лаунчера, подождите несколько секунд."); return; }
            if (sessionVersion != null || Session.IsRunning()) { Ask.Info(this, "Игра уже идёт."); return; }
            BuildInfo b = BuildFor(v);
            if (b == null) return;
            if (SaveSwap.GameRunning()) { Ask.Info(this, "Phasmophobia уже запущена. Закройте её и попробуйте ещё раз."); return; }
            if (!File.Exists(b.Exe)) { Ask.Info(this, "Нет файла " + b.Exe); return; }
            if (deleting == v.Name) return;
            if (voiceBusy == v.Name) return;
            if (cloudBusy) return;
            if (CloudBack.IsRunning()) { Ask.Info(this, "Steam ещё перезапускается после прошлой игры: программа возвращает облако. Подождите 1–2 минуты."); return; }

            ResetSlots();
            SaveSlot cur = CurrentSlot(v.Name);
            if (cur == null)
            {
                // first run of a version: «Мой прогресс» / «Стандартный 666» / «Новая игра (бомж)» (SaveUi.FirstRun)
                FirstRun(v);
                return;
            }
            Launch(v, cur.Id);
        }

        /// <summary>
        /// Launch after all questions. If the game's cloud is on, turn it off first without asking (otherwise the old save would go
        /// to the cloud): Steam restarts and the game starts once it signs in. The restore checkbox doesn't matter here.
        /// </summary>
        void Launch(GameVersion v, string slot)
        {
            RefreshEnv();
            if (env.CloudEnabled != false) { SetCloud(false, false, v, slot); return; }
            cloudError = cloudErrorVersion = null;
            StartPlay(v, slot);
        }

        void CloseModal()
        {
            modal = Over.None;
            pending = null;
            settingsScroll = 0;
            slotsVersion = null;
            slotsRename = null;
            slotsError = null;
            editVersion = null;
            editSlot = editError = null;
            PlaceEditBoxes();
            reportRect = RectangleF.Empty;
            PlaceSearch();
            Invalidate();
        }

        void StartPlay(GameVersion v, string slot)
        {
            BuildInfo b = BuildFor(v);
            if (b == null || readOnly || updating) return;
            try
            {
                if (SteamModeActive)
                {
                    UpdateShimCopy();
                    PlayRequest r = new PlayRequest();
                    r.Version = v.Name;
                    r.Build = b.Dir;
                    r.Slot = slot;
                    r.CloudBack = CloudBackWanted;
                    r.CreatedUtc = DateTime.UtcNow;
                    r.Save(layout.DataDir);
                    Log.Write("Играть " + v.Name + " через Steam");
                    sessionCloudBack = r.CloudBack;
                    sessionStartUtc = DateTime.UtcNow;
                    SteamEnv.OpenUrl("steam://rungameid/" + Catalog.AppId);
                    WaitForSteamSession(v.Name, slot);
                }
                else
                {
                    bool back = CloudBackWanted;
                    string args = "--session " + Fmt.QuoteArg(v.Name) + " --build " + Fmt.QuoteArg(b.Dir) + " --slot " + Fmt.QuoteArg(slot) +
                                  (back ? " --cloud-back" : "");
                    ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, args);
                    psi.UseShellExecute = false;
                    Log.Write("Играть " + v.Name + " напрямую" + (back ? ", потом вернуть облако" : ""));
                    sessionCloudBack = back;
                    sessionStartUtc = DateTime.UtcNow;
                    Process p = Process.Start(psi);
                    SessionStartedNoWatch(v.Name, slot);
                    WatchSession(p);
                }
            }
            catch (Exception ex)
            {
                Log.Write("Запуск: " + ex);
                Ask.Info(this, "Не удалось запустить: " + ex.Message);
            }
        }

        // Steam starts the shim within 1-3 seconds: wait until it takes the session lock.
        void WaitForSteamSession(string version, string slot)
        {
            DateTime until = DateTime.UtcNow.AddMinutes(2);
            System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
            timer.Interval = 1000;
            timer.Tick += delegate
            {
                if (Session.IsRunning())
                {
                    timer.Stop();
                    SessionStarted(version, slot);
                }
                else if (DateTime.UtcNow > until)
                {
                    timer.Stop();
                    ShowNotice("Steam не запустил игру за 2 минуты. Запрос на запуск " + version + " отменён.", true);
                }
            };
            timer.Start();
        }

        void SessionStartedNoWatch(string version, string slot)
        {
            sessionVersion = string.IsNullOrEmpty(version) ? "?" : version;
            sessionSlot = string.IsNullOrEmpty(slot) ? null : slot;
            doneVersion = doneSlot = null;
            if (blinkTimer != null) blinkTimer.Start();   // blinking "Идёт игра" dot
            Select(sessionVersion, true);
        }

        /// <summary>A session is running: wait for its lock in a background thread (no polling).</summary>
        void SessionStarted(string version, string slot)
        {
            SessionStartedNoWatch(version, slot);
            WatchSession(null);
        }

        /// <summary>
        /// The session ends when its lock is released (the process may still be restoring the cloud after that).
        /// p is the session process just started: it doesn't take the lock at once, so wait until it does or exits.
        /// </summary>
        void WatchSession(Process p)
        {
            Thread t = new Thread(delegate ()
            {
                if (p != null)
                {
                    using (p)
                        while (!Session.IsRunning())
                            if (p.WaitForExit(200)) break;
                }
                using (Mutex m = new Mutex(false, Session.MutexName))
                {
                    Locks.TryTake(m, Timeout.Infinite);
                    m.ReleaseMutex();
                }
                try { BeginInvoke(new MethodInvoker(SessionEnded)); }
                catch (InvalidOperationException) { }
            });
            t.IsBackground = true;
            t.Start();
        }

        /// <summary>
        /// The record of the session this window started, or null: an early refusal (another session, the game or the cloud on)
        /// writes none, and the file left is the previous game's.
        /// </summary>
        SessionRecord EndedRecord()
        {
            SessionRecord r = SessionRecord.Load(layout);
            if (r == null || sessionStartUtc == DateTime.MinValue) return r;
            return r.Started.ToUniversalTime() >= sessionStartUtc.AddSeconds(-2) ? r : null;   // "started" is written to the second
        }

        void SessionEnded()
        {
            string ended = sessionVersion, endedSlot = sessionSlot;
            sessionVersion = sessionSlot = null;
            if (blinkTimer != null) blinkTimer.Stop();
            if (Journal.Exists(layout))
            {
                try
                {
                    string migrated;
                    string r = Session.RecoverIfIdle(layout, out migrated);
                    if (r != null) ShowNotice("Сеанс завершился с ошибкой, программа вернула ваш сейв: " + r + ".", true);
                }
                catch (Exception ex) { ShowNotice("Не удалось вернуть сейв: " + ex.Message, true); }
            }
            ResetSlots();
            if (ended != null && ended == selName)
            {
                doneVersion = ended;
                doneRecord = EndedRecord();   // read once: the line above the card is painted on every hover
                SaveSlot ds = endedSlot != null ? SlotById(ended, endedSlot) : CurrentSlot(ended);
                bool kept = false;
                if (ds != null && ds.IsMine)
                {
                    // the game went into a new «Мой сейв + прогресс»
                    SessionRecord r = doneRecord;
                    string kid;
                    if (r != null && r.Extra.TryGetValue("kept", out kid) && SlotById(ended, kid) != null) { ds = SlotById(ended, kid); kept = true; }
                }
                doneSlot = ds == null ? null : ds.Id;
                doneKept = kept;
            }
            doneCloudBack = sessionCloudBack;
            ReloadOnline();
            cloudBack = null;
            if (sessionCloudBack) StartCloudWatch();
            sessionCloudBack = false;
            RefreshEnv();
        }

        // ------------------------------------------------------------ version saves

        /// <summary>The version's saves (by creation time). Read from disk once until ResetSlots; on error, an empty list.</summary>
        List<SaveSlot> SlotsOf(string version)
        {
            List<SaveSlot> r;
            if (version == null) return new List<SaveSlot>();
            if (slotCache.TryGetValue(version, out r)) return r;
            if (previewSlots) return new List<SaveSlot>();
            string cur = null;
            try
            {
                r = Slots.List(layout, version);
                cur = Slots.CurrentId(layout, version);
            }
            catch (Exception ex)
            {
                Log.Write("Сейвы " + version + ": " + ex.Message);
                r = new List<SaveSlot>();
            }
            slotCache[version] = r;
            slotCurrent[version] = cur;
            return r;
        }

        /// <summary>The version's selected save (version.ini); null: no saves.</summary>
        SaveSlot CurrentSlot(string version)
        {
            List<SaveSlot> all = SlotsOf(version);
            string cur;
            slotCurrent.TryGetValue(version, out cur);
            foreach (SaveSlot s in all) if (s.Id == cur) return s;
            return all.Count > 0 ? all[0] : null;
        }

        SaveSlot SlotById(string version, string id)
        {
            if (id == null) return null;
            foreach (SaveSlot s in SlotsOf(version)) if (s.Id == id) return s;
            return null;
        }

        /// <summary>Re-read saves on the next paint (after changes, a session, coming back to the window).</summary>
        void ResetSlots()
        {
            if (previewSlots) return;
            slotCache.Clear();
            slotCurrent.Clear();
        }

        /// <summary>"1 сейв", "3 сейва", "5 сейвов".</summary>
        static string SlotCount(int n)
        {
            int d = n % 10, h = n % 100;
            string w = d == 1 && h != 11 ? "сейв" : d >= 2 && d <= 4 && (h < 12 || h > 14) ? "сейва" : "сейвов";
            return n + " " + w;
        }

        /// <summary>"Сменить": opens the "Сейвы этой версии" dialog (with «Мой сейв» once it can be built).</summary>
        void OpenSlots(GameVersion v)
        {
            if (v == null) return;
            if (!readOnly && (sessionVersion != null || Session.IsRunning())) { Ask.Info(this, "Сейчас идёт игра: сейвы можно менять после неё."); return; }
            ResetSlots();
            EnsureMine(v);
            SaveSlot cur = CurrentSlot(v.Name);
            slotsVersion = v;
            slotsPick = cur == null ? null : cur.Id;
            slotsRename = null;
            slotsError = null;
            slotsFirst = 0;
            modal = Over.Saves;
            PlaceSearch();
            Invalidate();
        }

        /// <summary>Changes saves from the dialog. Errors show as a red line at the bottom; the list is re-read either way.</summary>
        bool SlotOp(Action op)
        {
            if (readOnly) return false;
            slotsError = null;
            bool ok = true;
            try { op(); }
            catch (Exception ex)
            {
                ok = false;
                slotsError = ex.Message;
                Log.Write("Сейвы " + (slotsVersion == null ? "?" : slotsVersion.Name) + ": " + ex.Message);
            }
            ResetSlots();
            if (slotsVersion != null && SlotById(slotsVersion.Name, slotsPick) == null)
            {
                SaveSlot cur = CurrentSlot(slotsVersion.Name);
                slotsPick = cur == null ? null : cur.Id;
            }
            Invalidate();
            return ok;
        }

        /// <summary>"Новый сейв: Пустой / Копия вашего основного": creates and checks it.</summary>
        void SlotNew(bool fromMain)
        {
            GameVersion v = slotsVersion;
            if (v == null) return;
            SlotOp(delegate
            {
                SaveSlot s = fromMain ? Slots.CreateFromMain(layout, v.Name, null, false) : Slots.CreateEmpty(layout, v.Name, null, false);
                slotsPick = s.Id;
                slotsFirst = int.MaxValue;   // show the new one: it is last in the list
            });
        }

        void SlotCopy(string id)
        {
            GameVersion v = slotsVersion;
            if (v == null) return;
            SlotOp(delegate
            {
                Slots.CreateCopy(layout, v.Name, id, false);
                slotsFirst = int.MaxValue;
            });
        }

        void SlotDelete(string id)
        {
            GameVersion v = slotsVersion;
            if (v == null || id == slotsPick) return;
            SlotOp(delegate
            {
                // the save selected in version.ini can't be deleted: write the checked one first
                if (slotsPick != null && Slots.CurrentId(layout, v.Name) == id) Slots.Select(layout, v.Name, slotsPick);
                Slots.Delete(layout, v.Name, id);
            });
        }

        /// <summary>Double click on a save: name field over the row.</summary>
        void BeginRename(string id)
        {
            SaveSlot s = slotsVersion == null ? null : SlotById(slotsVersion.Name, id);
            if (s == null || s.IsMine) return;
            if (slotsEdit == null)
            {
                slotsEdit = new TextBox();
                slotsEdit.BorderStyle = BorderStyle.None;
                slotsEdit.BackColor = Th.Bg;
                slotsEdit.ForeColor = Th.Text;
                slotsEdit.Font = Th.F(Face.Body, 15 * k, 600);
                slotsEdit.MaxLength = Slots.NameMax;
                slotsEdit.Visible = false;
                // in preview (screenshots) the window is inactive and loses focus at once, so the field isn't closed there
                slotsEdit.LostFocus += delegate { if (slotsRename != null && !readOnly) CommitRename(); };
                Controls.Add(slotsEdit);
            }
            slotsRename = id;
            slotsEdit.Text = s.Name;
            slotsError = null;
            Invalidate();   // the field position is known after the row is drawn (PlaceSlotsEdit)
        }

        void PlaceSlotsEdit()
        {
            if (slotsEdit == null) return;
            bool on = modal == Over.Saves && slotsRename != null && slotsEditRect.Width > 0;
            if (on)
            {
                int h = slotsEdit.PreferredHeight;
                Rectangle want = new Rectangle(S(slotsEditRect.X), S(slotsEditRect.Y + slotsEditRect.Height / 2) - h / 2, S(slotsEditRect.Width), h);
                if (slotsEdit.Bounds != want) slotsEdit.Bounds = want;
                if (!slotsEdit.Visible)
                {
                    slotsEdit.Visible = true;
                    slotsEdit.Focus();
                    slotsEdit.SelectAll();
                }
            }
            else if (slotsEdit.Visible) slotsEdit.Visible = false;
        }

        /// <summary>Enter, click outside the field or focus loss: save the name (an empty one is rejected with an error at the bottom).</summary>
        void CommitRename()
        {
            string id = slotsRename;
            if (id == null || slotsVersion == null || slotsEdit == null) return;
            slotsRename = null;
            string name = slotsEdit.Text;
            GameVersion v = slotsVersion;
            PlaceSlotsEdit();
            SaveSlot s = SlotById(v.Name, id);
            if (s != null && Slots.CleanName(name) == s.Name) { Invalidate(); return; }
            SlotOp(delegate
            {
                // the save folder is renamed with it: update the window's references
                string to = Slots.Rename(layout, v.Name, id, name).Id;
                if (slotsPick == id) slotsPick = to;
                if (doneSlot == id) doneSlot = to;
                if (cloudThenSlot == id) cloudThenSlot = to;
            });
        }

        void CancelRename()
        {
            slotsRename = null;
            PlaceSlotsEdit();
            Invalidate();
        }

        /// <summary>"Готово" or "Играть на этом сейве": write the checked save to version.ini.</summary>
        void SlotsDone(bool play)
        {
            if (slotsRename != null) CommitRename();
            GameVersion v = slotsVersion;
            string pick = slotsPick;
            if (v != null && pick != null && !readOnly)
                if (!SlotOp(delegate { Slots.Select(layout, v.Name, pick); })) return;
            CloseModal();
            if (play && v != null && pick != null) PlayVersion(v);
        }

        /// <summary>For screenshots: the version's saves only in the window's memory.</summary>
        void PreviewSlots(string version, int n)
        {
            string[][] data =
            {
                new[] { "2026-12-11 05-16 Сейв 1", "Сейв 1", "migrated", "", "2026-12-11 05:16", "2026-12-11 05:52" },
                new[] { "2026-12-11 06-03 Перед кошмаром", "Перед кошмаром", "copy", "Сейв 1", "2026-12-11 06:03", "" },
                new[] { "2026-12-11 06-15 Сейв 2", "Сейв 2", "empty", "", "2026-12-11 06:15", "2026-12-11 06:48" },
            };
            List<SaveSlot> all = new List<SaveSlot>();
            for (int i = 0; i < n && i < data.Length; i++)
            {
                SaveSlot s = new SaveSlot();
                s.Version = version;
                s.Id = data[i][0];
                s.Dir = Path.Combine(layout.VersionDir(version), s.Id);
                s.Name = data[i][1];
                s.From = data[i][2];
                s.Source = data[i][3];
                s.Created = data[i][4];
                s.Played = data[i][5];
                all.Add(s);
            }
            slotCache[version] = all;
            slotCurrent[version] = all.Count > 0 ? all[0].Id : null;
        }

        /// <summary>Preview: «Мой сейв» first and a «Мой сейв + прогресс» after the other saves.</summary>
        void PreviewMine(string version)
        {
            List<SaveSlot> all = slotCache[version];
            SaveSlot m = new SaveSlot();
            m.Version = version;
            m.Id = "2026-12-11 05-10 Мой сейв";
            m.Dir = Path.Combine(layout.VersionDir(version), m.Id);
            m.Name = "Мой сейв";
            m.From = SaveKinds.Mine;
            m.Created = "2026-12-11 05:10";
            m.Played = "";
            all.Insert(0, m);
            SaveSlot p = new SaveSlot();
            p.Version = version;
            p.Id = "2026-12-11 07-02 Мой сейв + прогресс";
            p.Dir = Path.Combine(layout.VersionDir(version), p.Id);
            p.Name = "Мой сейв + прогресс";
            p.From = SaveKinds.MinePlus;
            p.Source = "Мой сейв";
            p.Created = "2026-12-11 07:02";
            p.Played = "2026-12-11 07:02";
            all.Add(p);
        }

        /// <summary>Preview: a 0.8-like build (generation D) and the numbers of a save, without reading any file.</summary>
        void PreviewSave(string version)
        {
            BuildFacts f = new BuildFacts();
            f.Gen = SaveGen.D;
            facts[version] = f;
            previewProgress = new SaveProgress();
            previewProgress.Gen = SaveGen.D;
            previewProgress.Level = 87;
            previewProgress.Money = 41250;
            previewOld = new OldProgress();
            previewOld.Level = 87;
            previewOld.Exp = 8700;
            previewOld.Money = 41250;
        }

        // ------------------------------------------------------------ version deletion

        bool CanDelete(GameVersion v, BuildInfo b)
        {
            return v != null && b != null && !IsInstalled(v) && Builds.InBuildsFolder(b.Dir)
                && sessionVersion != v.Name && (job == null || job.Version != v.Name) && deleting == null && voiceBusy != v.Name;
        }

        void AskDelete(GameVersion v)
        {
            delVersion = v;
            delSave = false;
            modal = Over.Delete;
            PlaceSearch();
            Invalidate();
        }

        void Repaint()
        {
            try { BeginInvoke(new MethodInvoker(Invalidate)); }
            catch (InvalidOperationException) { }
        }

        void ConfirmDelete()
        {
            GameVersion v = delVersion;
            bool withSave = delSave;
            CloseModal();
            delVersion = null;
            if (v == null || readOnly) return;
            BuildInfo b = BuildFor(v);
            if (b == null || deleting != null) return;
            if (sessionVersion != null || Session.IsRunning()) { Ask.Info(this, "Сейчас идёт игра. Удалить версию можно после неё."); return; }
            if (SaveSwap.GameRunning()) { Ask.Info(this, "Phasmophobia запущена. Закройте её и попробуйте ещё раз."); return; }
            if (job != null && job.Version == v.Name) return;

            string name = v.Name, dir = b.Dir, drive = Drive(b.Dir);
            bool hadSave = layout.HasVersionSave(name);
            SaveLayout L = layout;
            deleting = name;
            delDone = 0;
            delTotal = Math.Max(0, b.Size);
            Log.Write("Удаляю версию " + name + ": " + dir + (withSave ? ", и её сейв" : ""));
            Invalidate();
            Thread t = new Thread(delegate ()
            {
                string error = null, saveDone = null;
                bool started = false;
                long freed = 0;
                try
                {
                    TreePlan plan;
                    string why = Builds.PlanDelete(dir, out plan);
                    if (why != null) throw new IOException("Удалять не стану: " + why + ".");
                    delTotal = plan.Bytes;
                    DateTime last = DateTime.MinValue;
                    started = true;
                    Builds.Delete(plan, delegate (long n)
                    {
                        delDone = n;
                        if ((DateTime.UtcNow - last).TotalMilliseconds > 150) { last = DateTime.UtcNow; Repaint(); }
                    });
                    freed = plan.OwnBytes;
                    dedupRecount = true;   // files shared with the deleted build now belong to one build only
                    if (withSave)
                    {
                        // all saves of the version go to the Recycle Bin; only with no session, swap or game (Slots.Exclusive)
                        try { saveDone = Slots.DeleteVersion(L, name) ?? ""; }
                        catch (Exception ex) { throw new IOException("Версия удалена, а сейвы нет: " + ex.Message, ex); }
                    }
                }
                catch (Exception ex) { error = ex.Message; Log.Write("Удаление " + name + ": " + ex); }
                try
                {
                    BeginInvoke(new MethodInvoker(delegate
                    {
                        deleting = null;
                        if (error != null && !started) Ask.Info(this, error);
                        else if (error != null && freed == 0)
                            ShowNotice("Удаление " + name + " оборвалось: " + error + " Нажмите «Удалить версию» ещё раз.", true);
                        else
                        {
                            if (error != null) ShowNotice(error, true);
                            deletedVersion = name;
                            deletedText = "Освобождено " + Gb(freed) + " на диске " + drive + ". " +
                                (withSave ? (saveDone != null && saveDone.Length > 0 ? "Сейвы этой версии тоже удалены, они в корзине Windows." : saveDone != null ? "Своих сейвов у этой версии не было." : "")
                                 : hadSave ? "Сейвы этой версии сохранены: если скачаете её снова, прогресс будет на месте." : "");
                        }
                        ResetSlots();
                        ScanAsync();
                        Invalidate();
                    }));
                }
                catch (InvalidOperationException) { }
            });
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.STA);   // Windows Recycle Bin (SHFileOperation) needs an STA thread
            t.Start();
        }

        // ------------------------------------------------------------ download

        void DownloadVersion(GameVersion v)
        {
            if (v == null || readOnly) return;
            if (job != null) { Ask.Info(this, "Уже идёт загрузка " + job.Version + "."); return; }
            if (env.SteamPath == null) { Ask.Info(this, "Steam не найден."); return; }
            if (!SteamEnv.SteamRunning())
            {
                int a = Ask.Show(this, "Steam не запущен. Запустите его, дождитесь входа в аккаунт и нажмите «Скачать» ещё раз.", "Запустить Steam", "Отмена");
                if (a == 0)
                {
                    try { SteamEnv.StartSteam(env.SteamExe, null); }
                    catch (SteamStartException ex) { Ask.Info(this, ex.Message + " Запустите Steam сами."); }
                }
                return;
            }
            string root = SelectedRoot;
            if (root == null) { OpenWizard(2, true); return; }
            try
            {
                DriveInfo di = new DriveInfo(Path.GetPathRoot(root));
                if (di.AvailableFreeSpace < v.SpaceEstimate)
                {
                    Ask.Info(this, "На диске " + di.Name + " свободно " + Fmt.Size(di.AvailableFreeSpace) + ", а для " + v.Name +
                        " нужно около " + Fmt.Size(v.SpaceEstimate) + ". Выберите другой диск в «Настройках».");
                    return;
                }
            }
            catch (Exception ex) { Ask.Info(this, "Диск недоступен: " + ex.Message); return; }

            bool junction = !FileUtil.SameVolume(root, env.SteamPath);
            StartDownload(v, root, junction);
        }

        void StartDownload(GameVersion v, string root, bool junction)
        {
            DownloadJob j;
            string msg;
            Downloader.Check c;
            try { c = Downloader.Prepare(env.SteamPath, v, root, junction, out j, out msg); }
            catch (Exception ex)
            {
                Log.Write("Подготовка загрузки: " + ex);
                Ask.Info(this, "Не удалось подготовить загрузку: " + ex.Message);
                return;
            }
            switch (c)
            {
                case Downloader.Check.Busy:
                    if (Ask.Show(this, "В папке Steam для загрузок уже что-то лежит:\n" + msg +
                        "\n\nВозможно, это прошлая загрузка. Разберитесь с ней и нажмите «Скачать» ещё раз.", "Открыть папку", "Закрыть") == 0)
                        OpenPath(msg, true);
                    return;
                case Downloader.Check.Leftover:
                    long size = FileUtil.DirSize(msg);
                    if (Ask.Show(this, "Там лежит недокачанная загрузка (" + Fmt.Size(size) + "):\n" + msg +
                        "\n\nДокачки у Steam нет. Удалить её и начать заново? Это нельзя отменить.", "Удалить и начать", "Отмена") != 0)
                        return;
                    try { Directory.Delete(msg, true); Log.Write("Удалена недокачанная загрузка " + msg); }
                    catch (Exception ex) { Ask.Info(this, "Не удалось удалить: " + ex.Message); return; }
                    StartDownload(v, root, junction);
                    return;
                case Downloader.Check.JunctionFailed:
                    if (Ask.Show(this, "Не получилось направить загрузку на выбранный диск:\n" + msg +
                        "\n\nКачать на диск Steam (" + Path.GetPathRoot(env.SteamPath) + ")? Версия там и останется.", "Качать на диск Steam", "Отмена") == 0)
                        StartDownload(v, Path.Combine(env.SteamPath, Builds.FolderName), false);
                    return;
            }

            job = j;
            try { job.Save(DownloadIni); }
            catch (Exception ex) { Log.Write("download.ini: " + ex.Message); }
            Log.Write("Загрузка " + v.Name + " → " + root + (junction ? " (через junction)" : ""));
            bool copied = CopyText(v.Command);
            SteamEnv.OpenUrl("steam://open/console");
            job.Message = copied ? null : "Буфер обмена занят другой программой. Нажмите «Скопировать ещё раз».";
            Select(v.Name, true);
            StartPolling();
        }

        void StartPolling()
        {
            pollStop = false;
            DownloadJob j = job;
            Invalidate();
            Thread t = new Thread(delegate ()
            {
                while (!pollStop)
                {
                    string done = null, error = null;
                    try
                    {
                        Downloader.Poll(j, true);
                        if (j.State == DownloadState.Completed)
                        {
                            done = Downloader.Complete(j, TimeSpan.FromSeconds(30));
                            File.Delete(DownloadIni);
                        }
                        else if (j.State == DownloadState.Denied || j.State == DownloadState.Interrupted)
                        {
                            Downloader.RemoveJunction(j);
                            File.Delete(DownloadIni);
                        }
                    }
                    catch (Exception ex)
                    {
                        error = ex.Message;
                        Log.Write("Слежение за загрузкой: " + ex);
                        if (j.State == DownloadState.Completed)
                        {
                            // the build couldn't be moved; download.ini stays, so the next window start tries again
                            j.State = DownloadState.Interrupted;
                            j.Message = "Steam закончил, но перенести версию не удалось: " + ex.Message +
                                " Закройте и откройте программу — она попробует ещё раз.";
                            error = null;
                        }
                    }
                    bool finished = j.State != DownloadState.Waiting && j.State != DownloadState.Running;
                    try
                    {
                        BeginInvoke(new MethodInvoker(delegate
                        {
                            if (job != j) return;
                            if (error != null) j.Message = "Ошибка: " + error;
                            if (done != null) DownloadFinished(done);
                            Invalidate();
                        }));
                    }
                    catch (InvalidOperationException) { return; }
                    if (finished) return;
                    Thread.Sleep(2500);
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        void DownloadFinished(string dir)
        {
            finishedVersion = job.Version;
            finishedDir = dir;
            if (VoiceAutoWanted) voiceAutoVersion = job.Version;   // fixed after the scan below, if it is on Photon Voice
            job = null;
            ScanAsync();
        }

        void CancelDownload()
        {
            if (job == null) return;
            if (job.State == DownloadState.Running && SteamEnv.SteamRunning())
            {
                Ask.Info(this, "Steam уже качает. Остановить загрузку из программы нельзя: закройте Steam — программа это увидит. Докачки у Steam нет.");
                return;
            }
            pollStop = true;
            try
            {
                Downloader.RemoveJunction(job);
                if (File.Exists(DownloadIni)) File.Delete(DownloadIni);
            }
            catch (Exception ex) { Ask.Info(this, "Не получилось: " + ex.Message); }
            job = null;
            Invalidate();
        }

        void CleanupPartial()
        {
            if (job == null || !Directory.Exists(job.DepotDir)) return;
            if (SteamEnv.SteamRunning() && job.State == DownloadState.Running) return;
            long size = FileUtil.DirSize(job.DepotDir);
            if (Ask.Show(this, "Удалить недокачанные файлы (" + Fmt.Size(size) + ")?\n" + job.DepotDir + "\n\nЭто нельзя отменить.", "Удалить", "Отмена") != 0)
                return;
            try
            {
                Directory.Delete(job.DepotDir, true);
                Log.Write("Удалена недокачанная загрузка " + job.DepotDir);
                if (job.Junction) Native.RemoveEmptyDirectory(job.DownloadDir);
            }
            catch (Exception ex) { Ask.Info(this, "Не удалось удалить: " + ex.Message); }
            Invalidate();
        }

        void CloseDownload()
        {
            job = null;
            Invalidate();
        }

        // ------------------------------------------------------------ misc

        bool CopyText(string text)
        {
            for (int i = 0; i < 5; i++)
            {
                try { Clipboard.SetText(text); return true; }
                catch (ExternalException) { Thread.Sleep(100); }
            }
            return false;
        }

        void OpenPath(string path, bool folder)
        {
            try
            {
                if (folder)
                {
                    Directory.CreateDirectory(path);
                    using (Process.Start(new ProcessStartInfo("explorer.exe", Fmt.QuoteArg(path)))) { }
                }
                else if (File.Exists(path))
                {
                    ProcessStartInfo psi = new ProcessStartInfo(path);
                    psi.UseShellExecute = true;
                    using (Process.Start(psi)) { }
                }
            }
            catch (Exception ex) { Ask.Info(this, ex.Message); }
        }

        /// <summary>Renders the window into a bitmap (the window may be off-screen).</summary>
        public Bitmap Snapshot()
        {
            Bitmap bmp = new Bitmap(Width, Height);
            DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
            return bmp;
        }

        /// <summary>
        /// For screenshots (preview mode only): shows a screen in the given state.
        /// Writes and starts nothing; the state is injected into this window only.
        /// </summary>
        public void Preview(string screen, string version)
        {
            if (!readOnly) throw new InvalidOperationException("Preview только для режима просмотра");
            GameVersion v = version == null ? null : Catalog.Find(version);
            modal = Over.None;
            wizard = false;
            job = null;
            sessionVersion = doneVersion = finishedVersion = deletedVersion = deleting = null;
            previewRecord = null;
            voices.Clear();
            profiles.Clear();
            voiceBusy = null;
            previewProgress = null;
            previewOld = null;
            sessionSlot = doneSlot = null;
            slotsVersion = null;
            slotsRename = slotsError = null;
            slotsFirst = 0;
            previewSlots = true;
            slotCache.Clear();
            slotCurrent.Clear();
            if (v != null) PreviewSlots(version, 1);   // a downloaded version gets "Сейв 1", as after the migration
            cloudBack = null;
            doneCloudBack = cloudBackRunning = false;
            sessionStartUtc = DateTime.MinValue;
            cloudBusy = false;
            cloudThen = null;
            cloudProgress = cloudError = cloudErrorVersion = null;
            env.CloudEnabled = false;
            filter = 0;
            hoverId = null;
            favorites = new List<string>(Catalog.DefaultStars);   // as for a new user (in memory only)
            Favorites.Save(settings, favorites);
            settings.Set("settings", "cloudBack", "0");   // in memory only: preview writes nothing
            switch (screen)
            {
                case "wizard-1": OpenWizard(1, false); break;
                case "wizard-2": OpenWizard(2, false); break;
                case "play-cloud-on": env.CloudEnabled = true; Select(version, true); break;
                case "play-cloud-off":
                    env.CloudEnabled = true;
                    Select(version, true);
                    cloudBusy = true;
                    cloudThen = v;
                    cloudProgress = "Жду, пока Steam войдёт в аккаунт…";
                    break;
                case "play-cloud-failed":
                    env.CloudEnabled = true;
                    Select(version, true);
                    cloudError = "Облако Steam не выключено, игра не запущена: Steam не вошёл в аккаунт за 3 мин. " +
                                 "Можно выключить вручную: Steam → Библиотека → Phasmophobia → Свойства → Общие → Steam Cloud.";
                    cloudErrorVersion = version;
                    break;
                case "settings-cloud-on": env.CloudEnabled = true; Select(version, true); modal = Over.Settings; break;
                case "library": Select(version, true); break;
                case "library-hover": Select(version, true); hoverId = "row:" + version; break;   // the star appears on hover
                case "library-stars": filter = 1; Select(version, true); break;
                case "download-1":
                case "download-2":
                    job = new DownloadJob();
                    job.Version = version;
                    job.SteamPath = env.SteamPath ?? "C:\\Program Files (x86)\\Steam";
                    job.Root = SelectedRoot ?? "D:\\Games\\PhasmoLauncher";
                    job.State = screen == "download-1" ? DownloadState.Waiting : DownloadState.Running;
                    job.Total = (long)(26.6 * 1024 * 1024 * 1024);
                    job.OnDisk = screen == "download-1" ? 0 : (long)(3.2 * 1024 * 1024 * 1024);
                    job.WriteSpeed = 41L * 1024 * 1024;
                    Select(version, true);
                    break;
                case "download-3":
                    Select(version, true);
                    finishedVersion = version;
                    finishedDir = Path.Combine(Path.Combine(SelectedRoot ?? "D:\\Games\\PhasmoLauncher", "builds"), version);
                    break;
                case "play-ask": PreviewSlots(version, 0); PreviewSave(version); Select(version, true); FirstRun(v); break;
                case "edit":
                case "edit-custom":
                    PreviewSlots(version, 3);
                    PreviewMine(version);
                    PreviewSave(version);
                    Select(version, true);
                    OpenSlots(v);
                    OpenCreate(v);
                    if (screen == "edit-custom") { editSlot = SaveKinds.Custom; AutoName(); }
                    break;
                case "playing": Select(version, true); sessionVersion = version; sessionSlot = "2026-12-11 05-16 Сейв 1"; break;
                case "played":
                case "played-problem":
                    PreviewSlots(version, 1);
                    Select(version, true);
                    doneVersion = version;
                    doneSlot = "2026-12-11 05-16 Сейв 1";
                    previewRecord = new SessionRecord();
                    previewRecord.Version = version;
                    previewRecord.Result = "ok";
                    previewRecord.Fit.Add("Престиж 20 → 0: в " + version + " престижей ещё нет");
                    previewRecord.Extra["stats"] = "Статистика из " + version + " добавлена в актуальную версию (4 значения)";
                    if (screen == "played-problem") previewRecord.Extra["problem"] = "Игра вылетела";
                    break;
                case "report": Select(version, true); OpenReport(); break;
                case "backups":
                    Select(version, true);
                    previewProgress = new SaveProgress();
                    previewProgress.Gen = SaveGen.E;
                    previewProgress.Level = 1695;
                    previewProgress.Prestige = 20;
                    previewProgress.Money = 11562081;
                    OpenBackups();
                    break;
                case "saves":
                    PreviewSlots(version, 3);
                    PreviewMine(version);
                    PreviewSave(version);
                    Select(version, true);
                    OpenSlots(v);
                    slotsPick = "2026-12-11 06-03 Перед кошмаром";   // another save is checked: the one selected in version.ini now has "Удалить"
                    break;
                case "saves-rename":
                    PreviewSlots(version, 3);
                    Select(version, true);
                    OpenSlots(v);
                    BeginRename("2026-12-11 06-03 Перед кошмаром");
                    slotsEdit.Text = "Перед кошмаром, Willow";
                    break;
                case "played-cloud":
                    settings.Set("settings", "cloudBack", "1");   // the cloud was being restored, so the checkbox was on
                    Select(version, true);
                    doneVersion = version;
                    doneSlot = "2026-12-11 05-16 Сейв 1";
                    doneCloudBack = true;
                    cloudBack = new CloudBackStatus();
                    cloudBack.State = "done";
                    cloudBack.Version = version;
                    cloudBack.Text = "Облако Steam снова включено.";
                    break;
                case "play-cloudback": settings.Set("settings", "cloudBack", "1"); Select(version, true); break;
                case "delete-ask": Select(version, true); delVersion = v; delSave = false; modal = Over.Delete; break;
                case "delete-ask-saves": PreviewSlots(version, 3); Select(version, true); delVersion = v; delSave = true; modal = Over.Delete; break;
                case "deleting":
                    Select(version, true);
                    deleting = version;
                    delTotal = (long)(26.6 * 1024 * 1024 * 1024);
                    delDone = (long)(11.3 * 1024 * 1024 * 1024);
                    break;
                case "deleted":
                    Select(version, true);
                    deletedVersion = version;
                    BuildInfo db = BuildFor(v);
                    deletedText = "Освобождено " + (db != null && db.Size > 0 ? Gb(db.Size) : "26,6 ГБ") + " на диске " + (db != null ? Drive(db.Dir) : "D:") +
                                  ". Сейвы этой версии сохранены: если скачаете её снова, прогресс будет на месте.";
                    break;
                case "voice-original": PreviewVoice(version, VoiceState.Original, false); Select(version, true); break;
                case "voice-busy": PreviewVoice(version, VoiceState.Original, true); Select(version, true); break;
                case "voice-fixed": PreviewVoice(version, VoiceState.Fixed, false); Select(version, true); break;
                case "voice-unknown": PreviewVoice(version, VoiceState.Unknown, false); Select(version, true); break;
                case "fixes-original": PreviewVoice(version, VoiceState.Original, false, ProfileState.Original); Select(version, true); break;
                case "fixes-fixed": PreviewVoice(version, VoiceState.Fixed, false, ProfileState.Fixed); Select(version, true); break;
                case "voice-played":
                    PreviewVoice(version, VoiceState.Original, false);
                    PreviewSlots(version, 1);
                    Select(version, true);
                    doneVersion = version;
                    doneSlot = "2026-12-11 05-16 Сейв 1";
                    previewRecord = new SessionRecord();
                    previewRecord.Version = version;
                    previewRecord.Result = "ok";
                    previewRecord.Extra["voice"] = "archived";
                    break;
                case "settings": Select(version, true); modal = Over.Settings; break;
                case "settings-end": Select(version, true); modal = Over.Settings; settingsScroll = 10000; break;
                case "steam-current":
                case "steam-current-default":
                    // a Steam build that is not in the catalog and no downloaded versions: the «Steam · текущая» card (v == null)
                    env.GameDir = "C:\\Steam\\steamapps\\common\\Phasmophobia";
                    env.GameBuildId = env.GameManifest = "999999999";
                    builds = new List<BuildInfo>();
                    if (screen == "steam-current") Select(CurrentRow, true);
                    else { selName = null; SelectDefault(); }
                    break;
            }
            PlaceSearch();
            Invalidate();
        }
    }
}
