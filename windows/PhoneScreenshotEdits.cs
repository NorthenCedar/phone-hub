using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;

internal static class ScreenshotRendering
{
    public static Bitmap CreateBrightSurface(Bitmap source)
    {
        var surface = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppPArgb);
        try
        {
            using var graphics = Graphics.FromImage(surface);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.DrawImageUnscaled(source, 0, 0);
            return surface;
        }
        catch
        {
            surface.Dispose();
            throw;
        }
    }

    public static Bitmap CreateDimmedSurface(Bitmap bright)
    {
        var surface = new Bitmap(bright.Width, bright.Height, PixelFormat.Format32bppPArgb);
        try
        {
            using var graphics = Graphics.FromImage(surface);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.DrawImageUnscaled(bright, 0, 0);
            graphics.CompositingMode = CompositingMode.SourceOver;
            using var shade = new SolidBrush(Color.FromArgb(118, 12, 20, 16));
            graphics.FillRectangle(shade, 0, 0, surface.Width, surface.Height);
            return surface;
        }
        catch
        {
            surface.Dispose();
            throw;
        }
    }

    public static GraphicsPath RoundedBox(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        int diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        if (diameter <= 1)
        {
            path.AddRectangle(bounds);
            return path;
        }
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void DrawShadow(Graphics graphics, Rectangle bounds, int radius, int padding)
    {
        bounds.Offset(0, padding / 3);
        for (int spread = padding * 2 / 3; spread > 0; spread -= Math.Max(1, padding / 7))
        {
            using var path = RoundedBox(Rectangle.Inflate(bounds, spread, spread), radius + spread);
            using var brush = new SolidBrush(Color.FromArgb(12, 8, 16, 12));
            graphics.FillPath(brush, path);
        }
    }

    public static Bitmap Render(Bitmap screen, Rectangle selection, List<ScreenshotMark> marks, int radius, int padding)
    {
        var content = screen.Clone(selection, PixelFormat.Format24bppRgb);
        try
        {
            using (var graphics = Graphics.FromImage(content))
            {
                graphics.TranslateTransform(-selection.X, -selection.Y);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                foreach (var mark in marks)
                    mark.Draw(graphics);
            }
            if (radius == 0 && padding == 0)
            {
                var result = content;
                content = null;
                return result;
            }

            var styled = new Bitmap(selection.Width + padding * 2, selection.Height + padding * 2, PixelFormat.Format32bppArgb);
            try
            {
                using var graphics = Graphics.FromImage(styled);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var bounds = new Rectangle(padding, padding, selection.Width, selection.Height);
                if (padding > 0)
                    DrawShadow(graphics, bounds, radius, padding);
                using var texture = new TextureBrush(content, WrapMode.Clamp);
                texture.TranslateTransform(bounds.X, bounds.Y);
                using var shape = RoundedBox(bounds, radius);
                graphics.FillPath(texture, shape);
                return styled;
            }
            catch
            {
                styled.Dispose();
                throw;
            }
        }
        finally { content?.Dispose(); }
    }
}

internal abstract class ScreenshotMark
{
    public abstract void Draw(Graphics graphics);
}

internal sealed class ScreenshotInk : ScreenshotMark
{
    private readonly List<Point> points = new();
    private readonly Color color;
    private readonly float width;

    public ScreenshotInk(Color color, float width)
    {
        this.color = color;
        this.width = width;
    }

    public void Add(Point point) => points.Add(point);

    public override void Draw(Graphics graphics)
    {
        if (points.Count == 1)
        {
            using var dot = new SolidBrush(color);
            graphics.FillEllipse(dot, points[0].X - width / 2, points[0].Y - width / 2, width, width);
            return;
        }
        using var pen = new Pen(color, width)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        graphics.DrawLines(pen, points.ToArray());
    }
}

internal sealed class ScreenshotMosaic : ScreenshotMark
{
    private readonly Bitmap screen;
    private readonly Rectangle area;
    private readonly int block;
    private readonly Dictionary<Point, Color> cells = new();

    public ScreenshotMosaic(Bitmap screen, Rectangle area, int block)
    {
        this.screen = screen;
        this.area = area;
        this.block = block;
    }

    public void Add(Point from, Point to)
    {
        int steps = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(to.X - from.X), Math.Abs(to.Y - from.Y)) / (block * 0.45)));
        for (int i = 0; i <= steps; i++)
        {
            int x = (int)(from.X + (to.X - from.X) * (i / (double)steps));
            int y = (int)(from.Y + (to.Y - from.Y) * (i / (double)steps));
            var cell = new Point(area.X + (x - area.X) / block * block, area.Y + (y - area.Y) / block * block);
            if (cells.ContainsKey(cell))
                continue;
            Rectangle rect = Bounds(cell);
            int red = 0, green = 0, blue = 0;
            for (int row = 0; row < 4; row++)
            {
                for (int column = 0; column < 4; column++)
                {
                    Color sample = screen.GetPixel(rect.X + rect.Width * column / 4, rect.Y + rect.Height * row / 4);
                    red += sample.R;
                    green += sample.G;
                    blue += sample.B;
                }
            }
            cells.Add(cell, Color.FromArgb(red / 16, green / 16, blue / 16));
        }
    }

    private Rectangle Bounds(Point cell) => Rectangle.Intersect(area, new Rectangle(cell.X, cell.Y, block, block));

    public override void Draw(Graphics graphics)
    {
        RectangleF clip = graphics.VisibleClipBounds;
        using var brush = new SolidBrush(Color.Black);
        foreach (var cell in cells)
        {
            Rectangle rect = Bounds(cell.Key);
            if (rect.IntersectsWith(Rectangle.Ceiling(clip)))
            {
                brush.Color = cell.Value;
                graphics.FillRectangle(brush, rect);
            }
        }
    }
}

internal sealed class ScreenshotText : ScreenshotMark
{
    public Rectangle Bounds { get; }
    public string Text { get; }
    public Color Color { get; }
    public int FontSize { get; }

    public ScreenshotText(Rectangle bounds, string text, Color color, int fontSize)
    {
        Bounds = bounds;
        Text = text;
        Color = color;
        FontSize = fontSize;
    }

    public static Font CreateFont(int size) => new("Microsoft YaHei UI", size, FontStyle.Bold, GraphicsUnit.Pixel);

    public bool Contains(Point point)
    {
        using var font = CreateFont(FontSize);
        Size text = TextRenderer.MeasureText(Text, font, Bounds.Size,
            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        return Rectangle.Intersect(Bounds, new Rectangle(Bounds.Location, text)).Contains(point);
    }

    public override void Draw(Graphics graphics)
    {
        using var font = CreateFont(FontSize);
        using var brush = new SolidBrush(Color);
        graphics.DrawString(Text, font, brush, Bounds, StringFormat.GenericTypographic);
    }
}
