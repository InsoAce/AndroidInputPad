using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace AndroidInputPad;

internal static class DeskTheme
{
    public static readonly Color Background = Color.FromArgb(244, 241, 234);
    public static readonly Color Card = Color.FromArgb(255, 253, 247);
    public static readonly Color Button = Color.FromArgb(249, 246, 239);
    public static readonly Color Hover = Color.FromArgb(236, 227, 212);
    public static readonly Color Line = Color.FromArgb(197, 188, 173);
    public static readonly Color Text = Color.FromArgb(38, 39, 33);
    public static readonly Color Muted = Color.FromArgb(101, 95, 85);
    public static readonly Color Accent = Color.FromArgb(244, 150, 98);
    public static readonly Color AccentOutline = Color.FromArgb(166, 65, 28);
    public static readonly Color Connected = Color.FromArgb(53, 99, 73);
    public static readonly Color Amber = Color.FromArgb(139, 83, 24);
    private static readonly Color AccentInk = Color.FromArgb(44, 30, 22);

    internal enum ButtonSymbol { None, Start, Stop, Scan }

    public static void Apply(Form form)
    {
        form.BackColor = Background;
        form.ForeColor = Text;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            form.HandleCreated += (_, _) =>
            {
                SetWindowColor(form.Handle, 35, Background); // DWMWA_CAPTION_COLOR
                SetWindowColor(form.Handle, 36, Text);       // DWMWA_TEXT_COLOR
            };
        }
    }

    public static void StyleInput(TextBox box)
    {
        box.BackColor = Card;
        box.ForeColor = Text;
        box.BorderStyle = BorderStyle.FixedSingle;
    }

    private static void SetWindowColor(IntPtr hwnd, int attribute, Color color)
    {
        int colorRef = ColorTranslator.ToWin32(color);
        _ = DwmSetWindowAttribute(hwnd, attribute, ref colorRef, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static GraphicsPath Rounded(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        float diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal sealed class ActionButton : System.Windows.Forms.Button
    {
        private bool emphasized;
        private ButtonSymbol symbol;
        private bool hover;
        private bool pressed;

        public ActionButton(bool primary = false)
        {
            emphasized = primary;
            UseVisualStyleBackColor = false;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Emphasized
        {
            get => emphasized;
            set
            {
                if (emphasized == value)
                    return;
                emphasized = value;
                Invalidate();
            }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public ButtonSymbol Symbol
        {
            get => symbol;
            set
            {
                if (symbol == value)
                    return;
                symbol = value;
                Invalidate();
            }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 4 || Height < 4)
                return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Color surface = Parent?.BackColor ?? Background;
            e.Graphics.Clear(surface);
            Color fill = !Enabled ? Background : emphasized ? Accent : Button;
            if (Enabled && hover)
                fill = emphasized ? Color.FromArgb(255, 168, 122) : Hover;
            if (Enabled && pressed)
                fill = emphasized ? Color.FromArgb(226, 124, 72) : Hover;
            float scale = DeviceDpi / 96f;
            using var outline = Rounded(new RectangleF(1, 1, Width - 3, Height - 3), 6 * scale);
            using var brush = new SolidBrush(fill);
            using var pen = new Pen((Focused && ShowFocusCues) || (Enabled && emphasized) ? AccentOutline : Line);
            e.Graphics.FillPath(brush, outline);
            e.Graphics.DrawPath(pen, outline);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -5, -5),
                    AccentInk, fill);
            Color ink = !Enabled ? Muted : emphasized ? AccentInk : DeskTheme.Text;
            var text = ClientRectangle;
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            if (symbol != ButtonSymbol.None && Width >= 90 * scale)
            {
                int labelWidth = TextRenderer.MeasureText(Text, Font, Size.Empty,
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
                int gap = (int)Math.Round(7 * scale);
                int icon = (int)Math.Round(13 * scale);
                int left = Math.Max(5, (Width - labelWidth - gap - icon) / 2);
                DrawSymbol(e.Graphics, new Rectangle(left, (Height - icon) / 2, icon, icon), ink, scale);
                text = Rectangle.FromLTRB(left + icon + gap, 0, Width - 5, Height);
                flags = (flags & ~TextFormatFlags.HorizontalCenter) | TextFormatFlags.NoPadding;
            }
            TextRenderer.DrawText(e.Graphics, Text, Font, text, ink, flags);
        }

        private void DrawSymbol(Graphics graphics, Rectangle frame, Color color, float scale)
        {
            using var paint = new SolidBrush(color);
            using var outline = new Pen(color, 1.3f * scale);
            float inset = 2 * scale;
            if (symbol == ButtonSymbol.Start)
            {
                graphics.FillPolygon(paint, [new PointF(frame.Left + inset, frame.Top + inset),
                    new PointF(frame.Right - inset, frame.Top + frame.Height / 2f),
                    new PointF(frame.Left + inset, frame.Bottom - inset)]);
            }
            else if (symbol == ButtonSymbol.Stop)
            {
                graphics.FillRectangle(paint, RectangleF.Inflate(frame, -inset, -inset));
            }
            else
            {
                float reach = 4 * scale;
                graphics.DrawLines(outline, [new PointF(frame.Left, frame.Top + reach), frame.Location,
                    new PointF(frame.Left + reach, frame.Top)]);
                graphics.DrawLines(outline, [new PointF(frame.Right - reach, frame.Top), new PointF(frame.Right, frame.Top),
                    new PointF(frame.Right, frame.Top + reach)]);
                graphics.DrawLines(outline, [new PointF(frame.Left, frame.Bottom - reach), new PointF(frame.Left, frame.Bottom),
                    new PointF(frame.Left + reach, frame.Bottom)]);
                graphics.DrawLines(outline, [new PointF(frame.Right - reach, frame.Bottom),
                    new PointF(frame.Right, frame.Bottom), new PointF(frame.Right, frame.Bottom - reach)]);
                graphics.DrawLine(outline, frame.Left + inset, frame.Top + frame.Height / 2f,
                    frame.Right - inset, frame.Top + frame.Height / 2f);
            }
        }
    }

    internal sealed class DeviceSelect : ComboBox
    {
        protected override CreateParams CreateParams
        {
            get
            {
                var styles = base.CreateParams;
                styles.Style &= ~0x00800000; // WS_BORDER
                styles.ExStyle &= ~0x00000200; // WS_EX_CLIENTEDGE
                return styles;
            }
        }

        protected override void WndProc(ref Message message)
        {
            const int paint = 0x000F;
            const int print = 0x0317;
            const int printClient = 0x0318;
            if ((message.Msg != paint && message.Msg != print && message.Msg != printClient) || Width < 25 || Height < 6)
            {
                base.WndProc(ref message);
                return;
            }

            using var graphics = message.Msg != paint && message.WParam != IntPtr.Zero
                ? Graphics.FromHdc(message.WParam) : Graphics.FromHwnd(Handle);
            float scale = DeviceDpi / 96f;
            int buttonSize = (int)(23 * scale);
            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            var arrow = new Rectangle(Width - buttonSize - 1, 1, buttonSize, Height - 2);
            using var fill = new SolidBrush(Card);
            graphics.FillRectangle(fill, ClientRectangle);
            using var border = new Pen(Focused && Enabled ? AccentOutline : Line);
            graphics.DrawRectangle(border, bounds);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float x = arrow.Left + arrow.Width / 2f;
            float y = arrow.Top + arrow.Height / 2f;
            using var ink = new Pen(Enabled ? DeskTheme.Text : Muted, 1.2f * scale)
            {
                StartCap = LineCap.Round, EndCap = LineCap.Round
            };
            graphics.DrawLines(ink, [new PointF(x - 3.5f * scale, y - 1.5f * scale),
                new PointF(x, y + 2 * scale), new PointF(x + 3.5f * scale, y - 1.5f * scale)]);
            Color color = SelectedItem is Adb.Device { State: "device" } ? DeskTheme.Text : Muted;
            var label = Rectangle.FromLTRB((int)(8 * scale), 0, arrow.Left - (int)(4 * scale), Height);
            TextRenderer.DrawText(graphics, SelectedItem?.ToString() ?? "选择手机", Font, label, color,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            if (message.Msg == paint)
                _ = ValidateRect(Handle, IntPtr.Zero);
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ValidateRect(IntPtr hwnd, IntPtr rect);
    }

    internal sealed class Toggle : CheckBox
    {
        public Toggle()
        {
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            Size native = base.GetPreferredSize(proposedSize);
            Size label = TextRenderer.MeasureText(Text, Font, Size.Empty,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            return new Size(Math.Max(native.Width, label.Width + (int)Math.Ceiling(37 * DeviceDpi / 96f)),
                Math.Max(native.Height, label.Height));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 18 || Height < 8)
                return;
            e.Graphics.Clear(Parent?.BackColor ?? Background);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = DeviceDpi / 96f;
            float height = 15 * scale;
            float width = 28 * scale;
            var track = new RectangleF(scale, (Height - height) / 2, width, height);
            using var path = Rounded(track, height / 2);
            using var fill = new SolidBrush(Checked ? Enabled ? Accent : Line : Card);
            using var border = new Pen(Checked && Enabled ? AccentOutline : Line);
            e.Graphics.FillPath(fill, path);
            e.Graphics.DrawPath(border, path);
            float thumb = 9 * scale;
            using var thumbBrush = new SolidBrush(Checked && Enabled ? AccentInk : Muted);
            e.Graphics.FillEllipse(thumbBrush, Checked ? track.Right - thumb - 3 * scale : track.Left + 3 * scale,
                track.Top + 3 * scale, thumb, thumb);
            var text = Rectangle.FromLTRB((int)(37 * scale), 0, Width, Height);
            TextRenderer.DrawText(e.Graphics, Text, Font, text, Enabled ? DeskTheme.Text : Muted,
                TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle, AccentOutline, Background);
        }
    }

    internal sealed class ConnectionBadge : Control
    {
        private Color tone = Muted;

        public ConnectionBadge()
        {
            TabStop = false;
            AccessibleRole = AccessibleRole.StaticText;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void UpdateState(string label, Color color)
        {
            if (Text == label && tone == color)
                return;
            tone = color;
            Text = label;
            AccessibleName = label;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 8 || Height < 8)
                return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.Clear(Parent?.BackColor ?? Background);
            float scale = DeviceDpi / 96f;
            using var marker = new SolidBrush(tone);
            Size text = TextRenderer.MeasureText(Text, Font, Size.Empty,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            int textLeft = Math.Max((int)(13 * scale), Width - text.Width - 2);
            e.Graphics.FillEllipse(marker, textLeft - 12 * scale, (Height - 6 * scale) / 2, 6 * scale, 6 * scale);
            var label = Rectangle.FromLTRB(textLeft, 0, Width, Height);
            TextRenderer.DrawText(e.Graphics, Text, Font, label, tone, TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
    }
}
