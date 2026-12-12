using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace PhasmoLauncher
{
    /// <summary>«Отчёт об ошибке» window: the text as it will be copied, «Скопировать», «Показать архив», «Приложить сейв».</summary>
    public partial class MainForm
    {
        string reportText;
        SessionRecord reportRec;
        bool reportWithSave;
        string reportNote;
        TextBox reportBox;
        RectangleF reportRect;

        void OpenReport()
        {
            reportRec = readOnly ? null : SessionRecord.Load(layout);
            try { reportText = readOnly ? PreviewReportText() : Report.Text(layout, reportRec); }
            catch (Exception ex) { reportText = "Отчёт не собрался: " + ex.Message; }
            reportWithSave = false;
            reportNote = null;
            if (reportBox == null)
            {
                reportBox = new TextBox();
                reportBox.Multiline = true;
                reportBox.ReadOnly = true;
                reportBox.ScrollBars = ScrollBars.Vertical;
                reportBox.BorderStyle = BorderStyle.None;
                reportBox.BackColor = Th.Bg;
                reportBox.ForeColor = Th.Text2;
                reportBox.Font = Th.F(Face.Mono, 12 * k, 400);
                reportBox.Visible = false;
                reportBox.KeyDown += delegate (object o, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) { CloseModal(); e.Handled = e.SuppressKeyPress = true; } };
                Controls.Add(reportBox);
            }
            reportBox.Text = (reportText ?? "").Replace("\n", "\r\n");
            modal = Over.Report;
            PlaceSearch();
            Invalidate();
        }

        static string PreviewReportText()
        {
            return "Отчёт об ошибке · лаунчер " + Report.AppVersion + " · Windows 10.0.26200.0\n" +
                   "Версия 0.8.1.7 (поколение D) · сейв «Мой прогресс» · Fit: Престиж 20 → 0: в 0.8.1.7 престижей ещё нет\n" +
                   "Сеанс 12.12 22:10–22:14 · сеанс закончен, сейв возвращён · игра вылетела (Crash_2026-12-12_221400181) · код выхода -1\n" +
                   "Видеокарта: Radeon RX 580 Series (ID=0x67df) · Онлайн: подключился к серверу (eu), своя комната\n" +
                   "Проблемы:\n  IndexOutOfRangeException: Index was outside the bounds of the array. | at PrestigeScreen.Load () | at MainManager.Start () (×2)\n" +
                   "Лаунчер: последние строки журнала этого сеанса\n  2026-12-12 22:14:03 [сеанс] Игра 0.8.1.7 закрыта";
        }

        void PlaceReportBox()
        {
            if (reportBox == null) return;
            bool on = modal == Over.Report && reportRect.Width > 0;
            if (on)
            {
                Rectangle want = new Rectangle(S(reportRect.X), S(reportRect.Y), S(reportRect.Width), S(reportRect.Height));
                if (reportBox.Bounds != want) reportBox.Bounds = want;
                if (!reportBox.Visible) reportBox.Visible = true;
            }
            else if (reportBox.Visible) reportBox.Visible = false;
        }

        void ReportCopy()
        {
            try
            {
                Clipboard.SetText((reportText ?? "").Replace("\n", "\r\n"));
                reportNote = "Скопировано. Вставьте в сообщение.";
            }
            catch (Exception ex) { reportNote = "Не скопировалось: " + ex.Message; }
            Invalidate();
        }

        void ReportShowZip()
        {
            if (readOnly) return;
            try
            {
                string zip = Report.Zip(layout, reportRec, reportText, reportWithSave);
                using (Process.Start(new ProcessStartInfo("explorer.exe", "/select," + Fmt.QuoteArg(zip)))) { }
                reportNote = "Архив: " + Path.GetFileName(zip) + ". Его можно перетащить в Telegram.";
            }
            catch (Exception ex) { reportNote = "Архив не собрался: " + ex.Message; }
            Invalidate();
        }

        void PaintReport(Canvas c, float w, float h)
        {
            float dw = Math.Min(760, w - 40), iw = dw - 64;
            Font hf = Th.F(Face.Body, 13, 400);
            string sub = "Личные данные уже убраны: путь профиля, имя пользователя, Steam ID, UnityID, IP. Текст влезает в одно сообщение Telegram. Ничего не отправляется само.";
            float sh = c.ParaH(sub, hf, iw, 19.5f);
            float dh = Math.Min(h - 40, 32 + 36 + 14 + sh + 16 + 300 + 16 + 24 + (reportNote != null ? 8 + 20 : 0) + 18 + 48 + 32);
            float boxH = dh - (32 + 36 + 14 + sh + 16 + 16 + 24 + (reportNote != null ? 8 + 20 : 0) + 18 + 48 + 32);
            RectangleF d = Dialog(c, w, h, dh, dw);
            float x = d.X + 32, y = d.Y + 32;
            c.Text("ОТЧЁТ ОБ ОШИБКЕ", Th.F(Face.Head, 32, 500), Th.Text, x, y + 18);
            y += 36 + 14;
            c.Para(sub, hf, Th.Text2, x, y, iw, 19.5f);
            y += sh + 16;
            RectangleF box = new RectangleF(x, y, iw, Math.Max(80, boxH));
            c.Box(box, Th.Bg, Th.Line2, 8);
            reportRect = new RectangleF(box.X + 12, box.Y + 10, box.Width - 16, box.Height - 20);
            y += box.Height + 16;

            // «Приложить сейв»: off by default
            AddHot(new RectangleF(x, y, 260, 24), "report:save", delegate { reportWithSave = !reportWithSave; Invalidate(); });
            CheckMark(c, x, y + 3, reportWithSave, Th.Accent);
            c.Text("Приложить сейв к архиву", Th.F(Face.Body, 14, 400), Th.Text, x + 18 + 10, y + 12);
            y += 24;
            if (reportNote != null) { c.Fit(reportNote, Th.F(Face.Body, 14, 600), Th.Accent, x, y + 8 + 10, iw); y += 8 + 20; }
            y += 18;
            float l = BtnRight(c, "report:copy", x + iw, y, 48, "Скопировать", Kind.Primary, Ico.None, ReportCopy);
            l = BtnRight(c, "report:zip", l - 12, y, 48, "Показать архив", readOnly ? Kind.Disabled : Kind.Ghost, Ico.None, ReportShowZip);
            BtnRight(c, "report:close", l - 12, y, 48, "Закрыть", Kind.Ghost, Ico.None, CloseModal);
            BeginInvoke(new MethodInvoker(PlaceReportBox));
        }
    }
}
