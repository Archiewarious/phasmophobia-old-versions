using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace PhasmoLauncher
{
    public enum Face { Head, Body, Mono, Hand }

    /// <summary>Colors and fonts of the design. Sizes are pixels at 100% scale.</summary>
    public static class Th
    {
        public static readonly Color Bg = C(0x0A0C0B), Panel = C(0x0F1311), Aside = C(0x0D100F), Card = C(0x141917),
            CardLine = C(0x222C27), CardLine2 = C(0x1F2824), Line = C(0x1E2723), Line2 = C(0x2A3830),
            Text = C(0xECEAE3), Text2 = C(0xAEB6B0), Text3 = C(0x8B958F),
            Accent = C(0x8FE3A7), AccentHover = C(0xA9EDBC), AccentLink = C(0xB5F0C6), Done = C(0x183022),
            Warn = C(0xE9B44C), WarnBg = C(0x2A2213), WarnLine = C(0x3A3220), Err = C(0xEF6B5E), ErrBg = C(0x2A1614), ErrLine = C(0x4A2A26),
            Sel = C(0x161D19), SelLine = C(0x2F4337), RowHover = C(0x121715),
            GhostLine = C(0x2C3A33), GhostHover = C(0x161C19), DisBg = C(0x161C19), DisLine = C(0x222C27), DisText = C(0x6F7A73),
            Future = C(0x3A4A41), OkBg = C(0x121A15), OkLine = C(0x2B4A36), WinHover = C(0x1A211D),
            BarFill = C(0x5E7A68), DlBar = C(0x1C2420), KeyLine = C(0x33433A), Console = C(0x050606), ConsoleHead = C(0x121715),
            StepLine = C(0x1A221E), Overlay = Color.FromArgb(199, 3, 4, 4);

        static Color C(int rgb) { return Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255); }

        // ------------------------------------------------------------ fonts

        static PrivateFontCollection embedded;
        static readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
        static readonly Dictionary<Font, float[]> metrics = new Dictionary<Font, float[]>();
        static List<IntPtr> pinned = new List<IntPtr>();

        /// <summary>Fonts from the exe resources (fonts\*.ttf at build time). Without them, system fallbacks.</summary>
        static void LoadEmbedded()
        {
            if (embedded != null) return;
            embedded = new PrivateFontCollection();
            Assembly a = typeof(Th).Assembly;
            foreach (string name in a.GetManifestResourceNames())
            {
                if (!name.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    using (Stream s = a.GetManifestResourceStream(name))
                    {
                        byte[] data = new byte[s.Length];
                        int read = 0;
                        while (read < data.Length) read += s.Read(data, read, data.Length - read);
                        IntPtr p = Marshal.AllocCoTaskMem(data.Length);   // font memory lives until exit
                        Marshal.Copy(data, 0, p, data.Length);
                        embedded.AddMemoryFont(p, data.Length);
                        pinned.Add(p);
                    }
                }
                catch (Exception ex) { Log.Write("Шрифт " + name + ": " + ex.Message); }
            }
        }

        static FontFamily EmbeddedFamily(string name)
        {
            LoadEmbedded();
            foreach (FontFamily f in embedded.Families)
                if (string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)) return f;
            return null;
        }

        static bool Installed(string name)
        {
            try { using (FontFamily f = new FontFamily(name)) return true; }
            catch (ArgumentException) { return false; }
        }

        /// <summary>Font of the given face, size px (at 100%) and weight (400-700).</summary>
        public static Font F(Face face, float px, int weight)
        {
            string key = face + "|" + px.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + weight;
            Font f;
            if (fonts.TryGetValue(key, out f)) return f;

            string[] names = { "Oswald", "Manrope", "JetBrains Mono", "Caveat" };
            FontFamily fam = EmbeddedFamily(names[(int)face]);
            if (fam != null)
            {
                FontStyle st = weight >= 600 ? FontStyle.Bold : FontStyle.Regular;
                if (!fam.IsStyleAvailable(st)) st = FontStyle.Regular;
                f = new Font(fam, px, st, GraphicsUnit.Pixel);
            }
            else
            {
                string name;
                FontStyle st = FontStyle.Regular;
                float k = 1f;
                switch (face)
                {
                    case Face.Head:
                        name = weight >= 500 ? "Bahnschrift SemiBold SemiConden" : "Bahnschrift SemiCondensed";
                        k = 1.08f;
                        break;
                    case Face.Mono:
                        name = "Consolas";
                        if (weight >= 600) st = FontStyle.Bold;
                        k = 1.04f;
                        break;
                    case Face.Hand:
                        name = "Segoe Print";
                        if (weight >= 600) st = FontStyle.Bold;
                        k = 0.7f;
                        break;
                    default:
                        name = weight >= 700 ? "Segoe UI" : weight >= 600 ? "Segoe UI Semibold" : "Segoe UI";
                        if (weight >= 700) st = FontStyle.Bold;
                        break;
                }
                if (!Installed(name)) { name = "Segoe UI"; k = 1f; }
                f = new Font(name, px * k, st, GraphicsUnit.Pixel);
            }
            fonts[key] = f;
            return f;
        }

        /// <summary>Letter top and bottom relative to the drawing point: [ascent, descent].</summary>
        static float[] Metrics(Font f)
        {
            float[] m;
            if (metrics.TryGetValue(f, out m)) return m;
            FontFamily fam = f.FontFamily;
            float em = fam.GetEmHeight(f.Style);
            m = new float[] { f.Size * fam.GetCellAscent(f.Style) / em, f.Size * fam.GetCellDescent(f.Style) / em };
            metrics[f] = m;
            return m;
        }

        public static float TextHeight(Font f) { float[] m = Metrics(f); return m[0] + m[1]; }

        // ------------------------------------------------------------ drawing

        public static readonly StringFormat Typo = MakeTypo();

        static StringFormat MakeTypo()
        {
            StringFormat s = new StringFormat(StringFormat.GenericTypographic);
            s.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap | StringFormatFlags.NoClip;
            s.Trimming = StringTrimming.None;
            return s;
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    /// <summary>Draws one frame: coordinates in design pixels, scaling via the transform.</summary>
    public sealed class Canvas
    {
        public readonly Graphics G;

        public Canvas(Graphics g)
        {
            G = g;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        }

        public void Fill(RectangleF r, Color c, float radius)
        {
            using (SolidBrush b = new SolidBrush(c))
            {
                if (radius <= 0) { G.FillRectangle(b, r); return; }
                using (GraphicsPath p = Th.Round(r, radius)) G.FillPath(b, p);
            }
        }

        /// <summary>Border of width w inside the rectangle, like a CSS border.</summary>
        public void Stroke(RectangleF r, Color c, float radius, float w, bool dashed)
        {
            RectangleF i = new RectangleF(r.X + w / 2, r.Y + w / 2, r.Width - w, r.Height - w);
            using (Pen pen = new Pen(c, w))
            {
                if (dashed) pen.DashPattern = new float[] { 3f, 3f };
                if (radius <= 0) { G.DrawRectangle(pen, i.X, i.Y, i.Width, i.Height); return; }
                using (GraphicsPath p = Th.Round(i, Math.Max(0, radius - w / 2))) G.DrawPath(pen, p);
            }
        }

        public void Box(RectangleF r, Color fill, Color line, float radius)
        {
            if (fill.A > 0) Fill(r, fill, radius);
            if (line.A > 0) Stroke(r, line, radius, 1, false);
        }

        public void Line(float x1, float y1, float x2, float y2, Color c, float w)
        {
            using (Pen p = new Pen(c, w)) G.DrawLine(p, x1, y1, x2, y2);
        }

        public void Circle(float cx, float cy, float r, Color fill)
        {
            using (SolidBrush b = new SolidBrush(fill)) G.FillEllipse(b, cx - r, cy - r, r * 2, r * 2);
        }

        public void Ring(float cx, float cy, float r, Color c, float w)
        {
            using (Pen p = new Pen(c, w)) G.DrawEllipse(p, cx - r + w / 2, cy - r + w / 2, r * 2 - w, r * 2 - w);
        }

        // ------------------------------------------------------------ text

        /// <summary>Small text uses ClearType (sharper), large text uses antialiasing.</summary>
        void Hint(Font f)
        {
            G.TextRenderingHint = f.Size >= 18 ? TextRenderingHint.AntiAlias : TextRenderingHint.ClearTypeGridFit;
        }

        public float W(string s, Font f)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            return G.MeasureString(s, f, PointF.Empty, Th.Typo).Width;
        }

        /// <summary>One line of text with the letters' middle at cy. Returns the width.</summary>
        public float Text(string s, Font f, Color c, float x, float cy)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            Hint(f);
            using (SolidBrush b = new SolidBrush(c))
                G.DrawString(s, f, b, x, cy - Th.TextHeight(f) / 2, Th.Typo);
            return W(s, f);
        }

        /// <summary>One line, with an ellipsis if it doesn't fit in max.</summary>
        public float Fit(string s, Font f, Color c, float x, float cy, float max)
        {
            return Text(Cut(s, f, max), f, c, x, cy);
        }

        public string Cut(string s, Font f, float max)
        {
            if (string.IsNullOrEmpty(s) || W(s, f) <= max) return s;
            int lo = 0, hi = s.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (W(s.Substring(0, mid).TrimEnd() + "…", f) <= max) lo = mid; else hi = mid - 1;
            }
            return s.Substring(0, lo).TrimEnd() + "…";
        }

        /// <summary>Spaced uppercase label. Returns the width.</summary>
        public float Spaced(string s, Font f, Color c, float x, float cy, float em)
        {
            s = s.ToUpper(System.Globalization.CultureInfo.GetCultureInfo("ru-RU"));
            float step = f.Size * em;
            float x0 = x;
            Hint(f);
            using (SolidBrush b = new SolidBrush(c))
            {
                float top = cy - Th.TextHeight(f) / 2;
                foreach (char ch in s)
                {
                    string t = ch.ToString();
                    G.DrawString(t, f, b, x, top, Th.Typo);
                    x += W(t, f) + step;
                }
            }
            return x - x0 - step;
        }

        public float SpacedW(string s, Font f, float em)
        {
            s = s.ToUpper(System.Globalization.CultureInfo.GetCultureInfo("ru-RU"));
            float w = 0, step = f.Size * em;
            foreach (char ch in s) w += W(ch.ToString(), f) + step;
            return s.Length == 0 ? 0 : w - step;
        }

        /// <summary>Word wrap. \n starts a new line.</summary>
        public List<string> Wrap(string s, Font f, float max)
        {
            List<string> lines = new List<string>();
            foreach (string para in (s ?? "").Split('\n'))
            {
                string line = "";
                foreach (string word in para.Split(' '))
                {
                    string next = line.Length == 0 ? word : line + " " + word;
                    if (line.Length > 0 && W(next, f) > max)
                    {
                        lines.Add(line);
                        line = word;
                    }
                    else line = next;
                }
                lines.Add(line);
            }
            return lines;
        }

        /// <summary>Paragraph with line height lh. Returns the height.</summary>
        public float Para(string s, Font f, Color c, float x, float y, float max, float lh)
        {
            List<string> lines = Wrap(s, f, max);
            for (int i = 0; i < lines.Count; i++) Text(lines[i], f, c, x, y + lh * i + lh / 2);
            return lines.Count * lh;
        }

        public float ParaH(string s, Font f, float max, float lh)
        {
            return Wrap(s, f, max).Count * lh;
        }

        /// <summary>Paragraph where *word* is highlighted and [Ctrl] is drawn as a key. Returns the height.</summary>
        public float Rich(string s, Font f, Font bold, Color c, Color cb, float x, float y, float max, float lh)
        {
            return RichLayout(s, f, bold, c, cb, x, y, max, lh, true);
        }

        public float RichH(string s, Font f, Font bold, float max, float lh)
        {
            return RichLayout(s, f, bold, Color.Empty, Color.Empty, 0, 0, max, lh, false);
        }

        float RichLayout(string s, Font f, Font bold, Color c, Color cb, float x, float y, float max, float lh, bool draw)
        {
            Font key = Th.F(Face.Mono, 13, 600);
            float space = W(" ", f), cx = 0;
            int line = 0;
            bool isBold = false;
            foreach (string word in s.Split(' '))
            {
                // word to pieces: plain, highlighted, key
                List<string> parts = new List<string>();
                List<int> kinds = new List<int>();          // 0: text, 1: highlight, 2: key
                string cur = "";
                bool inKey = false;
                foreach (char ch in word)
                {
                    if (ch == '*' || ch == '[' || ch == ']')
                    {
                        if (cur.Length > 0) { parts.Add(cur); kinds.Add(inKey ? 2 : isBold ? 1 : 0); cur = ""; }
                        if (ch == '*') isBold = !isBold;
                        else inKey = ch == '[';
                        continue;
                    }
                    cur += ch;
                }
                if (cur.Length > 0) { parts.Add(cur); kinds.Add(inKey ? 2 : isBold ? 1 : 0); }

                float ww = 0;
                for (int i = 0; i < parts.Count; i++)
                    ww += kinds[i] == 2 ? Math.Max(34, W(parts[i], key) + 20) : W(parts[i], kinds[i] == 1 ? bold : f);
                if (cx > 0 && cx + space + ww > max) { line++; cx = 0; }
                else if (cx > 0) cx += space;
                if (draw)
                {
                    float px = x + cx, cy = y + line * lh + lh / 2;
                    for (int i = 0; i < parts.Count; i++)
                    {
                        if (kinds[i] == 2)
                        {
                            float kw = Math.Max(34, W(parts[i], key) + 20);
                            Fill(new RectangleF(px, cy - 15, kw, 30), Th.KeyLine, 7);
                            Fill(new RectangleF(px + 1, cy - 14, kw - 2, 26), Th.DlBar, 6);
                            Text(parts[i], key, Th.Text, px + (kw - W(parts[i], key)) / 2, cy - 1);
                            px += kw;
                        }
                        else px += Text(parts[i], kinds[i] == 1 ? bold : f, kinds[i] == 1 ? cb : c, px, cy);
                    }
                }
                cx += ww;
            }
            return (line + 1) * lh;
        }

        // ------------------------------------------------------------ icons (paths from the design SVGs)

        public void Stroke(Color c, float w, float ox, float oy, float scale, params float[][] polylines)
        {
            using (Pen p = new Pen(c, w * scale))
            {
                p.StartCap = p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                foreach (float[] pl in polylines)
                {
                    PointF[] pts = new PointF[pl.Length / 2];
                    for (int i = 0; i < pts.Length; i++) pts[i] = new PointF(ox + pl[i * 2] * scale, oy + pl[i * 2 + 1] * scale);
                    G.DrawLines(p, pts);
                }
            }
        }

        public void Logo(float x, float y)
        {
            float[][] bars = { new float[] { 1, 11, 5, .35f }, new float[] { 5.2f, 8, 8, .55f }, new float[] { 9.4f, 5, 11, .75f }, new float[] { 13.6f, 2, 14, 1f } };
            foreach (float[] b in bars)
                Fill(new RectangleF(x + b[0], y + b[1], 2.6f, b[2]), Color.FromArgb((int)(255 * b[3]), Th.Accent), 1);
        }

        public void Check(float x, float y, float size, Color c, float w)
        {
            Stroke(c, w, x, y, size / 16f, new float[] { 3, 8.5f, 6.2f, 11.5f, 13, 4.5f });
        }

        public void ArrowRight(float x, float y, Color c) { Stroke(c, 1.8f, x, y, 1, new float[] { 3, 8, 13, 8 }, new float[] { 9, 4, 13, 8, 9, 12 }); }
        public void ArrowLeft(float x, float y, Color c) { Stroke(c, 1.8f, x, y, 1, new float[] { 13, 8, 3, 8 }, new float[] { 7, 4, 3, 8, 7, 12 }); }

        public void DownloadIcon(float x, float y, Color c)
        {
            Stroke(c, 2, x, y, 1, new float[] { 11, 3, 11, 14 }, new float[] { 6, 9.5f, 11, 14.5f, 16, 9.5f }, new float[] { 4, 18.5f, 18, 18.5f });
        }

        public void PlayIcon(float x, float y, Color c)
        {
            using (SolidBrush b = new SolidBrush(c))
                G.FillPolygon(b, new PointF[] { new PointF(x + 6, y + 3.5f), new PointF(x + 6, y + 16.5f), new PointF(x + 16.5f, y + 10) });
        }

        public void Shield(float x, float y, Color c)
        {
            using (GraphicsPath p = new GraphicsPath())
            using (Pen pen = new Pen(c, 1.5f))
            {
                pen.LineJoin = LineJoin.Round;
                p.AddLine(x + 10, y + 2, x + 16, y + 4.5f);
                p.AddLine(x + 16, y + 4.5f, x + 16, y + 9.5f);
                p.AddBezier(x + 16, y + 9.5f, x + 16, y + 13.5f, x + 13.4f, y + 16.3f, x + 10, y + 18);
                p.AddBezier(x + 10, y + 18, x + 6.6f, y + 16.3f, x + 4, y + 13.5f, x + 4, y + 9.5f);
                p.AddLine(x + 4, y + 9.5f, x + 4, y + 4.5f);
                p.CloseFigure();
                G.DrawPath(pen, p);
            }
        }

        public void CloudIcon(float x, float y, Color c)
        {
            using (GraphicsPath p = new GraphicsPath())
            using (Pen pen = new Pen(c, 1.7f))
            {
                pen.LineJoin = LineJoin.Round;
                p.AddLine(x + 7, y + 18, x + 17.5f, y + 18);
                p.AddArc(x + 13.5f, y + 10, 8, 8, 90, -180);          // right side (r=4)
                p.AddArc(x + 6.2f, y + 4.1f, 12, 12, -10, -150);      // top (r=6)
                p.AddArc(x + 2.5f, y + 9f, 9, 9, -110, -160);         // left side (r=4.5)
                p.CloseFigure();
                G.DrawPath(pen, p);
            }
        }

        public void DiskIcon(float x, float y)
        {
            Stroke(new RectangleF(x + 3 - .8f, y + 7 - .8f, 24 + 1.6f, 16 + 1.6f), Th.Text2, 3.8f, 1.6f, false);
            Circle(x + 22, y + 15, 1.6f, Th.Accent);
            Stroke(Th.Text2, 1.6f, x, y, 1, new float[] { 7, 15, 16, 15 });
        }

        public void Search(float x, float y, Color c)
        {
            Ring(x + 7, y + 7, 4.6f + .8f, c, 1.6f);
            Stroke(c, 1.6f, x, y, 1, new float[] { 10.5f, 10.5f, 14, 14 });
        }

        public void Gear(float x, float y, Color c)
        {
            float s = 14f / 16f;
            Ring(x + 8 * s, y + 8 * s, (2.4f + .75f) * s, c, 1.5f * s);
            Stroke(c, 1.5f, x, y, s,
                new float[] { 8, 1.5f, 8, 3.5f }, new float[] { 8, 12.5f, 8, 14.5f }, new float[] { 1.5f, 8, 3.5f, 8 }, new float[] { 12.5f, 8, 14.5f, 8 },
                new float[] { 3.4f, 3.4f, 4.8f, 4.8f }, new float[] { 11.2f, 11.2f, 12.6f, 12.6f }, new float[] { 3.4f, 12.6f, 4.8f, 11.2f }, new float[] { 11.2f, 4.8f, 12.6f, 3.4f });
        }

        public void Minimize(float x, float y, Color c) { Stroke(c, 1.4f, x, y, 1, new float[] { 2, 6, 10, 6 }); }
        public void Close(float x, float y, Color c) { Stroke(c, 1.4f, x, y, 1, new float[] { 2.5f, 2.5f, 9.5f, 9.5f }, new float[] { 9.5f, 2.5f, 2.5f, 9.5f }); }
    }
}
