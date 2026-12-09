using System;
using System.Drawing;
using System.Windows.Forms;

namespace DiscordVideoConverter
{
    // Seek bar with two draggable trim handles (blue) and a playhead (white).
    public class Timeline : Control
    {
        public double Duration, Start, End, Pos;
        public event Action<string, bool> Changed;  // ("start"|"end"|"pos", released)
        string drag;
        const int Pad = 14;

        public Timeline()
        {
            DoubleBuffered = true;
            Height = 48;
            Cursor = Cursors.Hand;
            BackColor = Theme.Card;
        }

        public void Set(double duration, double start, double end, double pos)
        {
            Duration = duration; Start = start; End = end; Pos = pos;
            Invalidate();
        }

        float X(double t)
        {
            float w = Math.Max(1, Width - 2 * Pad);
            return Pad + (Duration > 0 ? (float)(w * t / Duration) : 0);
        }

        double T(int x)
        {
            float w = Math.Max(1, Width - 2 * Pad);
            return Duration > 0 ? Math.Min(Duration, Math.Max(0, (x - Pad) / w * Duration)) : 0;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int mid = Height / 2;
            using (var b = new SolidBrush(Theme.Field)) g.FillRectangle(b, Pad, mid - 5, Width - 2 * Pad, 10);
            if (Duration <= 0) return;
            float xs = X(Start), xe = X(End), xp = X(Pos);
            using (var b = new SolidBrush(Theme.AccentSel)) g.FillRectangle(b, xs, mid - 5, xe - xs, 10);
            using (var b = new SolidBrush(Theme.Accent))
            {
                g.FillRectangle(b, xs - 4, mid - 15, 8, 30);
                g.FillRectangle(b, xe - 4, mid - 15, 8, 30);
            }
            using (var pen = new Pen(Color.White, 2)) g.DrawLine(pen, xp, 4, xp, Height - 2);
            g.FillPolygon(Brushes.White, new[] { new PointF(xp - 6, 1), new PointF(xp + 6, 1), new PointF(xp, 9) });
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (Duration <= 0) return;
            float ds = Math.Abs(e.X - X(Start)), de = Math.Abs(e.X - X(End));
            drag = Math.Min(ds, de) <= 9 ? (ds <= de ? "start" : "end") : "pos";
            Capture = true;
            MoveTo(e.X, false);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (drag != null) MoveTo(e.X, false);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (drag == null) return;
            MoveTo(e.X, true);
            drag = null;
            Capture = false;
        }

        void MoveTo(int x, bool released)
        {
            double t = T(x);
            if (drag == "start") { Start = Math.Min(t, End - 0.1); Pos = Start; }
            else if (drag == "end") { End = Math.Max(t, Start + 0.1); Pos = End; }
            else Pos = t;
            Invalidate();
            if (Changed != null) Changed(drag, released);
        }
    }

    public static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(0x1e, 0x1f, 0x22), Card = Color.FromArgb(0x2b, 0x2d, 0x31),
            Field = Color.FromArgb(0x38, 0x3a, 0x40), Hover = Color.FromArgb(0x4e, 0x50, 0x58), Fg = Color.FromArgb(0xdb, 0xde, 0xe1),
            Dim = Color.FromArgb(0x94, 0x9b, 0xa4), Accent = Color.FromArgb(0x58, 0x65, 0xf2), AccentSel = Color.FromArgb(0x3c, 0x42, 0x70),
            Good = Color.FromArgb(0x23, 0xa5, 0x5a), Warn = Color.FromArgb(0xf0, 0xb2, 0x32), Bad = Color.FromArgb(0xf2, 0x3f, 0x43);

        public static Font Ui(float size) { return new Font("Segoe UI", size); }
        public static Font Bold(float size) { return new Font("Segoe UI Semibold", size); }

        public static Button Button(string text, Color back)
        {
            var b = new Button { Text = text, FlatStyle = FlatStyle.Flat, BackColor = back, ForeColor = back == Accent || back == Bad ? Color.White : Fg,
                                 UseVisualStyleBackColor = false, Cursor = Cursors.Hand, AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = back == Accent ? Color.FromArgb(0x47, 0x52, 0xc4) : Hover;
            return b;
        }

        public static Label Label(string text, Color color, float size)
        {
            return new Label { Text = text, ForeColor = color, Font = Ui(size), AutoSize = true, BackColor = Color.Transparent };
        }

        public static ComboBox Combo(string[] items)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Field, ForeColor = Fg,
                                   Dock = DockStyle.Fill };
            c.Items.AddRange(items);
            return c;
        }

        public static TextBox Text(string text)
        {
            return new TextBox { Text = text, BackColor = Field, ForeColor = Fg, BorderStyle = BorderStyle.FixedSingle, Dock = DockStyle.Fill };
        }

        public static CheckBox Check(string text)
        {
            var c = new CheckBox { Text = text, ForeColor = Fg, AutoSize = true, FlatStyle = FlatStyle.Flat };
            c.FlatAppearance.BorderColor = Dim;
            c.FlatAppearance.CheckedBackColor = Accent;
            return c;
        }

        public static RadioButton Toggle(string text)
        {
            var r = new RadioButton { Text = text, Appearance = Appearance.Button, FlatStyle = FlatStyle.Flat, BackColor = Field, ForeColor = Fg,
                                      TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Fill, Margin = new Padding(1), Cursor = Cursors.Hand };
            r.FlatAppearance.BorderSize = 0;
            r.FlatAppearance.CheckedBackColor = Accent;
            r.FlatAppearance.MouseOverBackColor = Hover;
            return r;
        }
    }
}
