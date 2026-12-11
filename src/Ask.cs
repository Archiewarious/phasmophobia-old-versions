using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PhasmoLauncher
{
    /// <summary>Dark question dialog with explicit button labels instead of Yes/No.</summary>
    public static class Ask
    {
        /// <summary>Index of the pressed button, or -1 if the dialog was closed.</summary>
        public static int Show(IWin32Window owner, string text, params string[] buttons)
        {
            using (AskForm f = new AskForm(text, buttons))
            {
                f.StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
                f.ShowInTaskbar = owner == null;
                f.ShowDialog(owner);
                return f.Result;
            }
        }

        public static void Info(IWin32Window owner, string text)
        {
            Show(owner, text, "OK");
        }

        /// <summary>Renders the dialog off-screen into a bitmap, then closes it.</summary>
        public static Bitmap Snapshot(string text, params string[] buttons)
        {
            using (AskForm f = new AskForm(text, buttons))
            {
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new Point(-20000, -20000);
                f.ShowInTaskbar = false;
                f.Show();
                Bitmap b = new Bitmap(f.Width, f.Height);
                f.DrawToBitmap(b, new Rectangle(0, 0, f.Width, f.Height));
                f.Close();
                return b;
            }
        }
    }

    sealed class AskForm : Form
    {
        const float Wd = 520, Pad = 28, Lh = 23, BtnH = 40;
        readonly string text;
        readonly string[] buttons;
        readonly float k;
        readonly RectangleF[] rects;
        public int Result = -1;
        int hover = -1, press = -1;

        public AskForm(string text, string[] buttons)
        {
            this.text = text;
            this.buttons = buttons;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            Text = MainForm.AppTitle;
            BackColor = Th.Panel;
            KeyPreview = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);

            rects = new RectangleF[buttons.Length];
            float textH;
            using (Bitmap b = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(b))
            {
                Canvas c = new Canvas(g);
                textH = c.ParaH(text, Th.F(Face.Body, 15, 400), Wd - Pad * 2, Lh);
                float right = Wd - Pad, y = Pad + textH + 24;
                for (int i = buttons.Length - 1; i >= 0; i--)
                {
                    float w = c.W(buttons[i], Th.F(Face.Body, 14, 600)) + 36;
                    w = Math.Max(w, 96);
                    rects[i] = new RectangleF(right - w, y, w, BtnH);
                    right -= w + 10;
                }
            }
            ClientSize = new Size((int)Math.Round(Wd * k), (int)Math.Round((Pad + textH + 24 + BtnH + Pad) * k));
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x00020000;   // CS_DROPSHADOW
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
                int round = 2;
                DwmSetWindowAttribute(Handle, 33, ref round, 4);
                int border = Th.Line2.R | (Th.Line2.G << 8) | (Th.Line2.B << 16);
                DwmSetWindowAttribute(Handle, 34, ref border, 4);
            }
            catch (Exception) { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.ScaleTransform(k, k);
            Canvas c = new Canvas(e.Graphics);
            float w = ClientSize.Width / k, h = ClientSize.Height / k;
            c.Fill(new RectangleF(0, 0, w, h), Th.Panel, 0);
            c.Para(text, Th.F(Face.Body, 15, 400), Th.Text, Pad, Pad, Wd - Pad * 2, Lh);
            Font bf = Th.F(Face.Body, 14, 600);
            for (int i = 0; i < buttons.Length; i++)
            {
                RectangleF r = rects[i];
                bool on = hover == i;
                if (i == 0) c.Box(r, on ? Th.AccentHover : Th.Accent, Color.Transparent, 10);
                else c.Box(r, on ? Th.GhostHover : Color.Transparent, Th.GhostLine, 10);
                c.Text(buttons[i], bf, i == 0 ? Th.Bg : Th.Text, r.X + (r.Width - c.W(buttons[i], bf)) / 2, r.Y + r.Height / 2);
            }
            c.Stroke(new RectangleF(0, 0, w, h), Th.Line2, 0, 1 / k, false);
        }

        int ButtonAt(Point p)
        {
            PointF d = new PointF(p.X / k, p.Y / k);
            for (int i = 0; i < rects.Length; i++) if (rects[i].Contains(d)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int i = ButtonAt(e.Location);
            Cursor = i >= 0 ? Cursors.Hand : Cursors.Default;
            if (i != hover) { hover = i; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover >= 0) { hover = -1; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            press = ButtonAt(e.Location);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int i = ButtonAt(e.Location);
            if (i >= 0 && i == press) { Result = i; Close(); }
            press = -1;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Enter) { Result = 0; Close(); }
            else if (e.KeyCode == Keys.Escape) { Result = -1; Close(); }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84)   // WM_NCHITTEST: drag the window by any spot except the buttons
            {
                base.WndProc(ref m);
                long lp = m.LParam.ToInt64();
                Point p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                if (ButtonAt(p) < 0) m.Result = (IntPtr)2;
                return;
            }
            base.WndProc(ref m);
        }
    }
}
