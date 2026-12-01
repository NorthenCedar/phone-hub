using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace NorthCedar.PhoneHub
{
    public static class GalleryTheme
    {
        // 纸面、墨色与杉绿沿用北杉札记，深色导航取自写作台。
        public static readonly Color Paper = Color.FromArgb(245, 243, 235);
        public static readonly Color Surface = Color.FromArgb(250, 250, 247);
        public static readonly Color Ink = Color.FromArgb(26, 26, 26);
        public static readonly Color Muted = Color.FromArgb(90, 90, 86);
        public static readonly Color Line = Color.FromArgb(216, 213, 206);
        public static readonly Color Divider = Color.FromArgb(234, 232, 225);
        public static readonly Color Mat = Color.FromArgb(239, 237, 231);
        public static readonly Color Accent = Color.FromArgb(38, 107, 59);
        public static readonly Color AccentHover = Color.FromArgb(27, 88, 48);
        public static readonly Color Wash = Color.FromArgb(237, 243, 236);
        public static readonly Color WashPressed = Color.FromArgb(221, 235, 222);
        public static readonly Color Rail = Color.FromArgb(20, 23, 23);
        public static readonly Color RailText = Color.FromArgb(235, 240, 235);
        public static readonly Color RailMuted = Color.FromArgb(179, 191, 181);
        public static readonly Color RailHover = Color.FromArgb(35, 44, 39);
        public static readonly Color RailSelected = Color.FromArgb(44, 64, 51);
        public static readonly Color RailAccent = Color.FromArgb(173, 226, 172);

        public static int Pixels(Control control, int logical) =>
            Math.Max(1, (int)Math.Round(logical * control.DeviceDpi / 96.0));

        public static void DrawLabel(Graphics graphics, string text, Font font, Rectangle bounds, Color color,
            StringAlignment alignment = StringAlignment.Near)
        {
            if (string.IsNullOrEmpty(text) || bounds.Width < 1 || bounds.Height < 1) return;
            // GDI text clears alpha on an extended DWM frame. GDI+ keeps the text opaque over the glass.
            TextRenderingHint previous = graphics.TextRenderingHint;
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var format = new StringFormat(StringFormat.GenericTypographic)
            {
                FormatFlags = StringFormatFlags.NoWrap,
                Alignment = alignment,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter
            };
            using var brush = new SolidBrush(color);
            graphics.DrawString(text, font, brush, bounds, format);
            graphics.TextRenderingHint = previous;
        }

        public static void Rounded(Graphics g, Rectangle box, int radius, Color fill, Color line)
        {
            if (box.Width < 2 || box.Height < 2) return;
            int diameter = Math.Min(radius * 2, Math.Min(box.Width, box.Height) - 1);
            using var path = new GraphicsPath();
            path.AddArc(box.X, box.Y, diameter, diameter, 180, 90);
            path.AddArc(box.Right - diameter, box.Y, diameter, diameter, 270, 90);
            path.AddArc(box.Right - diameter, box.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(box.X, box.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            SmoothingMode previous = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
            if (!line.IsEmpty)
                using (var pen = new Pen(line)) g.DrawPath(pen, path);
            g.SmoothingMode = previous;
        }

        public static void DrawIcon(Graphics g, string icon, Rectangle box, Color color)
        {
            if (string.IsNullOrEmpty(icon)) return;
            var state = g.Save();
            g.TranslateTransform(box.X, box.Y);
            g.ScaleTransform(box.Width / 24f, box.Height / 24f);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(color, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            switch (icon)
            {
                case "back":
                    g.DrawLines(pen, new[] { new Point(11, 6), new Point(5, 12), new Point(11, 18) });
                    g.DrawLine(pen, 5, 12, 20, 12);
                    break;
                case "refresh":
                    g.DrawArc(pen, 4, 4, 16, 16, -40, 295);
                    g.DrawLines(pen, new[] { new Point(15, 10), new Point(20, 10), new Point(20, 5) });
                    break;
                case "folder":
                    g.DrawLines(pen, new[] { new Point(3, 19), new Point(3, 6), new Point(9, 6), new Point(12, 9),
                        new Point(21, 9), new Point(21, 19), new Point(3, 19) });
                    break;
                case "file":
                    g.DrawLines(pen, new[] { new Point(6, 3), new Point(14, 3), new Point(19, 8), new Point(19, 21),
                        new Point(6, 21), new Point(6, 3) });
                    g.DrawLines(pen, new[] { new Point(14, 3), new Point(14, 8), new Point(19, 8) });
                    g.DrawLine(pen, 9, 13, 16, 13);
                    g.DrawLine(pen, 9, 17, 16, 17);
                    break;
                case "image":
                    g.DrawRectangle(pen, 3, 5, 18, 14);
                    g.DrawEllipse(pen, 14, 8, 3, 3);
                    g.DrawLines(pen, new[] { new Point(4, 16), new Point(9, 11), new Point(16, 18) });
                    break;
                case "copy":
                    g.DrawRectangle(pen, 9, 8, 11, 13);
                    g.DrawLines(pen, new[] { new Point(6, 16), new Point(4, 16), new Point(4, 3), new Point(15, 3), new Point(15, 5) });
                    break;
                case "open":
                    g.DrawLines(pen, new[] { new Point(15, 11), new Point(15, 20), new Point(4, 20), new Point(4, 9), new Point(12, 9) });
                    g.DrawLine(pen, 11, 13, 20, 4);
                    g.DrawLines(pen, new[] { new Point(14, 4), new Point(20, 4), new Point(20, 10) });
                    break;
                case "save":
                    g.DrawLines(pen, new[] { new Point(5, 16), new Point(5, 20), new Point(19, 20), new Point(19, 16) });
                    g.DrawLine(pen, 12, 3, 12, 15);
                    g.DrawLines(pen, new[] { new Point(8, 11), new Point(12, 15), new Point(16, 11) });
                    break;
            }
            g.Restore(state);
        }
    }

    public sealed class GalleryButton : Button
    {
        private bool hot, pressed, current;

        public string Glyph { get; set; }
        public bool Primary { get; set; }
        public bool Navigation { get; set; }
        public GalleryMaterial Material { get; set; } = GalleryMaterial.Surface;
        public bool Current
        {
            get => current;
            set { if (value != current) { current = value; Invalidate(); } }
        }

        public GalleryButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed = e.Button == MouseButtons.Left; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { pressed = false; Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (SystemInformation.HighContrast)
            {
                base.OnPaint(e);
                return;
            }
            GalleryGlass.Paint(this, e.Graphics, ClientRectangle, Navigation ? GalleryMaterial.Rail : Material);
            bool acrylic = GalleryGlass.Enabled(this);
            Color fill = Navigation
                ? Current ? acrylic ? Color.FromArgb(56, 213, 241, 220) : GalleryTheme.RailSelected
                    : hot && Enabled ? acrylic ? Color.FromArgb(28, 236, 244, 236) : GalleryTheme.RailHover : Color.Empty
                : !Enabled ? GalleryTheme.Mat
                : Primary ? hot || pressed ? GalleryTheme.AccentHover : GalleryTheme.Accent
                : pressed ? GalleryTheme.WashPressed : hot ? GalleryTheme.Wash : GalleryTheme.Surface;
            Color ink = Navigation
                ? !Enabled ? GalleryTheme.RailMuted : Current ? GalleryTheme.RailAccent : GalleryTheme.RailText
                : !Enabled ? GalleryTheme.Muted : Primary ? Color.White : GalleryTheme.Ink;
            Color line = Navigation || Primary ? Color.Empty : GalleryTheme.Line;
            if (Focused && ShowFocusCues) line = Navigation ? GalleryTheme.RailAccent : Primary ? Color.White : GalleryTheme.Accent;
            Rectangle bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            if (!fill.IsEmpty || !line.IsEmpty)
                GalleryTheme.Rounded(e.Graphics, bounds, GalleryTheme.Pixels(this, 8), fill, line);

            int pad = GalleryTheme.Pixels(this, 10);
            int size = GalleryTheme.Pixels(this, 17);
            int gap = GalleryTheme.Pixels(this, 7);
            int iconWidth = string.IsNullOrEmpty(Glyph) ? 0 : size + gap;
            const TextFormatFlags measure = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            int labelWidth = TextRenderer.MeasureText(e.Graphics, Text, Font, new Size(int.MaxValue, Height), measure).Width;
            if (!Navigation && iconWidth + labelWidth + pad * 2 > Width)
            {
                pad = GalleryTheme.Pixels(this, 6);
                size = GalleryTheme.Pixels(this, 15);
                iconWidth = iconWidth == 0 ? 0 : size + GalleryTheme.Pixels(this, 5);
            }
            int left = Navigation ? pad : Math.Max(pad, (Width - iconWidth - labelWidth) / 2);
            GalleryTheme.DrawIcon(e.Graphics, Glyph, new Rectangle(left, (Height - size) / 2, size, size), ink);
            left += iconWidth;
            if (Width > left)
                GalleryTheme.DrawLabel(e.Graphics, Text, Font, new Rectangle(left, 0, Width - left - pad / 2, Height), ink);
        }
    }
}
