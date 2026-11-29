using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SbusMonitor
{
    internal static class Theme
    {
        public static bool Light { get; set; }

        private static Color Pair(int light, int dark)
        {
            return Color.FromArgb(unchecked((int)0xFF000000) | (Light ? light : dark));
        }

        public static Color Background { get { return Pair(0xEEF2F6, 0x0F141C); } }
        public static Color Surface { get { return Pair(0xFFFFFF, 0x18202C); } }
        public static Color Field { get { return Pair(0xE9EFF5, 0x212D3D); } }
        public static Color Border { get { return Pair(0xB8C5D3, 0x313F52); } }
        public static Color Text { get { return Pair(0x172634, 0xEBF2FB); } }
        public static Color Muted { get { return Pair(0x4C6074, 0xA8BACF); } }
        public static Color Accent { get { return Pair(0x006F60, 0x6CE2C8); } }
        public static Color AccentInk { get { return Pair(0xFFFFFF, 0x0C2522); } }
        public static Color AccentHover { get { return Pair(0x005F52, 0x95F0DC); } }
        public static Color AccentPressed { get { return Pair(0x004D43, 0x50C4AB); } }
        public static Color Selected { get { return Pair(0xD5F0EA, 0x1F4342); } }
        public static Color Warning { get { return Pair(0x875000, 0xFFBE70); } }
        public static Color Error { get { return Pair(0xAA2632, 0xFF9C9B); } }
        public static Color PoseX { get { return Pair(0xAD3536, 0xFA8072); } }
        public static Color PoseZ { get { return Pair(0x006A96, 0x00BFFF); } }
        public static Color PoseY { get { return Pair(0x836100, 0xFFD700); } }


        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        public static void ApplyTitleBar(IntPtr handle)
        {
            int dark = Light ? 0 : 1;
            if (DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int)) != 0)
                DwmSetWindowAttribute(handle, 19, ref dark, sizeof(int));
        }
    }

    internal sealed class Card : Panel
    {
        public Card()
        {
            BackColor = Theme.Surface;
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var border = new Pen(Theme.Border))
                e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        }
    }

    internal sealed class AccentDot : Control
    {
        public AccentDot()
        {
            ForeColor = Theme.Muted;
            DoubleBuffered = true;
            TabStop = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(ForeColor))
                e.Graphics.FillEllipse(brush, 0, 0, Width - 1, Height - 1);
        }
    }

    internal sealed class ThemeSwitch : CheckBox
    {
        public ThemeSwitch()
        {
            AutoSize = false;
            Cursor = Cursors.Hand;
            DoubleBuffered = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            // The checkbox uses a shared paint buffer. Cover it before drawing the switch.
            using (var background = new SolidBrush(BackColor))
                g.FillRectangle(background, ClientRectangle);

            g.SmoothingMode = SmoothingMode.AntiAlias;
            int top = (Height - 18) / 2;
            using (var track = new GraphicsPath())
            using (var surface = new SolidBrush(Checked ? Theme.Accent : Theme.Field))
            using (var border = new Pen(Checked ? Theme.Accent : Theme.Muted))
            using (var knob = new SolidBrush(Checked ? Theme.AccentInk : Theme.Muted))
            {
                track.AddArc(1, top, 18, 18, 90, 180);
                track.AddArc(16, top, 18, 18, 270, 180);
                track.CloseFigure();
                g.FillPath(surface, track);
                g.DrawPath(border, track);
                g.FillEllipse(knob, Checked ? 20 : 5, top + 4, 10, 10);
            }

            var caption = new Rectangle(40, 0, Width - 40, Height);
            TextRenderer.DrawText(g, Text, Font, caption, Theme.Text,
                TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, new Rectangle(0, 1, Width - 1, Height - 2), Theme.Accent, BackColor);
        }
    }


    internal sealed class ChannelMeter : Control
    {
        private int value;

        public int Value
        {
            get { return value; }
            set
            {
                if (this.value == value)
                    return;
                this.value = value;
                Invalidate();
            }
        }

        public ChannelMeter()
        {
            DoubleBuffered = true;
            TabStop = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var track = new SolidBrush(Theme.Field))
            using (var fill = new SolidBrush(Theme.Accent))
            using (var mark = new Pen(Theme.Muted))
            {
                e.Graphics.FillRectangle(track, 0, 0, Width, Height);
                e.Graphics.FillRectangle(fill, 0, 0, (int)(Width * (value / 2047.0)), Height);
                int middle = (int)(Width * (992.0 / 2047));
                e.Graphics.DrawLine(mark, middle, 0, middle, Height - 1);
            }
        }
    }

    internal sealed class ThemedComboBox : ComboBox
    {
        public ThemedComboBox()
        {
            DropDownStyle = ComboBoxStyle.DropDownList;
            DrawMode = DrawMode.OwnerDrawFixed;
            FlatStyle = FlatStyle.Flat;
            BackColor = Theme.Field;
            ForeColor = Theme.Text;
            IntegralHeight = true;
            MaxDropDownItems = 10;
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            ItemHeight = Font.Height + 9;
        }

        // Let WinForms manage the list and keyboard, and paint the border and arrow in our palette.
        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr window);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr window, IntPtr dc);

        private const int PaintMessage = 0x000F;
        private const int PrintMessage = 0x0317;
        private const int PrintClientMessage = 0x0318;

        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            bool painting = message.Msg == PaintMessage;
            if (!painting && message.Msg != PrintMessage && message.Msg != PrintClientMessage)
                return;
            if (Width <= 2 || Height <= 2 || !IsHandleCreated)
                return;

            IntPtr dc = painting ? GetDC(Handle) : message.WParam;
            if (dc == IntPtr.Zero)
                return;
            try
            {
                using (var graphics = Graphics.FromHdc(dc))
                    DrawChrome(graphics);
            }
            finally
            {
                if (painting)
                    ReleaseDC(Handle, dc);
            }
        }

        private void DrawChrome(Graphics graphics)
        {
            int buttonWidth = SystemInformation.VerticalScrollBarWidth + 4;
            int buttonLeft = Width - buttonWidth;
            var borderColor = Focused || DroppedDown ? Theme.Accent : Theme.Border;
            using (var surface = new SolidBrush(Theme.Field))
            using (var border = new Pen(borderColor))
            using (var inset = new Pen(Theme.Field))
            using (var arrow = new Pen(Enabled ? Theme.Text : Theme.Muted, 1.4f))
            {
                graphics.FillRectangle(surface, buttonLeft, 1, buttonWidth - 1, Height - 2);
                graphics.DrawRectangle(inset, 1, 1, Width - 3, Height - 3);
                graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
                graphics.DrawLine(border, buttonLeft, 5, buttonLeft, Height - 6);
                int x = buttonLeft + buttonWidth / 2;
                int y = Height / 2;
                graphics.DrawLines(arrow, new[] { new Point(x - 4, y - 2), new Point(x, y + 2), new Point(x + 4, y - 2) });
            }
        }


        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            bool inField = (e.State & DrawItemState.ComboBoxEdit) != 0;
            bool selected = !inField && (e.State & DrawItemState.Selected) != 0;
            using (var background = new SolidBrush(selected ? Theme.Selected : Theme.Field))
                e.Graphics.FillRectangle(background, e.Bounds);

            if (e.Index >= 0 && e.Index < Items.Count)
            {
                var area = Rectangle.Inflate(e.Bounds, -5, 0);
                TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, area, Enabled ? Theme.Text : Theme.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            e.DrawFocusRectangle();
        }
    }

    internal sealed class ThemedNumber : NumericUpDown
    {
        public ThemedNumber()
        {
            BackColor = Theme.Field;
            ForeColor = Theme.Text;
            BorderStyle = BorderStyle.FixedSingle;
            TextAlign = HorizontalAlignment.Center;
            Controls[0].Paint += PaintArrows;
        }

        private void PaintArrows(object sender, PaintEventArgs e)
        {
            var arrows = (Control)sender;
            Rectangle bounds = arrows.ClientRectangle;
            int middle = bounds.Height / 2;
            int x = bounds.Width / 2;
            e.Graphics.Clear(Theme.Field);
            using (var border = new Pen(Theme.Border))
            using (var arrow = new Pen(Enabled ? Theme.Text : Theme.Muted, 1.4f))
            {
                e.Graphics.DrawLine(border, 0, 0, 0, bounds.Height);
                e.Graphics.DrawLine(border, 0, middle, bounds.Width, middle);
                int top = middle / 2, bottom = middle + (bounds.Height - middle) / 2;
                e.Graphics.DrawLines(arrow, new[] { new Point(x - 3, top + 1), new Point(x, top - 2), new Point(x + 3, top + 1) });
                e.Graphics.DrawLines(arrow, new[] { new Point(x - 3, bottom - 1), new Point(x, bottom + 2), new Point(x + 3, bottom - 1) });
            }
        }
    }
}




