using System.Drawing.Drawing2D;

namespace Tarian.Companion;

internal sealed partial class Dashboard
{
    private static readonly Color BrassEdge = Color.FromArgb(128, 108, 61);
    private static readonly Color InstrumentBack = Color.FromArgb(8, 22, 25);
    private static readonly Color WarningInk = Color.FromArgb(240, 164, 60);

    private sealed class InstrumentPanel : Panel
    {
        internal InstrumentPanel()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (ClientSize.Width < 4 || ClientSize.Height < 4) return;
            using var outside = new Pen(BrassEdge);
            using var inside = new Pen(Edge);
            e.Graphics.DrawRectangle(outside, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            e.Graphics.DrawRectangle(inside, 2, 2, ClientSize.Width - 5, ClientSize.Height - 5);
        }
    }

    private sealed class TerminalLamp : Control
    {
        internal TerminalLamp() => SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int top = (Height - 12) / 2;
            using var bezel = new SolidBrush(BrassEdge);
            using var lamp = new SolidBrush(ForeColor);
            e.Graphics.FillEllipse(bezel, 2, top, 12, 12);
            e.Graphics.FillEllipse(lamp, 4, top + 2, 8, 8);
        }
    }

    private sealed class InstrumentMeter : Control
    {
        private string _reading = "—";
        private float? _fraction;
        private Color _signal;

        internal InstrumentMeter(string title)
        {
            Text = title;
            AccessibleName = title;
            Height = 41;
            Dock = DockStyle.Top;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        internal void ShowReading(string reading, double? fraction, Color signal)
        {
            float? fill = fraction is double number && double.IsFinite(number) ? (float)Math.Clamp(number, 0, 1) : null;
            if (_reading == reading && _fraction == fill && _signal == signal) return;
            _reading = reading;
            _fraction = fill;
            _signal = signal;
            AccessibleDescription = reading;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var box = ClientRectangle;
            int textHeight = box.Height - 11;
            int split = box.Width / 2;
            using var caption = new SolidBrush(Muted);
            using var value = new SolidBrush(_fraction.HasValue ? White : Muted);
            using var format = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            e.Graphics.DrawString(Text, Font, caption, new RectangleF(0, 0, split, textHeight), format);
            format.Alignment = StringAlignment.Far;
            e.Graphics.DrawString(_reading, Font, value, new RectangleF(split, 0, box.Width - split, textHeight), format);
            const int segments = 15;
            int left = 0;
            float width = box.Width / (float)segments;
            using var lit = new SolidBrush(_signal);
            using var dark = new SolidBrush(Edge);
            for (int step = 0; step < segments; step++)
            {
                int right = (int)MathF.Round(width * (step + 1));
                bool active = _fraction is float fill && step < MathF.Ceiling(fill * segments);
                e.Graphics.FillRectangle(active ? lit : dark, left, textHeight + 1, Math.Max(0, right - left - 2), 5);
                left = right;
            }
        }
    }

    private static Panel MeterBank(string heading, params InstrumentMeter[] readings)
    {
        var well = Card(heading);
        var stack = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = InstrumentBack };
        foreach (InstrumentMeter reading in readings.Reverse())
            stack.Controls.Add(reading);
        well.Controls.Add(stack);
        stack.BringToFront();
        return well;
    }
}
