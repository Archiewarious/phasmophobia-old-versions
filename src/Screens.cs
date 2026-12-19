using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace PhasmoLauncher
{
    /// <summary>Screen drawing. Coordinates are design pixels at 100%.</summary>
    public partial class MainForm
    {
        enum Kind { Primary, Ghost, Disabled }
        enum Ico { None, Next, Back, Download, Play }

        const float GB = 1024f * 1024 * 1024;

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.ScaleTransform(k, k);
            Canvas c = new Canvas(g);
            hots.Clear();
            blinkRect = RectangleF.Empty;
            thumb = RectangleF.Empty;
            float w = ClientSize.Width / k, h = ClientSize.Height / k;

            c.Fill(new RectangleF(0, 0, w, h), Th.Bg, 0);
            PaintTitle(c, w);
            float bottom = h;
            if (!wizard)
            {
                PaintStatus(c, w, h);
                bottom -= StatusH;
            }
            if (notice != null)
            {
                PaintNotice(c, new RectangleF(0, bottom - 48, w, 48));
                bottom -= 48;
            }
            RectangleF body = new RectangleF(0, TitleH, w, bottom - TitleH);
            GraphicsState clip = g.Save();
            g.SetClip(body);                       // in a short window the content doesn't run over the status bar
            if (wizard) PaintWizard(c, body);
            else PaintLibrary(c, body);
            g.Restore(clip);
            if (modal != Over.None) PaintModal(c, w, h);
            c.Stroke(new RectangleF(0, 0, w, h), Th.Line, 0, 1 / k, false);
        }

        // ------------------------------------------------------------ common elements

        Font Lbl { get { return Th.F(Face.Head, 12, 500); } }

        float Label(Canvas c, string text, Color col, float x, float cy)
        {
            return c.Spaced(text, Lbl, col, x, cy, .18f);
        }

        float BtnW(Canvas c, string text, float h, Ico icon)
        {
            Font f = Th.F(Face.Body, h >= 48 ? 15 : 14, 600);
            float pad = h >= 48 ? 24 : 18;
            return pad * 2 + c.W(text, f) + (icon == Ico.None ? 0 : 16 + 10);
        }

        void BtnColors(string id, Kind kind, out Color bg, out Color fg, out Color line)
        {
            bool hover = kind != Kind.Disabled && Hover(id);
            switch (kind)
            {
                case Kind.Primary: bg = hover ? Th.AccentHover : Th.Accent; fg = Th.Bg; line = Color.Transparent; break;
                case Kind.Ghost: bg = hover ? Th.GhostHover : Color.Transparent; fg = Th.Text; line = Th.GhostLine; break;
                default: bg = Th.DisBg; fg = Th.DisText; line = Th.DisLine; break;
            }
        }

        void Btn(Canvas c, string id, RectangleF r, string text, Kind kind, Ico icon, Action click)
        {
            Color bg, fg, line;
            BtnColors(id, kind, out bg, out fg, out line);
            c.Box(r, bg, line, 10);
            Font f = Th.F(Face.Body, r.Height >= 48 ? 15 : 14, 600);
            float tw = c.W(text, f) + (icon == Ico.None ? 0 : 26);
            float x = r.X + (r.Width - tw) / 2, cy = r.Y + r.Height / 2;
            if (icon == Ico.Back) { c.ArrowLeft(x, cy - 8, fg); x += 26; }
            x += c.Text(text, f, fg, x, cy);
            if (icon == Ico.Next) c.ArrowRight(x + 10, cy - 8, fg);
            AddHot(r, id, kind == Kind.Disabled ? null : click);
        }

        /// <summary>Button aligned to the right edge right; returns its left edge.</summary>
        float BtnRight(Canvas c, string id, float right, float y, float h, string text, Kind kind, Ico icon, Action click)
        {
            float w = BtnW(c, text, h, icon);
            Btn(c, id, new RectangleF(right - w, y, w, h), text, kind, icon, click);
            return right - w;
        }

        float BtnLeft(Canvas c, string id, float x, float y, float h, string text, Kind kind, Ico icon, Action click)
        {
            float w = BtnW(c, text, h, icon);
            Btn(c, id, new RectangleF(x, y, w, h), text, kind, icon, click);
            return x + w;
        }

        /// <summary>Big full-width button (60 px, Oswald, uppercase).</summary>
        void Big(Canvas c, string id, RectangleF r, string text, Kind kind, Ico icon, Action click)
        {
            Color bg, fg, line;
            BtnColors(id, kind, out bg, out fg, out line);
            c.Box(r, bg, line, 12);
            Font f = Th.F(Face.Head, 20, 500);
            float iw = icon == Ico.Download ? 22 : icon == Ico.Play ? 20 : 0;
            float tw = c.SpacedW(text, f, .16f) + (iw > 0 ? iw + 14 : 0);
            float x = r.X + (r.Width - tw) / 2, cy = r.Y + r.Height / 2;
            if (icon == Ico.Download) c.DownloadIcon(x, cy - 11, fg);
            if (icon == Ico.Play) c.PlayIcon(x, cy - 10, fg);
            if (iw > 0) x += iw + 14;
            c.Spaced(text, f, fg, x, cy, .16f);
            AddHot(r, id, kind == Kind.Disabled ? null : click);
        }

        float Link(Canvas c, string id, float x, float cy, string text, Action click)
        {
            return LinkC(c, id, x, cy, text, Th.Accent, Th.AccentLink, click);
        }

        float LinkW(Canvas c, string text) { return c.W(text, Th.F(Face.Body, 14, 500)); }

        float LinkC(Canvas c, string id, float x, float cy, string text, Color col, Color hoverCol, Action click)
        {
            Font f = Th.F(Face.Body, 14, 500);
            Color cc = Hover(id) ? hoverCol : col;
            float w = c.Text(text, f, cc, x, cy);
            float ul = cy + Th.TextHeight(f) / 2 - 1;
            c.Line(x, ul, x + w, ul, cc, 1);
            AddHot(new RectangleF(x - 2, cy - 11, w + 4, 22), id, click);
            return w;
        }

        static PointF[] StarPoints(float x, float cy, float size)
        {
            PointF[] p = new PointF[10];
            for (int i = 0; i < 10; i++)
            {
                double a = -Math.PI / 2 + i * Math.PI / 5;
                float rr = i % 2 == 0 ? size / 2 : size / 2 * 0.42f;
                p[i] = new PointF(x + size / 2 + (float)Math.Cos(a) * rr, cy + (float)Math.Sin(a) * rr + size * 0.05f);
            }
            return p;
        }

        void Star(Canvas c, float x, float cy, float size, Color col)
        {
            using (SolidBrush b = new SolidBrush(col)) c.G.FillPolygon(b, StarPoints(x, cy, size));
        }

        /// <summary>Empty star: the version is not starred.</summary>
        void StarOutline(Canvas c, float x, float cy, float size, Color col)
        {
            using (Pen pen = new Pen(col, 1.3f))
            {
                pen.LineJoin = LineJoin.Round;
                c.G.DrawPolygon(pen, StarPoints(x, cy, size));
            }
        }

        /// <summary>Text where "★ " is drawn as an icon (system fonts may lack the star).</summary>
        float StarText(Canvas c, string text, Font f, Color col, float x, float cy, bool spaced)
        {
            float x0 = x;
            if (text.StartsWith("★ ") || text.StartsWith("☆ "))
            {
                float s = f.Size * 0.9f;
                if (text[0] == '★') Star(c, x, cy, s, col);
                else StarOutline(c, x, cy, s, col);
                x += s + f.Size * 0.35f;
                text = text.Substring(2);
            }
            x += spaced ? c.Spaced(text, f, col, x, cy, .18f) : c.Text(text, f, col, x, cy);
            return x - x0;
        }

        float StarTextW(Canvas c, string text, Font f, bool spaced)
        {
            float w = 0;
            if (text.StartsWith("★ ") || text.StartsWith("☆ ")) { w = f.Size * 1.25f; text = text.Substring(2); }
            return w + (spaced ? c.SpacedW(text, f, .18f) : c.W(text, f));
        }

        static string Gb(long bytes)
        {
            if (bytes < 0) return "?";
            CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
            double g = bytes / (double)GB;
            if (g >= 100) return g.ToString("0", ru) + " ГБ";
            if (g >= 1) return g.ToString("0.0", ru) + " ГБ";
            return (bytes / (1024.0 * 1024)).ToString("0", ru) + " МБ";
        }

        static string Drive(string path)
        {
            if (string.IsNullOrEmpty(path)) return "?";
            return Path.GetPathRoot(path).TrimEnd('\\');
        }

        DiskChoice DiskFor(string root)
        {
            if (root == null) return null;
            foreach (DiskChoice d in DiskCards())
                if (FileUtil.SamePath(d.Root, root)) return d;
            foreach (DiskChoice d in disks)
                if (string.Equals(d.Drive, Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase)) return d;
            return null;
        }

        /// <summary>Short version caption: the description up to the first colon or period.</summary>
        static string ShortOf(GameVersion v)
        {
            string d = v.Description.Trim();
            while (d.Length > 0 && (char.IsSurrogate(d[0]) || (d[0] > 0x2000 && !char.IsLetterOrDigit(d[0]))))
                d = d.Substring(1).TrimStart();
            for (int i = 1; i < d.Length; i++)
            {
                if (d[i] == ':' || (d[i] == '.' && (i + 1 == d.Length || d[i + 1] == ' ') && !char.IsDigit(d[i - 1])))
                    return d.Substring(0, i);
            }
            return d.TrimEnd('.');
        }

        /// <summary>Version tag in the list and its color.</summary>
        string TagOf(GameVersion v, out Color col)
        {
            if (sessionVersion == v.Name) { col = Th.Err; return "Идёт игра"; }
            if (job != null && job.Version == v.Name) { col = Th.Accent; return "Качается" + JobPercent(" "); }
            if (deleting == v.Name) { col = Th.Text3; return "Удаляется"; }
            if (IsInstalled(v)) { col = Th.Accent; return "В Steam"; }
            if (BuildFor(v) != null) { col = Th.Accent; return "Скачана"; }
            col = Th.Text3;   // a starred version gets a star on the right of the row, not a tag
            return "";
        }

        /// <summary>Download "N %" while Steam downloads and the size is known; otherwise empty.</summary>
        string JobPercent(string prefix)
        {
            if (job == null || job.State != DownloadState.Running || job.Total <= 0) return "";
            return prefix + Math.Min(99, job.OnDisk * 100 / job.Total) + " %";
        }

        // ------------------------------------------------------------ title bar, status bar, notice

        void PaintTitle(Canvas c, float w)
        {
            c.Fill(new RectangleF(0, 0, w, TitleH), Th.Panel, 0);
            c.Line(0, TitleH - .5f, w, TitleH - .5f, Th.Line, 1);
            c.Logo(18, 13);
            Font f1 = Th.F(Face.Head, 13, 500), f2 = Th.F(Face.Head, 13, 400);
            float x = 18 + 18 + 10, cy = TitleH / 2;
            x += c.Spaced("Phasmophobia", f1, Th.Text, x, cy, .2f) + 10 + 13 * .2f;
            c.Spaced("старые версии", f2, Th.Text3, x, cy, .2f);

            RectangleF close = new RectangleF(w - 10 - 36, 8, 36, 28);
            RectangleF min = new RectangleF(close.X - 10 - 36, 8, 36, 28);
            if (Hover("win:min")) c.Fill(min, Th.WinHover, 6);
            if (Hover("win:close")) c.Fill(close, Th.WinHover, 6);
            c.Minimize(min.X + 12, min.Y + 8, Hover("win:min") ? Th.Text : Th.Text3);
            c.Close(close.X + 12, close.Y + 8, Hover("win:close") ? Th.Text : Th.Text3);
            AddHot(min, "win:min", delegate { WindowState = FormWindowState.Minimized; });
            AddHot(close, "win:close", delegate { Close(); });
        }

        float StatusItem(Canvas c, float x, float cy, Color dot, string text, string id, Action click)
        {
            Font f = Th.F(Face.Body, 13, 400);
            bool hover = click != null && Hover(id);
            c.Circle(x + 3.5f, cy, 3.5f, dot);
            float w = c.Text(text, f, hover ? Th.Text : Th.Text2, x + 14, cy);
            if (click != null) AddHot(new RectangleF(x - 4, cy - 12, w + 22, 24), id, click);
            return x + 14 + w;
        }

        static readonly string AppVersion = ((System.Reflection.AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(
            typeof(MainForm).Assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute))).InformationalVersion;
        const string TelegramUrl = "https://t.me/ArchiEWariouS";
        const string SourceUrl = "https://github.com/Archiewarious/phasmophobia-old-versions";

        /// <summary>Status bar link: grey, brighter on hover, opens the url in the browser.</summary>
        float StatusLink(Canvas c, string id, float x, float cy, string text, string url)
        {
            Font f = Th.F(Face.Body, 13, 400);
            Color col = Hover(id) ? Th.Text : Th.Text2;
            float lw = c.Text(text, f, col, x, cy);
            float ul = cy + Th.TextHeight(f) / 2 - 1;
            c.Line(x, ul, x + lw, ul, col, 1);
            AddHot(new RectangleF(x - 2, cy - 11, lw + 4, 22), id, delegate
            {
                try { SteamEnv.OpenUrl(url); } catch (Exception ex) { Log.Write("Ссылка " + url + ": " + ex.Message); }
            });
            return lw;
        }

        void PaintStatus(Canvas c, float w, float h)
        {
            RectangleF r = new RectangleF(0, h - StatusH, w, StatusH);
            c.Fill(r, Th.Panel, 0);
            c.Line(0, r.Y + .5f, w, r.Y + .5f, Th.Line, 1);
            float x = 20, cy = r.Y + StatusH / 2;
            Font f = Th.F(Face.Body, 13, 400);

            if (env.SteamPath == null) x = StatusItem(c, x, cy, Th.Err, "Steam не найден", null, null);
            else if (steamOpen) x = StatusItem(c, x, cy, Th.Accent, "Steam открыт", null, null);
            else x = StatusItem(c, x, cy, Th.Text3, "Steam закрыт", null, null);
            x += 18;

            if (cloudBackRunning) x = StatusItem(c, x, cy, Th.Warn, "Облако: возвращаю, Steam перезапускается…", null, null);
            else if (cloudBusy) x = StatusItem(c, x, cy, Th.Warn, "Облако: " + (cloudEnabling ? "включаю" : "выключаю") + ", Steam перезапускается…", null, null);
            else if (env.CloudEnabled == false) x = StatusItem(c, x, cy, Th.Accent, "Облако выключено", null, null);
            else x = StatusItem(c, x, cy, Th.Text3, env.CloudEnabled == true ? "Облако включено" : "Облако не проверено", null, null);
            x += 18;

            string root = SelectedRoot;
            if (root == null) x += c.Text(scanning ? "Ищу диски…" : "Диск для версий не выбран", f, Th.Text2, x, cy);
            else
            {
                x += c.Text("Версии на ", f, Th.Text2, x, cy);
                x += c.Text(Drive(root), Th.F(Face.Mono, 13, 400), Th.Text, x, cy);
                DiskChoice d = DiskFor(root);
                if (d != null && d.Free >= 0) x += c.Text(", свободно " + Gb(d.Free), f, Th.Text2, x, cy);
            }
            x += 18;

            if (job != null)
            {
                string jv = job.Version;
                x = StatusItem(c, x, cy, Th.Accent, "Качается " + job.Version + JobPercent(" · "), "st:job", delegate { Select(jv, true); }) + 18;
            }
            if (deleting != null)
            {
                string dv = deleting;
                x = StatusItem(c, x, cy, Th.Text3, "Удаляю " + deleting + DeletePercent(" · "), "st:del", delegate { Select(dv, true); });
            }

            // "Настройки" on the right
            Font sf = Th.F(Face.Body, 13, 500);
            float sw = 10 + 14 + 6 + c.W("Настройки", sf) + 10;
            RectangleF sb = new RectangleF(w - 16 - sw, r.Y + 4, sw, 28);

            // a newer release: «Доступна X — Обновить» instead of the version (6б)
            if (updateVersion != null)
            {
                string ut = updating ? "Скачиваю " + updateVersion + "…" : "Доступна " + updateVersion + " — Обновить";
                float uw = c.W(ut, f);
                float ux = sb.X - 12 - uw;
                if (ux > x + 18)
                {
                    Color uc = updating ? Th.Text3 : Hover("st:update") ? Th.Text : Th.Accent;
                    c.Text(ut, f, uc, ux, cy);
                    if (!updating)
                    {
                        float ul = cy + Th.TextHeight(f) / 2 - 1;
                        c.Line(ux, ul, ux + uw, ul, uc, 1);
                        AddHot(new RectangleF(ux - 2, cy - 11, uw + 4, 22), "st:update", DoUpdate);
                    }
                }
            }
            else
            {
                // Version, author and source links left of "Настройки"; hidden when the items on the left need the room
                string ver = "v" + AppVersion + " · автор ";
                float cw = c.W(ver, f) + c.W("archiewarious", f) + c.W(" · ", f) + c.W("код на GitHub", f);
                float cx = sb.X - 12 - cw;
                if (cx > x + 18)
                {
                    cx += c.Text(ver, f, Th.Text3, cx, cy);
                    cx += StatusLink(c, "st:tg", cx, cy, "archiewarious", TelegramUrl);
                    cx += c.Text(" · ", f, Th.Text3, cx, cy);
                    StatusLink(c, "st:src", cx, cy, "код на GitHub", SourceUrl);
                }
            }
            bool hover = Hover("st:settings");
            if (hover) c.Fill(sb, Th.WinHover, 6);
            Color col = hover ? Th.Text : Th.Text3;
            c.Gear(sb.X + 10, cy - 7, col);
            c.Text("Настройки", sf, col, sb.X + 30, cy);
            AddHot(sb, "st:settings", delegate { modal = Over.Settings; PlaceSearch(); Invalidate(); });
        }

        void PaintNotice(Canvas c, RectangleF r)
        {
            c.Fill(r, Th.Card, 0);
            c.Line(0, r.Y + .5f, r.Width, r.Y + .5f, Th.Line, 1);
            Color col = noticeWarn ? Th.Warn : Th.Accent;
            c.Circle(r.X + 24, r.Y + r.Height / 2, 4, col);
            float lw = LinkW(c, "Понятно");
            Font f = Th.F(Face.Body, 13, 400);
            float max = r.Width - 40 - lw - 40;
            List<string> lines = c.Wrap(notice, f, max);
            if (lines.Count > 2) { lines[1] = c.Cut(lines[1] + " " + lines[2], f, max); lines.RemoveRange(2, lines.Count - 2); }
            float y0 = r.Y + r.Height / 2 - lines.Count * 9;
            for (int i = 0; i < lines.Count; i++) c.Text(lines[i], f, Th.Text, r.X + 40, y0 + 9 + i * 18);
            Link(c, "notice:ok", r.Right - 24 - lw, r.Y + r.Height / 2, "Понятно", delegate { notice = null; Invalidate(); });
        }

        // ------------------------------------------------------------ setup wizard

        void PaintWizard(Canvas c, RectangleF r)
        {
            const float AsideW = 290;
            RectangleF aside = new RectangleF(r.X, r.Y, AsideW, r.Height);
            c.Fill(aside, Th.Panel, 0);
            c.Line(aside.Right - .5f, aside.Y, aside.Right - .5f, aside.Bottom, Th.Line, 1);
            float x = aside.X + 24, y = aside.Y + 36, iw = AsideW - 48;
            Label(c, "Первый запуск", Th.Text3, x + 6, y + 8);
            y += 16 + 24;

            string[] titles = { "Проверка", "Диск для версий" };
            string[] subs = { "Steam, игра и сейв", "куда класть скачанное" };
            string[] dones = { "всё найдено", "выбран" };
            for (int i = 0; i < titles.Length; i++)
            {
                int n = i + 1;
                bool active = n == wizStep, done = n < wizStep;
                RectangleF li = new RectangleF(x, y, iw, 66);
                if (active) c.Box(li, Th.Sel, Th.Line2, 10);
                float cx = li.X + 14 + 14, cy = li.Y + li.Height / 2;
                Font num = Th.F(Face.Mono, 13, active ? 600 : 400);
                if (active)
                {
                    c.Circle(cx, cy, 14, Th.Accent);
                    c.Text(n.ToString(), num, Th.Bg, cx - c.W(n.ToString(), num) / 2, cy);
                }
                else if (done)
                {
                    c.Circle(cx, cy, 14, Th.Done);
                    c.Check(cx - 7, cy - 7, 14, Th.Accent, 2);
                }
                else
                {
                    c.Ring(cx, cy, 14, Th.Future, 1);
                    c.Text(n.ToString(), num, Th.Text3, cx - c.W(n.ToString(), num) / 2, cy);
                }
                float tx = li.X + 14 + 28 + 14;
                c.Text(titles[i], Th.F(Face.Body, 15, 600), active ? Th.Text : Th.Text2, tx, cy - 10);
                c.Text(done ? dones[i] : subs[i], Th.F(Face.Body, 13, 400), active ? Th.Text2 : Th.Text3, tx, cy + 11);
                y += 66 + 6;
            }

            string note = wizStep == 1 ? "Это один раз и на пару минут. Дальше только «Играть»."
                : "Диск можно сменить в любой момент: уже скачанные версии программа найдёт сама.";
            Font hand = Th.F(Face.Hand, 23, 600);
            float nw = iw - 6, lh = 26.5f;
            float nh = c.ParaH(note, hand, nw, lh);
            float ny = aside.Bottom - 32 - nh;
            if (ny > y + 20)
            {
                GraphicsState st = c.G.Save();
                c.G.TranslateTransform(x + 6 + nw / 2, ny + nh / 2);
                c.G.RotateTransform(-2);
                c.Para(note, hand, Th.Accent, -nw / 2, -nh / 2, nw, lh);
                c.G.Restore(st);
            }

            RectangleF main = RectangleF.FromLTRB(aside.Right + 56, r.Y + 44, r.Right - 56, r.Bottom - 40);
            float my = main.Y;
            Label(c, "Шаг " + wizStep + " из " + titles.Length, Th.Accent, main.X, my + 8);
            my += 16 + 14;
            string h1 = wizStep == 1 ? Step1Title() : "Куда класть версии";
            Font hf = Th.F(Face.Head, 40, 500);
            my += c.Para(h1.ToUpper(CultureInfo.GetCultureInfo("ru-RU")), hf, Th.Text, main.X, my, main.Width, 44) + 14;
            string p = wizStep == 1 ? Step1Text()
                : "Одна версия занимает десятки гигабайт: например, 0.10.1.2 весит 26,6 ГБ. Выберите диск, где больше места.";
            my += c.Para(p, Th.F(Face.Body, 16, 400), Th.Text2, main.X, my, Math.Min(640, main.Width), 24.8f) + 14;

            if (wizStep == 1) PaintCheck(c, main, my);
            else PaintDisks(c, main, my);
        }

        bool SaveFound { get { return Directory.Exists(layout.LiveDir); } }

        string Step1Title()
        {
            if (env.SteamPath == null) return "Не найден Steam";
            return env.GameInstalled && SaveFound ? "Всё на месте" : "Почти всё на месте";
        }

        string Step1Text()
        {
            if (env.SteamPath == null) return "Без Steam программа не сможет ни скачать версию, ни запустить её. Ниже написано, что сделать.";
            return env.GameInstalled && SaveFound
                ? "Программа сама нашла Steam, игру и ваш сейв. Указывать ничего не нужно."
                : "Главное найдено. Ниже написано, чего не хватает и важно ли это.";
        }

        void CheckCard(Canvas c, RectangleF r, bool ok, string title, string sub, bool mono, string tag)
        {
            c.Box(r, Th.Card, Th.CardLine, 12);
            float cx = r.X + 20 + 18, cy = r.Y + r.Height / 2;
            if (ok)
            {
                c.Circle(cx, cy, 18, Th.Done);
                c.Check(cx - 8, cy - 8, 16, Th.Accent, 2);
            }
            else
            {
                c.Circle(cx, cy, 18, Th.WarnBg);
                Font bang = Th.F(Face.Body, 18, 700);
                c.Text("!", bang, Th.Warn, cx - c.W("!", bang) / 2, cy);
            }
            float tagW = c.SpacedW(tag, Lbl, .18f);
            float tx = cx + 18 + 16, tw = r.Right - 20 - tagW - 16 - tx;
            c.Text(title, Th.F(Face.Body, 16, 600), Th.Text, tx, cy - 11);
            c.Fit(sub, mono ? Th.F(Face.Mono, 13, 400) : Th.F(Face.Body, 13, 400), ok ? Th.Text3 : Th.Text2, tx, cy + 11, tw);
            Label(c, tag, ok ? Th.Accent : Th.Warn, r.Right - 20 - tagW, cy);
        }

        static string ShortPath(string path)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home) && path.StartsWith(home, StringComparison.OrdinalIgnoreCase))
                return "…" + path.Substring(home.Length);
            return path;
        }

        void PaintCheck(Canvas c, RectangleF main, float y)
        {
            y += 10;
            GameVersion iv = env.InstalledVersion;
            bool steam = env.SteamPath != null, game = env.GameInstalled, save = SaveFound;
            CheckCard(c, new RectangleF(main.X, y, main.Width, 72), steam, "Steam",
                steam ? env.SteamPath + (env.AccountId != 0 ? " · вход выполнен" : " · войдите в аккаунт")
                      : "Установите Steam и войдите в аккаунт, потом нажмите «Проверить снова»",
                steam, steam ? "Найден" : "Нет");
            y += 82;
            CheckCard(c, new RectangleF(main.X, y, main.Width, 72), game,
                game ? "Phasmophobia " + (iv != null ? iv.Name : "build " + env.GameBuildId) : "Phasmophobia",
                game ? "текущая версия в Steam" : "Не установлена в Steam. Старые версии работают и без неё, если игра есть в аккаунте",
                game, game ? "Найдена" : "Нет");
            y += 82;
            CheckCard(c, new RectangleF(main.X, y, main.Width, 72), save, "Ваш сейв",
                save ? ShortPath(layout.LiveDir) : "Пока нет. Ничего страшного: у старой версии будет свой сейв",
                save, save ? "Найден" : "Нет");
            y += 72 + 20;

            string safe = "Ваш прогресс в безопасности. Перед игрой в старую версию программа откладывает ваш сейв в сторону и делает копию, а после выхода из игры возвращает его на место.";
            Font f = Th.F(Face.Body, 14, 400);
            float tw = main.Width - 40 - 20 - 14;
            float th = c.ParaH(safe, f, tw, 21.7f);
            RectangleF box = new RectangleF(main.X, y, main.Width, th + 32);
            c.Stroke(box, Th.GhostLine, 12, 1, true);
            c.Shield(box.X + 20, box.Y + 17, Th.Text2);
            c.Para(safe, f, Th.Text2, box.X + 20 + 20 + 14, box.Y + 16, tw, 21.7f);

            float by = main.Bottom - 48;
            if (!steam || !game)
                BtnLeft(c, "wz:recheck", main.X, by, 48, "Проверить снова", Kind.Ghost, Ico.None, delegate { RefreshEnv(); });
            BtnRight(c, "wz:next", main.Right, by, 48, "Далее", steam ? Kind.Primary : Kind.Disabled, Ico.Next, WizardNext);
        }

        void PaintDisks(Canvas c, RectangleF main, float y)
        {
            y += 8;
            List<DiskChoice> cards = DiskCards();
            if (cards.Count == 0)
            {
                c.Text(scanning ? "Ищу диски…" : "Не нашлось ни одного локального диска NTFS.", Th.F(Face.Body, 15, 400), Th.Text2, main.X, y + 12);
                y += 40;
            }
            else
            {
                bool compact = cards.Count > 2;
                int cols = cards.Count <= 4 ? 2 : 3;
                float gap = 14, cw = (main.Width - gap * (cols - 1)) / cols;
                long bestFree = -1;
                foreach (DiskChoice d in cards) if (d.Free > bestFree) bestFree = d.Free;
                float noteH = 19.5f;
                foreach (DiskChoice d in cards)
                {
                    bool warn;
                    noteH = Math.Max(noteH, c.ParaH(DiskNote(d, d.Free == bestFree && cards.Count > 1, out warn), Th.F(Face.Body, 13, 400), cw - (compact ? 32 : 44), 19));
                }
                float chh = (compact ? 128 : 169) - 19.5f + noteH;
                for (int i = 0; i < cards.Count; i++)
                {
                    RectangleF r = new RectangleF(main.X + (i % cols) * (cw + gap), y + (i / cols) * (chh + gap), cw, chh);
                    DiskCard(c, r, cards[i], compact, cards[i].Free == bestFree && cards.Count > 1);
                }
                y += ((cards.Count + cols - 1) / cols) * (chh + gap);
            }

            // path row
            RectangleF pl = new RectangleF(main.X, y, main.Width, 50);
            c.Box(pl, Th.Panel, Th.Line, 12);
            Font f14 = Th.F(Face.Body, 14, 400);
            float x = pl.X + 18, cy = pl.Y + 25;
            x += c.Text("Версии будут лежать в", f14, Th.Text3, x, cy) + 10;
            string lt = "Другая папка…";
            float lw = LinkW(c, lt);
            string path = wizRoot == null ? "—" : Path.Combine(wizRoot, "builds");
            c.Fit(path, Th.F(Face.Mono, 13, 400), Th.Text, x, cy, pl.Right - 18 - lw - 10 - x);
            Link(c, "wz:folder", pl.Right - 18 - lw, cy, lt, OtherFolder);

            float by = main.Bottom - 48;
            BtnLeft(c, "wz:back", main.X, by, 48, wizSingle ? "Отмена" : "Назад", Kind.Ghost, Ico.Back, WizardBack);
            BtnRight(c, "wz:next", main.Right, by, 48, wizSingle ? "Готово" : "Готово, к версиям",
                wizRoot != null ? Kind.Primary : Kind.Disabled, Ico.Next, WizardNext);
        }

        void DiskCard(Canvas c, RectangleF r, DiskChoice d, bool compact, bool most)
        {
            string id = "disk:" + d.Root;
            bool on = wizRoot != null && FileUtil.SamePath(wizRoot, d.Root);
            c.Box(r, on ? Th.OkBg : Th.Card, on ? Th.Accent : Hover(id) ? Th.Future : Th.CardLine, 14);
            float px = compact ? 16 : 22, py = compact ? 14 : 20;
            float x = r.X + px, y = r.Y + py, right = r.Right - px;

            // top: icon, letter, label, type; radio on the right
            c.DiskIcon(x, y + 8);
            float tx = x + 30 + 14;
            string letter = Drive(d.Root);
            Font lf = Th.F(Face.Mono, 22, 600);
            float lw = c.Text(letter, lf, Th.Text, tx, y + 14);
            string label = d.Custom ? "Своя папка" : string.IsNullOrEmpty(d.Label) ? "Локальный диск" : d.Label;
            c.Fit(label, Th.F(Face.Body, 15, 600), Th.Text, tx + lw + 10, y + 15, right - 22 - 14 - (tx + lw + 10));
            string kind = (d.Ssd == true ? "SSD" : d.Ssd == false ? "HDD" : "Диск") + (d.SteamLibrary ? " · здесь Steam" : "");
            Label(c, kind, Th.Text3, tx, y + 38);
            float rx = right - 11, ry = y + 23;
            if (on)
            {
                c.Circle(rx, ry, 11, Th.Accent);
                c.Circle(rx, ry, 5, Th.Bg);
            }
            else c.Ring(rx, ry, 11, Th.Future, 2);
            y += 47 + (compact ? 10 : 14);

            // space
            long total;
            if (!diskTotals.TryGetValue(d.Drive, out total)) total = -1;
            bool warn;
            string note = DiskNote(d, most, out warn);
            Font f14 = Th.F(Face.Body, 14, 400);
            float fx = x + c.Text("Свободно ", f14, Th.Text2, x, y + 9);
            c.Text(Gb(d.Free), Th.F(Face.Mono, 14, 600), Th.Text, fx, y + 9);
            if (total > 0)
            {
                string of = "из " + Gb(total);
                Font mf = Th.F(Face.Mono, 14, 400);
                c.Text(of, mf, Th.Text3, right - c.W(of, mf), y + 9);
            }
            y += 19 + 8;
            RectangleF bar = new RectangleF(x, y, right - x, 6);
            c.Fill(bar, Th.CardLine, 3);
            if (total > 0 && d.Free >= 0)
            {
                float used = Math.Max(0, Math.Min(1, (total - d.Free) / (float)total));
                if (used > 0) c.Fill(new RectangleF(bar.X, bar.Y, Math.Max(6, bar.Width * used), 6), warn ? Th.Warn : Th.BarFill, 3);
            }
            y += 6 + (compact ? 10 : 14);

            c.Para(note, Th.F(Face.Body, 13, 400), warn ? Th.Warn : Th.Accent, x, y, right - x, 19);

            AddHot(r, id, delegate { wizRoot = d.Root; Invalidate(); });
        }

        /// <summary>How many versions fit on the drive (about 27 GB each, like 0.10.1.2).</summary>
        static string DiskNote(DiskChoice d, bool most, out bool warn)
        {
            long n = d.Free < 0 ? -1 : d.Free / (long)(27 * GB);
            warn = n >= 0 && n < 2;
            return n < 0 ? "Не удалось узнать свободное место"
                : n == 0 ? "Места мало: версия не поместится"
                : n == 1 ? "Места впритык: хватит на одну версию"
                : (most ? "Больше всего места: хватит" : "Хватит") + " примерно на " + n + " " + Versions(n);
        }

        static string Versions(long n)
        {
            long m10 = n % 10, m100 = n % 100;
            if (m10 == 1 && m100 != 11) return "такую версию";
            if (m10 >= 2 && m10 <= 4 && (m100 < 12 || m100 > 14)) return "такие версии";
            return "таких версий";
        }

        // ------------------------------------------------------------ library

        sealed class Row
        {
            public int Year;
            public GameVersion V;
            public bool Current;
            public string Name { get { return Current ? CurrentRow : V == null ? null : V.Name; } }
        }

        bool Playable(GameVersion v) { return IsInstalled(v) || BuildFor(v) != null; }

        List<Row> BuildRows(out int countAll, out int countStar, out int countHave)
        {
            string q = search.Text.Trim();
            List<Row> rows = new List<Row>();
            countAll = Catalog.All.Count + (HasUnknownCurrent ? 1 : 0);
            countStar = countHave = 0;
            foreach (GameVersion v in Catalog.All)
            {
                if (IsFav(v)) countStar++;
                if (Playable(v)) countHave++;
            }
            if (HasUnknownCurrent)
            {
                countHave++;
                if (filter != 1 && q.Length == 0)
                {
                    rows.Add(new Row { Year = -1 });
                    rows.Add(new Row { Current = true });
                }
            }
            int last = int.MinValue;
            foreach (GameVersion v in Catalog.All)
            {
                if (filter == 1 && !IsFav(v)) continue;
                if (filter == 2 && !Playable(v)) continue;
                if (q.Length > 0 && !Matches(v, q)) continue;
                if (v.Year != last) { rows.Add(new Row { Year = v.Year }); last = v.Year; }
                rows.Add(new Row { V = v });
            }
            return rows;
        }

        void PaintLibrary(Canvas c, RectangleF r)
        {
            const float AsideW = 400;
            RectangleF aside = new RectangleF(r.X, r.Y, AsideW, r.Height);
            c.Fill(aside, Th.Aside, 0);
            c.Line(aside.Right - .5f, aside.Y, aside.Right - .5f, aside.Bottom, Th.Line, 1);

            // search: the input itself is a real TextBox on top
            RectangleF sb = new RectangleF(aside.X + 20, aside.Y + 20, AsideW - 36, 42);
            c.Box(sb, Th.Card, search.Focused ? Th.Line2 : Th.CardLine, 10);
            c.Search(sb.X + 14, sb.Y + 13, Th.Text3);
            AddHot(sb, "search", delegate { search.Focus(); });

            int all, star, have;
            List<Row> rows = BuildRows(out all, out star, out have);

            // filters
            float px = aside.X + 20, py = sb.Bottom + 14;
            string[] pills = { "Все " + all, "★ Лучшие " + star, "Скачанные " + have };
            Font pf = Th.F(Face.Body, 13, 600);
            for (int i = 0; i < 3; i++)
            {
                float pw = StarTextW(c, pills[i], pf, false) + 24 + 2;
                RectangleF pr = new RectangleF(px, py, pw, 34);
                string id = "pill:" + i;
                bool on = filter == i;
                c.Box(pr, on ? Th.Text : Color.Transparent, on ? Th.Text : Th.Line2, 17);
                StarText(c, pills[i], pf, on ? Th.Bg : Hover(id) ? Th.Text : Th.Text2, pr.X + 13, pr.Y + 17, false);
                int fi = i;
                AddHot(pr, id, delegate { filter = fi; listScroll = 0; Invalidate(); });
                px += pw + 8;
            }

            // list
            listView = RectangleF.FromLTRB(aside.X + 20, py + 34 + 14, aside.Right - 16, aside.Bottom);
            float rowW = listView.Width - 4;
            order.Clear();
            float total = 0, selTop = -1, selBottom = -1;
            foreach (Row row in rows)
            {
                if (row.V == null && !row.Current) { total += 36; continue; }
                if (row.Name == selName) { selTop = total; selBottom = total + 63; }
                order.Add(row.Name);
                total += 63 + 2;
            }
            total += 16;
            listContentH = total;
            if (scrollPending && selTop >= 0)
            {
                if (selTop - 36 < listScroll) listScroll = Math.Max(0, selTop - 36);
                else if (selBottom + 16 > listScroll + listView.Height) listScroll = selBottom + 16 - listView.Height;
            }
            scrollPending = false;
            listScroll = Math.Max(0, Math.Min(Math.Max(0, total - listView.Height), listScroll));

            GraphicsState gs = c.G.Save();
            c.G.SetClip(listView);
            float y = listView.Y - listScroll;
            Font mono = Th.F(Face.Mono, 15, 600), shortF = Th.F(Face.Body, 13, 400);
            int items = 0;
            foreach (Row row in rows)
            {
                if (row.V == null && !row.Current)
                {
                    if (y + 36 > listView.Y && y < listView.Bottom)
                        Label(c, row.Year < 0 ? "Сейчас в Steam" : row.Year.ToString(CultureInfo.InvariantCulture), Th.Text3, listView.X + 14, y + 14 + 8);
                    y += 36;
                    continue;
                }
                items++;
                RectangleF rr = new RectangleF(listView.X, y, rowW, 63);
                if (rr.Bottom > listView.Y && rr.Y < listView.Bottom)
                {
                    string id = "row:" + row.Name, fid = "fav:" + row.Name;
                    bool sel = row.Name == selName;
                    if (sel) c.Box(rr, Th.Sel, Th.SelLine, 10);
                    else if (Hover(id) || Hover(fid)) c.Fill(rr, Th.RowHover, 10);
                    string name, sub, tag;
                    Color tagCol;
                    if (row.Current)
                    {
                        name = "Steam · текущая";
                        sub = "build " + env.GameBuildId + ", обычный запуск из Steam";
                        tag = "В Steam";
                        tagCol = Th.Accent;
                    }
                    else
                    {
                        name = row.V.Name;
                        sub = ShortOf(row.V);
                        tag = TagOf(row.V, out tagCol);
                    }
                    float tagW = StarTextW(c, tag, Lbl, true);
                    float l1 = rr.Y + 11 + 10;
                    float nameW = c.Text(name, mono, Th.Text, rr.X + 15, l1);
                    float right = rr.Right - 15;
                    RectangleF starR = RectangleF.Empty;
                    if (row.V != null)
                    {
                        // star: always for starred versions, on row hover for the rest
                        bool fav = IsFav(row.V), over = Hover(fid);
                        if (fav) Star(c, right - 15, l1, 15, over ? Th.Text : Th.Warn);
                        else if (over || Hover(id)) StarOutline(c, right - 15, l1, 15, over ? Th.Warn : Th.Text3);
                        starR = new RectangleF(right - 15 - 7, rr.Y + 2, 15 + 14, 38);
                        right -= 15 + 10;
                    }
                    if (tag.Length > 0) StarText(c, tag, Lbl, tagCol, right - tagW, l1, true);
                    // release day and month: next to the number, or on a second line if it doesn't fit before the tag
                    string dm = row.V != null ? row.V.DayMonth : "";
                    Font df = Th.F(Face.Mono, 12, 400);
                    float dx = rr.X + 15 + nameW + 10;
                    bool dateUp = dm.Length > 0 && dx + c.W(dm, df) <= right - tagW - (tag.Length > 0 ? 12 : 0);
                    if (dateUp) c.Text(dm, df, Th.Text3, dx, l1 + 1);
                    c.Fit(dm.Length > 0 && !dateUp ? dm + " · " + sub : sub, shortF, Th.Text2, rr.X + 15, rr.Y + 11 + 20 + 3 + 9, rr.Width - 30);
                    string nm = row.Name;
                    AddHot(RectangleF.Intersect(rr, listView), id, delegate { Select(nm, false); });
                    if (row.V != null) AddHot(RectangleF.Intersect(starR, listView), fid, delegate { ToggleFav(nm); });
                }
                y += 63 + 2;
            }
            if (items == 0)
            {
                string empty = filter == 2 && search.Text.Trim().Length == 0
                    ? "Пока ничего не скачано. Выберите версию и нажмите «Скачать»."
                    : "Ничего не нашлось. Попробуйте номер версии, карту или ивент.";
                c.Para(empty, Th.F(Face.Hand, 22, 600), Th.Text2, listView.X + 14, listView.Y + 24, rowW - 28, 26.4f);
            }
            c.G.Restore(gs);

            // scroll bar
            if (total > listView.Height)
            {
                float th = Math.Max(30, listView.Height * listView.Height / total);
                float ty = listView.Y + (listView.Height - th) * listScroll / (total - listView.Height);
                thumb = new RectangleF(listView.Right - 4, ty, 4, th);
                c.Fill(thumb, dragThumb ? Th.Future : Th.Line2, 2);
                AddHot(new RectangleF(thumb.X - 3, thumb.Y, 10, thumb.Height), "thumb", null);
            }

            PaintPane(c, RectangleF.FromLTRB(aside.Right, r.Y, r.Right, r.Bottom));
        }

        // ------------------------------------------------------------ library right pane

        void PaintPane(Canvas c, RectangleF r)
        {
            if (selName == CurrentRow) { PaintVersion(c, r, null); return; }
            GameVersion v = Selected;
            if (v == null)
            {
                c.Para(scanning ? "Ищу скачанные версии…" : "Выберите версию слева.", Th.F(Face.Hand, 28, 600), Th.Text2, r.X + 48, r.Y + 36, r.Width - 96, 34);
                return;
            }
            if (sessionVersion == v.Name) PaintPlaying(c, r, v);
            else if (job != null && job.Version == v.Name) PaintDownload(c, r, v);
            else if (finishedVersion == v.Name) PaintDownload(c, r, v);
            else if (deletedVersion == v.Name && deleting == null) PaintDeleted(c, r, v);
            else PaintVersion(c, r, v);   // after a game too: the card with a line on top (no separate screen)
        }

        /// <summary>Version header: tag, star button, number and release date, caption. Returns the bottom.</summary>
        float VersionHead(Canvas c, float x, float y, float w, GameVersion v, string tag, Color tagCol, bool full, float reserve)
        {
            float lx = x;
            if (tag.Length > 0) lx += StarText(c, tag, Lbl, tagCol, x, y + 9, true) + 14;
            if (full && v != null)
            {
                // "☆ В лучшие" / "★ В лучших": the user's own list
                bool fav = IsFav(v), over = Hover("pane:fav");
                string ft = fav ? "★ В лучших" : "☆ В лучшие";
                Font ff = Th.F(Face.Body, 13, 600);
                RectangleF fr = new RectangleF(lx, y - 3, StarTextW(c, ft, ff, false) + 22, 24);
                if (fr.Right <= x + w - reserve)
                {
                    c.Box(fr, fav ? Th.WarnBg : Color.Transparent, over ? Th.Line2 : fav ? Th.WarnLine : Th.CardLine, 12);
                    StarText(c, ft, ff, fav ? Th.Warn : over ? Th.Text : Th.Text2, fr.X + 11, y + 9, false);
                    string fn = v.Name;
                    AddHot(fr, "pane:fav", delegate { ToggleFav(fn); });
                }
            }
            y += 18 + 16;
            string name = v == null ? "Steam · текущая" : v.Name;
            Font hf = Th.F(Face.Head, 76, 500);
            if (c.W(name, hf) > w) hf = Th.F(Face.Head, 56, 500);
            float nw = c.Text(name, hf, Th.Text, x, y + 38);
            // "Вышла 15 августа 2024": right of the number at its baseline; if it doesn't fit, on a line below
            string rel = full && v != null ? v.Released : "";
            Font rf = Th.F(Face.Body, 17, 500);
            bool relBelow = rel.Length > 0 && nw + 28 + c.W(rel, rf) > w;
            if (rel.Length > 0 && !relBelow) c.Text(rel, rf, Th.Text2, x + nw + 28, y + 38 + 19);
            y += 76 + 2;
            if (relBelow) { c.Text(rel, rf, Th.Text2, x, y + 12); y += 24 + 6; }
            string sub = v == null ? "build " + env.GameBuildId : ShortOf(v);
            y += c.Para(sub, Th.F(Face.Hand, 28, 600), Th.Accent, x, y, w, 33.6f) + 16;
            return y;
        }

        void InfoCards(Canvas c, float x, float y, float w, string size, string save)
        {
            float cw = (w - 10) / 2;
            string[] t = { "Размер", "Сейв" }, v = { size, save };
            for (int i = 0; i < 2; i++)
            {
                RectangleF r = new RectangleF(x + i * (cw + 10), y, cw, 66);
                c.Box(r, Th.Card, Th.CardLine2, 10);
                Label(c, t[i], Th.Text3, r.X + 16, r.Y + 12 + 8);
                c.Fit(v[i], Th.F(Face.Body, 15, 400), Th.Text, r.X + 16, r.Y + 12 + 16 + 4 + 10, cw - 32);
            }
        }

        List<string> Warnings(GameVersion v)
        {
            List<string> w = new List<string>();
            if (v == null || IsInstalled(v)) return w;
            if (v.SoloOnly) w.Add("Только одиночная игра: онлайн работает со сборки от 29.10.2020.");
            if (v.WindowsVoiceOnly) w.Add("Голос призрак слышит только через распознавание речи Windows — на Windows 11 оно почти наверняка не работает.");
            w.Add("Не нажимайте в игре Reset Save File: с 0.8.0.0 он стирает и облачный бэкап самой игры.");
            w.Add("Играть вместе можно только на одной и той же версии.");
            return w;
        }

        void PaintVersion(Canvas c, RectangleF r, GameVersion v)
        {
            float x = r.X + 48, y = r.Y + 36, w = r.Width - 96, bottom = r.Bottom - 32;
            bool current = v == null || IsInstalled(v);
            BuildInfo b = BuildFor(v);
            string tag;
            Color tagCol;
            if (current) { tag = "В Steam"; tagCol = Th.Accent; }
            else if (b != null) { tag = "Скачана"; tagCol = Th.Accent; }
            else { tag = "Версия"; tagCol = Th.Text3; }
            bool old = b != null && !current;
            bool del = old && deleting == v.Name;
            if (old && b.Size > 0) tag += " · " + Gb(b.Size) + (b.Own >= 0 && b.Own < b.Size - (1L << 28) ? " · своих " + Gb(b.Own) : "");
            float reserve = 0;
            if (CanDelete(v, b))
            {
                // "Удалить версию": a gray link on the right of the tag row
                string dt = "Удалить версию";
                reserve = LinkW(c, dt) + 16;
                GameVersion dv = v;
                LinkC(c, "pane:delete", x + w - LinkW(c, dt), y + 9, dt, Th.Text2, Th.Text, delegate { AskDelete(dv); });
            }
            y = VersionHead(c, x, y, w, v, tag, tagCol, true, reserve);

            List<SaveSlot> slots = current ? new List<SaveSlot>() : SlotsOf(v.Name);
            SaveSlot cs = old && !del && slots.Count > 0 ? CurrentSlot(v.Name) : null;   // save row above "Играть"
            string desc = v == null ? "Обычный запуск через Steam: текущая версия и ваш сейв. Папка игры: " + env.GameDir : v.Description;
            if (b != null && !current)
                desc = slots.Count > 0
                    ? "Перед запуском программа отложит ваш основной сейв, а после выхода вернёт. Прогресс запишется в выбранный сейв этой версии."
                    : "Скачана и готова. При первом запуске программа спросит, с какого сейва начать.";
            if (del) desc = "Удаляю версию: файлы стираются навсегда, мимо корзины. Окно можно не закрывать, это займёт до пары минут.";
            Font df = Th.F(Face.Body, 15, 400);
            y += c.Para(desc, df, Th.Text2, x, y, Math.Min(560, w), 24) + 20;
            if (v != null && !current && !del && doneVersion != v.Name)
            {
                // three fact lines (6ж): progression, which save, online; after a game the line about it needs the room
                string[] facts6 = CardFacts(v, cs, b != null);
                string[] names6 = { "Прокачка", "Сейв", "Онлайн" };
                Font ff = Th.F(Face.Body, 14, 400);
                // then the fixes of the build's files (voice, profile); in a short window the plain lines give way to them, top first
                List<FixRow> fixes = old ? FixRows(v) : new List<FixRow>();
                if (fixes.Count > 0)
                {
                    float upper0 = bottom - CloudBackH(c, w) - 12 - 60 - (cs != null ? 12 + 56 : 66 + 14);
                    float room = upper0 - 38 - y, need = 0;   // the «Открыть папку» line stays free
                    foreach (FixRow fr in fixes) need += fr.H;
                    for (int i = 0; i < 3; i++) if (facts6[i] != null) need += 22;
                    for (int i = 0; i < 3 && need > room; i++)
                        if (facts6[i] != null) { facts6[i] = null; need -= 22; }
                }
                bool any = false;
                for (int i = 0; i < 3; i++)
                {
                    if (facts6[i] == null) continue;
                    Label(c, names6[i], Th.Text3, x, y + 10);
                    c.Fit(facts6[i], ff, Th.Text, x + 96, y + 10, w - 96);
                    y += 22;
                    any = true;
                }
                foreach (FixRow fr in fixes) { y += PaintFixRow(c, fr, x, y, w); any = true; }
                if (any) y += 14;
            }

            string size, save;
            if (current) { size = "Уже установлена в Steam"; save = "Ваш основной"; }
            else
            {
                size = b != null ? (b.Size > 0 ? Gb(b.Size) + " на " + Drive(b.Dir) : "Скачана, на " + Drive(b.Dir)) : "Steam покажет в начале загрузки";
                string last = "";
                foreach (SaveSlot s in slots) if (string.CompareOrdinal(s.Played ?? "", last) > 0) last = s.Played;
                string day = SaveSlot.Show(last);
                if (day.IndexOf(',') > 0) day = day.Substring(0, day.IndexOf(','));
                save = slots.Count > 0 ? SlotCount(slots.Count) + (last.Length > 0 ? ", играли " + day : "")
                    : b != null ? "Ещё нет: спросим при первом запуске" : "Свой, отдельно от основного";
            }
            // a downloaded version with saves shows the save row above "Играть" instead of cards (the size is already in the tag)
            if (cs == null)
            {
                InfoCards(c, x, y, w, size, save);
                y += 66;
            }
            if (v != null && doneVersion == v.Name && doneCloudBack)
            {
                float ch = PaintCloudResult(c, x, y + 16, w);   // the cloud restore after this game
                if (ch > 0) y += 16 + ch;
            }

            // bottom: button and caption (a downloaded old version shows the cloud checkbox instead of the caption)
            string note;
            Kind kind;
            Ico icon;
            string text;
            Action click;
            bool busy = sessionVersion != null;
            string first = null;     // important line above the warnings
            bool firstWarn = false;  // ...and it is an error
            bool firstReport = false;  // ...with «Отчёт об ошибке» under it
            bool cloudHere = cloudBusy && cloudThen != null && v != null && cloudThen.Name == v.Name;
            if (current)
            {
                text = "Играть"; icon = Ico.Play;
                kind = busy ? Kind.Disabled : Kind.Ghost;
                note = busy ? "Сейчас идёт игра " + sessionVersion + ". Текущая версия запустится после неё."
                    : "Текущая версия запускается как обычно, через Steam. Ваш сейв на месте.";
                click = PlayCurrent;
            }
            else if (b != null)
            {
                text = del ? "Удаляю" + DeletePercent(" ") : cloudHere ? "Выключаю облако…" : "Играть";
                icon = del || cloudHere ? Ico.None : Ico.Play;
                kind = busy || del || cloudHere || voiceBusy == v.Name ? Kind.Disabled : Kind.Primary;
                note = "";
                if (busy) first = "Сейчас идёт игра " + sessionVersion + ".";
                else if (cloudHere)
                    first = "Выключаю облако Steam для Phasmophobia, Steam перезапускается, это 1–2 минуты." +
                            (cloudProgress != null ? " Сейчас: " + char.ToLower(cloudProgress[0]) + cloudProgress.Substring(1) : "");
                else if (cloudErrorVersion == v.Name && cloudError != null) { first = cloudError; firstWarn = true; }
                else if (doneVersion == v.Name) { first = DoneLine(v, out firstWarn); firstReport = firstWarn; }
                else if (cloudBackRunning) first = "Steam перезапускается: программа возвращает облако после прошлой игры. Подождите 1–2 минуты.";
                else if (env.CloudEnabled != false && !del)
                    first = CloudBackWanted ? "Облако Steam включено: перед игрой программа выключит его сама (Steam перезапустится, 1–2 минуты), а после игры вернёт."
                        : "Облако Steam включено: перед игрой программа выключит его сама, Steam перезапустится, это 1–2 минуты.";
                GameVersion pv = v;
                click = delegate { PlayVersion(pv); };
            }
            else
            {
                text = "Скачать"; icon = Ico.Download;
                kind = job != null ? Kind.Disabled : Kind.Primary;
                string root = SelectedRoot;
                note = job != null ? "Сейчас качается " + job.Version + ": Steam качает по одной версии."
                    : "Качает сам Steam, на диск " + (root == null ? "для версий" : Drive(root)) + ". Вам нужно будет один раз вставить команду в консоль Steam, программа подскажет как.";
                GameVersion dv = v;
                click = delegate { DownloadVersion(dv); };
            }
            Font nf = Th.F(Face.Body, 13, 400);
            float by;
            if (old)
            {
                // under the button: cloud checkbox or delete progress bar
                float ch = del ? 10 + 8 + 18 : CloudBackH(c, w);
                by = bottom - ch - 12 - 60;
                Big(c, "pane:main", new RectangleF(x, by, w, 60), text, kind, icon, click);
                if (del) PaintDeleteBar(c, x, by + 60 + 12, w);
                else PaintCloudBack(c, x, by + 60 + 12, w);
            }
            else
            {
                float nh = c.ParaH(note, nf, w, 19.5f);
                by = bottom - nh - 16 - 60;
                Big(c, "pane:main", new RectangleF(x, by, w, 60), text, kind, icon, click);
                c.Para(note, nf, Th.Text3, x, by + 60 + 16, w, 19.5f);
            }
            float upper = by;   // top of the block at the button: save row or the button itself
            if (cs != null)
            {
                upper = by - 12 - 56;
                PaintSaveRow(c, x, upper, w, v, cs, !busy && !cloudHere && !cloudBusy);
            }
            if ((b != null && !del) || (current && v == null && env.GameDir != null))
            {
                GameVersion ov = v;
                string lt = "Открыть папку";
                float lw = LinkW(c, lt);
                Link(c, "pane:folder", x + w - lw, upper - 16 - 11, lt, delegate { OpenVersionFolder(ov); });
            }

            // warnings: as many as fit between the cards and the button; the important line goes first
            List<string> warns = del ? new List<string>() : Warnings(v);
            if (first != null) warns.Insert(0, first);
            float wy = y + 16, limit = upper - 16 - (b != null ? 26 : 0);
            Font wf = Th.F(Face.Body, 13, 400);
            for (int i = 0; i < warns.Count; i++)
            {
                string s = warns[i];
                float hh = c.ParaH(s, wf, w - 16, 19.5f);
                if (wy + hh > limit) break;
                bool top = first != null && i == 0;
                c.Circle(x + 3, wy + 9.75f, 2.5f, top ? (firstWarn ? Th.Err : Th.Accent) : Th.Warn);
                c.Para(s, wf, top ? Th.Text : Th.Text2, x + 14, wy, w - 14, 19.5f);
                wy += hh + 4;
                float lx = x + 14;
                if (top && firstReport) lx += Link(c, "pane:report", lx, upper - 16 - 11, "Отчёт об ошибке", OpenReport) + 20;   // left of «Открыть папку»
                if (top && VoiceLinkAfterGame(v)) { GameVersion fv = v; Link(c, "voice:fix", lx, upper - 16 - 11, "Починить голос", delegate { StartVoice(fv, false, true); }); }
            }
        }

        const string CloudBackTitle = "Автоматически возвращать актуальную версию и облако Steam";
        const string CloudBackText = "После выхода из старой версии всё станет как было: сейв и настройки актуальной версии на месте, облако снова включено. Steam при этом перезапустится, это 1–2 минуты.";

        float CloudBackH(Canvas c, float w)
        {
            float tw = w - 32 - 18 - 12;
            return 14 + c.ParaH(CloudBackTitle, Th.F(Face.Body, 15, 600), tw, 21) + 3 + c.ParaH(CloudBackText, Th.F(Face.Body, 13, 400), tw, 19.5f) + 14;
        }

        void CheckMark(Canvas c, float x, float y, bool on, Color accent)
        {
            RectangleF r = new RectangleF(x, y, 18, 18);
            if (on) { c.Box(r, accent, Color.Transparent, 4); c.Check(x + 3, y + 3, 12, Th.Bg, 2); }
            else c.Box(r, Th.Bg, Th.Future, 4);
        }

        /// <summary>The "Автоматически возвращать..." checkbox under "Играть": shared by all versions, kept in settings.ini.</summary>
        void PaintCloudBack(Canvas c, float x, float y, float w)
        {
            RectangleF r = new RectangleF(x, y, w, CloudBackH(c, w));
            bool hover = Hover("pane:cloudback");
            c.Box(r, Th.Card, hover ? Th.Line2 : Th.CardLine, 12);
            CheckMark(c, x + 16, y + 14 + 1, CloudBackWanted, Th.Accent);
            float tx = x + 16 + 18 + 12, tw = w - 32 - 18 - 12;
            float ty = y + 14;
            ty += c.Para(CloudBackTitle, Th.F(Face.Body, 15, 600), Th.Text, tx, ty, tw, 21) + 3;
            c.Para(CloudBackText, Th.F(Face.Body, 13, 400), Th.Text2, tx, ty, tw, 19.5f);
            AddHot(r, "pane:cloudback", ToggleCloudBack);
        }

        string DeletePercent(string prefix)
        {
            if (deleting == null || delTotal <= 0) return "";
            return prefix + Math.Min(100, delDone * 100 / delTotal) + " %";
        }

        void PaintDeleteBar(Canvas c, float x, float y, float w)
        {
            RectangleF bar = new RectangleF(x, y, w, 10);
            c.Fill(bar, Th.DlBar, 5);
            if (delTotal > 0 && delDone > 0)
                c.Fill(new RectangleF(x, y, Math.Max(10, w * Math.Min(1f, delDone / (float)delTotal)), 10), Th.Err, 5);
            Font mf = Th.F(Face.Mono, 13, 400), mb = Th.F(Face.Mono, 13, 600);
            float lx = x, ly = y + 10 + 8 + 9;
            CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
            lx += c.Text("удалено " , mf, Th.Text2, lx, ly);
            lx += c.Text((delDone / (double)GB).ToString("0.0", ru), mb, Th.Text, lx, ly);
            c.Text(delTotal > 0 ? " из " + Gb(delTotal) : " ГБ", mf, Th.Text2, lx, ly);
        }

        void PaintDeleted(Canvas c, RectangleF r, GameVersion v)
        {
            float x = r.X + 48, y = r.Y + 36, w = r.Width - 96, bottom = r.Bottom - 32;
            Label(c, "Версия удалена", Th.Text3, x, y + 9);
            y += 18 + 16;
            c.Text(v.Name, Th.F(Face.Head, 76, 500), Th.Text3, x, y + 38);
            y += 76 + 16;
            c.Para(deletedText ?? "", Th.F(Face.Body, 15, 400), Th.Text2, x, y, Math.Min(560, w), 24);
            GameVersion dv = v;
            Big(c, "pane:redownload", new RectangleF(x, bottom - 60, w, 60), "Скачать снова", job == null ? Kind.Primary : Kind.Disabled, Ico.Download,
                delegate { deletedVersion = null; DownloadVersion(dv); });
        }

        void PaintPlaying(Canvas c, RectangleF r, GameVersion v)
        {
            float x = r.X + 48, y = r.Y + 36, w = r.Width - 96;
            float a = 0.5f + 0.5f * (float)Math.Cos(blinkPhase * Math.PI * 2);
            blinkRect = new RectangleF(x - 2, y + 2, 14, 14);
            c.Circle(x + 5, y + 9, 5, Color.FromArgb((int)(255 * (0.35f + 0.65f * a)), Th.Err));
            Label(c, "Идёт игра", Th.Err, x + 20, y + 9);
            y += 18 + 16;
            c.Text(v.Name, Th.F(Face.Head, 76, 500), Th.Text, x, y + 38);
            y += 76 + 24;

            string[] items =
            {
                "Ваш сейв отложен в сторону, копия сделана",
                PlayingLine(v),
                "После выхода из игры ваш сейв вернётся сам"
            };
            Font f = Th.F(Face.Body, 15, 400);
            for (int i = 0; i < 3; i++)
            {
                float cx = x + 13, cy = y + 13;
                if (i == 0) { c.Circle(cx, cy, 13, Th.Done); c.Check(cx - 6.5f, cy - 6.5f, 13, Th.Accent, 2); }
                else if (i == 1) { c.Circle(cx, cy, 13, Th.Accent); c.Circle(cx, cy, 4, Th.Bg); }
                else c.Ring(cx, cy, 13, Th.Future, 1);
                c.Fit(items[i], f, i == 2 ? Th.Text2 : Th.Text, x + 26 + 14, cy, w - 40);
                y += 26 + 12;
            }
            y += 4;
            c.Para("Окно программы можно закрыть, всё вернётся и без него.", Th.F(Face.Hand, 24, 600), Th.Accent, x, y, w, 28.8f);
        }

        /// <summary>"Игра закрыта" banner: progress of the cloud restore (the checkbox was on).</summary>
        float PaintCloudResult(Canvas c, float x, float y, float w)
        {
            CloudBackStatus s = cloudBack;
            string main, extra = null;
            bool warn = false;
            if (s == null) main = cloudBackRunning || (cloudTimer != null && cloudTimer.Enabled) ? "Проверяю, можно ли вернуть облако Steam…" : null;
            else if (s.State == "working") main = "Возвращаю облако Steam: " + s.Text;
            else if (s.State == "done")
            {
                main = "Облако Steam снова включено. Steam перезапускается, это 1–2 минуты.";
                extra = "Если Steam спросит о конфликте облака, оставьте файлы с этого компьютера (если не играли на другом ПК).";
            }
            else if (s.State == "none") main = "Облако Steam уже включено.";
            else if (s.State == "test") main = "Проверка: облако пора включать.";
            else if (s.State == "nosteam") { main = "Облако Steam включено, но " + char.ToLower(s.Text[0]) + s.Text.Substring(1); warn = true; }
            else { main = "Облако Steam не включено: " + s.Text + "."; warn = true; }
            if (main == null) return 0;
            Font f = Th.F(Face.Body, 14, 400), ef = Th.F(Face.Body, 13, 400);
            float tw = w - 32 - 20 - 12;
            float h = 14 + c.ParaH(main, f, tw, 21) + (extra != null ? 4 + c.ParaH(extra, ef, tw, 19.5f) : 0) + 14;
            RectangleF r = new RectangleF(x, y, w, h);
            c.Box(r, warn ? Th.WarnBg : Th.OkBg, warn ? Th.WarnLine : Th.OkLine, 12);
            c.CloudIcon(x + 16, y + 14, warn ? Th.Warn : Th.Accent);
            float ty = y + 14;
            ty += c.Para(main, f, Th.Text, x + 16 + 20 + 12, ty, tw, 21);
            if (extra != null) c.Para(extra, ef, Th.Text2, x + 16 + 20 + 12, ty + 4, tw, 19.5f);
            return h;
        }

        // ------------------------------------------------------------ download

        /// <summary>Download step: 1 waiting for the command, 2 Steam downloading or stopped, 3 done.</summary>
        int DownloadStep()
        {
            if (job == null) return 3;
            return job.State == DownloadState.Waiting ? 1 : job.State == DownloadState.Completed ? 3 : 2;
        }

        float Section(Canvas c, float x, float y, float w, int n, int step, bool failed, string title, string side, float contentH)
        {
            bool active = n == step, done = n < step;
            float h = active ? 20 + 26 + 14 + contentH + 20 : 14 + 26 + 14;
            RectangleF r = new RectangleF(x, y, w, h);
            if (active) c.Box(r, Th.Card, Th.Line2, 14);
            else c.Stroke(r, Th.StepLine, 14, 1, false);
            float dy = r.Y + (active ? 20 : 14) + 13, dx = r.X + 22 + 13;
            Font num = Th.F(Face.Mono, 12, 600);
            if (active && failed) { c.Circle(dx, dy, 13, Th.ErrBg); c.Text("!", Th.F(Face.Body, 14, 700), Th.Err, dx - 2.5f, dy); }
            else if (active) { c.Circle(dx, dy, 13, Th.Accent); c.Text(n.ToString(), num, Th.Bg, dx - c.W(n.ToString(), num) / 2, dy); }
            else if (done) { c.Circle(dx, dy, 13, Th.Done); c.Check(dx - 6, dy - 6, 12, Th.Accent, 2); }
            else { c.Ring(dx, dy, 13, Th.Future, 1); c.Text(n.ToString(), Th.F(Face.Mono, 12, 400), Th.Text3, dx - c.W(n.ToString(), num) / 2, dy); }
            c.Text(title, Th.F(Face.Body, 17, 700), Th.Text, dx + 13 + 12, dy);
            if (!string.IsNullOrEmpty(side))
            {
                Font sf = Th.F(Face.Mono, 13, 400);
                c.Text(side, sf, Th.Text3, r.Right - 22 - c.W(side, sf), dy);
            }
            return h;
        }

        void PaintDownload(Canvas c, RectangleF r, GameVersion v)
        {
            float x = r.X + 44, y = r.Y + 30, w = r.Width - 88;
            int step = job != null && job.Version == v.Name ? DownloadStep() : 3;
            bool failed = job != null && (job.State == DownloadState.Denied || job.State == DownloadState.Interrupted);

            Font hf = Th.F(Face.Head, 44, 500);
            float nw = c.Text(v.Name, hf, Th.Text, x, y + 22);
            string where = job != null ? job.Root : finishedDir;
            BuildInfo hb = BuildFor(v);
            string head = job != null
                ? "загрузка · на " + Drive(where) + (job.Total > 0 ? " · " + Gb(job.Total) : "")
                : "скачана · на " + Drive(where) + (hb != null && hb.Size > 0 ? " · " + Gb(hb.Size) : "");
            Label(c, head, Th.Text3, x + nw + 16, y + 28);
            y += 44 + 14;

            Font f14 = Th.F(Face.Body, 14, 400);
            float iw = w - 44;

            // step 1: command
            string cmd = v.Command;
            string text1 = job != null && job.Message != null && step == 1
                ? job.Message + " Затем в консоли Steam [Ctrl]\u00A0+\u00A0[V]\u00A0и\u00A0[Enter]"
                : "Команда уже скопирована, а консоль Steam открыта. Перейдите в неё и нажмите [Ctrl]\u00A0+\u00A0[V],\u00A0затем\u00A0[Enter]";
            float t1 = c.RichH(text1, f14, Th.F(Face.Body, 14, 700), iw, 34);
            float c1 = t1 + 14 + 80 + 14 + 40;
            float h1 = Section(c, x, y, w, 1, step, false, "Вставьте команду в консоль Steam", null, c1);
            if (step == 1)
            {
                float yy = y + 20 + 26 + 14, xx = x + 22;
                c.Rich(text1, f14, Th.F(Face.Body, 14, 700), job != null && job.Message != null ? Th.Warn : Th.Text2, Th.Text, xx, yy, iw, 34);
                yy += t1 + 14;
                RectangleF con = new RectangleF(xx, yy, iw, 80);
                c.Box(con, Th.Console, Color.Transparent, 10);
                using (GraphicsPath clip = Th.Round(con, 10))
                {
                    // console header with rounded top corners
                    GraphicsState s = c.G.Save();
                    c.G.SetClip(clip);
                    c.Fill(new RectangleF(con.X, con.Y, con.Width, 32), Th.ConsoleHead, 0);
                    c.Line(con.X, con.Y + 31.5f, con.Right, con.Y + 31.5f, Th.CardLine, 1);
                    c.G.Restore(s);
                }
                c.Stroke(con, Th.Line2, 10, 1, false);
                Label(c, "Steam · консоль", Th.Text3, con.X + 14, con.Y + 16);
                Font mf = Th.F(Face.Mono, 13, 400);
                float lx = con.X + 14, ly = con.Y + 32 + 24;
                lx += c.Text("]", mf, Th.Accent, lx, ly) + 8;
                lx += c.Fit(cmd, mf, Th.Text, lx, ly, con.Right - 14 - 16 - lx);
                c.Fill(new RectangleF(lx + 8, ly - 8, 8, 16), Th.Accent, 0);
                yy += 80 + 14;
                float bx = BtnLeft(c, "dl:copy", xx, yy, 40, "Скопировать ещё раз", Kind.Ghost, Ico.None, delegate
                {
                    if (CopyText(cmd) && job != null) job.Message = null;
                    Invalidate();
                });
                BtnLeft(c, "dl:console", bx + 10, yy, 40, "Открыть консоль", Kind.Ghost, Ico.None, delegate { SteamEnv.OpenUrl("steam://open/console"); });
                string lt = "Отменить";
                Link(c, "dl:cancel", xx + iw - LinkW(c, lt), yy + 20, lt, CancelDownload);
            }
            y += h1 + 14;

            // step 2: Steam downloading
            string pct = job != null && job.Total > 0 && step == 2 && !failed ? Math.Min(99, job.OnDisk * 100 / job.Total) + " %" : "";
            string msg2 = failed ? (job.Message ?? "Steam не стал качать эту версию.") : null;
            string text2 = "Окно можно закрыть: Steam докачает сам, а программа подхватит версию при следующем открытии. Остановить загрузку можно только закрыв Steam, докачки у Steam нет.";
            float c2 = failed ? c.ParaH(msg2, f14, iw, 21.7f) + 14 + 40 : 10 + 8 + 18 + 14 + c.ParaH(text2, f14, iw, 21.7f);
            float h2 = Section(c, x, y, w, 2, step, failed, failed ? "Загрузка остановилась" : "Steam качает", pct, c2);
            if (step == 2)
            {
                float yy = y + 20 + 26 + 14, xx = x + 22;
                if (failed)
                {
                    yy += c.Para(msg2, f14, Th.Warn, xx, yy, iw, 21.7f) + 14;
                    float bx = xx;
                    if (Directory.Exists(job.DepotDir))
                        bx = BtnLeft(c, "dl:cleanup", xx, yy, 40, "Убрать недокачанное", Kind.Ghost, Ico.None, CleanupPartial) + 10;
                    BtnLeft(c, "dl:close", bx, yy, 40, "Закрыть", Kind.Ghost, Ico.None, CloseDownload);
                }
                else
                {
                    RectangleF bar = new RectangleF(xx, yy, iw, 10);
                    c.Fill(bar, Th.DlBar, 5);
                    if (job.Total > 0 && job.OnDisk > 0)
                        c.Fill(new RectangleF(bar.X, bar.Y, Math.Max(10, bar.Width * Math.Min(1f, job.OnDisk / (float)job.Total)), 10), Th.Accent, 5);
                    yy += 10 + 8;
                    Font mf = Th.F(Face.Mono, 13, 400), mb = Th.F(Face.Mono, 13, 600);
                    float lx = xx, ly = yy + 9;
                    CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
                    lx += c.Text((job.OnDisk / (double)GB).ToString("0.0", ru), mb, Th.Text, lx, ly);
                    lx += c.Text(job.Total > 0 ? " из " + Gb(job.Total) : " ГБ на диске", mf, Th.Text2, lx, ly) + 18;
                    if (job.WriteSpeed > 0)
                    {
                        lx += c.Text(Gb(job.WriteSpeed).Replace(" ГБ", " ГБ/с").Replace(" МБ", " МБ/с"), mf, Th.Text2, lx, ly) + 18;
                        if (job.Total > job.OnDisk)
                        {
                            double min = (job.Total - job.OnDisk) / (double)job.WriteSpeed / 60;
                            c.Text("осталось ≈ " + (min < 1 ? "меньше минуты" : min < 90 ? Math.Ceiling(min) + " мин" : (min / 60).ToString("0.0", ru) + " ч"), mf, Th.Text2, lx, ly);
                        }
                    }
                    yy += 18 + 14;
                    c.Para(text2, f14, Th.Text2, xx, yy, iw, 21.7f);
                }
            }
            y += h2 + 14;

            // step 3: done
            string dir = finishedDir ?? (job != null ? job.BuildDir : "");
            float h3 = Section(c, x, y, w, 3, step, false, "Готово", null, 21.7f + 14 + 56 + 12 + CloudBackH(c, iw));
            if (step == 3)
            {
                float yy = y + 20 + 26 + 14, xx = x + 22;
                float lx = xx + c.Text("Версия на месте: ", f14, Th.Text2, xx, yy + 11);
                c.Fit(dir, Th.F(Face.Mono, 14, 400), Th.Text, lx, yy + 11, xx + iw - lx);
                yy += 21.7f + 14;
                BuildInfo b = BuildFor(v);
                GameVersion pv = v;
                Big(c, "dl:play", new RectangleF(xx, yy, iw, 56), b != null ? "Играть" : "Ищу версию…", b != null && sessionVersion == null ? Kind.Primary : Kind.Disabled, Ico.Play,
                    delegate { PlayVersion(pv); });
                PaintCloudBack(c, xx, yy + 56 + 12, iw);   // only old versions are downloaded
            }
            y += h3;
        }

        // ------------------------------------------------------------ version saves

        const float SlotRowH = 60, SlotGap = 8;

        /// <summary>Floppy icon.</summary>
        static void Floppy(Canvas c, float x, float y, float s, Color col)
        {
            float u = s / 18f;
            using (Pen p = new Pen(col, 1.6f))
            {
                p.LineJoin = LineJoin.Round;
                c.G.DrawPolygon(p, new PointF[] { new PointF(x, y), new PointF(x + 13 * u, y), new PointF(x + s, y + 5 * u), new PointF(x + s, y + s), new PointF(x, y + s) });
                c.G.DrawRectangle(p, x + 4 * u, y, 8 * u, 5 * u);
                c.G.DrawRectangle(p, x + 3.5f * u, y + 10 * u, 11 * u, 8 * u);
            }
        }

        /// <summary>Row above "Играть": "Сейв: name · играли ..." and the "Сменить" button.</summary>
        void PaintSaveRow(Canvas c, float x, float y, float w, GameVersion v, SaveSlot s, bool enabled)
        {
            RectangleF r = new RectangleF(x, y, w, 56);
            c.Box(r, Th.Card, Th.CardLine2, 12);
            Floppy(c, x + 16, y + 19, 18, Th.Accent);
            string bt = "Сменить";
            float bw = BtnW(c, bt, 36, Ico.None);
            GameVersion sv = v;
            Btn(c, "pane:slots", new RectangleF(x + w - 10 - bw, y + 10, bw, 36), bt, enabled ? Kind.Ghost : Kind.Disabled, Ico.None, delegate { OpenSlots(sv); });
            Font nf = Th.F(Face.Body, 15, 600), wf = Th.F(Face.Body, 14, 400);
            float lx = x + 16 + 18 + 12, cy = y + 28, end = x + w - 10 - bw - 16;
            string nums = SlotNumbers(v, s);
            string when = (nums.Length > 0 ? " · " + nums : "") + " · " + s.When;
            lx += c.Text("Сейв: ", wf, Th.Text2, lx, cy);
            lx += c.Fit(s.Name, nf, Th.Text, lx, cy, Math.Max(60, end - lx - c.W(when, wf)));
            c.Fit(when, wf, Th.Text2, lx, cy, end - lx);
        }

        /// <summary>"Играете в X на сейве «Y»" (unknown save: as before).</summary>
        string PlayingLine(GameVersion v)
        {
            SaveSlot s = SlotById(v.Name, sessionSlot);
            return s != null ? "Играете в " + v.Name + " на сейве «" + s.Name + "»" : "Играете в " + v.Name + " со своим сейвом и настройками";
        }

        /// <summary>"Сейвы этой версии" dialog: select, rename (double click), copy, delete, new.</summary>
        void PaintSlots(Canvas c, float w, float h)
        {
            GameVersion v = slotsVersion;
            if (v == null) { CloseModal(); return; }
            List<SaveSlot> all = SlotsOf(v.Name);
            float dw = Math.Min(720, w - 40), iw = dw - 64;
            Font introF = Th.F(Face.Body, 14, 400), footF = Th.F(Face.Body, 13, 400);
            string intro = "Прогресс " + v.Name + " записывается в отмеченный сейв. «Мой сейв» — оригинал: он собирается из основного перед каждым запуском, " +
                           "а игра на нём сохранится в новый «Мой сейв + прогресс». Двойной щелчок по имени — переименовать.";
            float ih = c.ParaH(intro, introF, iw, 21);
            string foot = slotsError ?? "Удалить нельзя только тот, что отмечен. Удалённые сейвы лежат в корзине Windows.";
            float playW = BtnW(c, "Играть на этом сейве", 48, Ico.None), doneW = BtnW(c, "Готово", 48, Ico.None);
            float footW = iw - playW - doneW - 12 - 20;
            float fh = Math.Max(48, c.ParaH(foot, footF, footW, 19.5f));
            float fixedH = 32 + 16 + 18 + 36 + 12 + ih + 18 + 18 + 40 + 18 + 1 + 18 + fh + 32;
            int fit = Math.Max(1, (int)((h - 40 - fixedH + SlotGap) / (SlotRowH + SlotGap)));
            int rows = Math.Max(1, Math.Min(all.Count, fit));
            float listH = rows * SlotRowH + (rows - 1) * SlotGap;
            float dh = fixedH + listH;
            RectangleF d = new RectangleF((w - dw) / 2, Math.Max(20, (h - dh) / 2), dw, dh);
            c.Box(d, Th.Panel, Th.Line2, 16);
            float x = d.X + 32, y = d.Y + 32;
            Label(c, "Версия " + v.Name, Th.Accent, x, y + 8);
            y += 16 + 18;
            c.Text("СЕЙВЫ ЭТОЙ ВЕРСИИ", Th.F(Face.Head, 32, 500), Th.Text, x, y + 18);
            y += 36 + 12;
            c.Para(intro, introF, Th.Text2, x, y, iw, 21);
            y += ih + 18;

            // list: scrolls by whole rows with the mouse wheel
            slotsFirst = Math.Max(0, Math.Min(slotsFirst, all.Count - rows));
            slotsView = new RectangleF(x, y, iw, listH);
            slotsEditRect = RectangleF.Empty;
            if (all.Count == 0) c.Text("У этой версии пока нет сейвов.", introF, Th.Text3, x, y + SlotRowH / 2);
            for (int i = 0; i < rows && slotsFirst + i < all.Count; i++)
                PaintSlotRow(c, all[slotsFirst + i], x, y + i * (SlotRowH + SlotGap), iw);
            if (all.Count > rows)
            {
                float tx = x + iw + 12, th = Math.Max(24, listH * rows / all.Count);
                float ty = y + (listH - th) * slotsFirst / (all.Count - rows);
                c.Fill(new RectangleF(tx, y, 4, listH), Th.Line, 2);
                c.Fill(new RectangleF(tx, ty, 4, th), Th.Line2, 2);
            }
            y += listH + 18;

            // new save
            NewSlotButtons(c, v, x, y);
            y += 40 + 18;
            c.Line(x, y + .5f, x + iw, y + .5f, Th.Line, 1);
            y += 1 + 18;

            // bottom: hint or error, "Готово", "Играть на этом сейве"
            c.Para(foot, footF, slotsError != null ? Th.Err : Th.Text3, x, y + (fh - c.ParaH(foot, footF, footW, 19.5f)) / 2, footW, 19.5f);
            bool canPlay = BuildFor(v) != null && !IsInstalled(v) && sessionVersion == null && slotsPick != null && !cloudBusy && deleting != v.Name;
            float l = BtnRight(c, "slots:play", x + iw, y + (fh - 48) / 2, 48, "Играть на этом сейве", canPlay ? Kind.Primary : Kind.Disabled, Ico.None, delegate { SlotsDone(true); });
            BtnRight(c, "slots:done", l - 12, y + (fh - 48) / 2, 48, "Готово", Kind.Ghost, Ico.None, delegate { SlotsDone(false); });
            if (slotsEdit != null && (slotsRename != null || slotsEdit.Visible)) BeginInvoke(new MethodInvoker(PlaceSlotsEdit));
        }

        void PaintSlotRow(Canvas c, SaveSlot s, float x, float y, float w)
        {
            RectangleF r = new RectangleF(x, y, w, SlotRowH);
            string id = s.Id;
            bool picked = id == slotsPick, hover = Hover("slot:row:" + id);
            c.Box(r, picked ? Th.OkBg : Th.Card, picked ? Th.Accent : hover ? Th.Line2 : Th.CardLine, 12);
            AddHot(r, "slot:row:" + id, delegate
            {
                if (slotsPick == id) return;
                slotsPick = id;
                slotsError = null;
                Invalidate();
            });
            float cx = x + 18 + 9, cy = y + SlotRowH / 2;
            if (picked) { c.Circle(cx, cy, 9, Th.Accent); c.Circle(cx, cy, 3.5f, Th.Bg); }
            else c.Ring(cx, cy, 9, hover ? Th.Text3 : Th.Future, 1.5f);

            // "Копия" and "Удалить" on the right; the selected save has no "Удалить", its spot stays empty
            // «Мой сейв»: neither, it is built from the main save before every launch
            float right = x + w - 16;
            string dt = "Удалить";
            float dl = right - LinkW(c, dt);
            float cl = right + 16;
            if (!s.IsMine)
            {
                if (!picked) LinkC(c, "slot:del:" + id, dl, cy, dt, Th.Err, Color.FromArgb(255, 0xF2, 0x84, 0x79), delegate { SlotDelete(id); });
                cl = BtnRight(c, "slot:copy:" + id, dl - 16, y + (SlotRowH - 34) / 2, 34, "Копия", Kind.Ghost, Ico.None, delegate { SlotCopy(id); });
                if (id != slotsRename)
                    cl = BtnRight(c, "slot:ren:" + id, cl - 8, y + (SlotRowH - 34) / 2, 34, "Переименовать", Kind.Ghost, Ico.None, delegate { BeginRename(id); });
            }

            float tx = cx + 9 + 14, tw = cl - 16 - tx;
            if (id == slotsRename)
            {
                RectangleF e = new RectangleF(tx - 8, y + 10, tw + 8, SlotRowH - 20);
                c.Box(e, Th.Bg, Th.Accent, 8);
                slotsEditRect = new RectangleF(e.X + 10, e.Y, e.Width - 20, e.Height);
            }
            else
            {
                c.Fit(s.Name, Th.F(Face.Body, 15, 600), Th.Text, tx, y + 20, tw);
                string nums = slotsVersion != null ? SlotNumbers(slotsVersion, s) : "";
                c.Fit((nums.Length > 0 ? nums + " · " : "") + s.When, Th.F(Face.Body, 13, 400), Th.Text2, tx, y + 41, tw);
            }
        }

        // ------------------------------------------------------------ overlays

        void PaintModal(Canvas c, float w, float h)
        {
            c.Fill(new RectangleF(0, 0, w, h), Th.Overlay, 0);
            AddHot(new RectangleF(0, 0, w, h), "modal:block", null);
            if (modal == Over.SaveChoice) PaintSaveChoice(c, w, h);
            else if (modal == Over.Delete) PaintDeleteAsk(c, w, h);
            else if (modal == Over.Saves) PaintSlots(c, w, h);
            else if (modal == Over.Edit) PaintEdit(c, w, h);
            else if (modal == Over.Report) PaintReport(c, w, h);
            else if (modal == Over.Backups) PaintBackups(c, w, h);
            else PaintSettings(c, w, h);
        }

        /// <summary>"Удалить X?": how much space is freed, where, and the "and this version's saves" checkbox.</summary>
        void PaintDeleteAsk(Canvas c, float w, float h)
        {
            GameVersion v = delVersion;
            BuildInfo b = BuildFor(v);
            if (v == null || b == null) { CloseModal(); return; }
            float dw = Math.Min(560, w - 40), iw = dw - 64;
            Font tf = Th.F(Face.Body, 15, 400), cf = Th.F(Face.Body, 14, 400);
            string text = (b.Size > 0 ? "Освободится " + Gb(b.Size) + " на диске " + Drive(b.Dir) + "." : "Папка версии на диске " + Drive(b.Dir) + " удалится целиком.") +
                          " Вернуть можно только скачав заново.";
            int saves = SlotsOf(v.Name).Count;
            bool hasSave = saves > 0;
            string ct = (saves == 1 ? "Удалить и сейв этой версии" : "Удалить и все сейвы этой версии (" + saves + ")") +
                        ", в корзину Windows. Ваш основной сейв не трогается.";
            float th = c.ParaH(text, tf, iw, 23.25f);
            float chh = hasSave ? 16 + Math.Max(18, c.ParaH(ct, cf, iw - 30, 21)) : 0;
            float dh = 32 + 33 + 16 + th + chh + 16 + 40 + 32;
            float dx = (w - dw) / 2;
            RectangleF d = new RectangleF(dx, Math.Max(20, (h - dh) / 2), dw, dh);
            c.Box(d, Th.Panel, Th.ErrLine, 16);
            float x = d.X + 32, y = d.Y + 32;
            c.Text("УДАЛИТЬ " + v.Name + "?", Th.F(Face.Head, 30, 500), Th.Text, x, y + 16.5f);
            y += 33 + 16;
            c.Para(text, tf, Th.Text2, x, y, iw, 23.25f);
            y += th;
            if (hasSave)
            {
                y += 16;
                float rh = Math.Max(18, c.ParaH(ct, cf, iw - 30, 21));
                CheckMark(c, x, y + (rh - 18) / 2, delSave, Th.Err);
                c.Para(ct, cf, Th.Text, x + 30, y + (rh - c.ParaH(ct, cf, iw - 30, 21)) / 2, iw - 30, 21);
                AddHot(new RectangleF(x, y - 4, iw, rh + 8), "del:save", delegate { delSave = !delSave; Invalidate(); });
                y += rh;
            }
            y += 16;
            float bw = BtnW(c, "Удалить", 40, Ico.None);
            RectangleF del = new RectangleF(x + iw - bw, y, bw, 40);
            bool hov = Hover("del:ok");
            c.Box(del, hov ? Color.FromArgb(255, 0xF2, 0x84, 0x79) : Th.Err, Color.Transparent, 10);
            Font bf = Th.F(Face.Body, 14, 600);
            c.Text("Удалить", bf, Th.Bg, del.X + (bw - c.W("Удалить", bf)) / 2, del.Y + 20);
            AddHot(del, "del:ok", ConfirmDelete);
            BtnRight(c, "del:cancel", del.X - 12, y, 40, "Отмена", Kind.Ghost, Ico.None, delegate { delVersion = null; CloseModal(); });
        }

        /// <summary>A modal box dw wide (the caller lays its content out for the same width) and dh high, centered.</summary>
        RectangleF Dialog(Canvas c, float w, float h, float dh, float dw)
        {
            RectangleF d = new RectangleF((w - dw) / 2, Math.Max(20, (h - dh) / 2), dw, dh);
            c.Box(d, Th.Panel, Th.Line2, 16);
            return d;
        }

        float settingsScroll;   // the settings window is taller than a short main window: it scrolls with the wheel

        void PaintSettings(Canvas c, float w, float h)
        {
            float dw = Math.Min(640, w - 40), iw = dw - 64;
            Font tf = Th.F(Face.Body, 16, 600), f14 = Th.F(Face.Body, 14, 400), f13 = Th.F(Face.Body, 13, 400);

            bool wanted = SteamModeWanted, configured = env.SteamModeConfigured;
            string steamText = "Необязательно. Нужен только для оверлея Steam и приглашений друзей. Без него старые версии запускаются напрямую: Steam просто должен быть открыт, вставлять в него ничего не нужно.";
            string steamState = !env.GameInstalled ? "Нужна игра, установленная в Steam."
                : wanted && configured ? "Строка в параметрах запуска Steam есть" + (probeOk ? ", проверено." : ". Можно проверить.")
                : wanted ? "Строки в параметрах запуска Steam не видно: вставьте её и нажмите «Проверить»."
                : configured ? "Строка в параметрах запуска Steam есть, но старые версии идут напрямую."
                : "";
            float bw2 = wanted ? BtnW(c, "Проверить", 40, Ico.None) + 10 + BtnW(c, "Выключить", 40, Ico.None) : BtnW(c, "Включить", 40, Ico.None);
            float s2h = 22 + 8 + c.ParaH(steamText, f14, iw - bw2 - 20, 21) + (steamState.Length > 0 ? 6 + c.ParaH(steamState, f13, iw - bw2 - 20, 19.5f) : 0);
            bool cloudOn = env.CloudEnabled != false;
            string cloudBtn = cloudBusy ? "Подождите…" : env.CloudEnabled == null ? "Проверить" : cloudOn ? "Выключить" : "Включить";
            string cloudText = cloudBusy ? (cloudProgress ?? "Перезапускаю Steam…")
                : "Перед игрой в старую версию программа выключает облако сама. Здесь — вручную, если нужно. Steam перезапустится, это 1–2 минуты. Остальные игры не затрагиваются.";
            float cbw = BtnW(c, cloudBtn, 40, Ico.None);
            float s3h = 22 + 8 + c.ParaH(cloudText, f14, iw - cbw - 20, 21);
            string[][] opts =
            {
                new[] { "set:stats", "Переносить статистику в актуальную версию", "Смерти, фото, призраки и карты из старой версии 0.7+ прибавляются к основному сейву, перед этим — резервная копия." },
                new[] { "set:carry", "Брать звук, мышь, микрофон и экран из актуальной", "Если поменять их в старой версии, при следующем запуске вернутся как в актуальной. Графика у каждого сейва своя." },
                new[] { "set:dedup", "Хранить одинаковые файлы версий один раз", "Одинаковые файлы скачанных версий на одном диске занимают место один раз (жёсткие ссылки)." },
                new[] { "set:voice", "Чинить старые версии сразу после скачивания", "Голос в 0.9–0.10 (сервер Kinetic отключён, онлайн лагает) и профиль из облака Kinetic поверх сейва. Меняются файлы версии, оригиналы остаются, вернуть можно на карточке. Без облака игра при запуске показывает окно об ошибке Unity — его закрывают кнопкой «Принять»." },
            };
            bool[] optOn = { StatsSyncWanted, SettingsFromMainWanted, DedupWanted, VoiceAutoWanted };
            Action[] optDo = { ToggleStatsSync, ToggleSettingsFromMain, ToggleDedup, ToggleVoiceAuto };
            float s4h = 0;
            foreach (string[] o in opts) s4h += 21 + 2 + c.ParaH(o[2], f13, iw - 28, 19.5f) + 12;
            s4h -= 12;
            float dh = 32 + 36 + 22 + 64 + 18 + 1 + 18 + s3h + 18 + 1 + 18 + s4h + 18 + 1 + 18 + s2h + 18 + 1 + 18 + 40 + 6 + 19 + 28 + 48 + 32;
            float fullH = dh;
            dh = Math.Min(dh, h - 40);
            settingsScroll = Math.Max(0, Math.Min(fullH - dh, settingsScroll));
            RectangleF d = Dialog(c, w, h, dh, dw);
            int hot0 = hots.Count;
            GraphicsState gs = c.G.Save();
            bool scrolls = fullH > dh;
            RectangleF view = scrolls ? new RectangleF(d.X, d.Y + 16, d.Width, d.Height - 32) : d;   // scrolled content stays off the rounded corners
            c.G.SetClip(view, CombineMode.Intersect);
            float x = d.X + 32, y = d.Y + 32 - settingsScroll;
            c.Text("НАСТРОЙКИ", Th.F(Face.Head, 32, 500), Th.Text, x, y + 18);
            y += 36 + 22;

            // drive
            c.Text("Диск для версий", tf, Th.Text, x, y + 11);
            string root = SelectedRoot;
            float cw = BtnW(c, "Сменить", 40, Ico.None);
            c.Fit(root == null ? "не выбран" : Path.Combine(root, "builds"), Th.F(Face.Mono, 13, 400), Th.Text2, x, y + 22 + 8 + 10, iw - cw - 20);
            BtnRight(c, "set:disk", x + iw, y + 12, 40, "Сменить", Kind.Ghost, Ico.None, delegate { OpenWizard(2, true); });
            y += 64 + 18;
            c.Line(x, y + .5f, x + iw, y + .5f, Th.Line, 1);
            y += 1 + 18;

            // Steam cloud: manual
            float cx2 = x + c.Text("Облако Steam для Phasmophobia", tf, Th.Text, x, y + 11) + 12;
            string cpill = cloudBusy ? (cloudEnabling ? "Включаю" : "Выключаю") : env.CloudEnabled == null ? "Не проверено" : cloudOn ? "Включено" : "Выключено";
            float cpw = c.SpacedW(cpill, Lbl, .18f) + 20;
            c.Fill(new RectangleF(cx2, y, cpw, 22), cloudOn || cloudBusy ? Th.Card : Th.Done, 11);
            Label(c, cpill, cloudOn || cloudBusy ? Th.Text3 : Th.Accent, cx2 + 10, y + 11);
            c.Para(cloudText, f14, Th.Text2, x, y + 22 + 8, iw - cbw - 20, 21);
            BtnRight(c, "set:cloud", x + iw, y, 40, cloudBtn, cloudBusy || cloudBackRunning ? Kind.Disabled : Kind.Ghost, Ico.None, ToggleCloud);
            y += s3h + 18;
            c.Line(x, y + .5f, x + iw, y + .5f, Th.Line, 1);
            y += 1 + 18;

            // old versions: statistics (6к), settings from the current version (6д), identical files once (6з)
            for (int i = 0; i < opts.Length; i++)
            {
                float oh = 21 + 2 + c.ParaH(opts[i][2], f13, iw - 28, 19.5f);
                Action act = optDo[i];
                AddHot(new RectangleF(x - 6, y - 4, iw + 12, oh + 8), opts[i][0], act);
                if (Hover(opts[i][0])) c.Fill(new RectangleF(x - 6, y - 4, iw + 12, oh + 8), Th.WinHover, 6);
                CheckMark(c, x, y + 1.5f, optOn[i], Th.Accent);
                c.Text(opts[i][1], Th.F(Face.Body, 15, 600), Th.Text, x + 28, y + 10.5f);
                c.Para(opts[i][2], f13, Th.Text2, x + 28, y + 23, iw - 28, 19.5f);
                y += oh + 12;
            }
            y += -12 + 18;
            c.Line(x, y + .5f, x + iw, y + .5f, Th.Line, 1);
            y += 1 + 18;

            // launch via Steam
            float tx2 = x + c.Text("Запуск через Steam", tf, Th.Text, x, y + 11) + 12;
            string pill = SteamModeActive ? "Включён" : wanted ? "Не настроен" : "Выключен";
            float pw = c.SpacedW(pill, Lbl, .18f) + 20;
            c.Fill(new RectangleF(tx2, y, pw, 22), SteamModeActive ? Th.Done : wanted ? Th.WarnBg : Th.Card, 11);
            Label(c, pill, SteamModeActive ? Th.Accent : wanted ? Th.Warn : Th.Text3, tx2 + 10, y + 11);
            float ty = y + 22 + 8;
            ty += c.Para(steamText, f14, Th.Text2, x, ty, iw - bw2 - 20, 21);
            if (steamState.Length > 0) c.Para(steamState, f13, Th.Text3, x, ty + 6, iw - bw2 - 20, 19.5f);
            if (wanted)
            {
                float l = BtnRight(c, "set:off", x + iw, y, 40, "Выключить", Kind.Ghost, Ico.None, DisableSteamMode);
                BtnRight(c, "set:probe", l - 10, y, 40, "Проверить", Kind.Ghost, Ico.None, ProbeSteamMode);
            }
            else BtnRight(c, "set:on", x + iw, y, 40, "Включить", env.GameInstalled ? Kind.Ghost : Kind.Disabled, Ico.None, EnableSteamMode);
            y += s2h + 18;
            c.Line(x, y + .5f, x + iw, y + .5f, Th.Line, 1);
            y += 1 + 18;

            // files: data folder LocalLow\PhasmoLauncher (created if missing, OpenPath), backups, log
            float dbw = BtnW(c, "Открыть папку с данными", 40, Ico.None);
            BtnRight(c, "set:data", x + dbw, y, 40, "Открыть папку с данными", Kind.Ghost, Ico.None, delegate { OpenPath(layout.DataDir, true); });
            float lx = x + dbw + 24;
            lx += Link(c, "set:backups", lx, y + 20, "Резервные копии", OpenBackups) + 20;
            lx += Link(c, "set:log", lx, y + 20, "log.txt", delegate { OpenPath(Path.Combine(layout.DataDir, "log.txt"), false); }) + 20;
            Link(c, "set:report", lx, y + 20, "Отчёт об ошибке", OpenReport);
            c.Fit("Сейвы старых версий, бэкапы вашего сейва и настройки программы", f13, Th.Text3, x, y + 40 + 6 + 9.5f, iw);
            y += 40 + 6 + 19 + 28;

            Link(c, "set:wizard", x, y + 24, "Пройти первый запуск заново", delegate { OpenWizard(1, false); });
            BtnRight(c, "set:close", x + iw, y, 48, "Закрыть", Kind.Ghost, Ico.None, CloseModal);
            c.G.Restore(gs);
            if (!scrolls) return;
            // what scrolled out of the window can't be clicked through the overlay
            for (int i = hots.Count - 1; i >= hot0; i--)
            {
                RectangleF r = RectangleF.Intersect(hots[i].R, view);
                if (r.Width <= 0 || r.Height <= 0) hots.RemoveAt(i);
                else hots[i].R = r;
            }
            // more below: the bottom fades out with a hint, and the bar shows where we are
            if (settingsScroll < fullH - dh - 1)
            {
                RectangleF fade = new RectangleF(d.X + 1, view.Bottom - 56, d.Width - 2, 56);
                using (LinearGradientBrush fb = new LinearGradientBrush(new PointF(0, fade.Y - 1), new PointF(0, fade.Bottom + 1), Color.FromArgb(0, Th.Panel), Th.Panel))
                {
                    ColorBlend cb = new ColorBlend();
                    cb.Colors = new[] { Color.FromArgb(0, Th.Panel), Th.Panel, Th.Panel };   // solid under the hint
                    cb.Positions = new[] { 0f, .55f, 1f };
                    fb.InterpolationColors = cb;
                    c.G.FillRectangle(fb, fade);
                }
                string more = "Ниже ещё ▾";
                Font mf = Th.F(Face.Body, 13, 600);
                c.Text(more, mf, Th.Text2, d.X + (d.Width - c.W(more, mf)) / 2, view.Bottom - 10);
            }
            float track = view.Height, bar = Math.Max(40, track * dh / fullH);
            c.Fill(new RectangleF(d.Right - 9, view.Y + (track - bar) * settingsScroll / (fullH - dh), 5, bar), Th.Text3, 2.5f);
        }
    }
}
