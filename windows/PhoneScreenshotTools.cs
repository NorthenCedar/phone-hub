using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class ScreenshotToolButton : Button
{
    private bool hover;
    public bool Active { get; set; }
    public Color Swatch { get; set; }
    public static readonly Color Surface = Color.FromArgb(25, 39, 34);
    private readonly string glyph;

    public ScreenshotToolButton(string glyph, string label)
    {
        this.glyph = glyph;
        AccessibleName = label;
        BackColor = Surface;
        ForeColor = Color.FromArgb(224, 237, 229);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var graphics = e.Graphics;
        graphics.Clear(Surface);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        if (Active || hover || Focused || glyph == "done")
        {
            var fill = glyph == "done" ? Color.FromArgb(62, 127, 86)
                : Active ? Color.FromArgb(55, 93, 74) : Color.FromArgb(44, 63, 55);
            if (hover && glyph == "done")
                fill = Color.FromArgb(77, 145, 99);
            using var path = ScreenshotRendering.RoundedBox(Rectangle.Inflate(ClientRectangle, -2, -2), Math.Max(4, Height / 5));
            using var brush = new SolidBrush(fill);
            graphics.FillPath(brush, path);
        }

        var tint = !Enabled ? Color.FromArgb(132, 152, 142)
            : glyph == "cancel" ? Color.FromArgb(255, 172, 164) : ForeColor;
        if (glyph == "size")
        {
            TextRenderer.DrawText(graphics, Text, Font, ClientRectangle, tint,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            return;
        }
        float scale = Math.Min(Width, Height) * 0.62f / 24f;
        graphics.TranslateTransform((Width - 24 * scale) / 2, (Height - 24 * scale) / 2);
        graphics.ScaleTransform(scale, scale);
        using var line = new Pen(tint, 1.65f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        void Trace(params PointF[] points) => graphics.DrawLines(line, points);

        switch (glyph)
        {
            case "pen":
                Trace(new(4, 19), new(5, 14), new(15, 4), new(19, 8), new(9, 18), new(4, 19));
                graphics.DrawLine(line, 12, 7, 16, 11);
                break;
            case "text":
                Trace(new(4, 19), new(11.5f, 4), new(19, 19));
                graphics.DrawLine(line, 7, 13, 16, 13);
                break;
            case "mosaic":
                using (var brush = new SolidBrush(tint))
                {
                    graphics.DrawRectangle(line, 4, 4, 16, 16);
                    graphics.FillRectangle(brush, 4, 4, 8, 8);
                    graphics.FillRectangle(brush, 12, 12, 8, 8);
                }
                break;
            case "crop":
                Trace(new(7, 3), new(7, 17), new(21, 17));
                Trace(new(3, 7), new(17, 7), new(17, 21));
                break;
            case "undo":
                Trace(new(8, 4), new(4, 8), new(8, 12));
                graphics.DrawLine(line, 4, 8, 14, 8);
                graphics.DrawArc(line, 8, 8, 12, 11, -90, 180);
                break;
            case "save":
                graphics.DrawLine(line, 12, 3, 12, 14);
                Trace(new(7, 10), new(12, 15), new(17, 10));
                Trace(new(4, 15), new(4, 20), new(20, 20), new(20, 15));
                break;
            case "cancel":
                graphics.DrawLine(line, 6, 6, 18, 18);
                graphics.DrawLine(line, 6, 18, 18, 6);
                break;
            case "done":
                Trace(new(4, 12), new(9, 17), new(20, 6));
                break;
            case "color":
                using (var brush = new SolidBrush(Swatch))
                    graphics.FillEllipse(brush, 5, 5, 14, 14);
                graphics.DrawEllipse(line, 5, 5, 14, 14);
                break;
        }
    }
}

internal sealed class ScreenshotTextBox : System.Windows.Forms.Integration.ElementHost
{
    private readonly System.Windows.Controls.TextBox input;
    private int fontPixels;

    public event Action CommitRequested;
    public event Action CancelRequested;
    public event Action SaveRequested;

    public ScreenshotTextBox(Bitmap backdrop)
    {
        IntPtr bitmap = backdrop.GetHbitmap();
        System.Windows.Media.Imaging.BitmapSource source;
        try
        {
            source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero,
                System.Windows.Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
        }
        finally { DeleteObject(bitmap); }

        var background = new System.Windows.Media.ImageBrush(source);
        background.Freeze();
        var view = new System.Windows.Controls.Grid
        {
            Background = background, SnapsToDevicePixels = true, UseLayoutRounding = true
        };
        input = new System.Windows.Controls.TextBox
        {
            Background = System.Windows.Media.Brushes.Transparent,
            FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI"),
            FontWeight = System.Windows.FontWeights.Bold, Padding = new System.Windows.Thickness(0),
            BorderThickness = new System.Windows.Thickness(0), AcceptsReturn = true, MaxLength = 2048,
            TextWrapping = System.Windows.TextWrapping.Wrap,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Hidden
        };
        System.Windows.Automation.AutomationProperties.SetName(input, "截图标注文字");
        input.PreviewKeyDown += OnEditorKey;
        view.Children.Add(input);
        Child = view;
    }

    public string Value { get => input.Text; set => input.Text = value; }

    public Color TextColor
    {
        get
        {
            var color = ((System.Windows.Media.SolidColorBrush)input.Foreground).Color;
            return Color.FromArgb(color.A, color.R, color.G, color.B);
        }
        set => input.Foreground = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromArgb(value.A, value.R, value.G, value.B));
    }

    public int FontPixels
    {
        get => fontPixels;
        set
        {
            fontPixels = value;
            input.FontSize = fontPixels * 96.0 / DeviceDpi;
        }
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        FontPixels = fontPixels;
    }

    public void FocusText()
    {
        Focus();
        input.Focus();
        input.CaretIndex = input.Text.Length;
    }

    private void OnEditorKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var key = e.Key;
        var modifiers = System.Windows.Input.Keyboard.Modifiers;
        if (key == System.Windows.Input.Key.Escape)
        {
            e.Handled = true;
            CancelRequested?.Invoke();
        }
        else if (key == System.Windows.Input.Key.Enter && modifiers == System.Windows.Input.ModifierKeys.None)
        {
            e.Handled = true;
            CommitRequested?.Invoke();
        }
        else if (key == System.Windows.Input.Key.S && modifiers == System.Windows.Input.ModifierKeys.Control)
        {
            e.Handled = true;
            SaveRequested?.Invoke();
        }
    }

    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
}
