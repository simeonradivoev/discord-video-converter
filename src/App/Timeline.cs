using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace DiscordVideoConverter
{
    // Seek bar with two draggable trim handles (blue) and a playhead (white).
    public class Timeline : Control
    {
        public double Duration, Start, End, Pos;
        public event Action<string, bool> Changed;  // ("start"|"end"|"pos", released)
        string drag;
        const double Pad = 14;
        static readonly IBrush back = Skin.Brush(Skin.Card), track = Skin.Brush(Skin.Field), sel = Skin.Brush(Skin.AccentSel),
                               handle = Skin.Brush(Skin.Accent);
        static readonly Pen playPen = new Pen(Brushes.White, 2);

        public Timeline()
        {
            Height = 48;
            Cursor = new Cursor(StandardCursorType.Hand);
            ClipToBounds = true;
        }

        public void Set(double duration, double start, double end, double pos)
        {
            Duration = duration; Start = start; End = end; Pos = pos;
            InvalidateVisual();
        }

        double X(double t)
        {
            double w = Math.Max(1, Bounds.Width - 2 * Pad);
            return Pad + (Duration > 0 ? w * t / Duration : 0);
        }

        double T(double x)
        {
            double w = Math.Max(1, Bounds.Width - 2 * Pad);
            return Duration > 0 ? Math.Min(Duration, Math.Max(0, (x - Pad) / w * Duration)) : 0;
        }

        public override void Render(DrawingContext g)
        {
            double w = Bounds.Width, h = Bounds.Height, mid = h / 2;
            g.FillRectangle(back, new Rect(0, 0, w, h));  // also makes the whole strip clickable
            g.FillRectangle(track, new Rect(Pad, mid - 5, Math.Max(0, w - 2 * Pad), 10));
            if (Duration <= 0) return;
            double xs = X(Start), xe = X(End), xp = X(Pos);
            g.FillRectangle(sel, new Rect(xs, mid - 5, Math.Max(0, xe - xs), 10));
            g.FillRectangle(handle, new Rect(xs - 4, mid - 15, 8, 30));
            g.FillRectangle(handle, new Rect(xe - 4, mid - 15, 8, 30));
            g.DrawLine(playPen, new Point(xp, 4), new Point(xp, h - 2));
            g.DrawGeometry(Brushes.White, null, new PolylineGeometry(new[] { new Point(xp - 6, 1), new Point(xp + 6, 1), new Point(xp, 9) }, true));
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (Duration <= 0) return;
            double x = e.GetPosition(this).X;
            double ds = Math.Abs(x - X(Start)), de = Math.Abs(x - X(End));
            drag = Math.Min(ds, de) <= 9 ? (ds <= de ? "start" : "end") : "pos";
            e.Pointer.Capture(this);
            MoveTo(x, false);
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (drag != null) MoveTo(e.GetPosition(this).X, false);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (drag == null) return;
            MoveTo(e.GetPosition(this).X, true);
            drag = null;
            e.Pointer.Capture(null);
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            drag = null;
        }

        void MoveTo(double x, bool released)
        {
            double t = T(x);
            if (drag == "start") { Start = Math.Min(t, End - 0.1); Pos = Start; }
            else if (drag == "end") { End = Math.Max(t, Start + 0.1); Pos = End; }
            else Pos = t;
            InvalidateVisual();
            Changed?.Invoke(drag, released);
        }
    }
}
