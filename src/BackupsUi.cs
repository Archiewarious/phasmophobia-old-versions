using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;

namespace PhasmoLauncher
{
    /// <summary>«Резервные копии основного сейва» (from «Настройки»): what each backup holds and «Вернуть».</summary>
    public partial class MainForm
    {
        List<BackupInfo> backupList = new List<BackupInfo>();
        string backupsError;

        void OpenBackups()
        {
            backupsError = null;
            if (readOnly) backupList = PreviewBackups();
            else
            {
                try { backupList = Restore.List(layout); }
                catch (Exception ex) { backupList = new List<BackupInfo>(); backupsError = ex.Message; }
            }
            modal = Over.Backups;
            PlaceSearch();
            Invalidate();
        }

        static List<BackupInfo> PreviewBackups()
        {
            List<BackupInfo> r = new List<BackupInfo>();
            string[][] data =
            {
                new[] { "2026-12-12 11:16", "перед 0.8.1.7", "1695", "11562081" },
                new[] { "2026-12-12 10:49", "перед 0.10.1.2", "1695", "11562081" },
                new[] { "2026-12-11 15:19", "перед 0.10.1.2", "1695", "11540300" },
                new[] { "2026-12-11 09:02", "перед статистикой из 0.8.1.7", "1694", "11512000" },
            };
            foreach (string[] d in data)
            {
                BackupInfo b = new BackupInfo();
                b.When = DateTime.ParseExact(d[0], "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                b.Why = d[1];
                b.Progress = new SaveProgress();
                b.Progress.Gen = SaveGen.E;
                b.Progress.Level = long.Parse(d[2], CultureInfo.InvariantCulture);
                b.Progress.Prestige = 20;
                b.Progress.Money = long.Parse(d[3], CultureInfo.InvariantCulture);
                r.Add(b);
            }
            return r;
        }

        static string BackupNumbers(BackupInfo b)
        {
            return b.Progress != null ? b.Progress.Short() : "не читается";
        }

        void RestoreBackup(BackupInfo b)
        {
            if (readOnly || b == null) return;
            string when = b.When.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture);
            if (Ask.Show(this, "Вернуть сейв от " + when + " (" + BackupNumbers(b) + ")?\n\nНынешний сохранится в резервную копию, его можно будет вернуть тем же окном. Настройки игры не меняются.",
                         "Вернуть", "Отмена") != 0) return;
            try
            {
                Restore.Run(layout, b.Path);
                progressCache.Clear();
                backupList = Restore.List(layout);
                backupsError = null;
                ShowNotice("Сейв от " + when + " на месте. Прежний — в резервных копиях." +
                           (env.CloudEnabled != false ? " Если Steam спросит, какие файлы оставить, выберите файлы с этого компьютера." : ""), false);
            }
            catch (Exception ex)
            {
                backupsError = ex.Message;
                Log.Write("Возврат сейва из копии: " + ex);
            }
            Invalidate();
        }

        void PaintBackups(Canvas c, float w, float h)
        {
            float dw = Math.Min(720, w - 40), iw = dw - 64;
            Font f14 = Th.F(Face.Body, 14, 400), f13 = Th.F(Face.Body, 13, 400), mono = Th.F(Face.Mono, 13, 400);
            const float RowH = 48;
            string note = "Перед возвратом нынешний сейв тоже сохранится в копию. Настройки игры (громкость, графика) не меняются. Если Steam спросит, какие файлы оставить, выберите файлы с этого компьютера.";
            float nh = c.ParaH(note, f13, iw, 19.5f);
            float fixedH = 32 + 36 + 22 + 22 + 12 + 1 + nh + 16 + (backupsError != null ? 28 : 0) + 18 + 48 + 32;
            int fit = Math.Max(1, (int)((h - 40 - fixedH) / RowH));
            int rows = Math.Min(Math.Max(1, backupList.Count), fit);
            RectangleF d = Dialog(c, w, h, fixedH + rows * RowH, dw);
            float x = d.X + 32, y = d.Y + 32;
            c.Text("РЕЗЕРВНЫЕ КОПИИ ОСНОВНОГО СЕЙВА", Th.F(Face.Head, 28, 500), Th.Text, x, y + 18);
            y += 36 + 22;
            SaveProgress now = MainProgress();
            c.Fit("Сейчас: " + (now != null ? now.Short() : "сейв не читается"), Th.F(Face.Body, 14, 600), Th.Text, x, y + 11, iw);
            y += 22 + 12;
            if (backupList.Count == 0)
            {
                c.Fit("Копий пока нет: они появляются перед игрой в старую версию, если сейв изменился.", f14, Th.Text2, x, y + RowH / 2, iw);
                y += RowH;
            }
            for (int i = 0; i < backupList.Count && i < rows; i++)
            {
                BackupInfo b = backupList[i];
                c.Line(x, y + .5f, x + iw, y + .5f, Th.Line, 1);
                float bw = BtnW(c, "Вернуть", 36, Ico.None);
                c.Text(b.When.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture), mono, Th.Text2, x, y + RowH / 2);
                c.Fit(b.Why, f14, Th.Text, x + 110, y + RowH / 2, 230);
                c.Fit(BackupNumbers(b), f14, b.Progress != null ? Th.Text2 : Th.Warn, x + 350, y + RowH / 2, iw - 350 - bw - 16);
                BackupInfo pick = b;
                BtnRight(c, "bak:" + i, x + iw, y + (RowH - 36) / 2, 36, "Вернуть", b.Progress != null && !readOnly ? Kind.Ghost : Kind.Disabled, Ico.None,
                         delegate { RestoreBackup(pick); });
                y += RowH;
            }
            c.Line(x, y + .5f, x + iw, y + .5f, Th.Line, 1);
            y += 1 + 12;
            c.Para(note, f13, Th.Text3, x, y, iw, 19.5f);
            y += nh + 16;
            if (backupsError != null) { c.Fit(backupsError, Th.F(Face.Body, 14, 600), Th.Err, x, y + 10, iw); y += 28; }
            y += 18;
            Link(c, "bak:folder", x, y + 24, "Открыть папку", delegate { OpenPath(layout.BackupsDir, true); });
            BtnRight(c, "bak:close", x + iw, y, 48, "Закрыть", Kind.Ghost, Ico.None, CloseModal);
        }
    }
}
