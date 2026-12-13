using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace PhasmoLauncher
{
    /// <summary>Window parts for save formats: first run, the save row numbers, «Создать сохранение».</summary>
    public partial class MainForm
    {
        // what each downloaded build knows (Detect, background, cached in build.ini)
        readonly Dictionary<string, BuildFacts> facts = new Dictionary<string, BuildFacts>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, KeyValuePair<string, SaveProgress>> progressCache = new Dictionary<string, KeyValuePair<string, SaveProgress>>(StringComparer.OrdinalIgnoreCase);
        SaveProgress previewProgress;  // preview mode: numbers for the save row
        SessionRecord previewRecord;   // preview mode: last-session.ini
        OldProgress previewOld;

        // first-run choice
        List<string> choiceKinds = new List<string>();
        string choicePick;
        SaveGen choiceGen;

        // «Создать сохранение»
        GameVersion editVersion;
        string editSlot;               // kind picked: SaveKinds.Standard / NewGame / Custom
        string editError;
        readonly TextBox[] editBox = new TextBox[4];      // level, prestige, money, name
        readonly RectangleF[] editRect = new RectangleF[4];
        const int NameBox = 3;
        bool nameAuto = true, nameSetting;                 // the name follows the template until the user types one

        /// <summary>Detect for every downloaded build, in the scan thread (the first read of a build takes ~0.5 s, then build.ini).</summary>
        static Dictionary<string, BuildFacts> DetectAll(List<BuildInfo> list)
        {
            Dictionary<string, BuildFacts> r = new Dictionary<string, BuildFacts>(StringComparer.OrdinalIgnoreCase);
            foreach (BuildInfo b in list)
            {
                try
                {
                    BuildFacts f = SaveAdapter.Detect(b.Dir);
                    if (f != null) r[b.Version] = f;
                }
                catch (Exception ex) { Log.Write("Поколение сейва " + b.Version + ": " + ex.Message); }
            }
            return r;
        }

        /// <summary>What the build of v knows; null if it isn't downloaded or can't be read.</summary>
        BuildFacts FactsFor(GameVersion v)
        {
            if (v == null) return null;
            BuildFacts f;
            if (facts.TryGetValue(v.Name, out f)) return f;
            if (readOnly) return null;
            BuildInfo b = BuildFor(v);
            if (b == null) return null;
            try { f = SaveAdapter.Detect(b.Dir); }
            catch (Exception ex) { Log.Write("Поколение сейва " + v.Name + ": " + ex.Message); f = null; }
            if (f != null) facts[v.Name] = f;
            return f;
        }

        SaveGen GenOf(GameVersion v)
        {
            BuildFacts f = FactsFor(v);
            return f != null ? f.Gen : v == null ? SaveGen.E : Catalog.GenGuess(v);
        }

        /// <summary>Progress in a game folder, re-read only when the file's size or time changes.</summary>
        SaveProgress ProgressIn(string gameDir, SaveGen g)
        {
            if (readOnly) return previewProgress;
            string name = SaveAdapter.FileOf(g);
            if (name == null || gameDir == null) return null;
            string p = Path.Combine(gameDir, name);
            try
            {
                FileInfo fi = new FileInfo(p);
                if (!fi.Exists) return null;
                string key = fi.LastWriteTimeUtc.Ticks + ":" + fi.Length;
                KeyValuePair<string, SaveProgress> c;
                if (progressCache.TryGetValue(p, out c) && c.Key == key) return c.Value;
                SaveProgress r = SaveAdapter.ReadProgress(gameDir, g);
                progressCache[p] = new KeyValuePair<string, SaveProgress>(key, r);
                return r;
            }
            catch (Exception) { return null; }
        }

        SaveProgress MainProgress() { return ProgressIn(layout.LiveDir, SaveGen.E); }

        string mainOldKey;
        OldProgress mainOld;

        /// <summary>Pre-prestige progress of the main save, decrypted again only when the file's size or time changes.</summary>
        OldProgress MainOld()
        {
            if (readOnly) return previewOld;
            try
            {
                FileInfo fi = new FileInfo(MainSave.FilePath(layout));
                string key = fi.Exists ? fi.LastWriteTimeUtc.Ticks + ":" + fi.Length : "";
                if (key != mainOldKey)
                {
                    mainOld = fi.Exists ? MainSave.Old(MainSave.Text(layout)) : null;
                    mainOldKey = key;
                }
                return mainOld;
            }
            catch (Exception) { return null; }
        }

        /// <summary>"ур. 1695 · престиж 20 · 11 562 081 $" of a version's save, or "".</summary>
        string SlotNumbers(GameVersion v, SaveSlot s)
        {
            if (v == null || s == null) return "";
            SaveGen g = GenOf(v);
            if (s.IsMine)
            {
                // built from the main save before every launch: show what it will be
                SaveProgress m = FittedMain(v, g);
                return m == null ? "" : m.Short();
            }
            SaveProgress p = ProgressIn(s.GameDir, g);
            return p == null ? "" : p.Short();
        }

        // ------------------------------------------------------------ first run

        /// <summary>Whether «Мой сейв» of version v can be built from the main save now.</summary>
        bool MineOk(GameVersion v)
        {
            SaveGen g = GenOf(v);
            if (readOnly) return g != SaveGen.Unknown && (g == SaveGen.E || previewOld != null);
            if (g == SaveGen.Unknown) return false;
            return g == SaveGen.E ? File.Exists(MainSave.FilePath(layout)) : MainOld() != null;
        }

        /// <summary>First run of a version: «Мой сейв» if it can be built, otherwise «0 (бомж)»; asks only if the format is unknown.</summary>
        void FirstRun(GameVersion v)
        {
            BuildFacts f = FactsFor(v);
            choiceGen = f == null ? SaveGen.Unknown : f.Gen;
            if (choiceGen != SaveGen.Unknown)
            {
                CreateAndLaunch(v, SaveKinds.First(MineOk(v)));
                return;
            }
            // the format could not be read: as in 0.1, an empty save or a copy of the main one
            choiceKinds.Clear();
            choiceKinds.Add("main");
            choiceKinds.Add("empty");
            choicePick = "main";
            pending = v;
            modal = Over.SaveChoice;
            PlaceSearch();
            Invalidate();
        }

        void CreateAndLaunch(GameVersion v, string kind)
        {
            if (readOnly || v == null) return;
            BuildInfo b = BuildFor(v);
            if (b == null) return;
            SaveSlot s;
            try
            {
                if (kind == "main") s = Slots.CreateFromMain(layout, v.Name, "Сейв 1", true);
                else if (kind == "empty") s = Slots.CreateEmpty(layout, v.Name, "Сейв 1", true);
                else s = Slots.CreateKind(layout, v, kind, b.Dir, true);
            }
            catch (Exception ex)
            {
                Log.Write("Первый сейв " + v.Name + ": " + ex);
                Ask.Info(this, "Не удалось создать сейв: " + ex.Message);
                return;
            }
            finally { ResetSlots(); }
            Launch(v, s.Id);
        }

        void ChoicePlay()
        {
            GameVersion v = pending;
            string kind = choicePick;
            CloseModal();
            if (v != null && kind != null) CreateAndLaunch(v, kind);
        }

        static string ChoiceTitle(string kind)
        {
            if (kind == "main") return "Копия вашего";
            if (kind == "empty") return "Пустой сейв";
            return SaveKinds.Title(kind);
        }

        string ChoiceText(string kind)
        {
            if (kind == "main") return "Ваш прогресс в копии. Оригинал не меняется и вернётся после игры.";
            if (kind == "empty") return "Начнёте с нуля, как в первый раз.";
            return SaveKinds.Describe(kind, choiceGen, MainOld(), MainProgress());
        }

        void PaintSaveChoice(Canvas c, float w, float h)
        {
            GameVersion v = pending;
            if (v == null) return;
            float dw = Math.Min(640, w - 40), iw = dw - 64;
            Font tf = Th.F(Face.Body, 16, 700), of = Th.F(Face.Body, 14, 400), ff = Th.F(Face.Body, 13, 400);
            const float RowH = 64, Gap = 10;
            string foot = "Получится сейв версии " + v.Name + ". Потом любой вариант можно добавить ещё одним сейвом: «Сменить» над «Играть». " +
                          "Основной сейв не меняется.";
            float playW = BtnW(c, "Играть", 48, Ico.Play), cancelW = BtnW(c, "Отмена", 48, Ico.None);
            float fw = iw - playW - cancelW - 12 - 16;
            float fh = Math.Max(48, c.ParaH(foot, ff, fw, 19.5f));
            float listH = choiceKinds.Count * RowH + (choiceKinds.Count - 1) * Gap;
            float dh = 32 + 16 + 18 + 36 + 18 + listH + 18 + fh + 32;
            RectangleF d = Dialog(c, w, h, dh, dw);
            float x = d.X + 32, y = d.Y + 32;
            Label(c, "Первый запуск " + v.Name, Th.Accent, x, y + 8);
            y += 16 + 18;
            c.Text("С ЧЕГО НАЧАТЬ?", Th.F(Face.Head, 32, 500), Th.Text, x, y + 18);
            y += 36 + 18;
            foreach (string kind in choiceKinds)
            {
                RectangleF o = new RectangleF(x, y, iw, RowH);
                string id = "choice:" + kind, k2 = kind;
                bool on = kind == choicePick, hover = Hover(id);
                c.Box(o, on ? Th.OkBg : Th.Card, on ? Th.Accent : hover ? Th.Line2 : Th.CardLine, 12);
                float cx = x + 18 + 9, cy = y + RowH / 2;
                if (on) { c.Circle(cx, cy, 9, Th.Accent); c.Circle(cx, cy, 3.5f, Th.Bg); }
                else c.Ring(cx, cy, 9, hover ? Th.Text3 : Th.Future, 1.5f);
                float tx = cx + 9 + 14;
                c.Fit(ChoiceTitle(kind), tf, Th.Text, tx, y + 21, iw - (tx - x) - 16);
                c.Fit(ChoiceText(kind), of, Th.Text2, tx, y + 43, iw - (tx - x) - 16);
                AddHot(o, id, delegate { choicePick = k2; Invalidate(); });
                y += RowH + Gap;
            }
            y += 18 - Gap;
            c.Para(foot, ff, Th.Text3, x, y + (fh - c.ParaH(foot, ff, fw, 19.5f)) / 2, fw, 19.5f);
            float l = BtnRight(c, "choice:play", x + iw, y + (fh - 48) / 2, 48, "Играть", choicePick != null ? Kind.Primary : Kind.Disabled, Ico.Play, ChoicePlay);
            BtnRight(c, "choice:cancel", l - 12, y + (fh - 48) / 2, 48, "Отмена", Kind.Ghost, Ico.None, CloseModal);
        }

        // ------------------------------------------------------------ «Новый сейв» in «Сейвы этой версии»

        /// <summary>«Создать сохранение» under the list (an unknown format: «Пустой» and «Копия вашего основного», as in 0.1). Returns the right edge.</summary>
        float NewSlotButtons(Canvas c, GameVersion v, float x, float y)
        {
            SaveGen g = GenOf(v);
            if (g == SaveGen.Unknown || FactsFor(v) == null)
            {
                x = BtnLeft(c, "slots:new-empty", x, y, 40, "Пустой", Kind.Ghost, Ico.None, delegate { SlotNew(false); }) + 10;
                return BtnLeft(c, "slots:new-main", x, y, 40, "Копия вашего основного", Kind.Ghost, Ico.None, delegate { SlotNew(true); });
            }
            return BtnLeft(c, "slots:create", x, y, 40, "Создать сохранение", Kind.Ghost, Ico.None, delegate { OpenCreate(v); });
        }

        /// <summary>Opening «Сейвы этой версии»: «Мой сейв» appears once it can be built (the build is needed for its format).</summary>
        void EnsureMine(GameVersion v)
        {
            if (readOnly || v == null || !MineOk(v)) return;
            BuildInfo b = BuildFor(v);
            if (b == null || Slots.FindMine(layout, v.Name) != null) return;
            try { Slots.CreateKind(layout, v, SaveKinds.Mine, b.Dir, false); }
            catch (Exception ex) { Log.Write("«Мой сейв» " + v.Name + ": " + ex.Message); }
            ResetSlots();
        }

        // ------------------------------------------------------------ «Создать сохранение»

        void OpenCreate(GameVersion v)
        {
            if (v == null) return;
            if (!readOnly && (sessionVersion != null || Session.IsRunning())) { Ask.Info(this, "Сейчас идёт игра: сейв можно создать после неё."); return; }
            if (!readOnly && BuildFor(v) == null) { slotsError = "Версия не скачана: сейв собирается по её файлам."; Invalidate(); return; }
            editVersion = v;
            editSlot = SaveKinds.Standard;
            editError = null;
            EnsureEditBoxes();
            nameAuto = true;
            CreateFromMine();
            AutoName();
            editError = null;
            modal = Over.Edit;
            PlaceSearch();
            Invalidate();
        }

        /// <summary>The main save cut to the version's limits.</summary>
        SaveProgress FittedMain(GameVersion v, SaveGen g)
        {
            SaveProgress m = MainProgress();
            if (m == null) return null;
            SaveProgress p = new SaveProgress();
            p.Gen = g;
            p.Money = m.Money;
            if (g == SaveGen.E)
            {
                p.Level = Math.Min(m.Level, Catalog.MaxLevel(v, g));
                p.Prestige = Math.Min(m.Prestige, Catalog.MaxPrestige(v, g));
                return p;
            }
            OldProgress o = MainOld();
            p.Level = o != null ? o.LevelFor(g) : 1;
            p.Money = o != null ? o.Money : m.Money;
            return p;
        }

        void EnsureEditBoxes()
        {
            for (int i = 0; i < editBox.Length; i++)
            {
                if (editBox[i] != null) continue;
                TextBox t = new TextBox();
                t.BorderStyle = BorderStyle.None;
                t.BackColor = Th.Bg;
                t.ForeColor = Th.Text;
                t.Visible = false;
                if (i == NameBox)
                {
                    t.Font = Th.F(Face.Body, 15 * k, 600);
                    t.MaxLength = Slots.NameMax;
                    t.TextChanged += delegate { if (!nameSetting) nameAuto = false; };
                }
                else
                {
                    t.Font = Th.F(Face.Mono, 15 * k, 600);
                    t.MaxLength = 10;
                    t.KeyPress += delegate (object o, KeyPressEventArgs e) { if (!char.IsDigit(e.KeyChar) && !char.IsControl(e.KeyChar)) e.Handled = true; };
                    if (i == 0) t.TextChanged += delegate { AutoName(); };
                }
                t.KeyDown += delegate (object o, KeyEventArgs e)
                {
                    if (e.KeyCode == Keys.Enter) { CreateSave(); e.Handled = e.SuppressKeyPress = true; }
                    else if (e.KeyCode == Keys.Escape) { CreateBack(); e.Handled = e.SuppressKeyPress = true; }
                };
                Controls.Add(t);
                editBox[i] = t;
            }
        }

        void PlaceEditBoxes()
        {
            for (int i = 0; i < editBox.Length; i++)
            {
                TextBox t = editBox[i];
                if (t == null) continue;
                bool on = modal == Over.Edit && editRect[i].Width > 0;
                if (on)
                {
                    int hh = t.PreferredHeight;
                    Rectangle want = new Rectangle(S(editRect[i].X), S(editRect[i].Y + editRect[i].Height / 2) - hh / 2, S(editRect[i].Width), hh);
                    if (t.Bounds != want) t.Bounds = want;
                    if (!t.Visible)
                    {
                        t.Visible = true;
                        if (i == 0 || (i == NameBox && editRect[0].Width == 0)) { t.Focus(); t.SelectAll(); }
                    }
                }
                else if (t.Visible) t.Visible = false;
            }
        }

        static bool Num(TextBox t, out long v)
        {
            return long.TryParse((t.Text ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out v);
        }

        /// <summary>The new save's name while the user hasn't typed one: «666 (не бомж)», «0 (бомж)», «Свой 333».</summary>
        void AutoName()
        {
            if (!nameAuto || editBox[NameBox] == null || editVersion == null) return;
            string n = SaveKinds.Title(editSlot);
            if (editSlot == SaveKinds.Custom && editBox[0] != null && editBox[0].Text.Trim().Length > 0) n += " " + editBox[0].Text.Trim();
            nameSetting = true;
            editBox[NameBox].Text = n;
            nameSetting = false;
            Invalidate();
        }

        /// <summary>«Свой»: the fields get the numbers of «Мой сейв» (the main save within the version's limits).</summary>
        void CreateFromMine()
        {
            GameVersion v = editVersion;
            if (v == null) return;
            SaveProgress p = FittedMain(v, GenOf(v));
            editBox[0].Text = p != null ? Math.Max(1, p.Level).ToString(CultureInfo.InvariantCulture) : "1";
            editBox[1].Text = p != null ? Math.Max(0, p.Prestige).ToString(CultureInfo.InvariantCulture) : "0";
            editBox[2].Text = p != null ? p.Money.ToString(CultureInfo.InvariantCulture) : "0";
            if (p == null) editError = "Основной сейв не прочитан.";
            Invalidate();
        }

        /// <summary>Back to «Сейвы этой версии».</summary>
        void CreateBack()
        {
            editVersion = null;
            editError = null;
            modal = slotsVersion != null ? Over.Saves : Over.None;
            PlaceEditBoxes();
            PlaceSearch();
            Invalidate();
        }

        void CreateSave()
        {
            GameVersion v = editVersion;
            if (v == null || readOnly) return;
            string kind = editSlot;
            SaveGen g = GenOf(v);
            SaveProgress n = null;
            if (kind == SaveKinds.Custom)
            {
                long level, prestige = 0, money;
                if (!Num(editBox[0], out level) || !Num(editBox[2], out money) || (g == SaveGen.E && !Num(editBox[1], out prestige)))
                {
                    editError = "Нужны целые числа.";
                    Invalidate();
                    return;
                }
                editError = SaveEdit.Check(v, g, level, prestige, money);
                if (editError != null) { Invalidate(); return; }
                n = new SaveProgress();
                n.Gen = g;
                n.Level = level;
                n.Prestige = prestige;
                n.Money = money;
            }
            BuildInfo b = BuildFor(v);
            if (b == null) { editError = "Версия не скачана."; Invalidate(); return; }
            try
            {
                SaveSlot s = Slots.CreateKind(layout, v, kind, b.Dir, false, n, editBox[NameBox].Text);
                ResetSlots();
                progressCache.Clear();
                slotsPick = s.Id;
                slotsFirst = int.MaxValue;   // show the new one: it is last in the list
                CreateBack();
            }
            catch (Exception ex)
            {
                editError = ex.Message;
                Log.Write("Создать сохранение " + v.Name + ": " + ex.Message);
                Invalidate();
            }
        }

        void PaintEdit(Canvas c, float w, float h)
        {
            GameVersion v = editVersion;
            if (v == null) return;
            SaveGen g = GenOf(v);
            long maxL, maxP;
            SaveEdit.Limits(v, g, out maxL, out maxP);
            bool custom = editSlot == SaveKinds.Custom, hasP = g == SaveGen.E;
            CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
            Font tf = Th.F(Face.Body, 16, 700), of = Th.F(Face.Body, 14, 400), lf = Th.F(Face.Body, 15, 600), hf = Th.F(Face.Body, 13, 400);
            const float RowH = 64, Gap = 10;
            string note = "Новый сейв появится в списке и будет копить прогресс. Остальные сейвы и основной не меняются.";
            float dw = Math.Min(640, w - 40), iw = dw - 64;
            float nh = c.ParaH(note, hf, iw, 19.5f);
            int rows = hasP ? 3 : 2;
            float fieldsH = (custom ? 18 + rows * 52 - 12 : 0) + 18 + 40;
            float listH = SaveKinds.Templates.Length * RowH + (SaveKinds.Templates.Length - 1) * Gap;
            float dh = 32 + 16 + 18 + 36 + 22 + listH + fieldsH + 18 + nh + (editError != null ? 8 + 20 : 0) + 18 + 48 + 32;
            RectangleF d = Dialog(c, w, h, dh, dw);
            float x = d.X + 32, y = d.Y + 32;
            Label(c, "Версия " + v.Name, Th.Accent, x, y + 8);
            y += 16 + 18;
            c.Text("СОЗДАТЬ СОХРАНЕНИЕ", Th.F(Face.Head, 32, 500), Th.Text, x, y + 18);
            y += 36 + 22;
            foreach (string kind in SaveKinds.Templates)
            {
                RectangleF o = new RectangleF(x, y, iw, RowH);
                string id = "create:" + kind, k2 = kind;
                bool on = kind == editSlot, hover = Hover(id);
                c.Box(o, on ? Th.OkBg : Th.Card, on ? Th.Accent : hover ? Th.Line2 : Th.CardLine, 12);
                float cx = x + 18 + 9, cy = y + RowH / 2;
                if (on) { c.Circle(cx, cy, 9, Th.Accent); c.Circle(cx, cy, 3.5f, Th.Bg); }
                else c.Ring(cx, cy, 9, hover ? Th.Text3 : Th.Future, 1.5f);
                float tx = cx + 9 + 14;
                c.Fit(SaveKinds.Title(kind), tf, Th.Text, tx, y + 21, iw - (tx - x) - 16);
                c.Fit(SaveKinds.Describe(kind, g, null, null), of, Th.Text2, tx, y + 43, iw - (tx - x) - 16);
                AddHot(o, id, delegate { editSlot = k2; editError = null; AutoName(); Invalidate(); });
                y += RowH + Gap;
            }
            y -= Gap;
            string[] labels = { "Уровень", "Престиж", "Деньги" };
            string[] hints =
            {
                (g == SaveGen.B || g == SaveGen.C ? "опыт = уровень × 100" : "до " + maxL.ToString("#,0", ru)),
                "до " + maxP.ToString(CultureInfo.InvariantCulture),
                "$"
            };
            if (custom)
            {
                y += 18;
                for (int i = 0; i < 3; i++)
                {
                    if (i == 1 && !hasP) { editRect[1] = RectangleF.Empty; continue; }
                    c.Text(labels[i], lf, Th.Text, x, y + 20);
                    RectangleF box = new RectangleF(x + 130, y, 200, 40);
                    c.Box(box, Th.Bg, Th.Line2, 8);
                    editRect[i] = new RectangleF(box.X + 12, box.Y, box.Width - 24, box.Height);
                    c.Text(hints[i], hf, Th.Text2, box.Right + 14, y + 20);
                    // beside money: the window fits 720 px with the name field
                    if (i == 2) BtnRight(c, "create:mine", x + iw, y, 40, "Взять из «Мой сейв»", Kind.Ghost, Ico.None, CreateFromMine);
                    y += 52;
                }
                y -= 12;
            }
            else for (int i = 0; i < 3; i++) editRect[i] = RectangleF.Empty;
            // the name, with a meaningful default
            y += 18;
            c.Text("Имя", lf, Th.Text, x, y + 20);
            RectangleF nb = new RectangleF(x + 130, y, iw - 130, 40);
            c.Box(nb, Th.Bg, Th.Line2, 8);
            editRect[NameBox] = new RectangleF(nb.X + 12, nb.Y, nb.Width - 24, nb.Height);
            y += 40;
            y += 18;
            c.Para(note, hf, Th.Text3, x, y, iw, 19.5f);
            y += nh;
            if (editError != null) { c.Fit(editError, Th.F(Face.Body, 14, 600), Th.Err, x, y + 8 + 10, iw); y += 8 + 20; }
            y += 18;
            float l = BtnRight(c, "create:save", x + iw, y, 48, "Создать", Kind.Primary, Ico.None, CreateSave);
            BtnRight(c, "create:cancel", l - 12, y, 48, "Отмена", Kind.Ghost, Ico.None, CreateBack);
            BeginInvoke(new MethodInvoker(PlaceEditBoxes));   // field positions are known only after drawing
        }
    }
}

namespace PhasmoLauncher
{
    public partial class MainForm
    {
        /// <summary>
        /// The line above the card after a game (6а): where the progress went and what Fit changed before it.
        /// warn: something to look at.
        /// </summary>
        string DoneLine(GameVersion v, out bool warn)
        {
            warn = false;
            SaveSlot ds = SlotById(v.Name, doneSlot);
            string s = ds == null ? "Игра закрыта, ваш сейв на месте."
                     : ds.IsMine ? "Игра закрыта, сейв не изменился, копии нет."
                     : doneKept ? "Игра закрыта, прогресс записан в новый сейв «" + ds.Name + "», он выбран. Основной сейв не тронут."
                     : "Игра закрыта, прогресс записан в «" + ds.Name + "».";
            SessionRecord r = readOnly ? previewRecord : SessionRecord.Load(layout);
            if (r != null && r.Version == v.Name)
            {
                string problem;
                if (r.Extra.TryGetValue("problem", out problem))
                {
                    s = problem + ". " + (ds != null ? "Сейв «" + ds.Name + "» и основной на месте." : "Основной сейв на месте.");
                    warn = true;
                }
                if (r.Fit.Count > 0) s += " Перед игрой: " + string.Join("; ", r.Fit.ToArray()) + ".";
                string st;
                if (r.Extra.TryGetValue("stats", out st)) s += " " + st + ".";
                if (r.Result != "ok" && r.Error != null) { s += " Ошибка сеанса: " + r.Error; warn = true; }
            }
            if (GenOf(v) == SaveGen.E) s += " Облако аккаунта обновится, когда запустишь актуальную версию.";
            return s;
        }
    }
}
