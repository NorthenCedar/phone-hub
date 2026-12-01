using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class CaptureOverlay : Form
{
    private enum Tool { Select, Pen, Text, Mosaic, Crop }

    private static readonly long MinFrameTicks = Math.Max(1, Stopwatch.Frequency / 120);
    private readonly Bitmap image;
    private readonly Bitmap brightImage;
    private readonly Bitmap dimmedImage;
    private readonly List<Rectangle> windows;
    private readonly List<ScreenshotMark> marks = new();
    private readonly Stack<(Rectangle Bounds, ScreenshotMark[] Marks)> undo = new();
    private readonly Dictionary<Tool, ScreenshotToolButton> toolButtons = new();
    private readonly Panel controlsBar = new() { BackColor = ScreenshotToolButton.Surface };
    private readonly Panel cornersBar = new() { BackColor = ScreenshotToolButton.Surface };
    private readonly ToolTip tips = new();
    private readonly Label dimensions = new() { TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label radiusLabel = new() { TextAlign = ContentAlignment.MiddleLeft };
    private readonly TrackBar radius = new() { Minimum = 0, Maximum = 96, TickStyle = TickStyle.None, AutoSize = false, AccessibleName = "圆角半径" };
    private readonly CheckBox shadow = new() { Text = "阴影", FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand };
    private readonly ScreenshotToolButton colorButton;
    private readonly ScreenshotToolButton sizeButton;
    private readonly NumericUpDown fontSizeInput = new()
    {
        Minimum = 8, Maximum = 200, Value = 24, TextAlign = HorizontalAlignment.Center,
        AccessibleName = "文字字号（像素）", BackColor = ScreenshotToolButton.Surface,
        ForeColor = Color.FromArgb(229, 240, 233), BorderStyle = BorderStyle.FixedSingle
    };
    private readonly ScreenshotToolButton undoButton;
    private readonly ScreenshotToolButton saveButton;
    private readonly ScreenshotToolButton cancelButton;
    private readonly ScreenshotToolButton doneButton;
    private Color inkColor = Color.FromArgb(231, 80, 61);
    private int penSize = 1, mosaicSize = 1;
    private Rectangle selection;
    private Rectangle draftArea;
    private Rectangle barMonitor;
    private Point start, last;
    private Tool tool;
    private Tool? gesture;
    private bool dragged, selected;
    private ScreenshotInk ink;
    private ScreenshotMosaic mosaic;
    private ScreenshotTextBox editor;
    private ScreenshotText editingMark;
    private volatile bool saving;
    private volatile bool choosingColor;
    private long lastPaintTimestamp;

    public bool HasModalDialog => saving || choosingColor;

    public void HandleEscape()
    {
        if (IsDisposed || HasModalDialog)
            return;
        if (editor != null)
            EndText(save: false);
        else
            Close();
    }

    public CaptureOverlay(Bitmap image, Rectangle desktop, List<Rectangle> windows)
    {
        this.image = image;
        brightImage = ScreenshotRendering.CreateBrightSurface(image);
        try
        {
            dimmedImage = ScreenshotRendering.CreateDimmedSurface(brightImage);
        }
        catch
        {
            brightImage.Dispose();
            throw;
        }
        this.windows = windows;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = desktop;
        TopMost = true;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        KeyPreview = true;
        Cursor = Cursors.Cross;
        Text = "手机互通截图";

        controlsBar.Visible = cornersBar.Visible = false;
        controlsBar.Cursor = cornersBar.Cursor = Cursors.Default;
        cornersBar.ForeColor = Color.FromArgb(229, 240, 233);
        dimensions.ForeColor = Color.FromArgb(181, 205, 192);
        cornersBar.Controls.AddRange(new Control[] { dimensions, radiusLabel, radius, shadow });
        tips.SetToolTip(radius, "圆角半径（像素）");
        tips.SetToolTip(shadow, "给导出的截图加阴影");
        radius.ValueChanged += (_, _) => UpdateCorners();
        shadow.CheckedChanged += (_, _) => Invalidate();

        AddTool(Tool.Pen, "pen", "涂鸦笔");
        AddTool(Tool.Text, "text", "编辑文字");
        tips.SetToolTip(toolButtons[Tool.Text], "拖出文字区域，单击已有文字可修改");
        AddTool(Tool.Mosaic, "mosaic", "马赛克");
        AddTool(Tool.Crop, "crop", "从选区裁小图");
        colorButton = AddButton("color", "标注颜色", ChooseColor);
        sizeButton = AddButton("size", "切换标注大小", CycleSize);
        controlsBar.Controls.Add(fontSizeInput);
        tips.SetToolTip(fontSizeInput, "文字字号（像素）");
        fontSizeInput.ValueChanged += (_, _) => UpdateEditorFont();
        undoButton = AddButton("undo", "撤销 (Ctrl+Z)", Undo);
        saveButton = AddButton("save", "保存到文件 (Ctrl+S)", Save);
        cancelButton = AddButton("cancel", "取消 (Esc)", Close);
        doneButton = AddButton("done", "复制并完成 (Enter)", Confirm);
        Controls.AddRange(new Control[] { cornersBar, controlsBar });
    }

    private void AddTool(Tool mode, string icon, string label)
    {
        toolButtons.Add(mode, AddButton(icon, label, () => SelectTool(tool == mode ? Tool.Select : mode)));
    }

    private ScreenshotToolButton AddButton(string icon, string label, Action action)
    {
        var button = new ScreenshotToolButton(icon, label);
        button.Click += (_, _) => action();
        tips.SetToolTip(button, label);
        controlsBar.Controls.Add(button);
        return button;
    }

    private int Pixels(int logical) => Math.Max(1, (logical * DeviceDpi + 48) / 96);
    private int Radius => Math.Min(radius.Value, Math.Min(selection.Width, selection.Height) / 2);
    private int ShadowPadding => shadow.Checked ? Pixels(22) : 0;

    private void UpdateCorners()
    {
        radiusLabel.Text = $"圆角 {Radius}";
        ClipEditor();
        Invalidate();
    }

    private void ClipEditor()
    {
        if (editor == null)
            return;
        var previous = editor.Region;
        if (Radius == 0)
        {
            editor.Region = null;
        }
        else
        {
            var clip = selection;
            clip.Offset(-editor.Left, -editor.Top);
            using var shape = ScreenshotRendering.RoundedBox(clip, Radius);
            editor.Region = new Region(shape);
        }
        previous?.Dispose();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        SetSelection(FindWindow(PointToClient(Cursor.Position)));
        SetForegroundWindow(Handle);
        Activate();
        Focus();
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }

    private void DrawOutsideSelection(Graphics graphics, Rectangle dirty, Rectangle content)
    {
        if (content.IsEmpty)
        {
            graphics.DrawImage(dimmedImage, dirty, dirty, GraphicsUnit.Pixel);
            return;
        }
        if (content.Top > dirty.Top)
        {
            var top = Rectangle.FromLTRB(dirty.Left, dirty.Top, dirty.Right, content.Top);
            graphics.DrawImage(dimmedImage, top, top, GraphicsUnit.Pixel);
        }
        if (content.Bottom < dirty.Bottom)
        {
            var bottom = Rectangle.FromLTRB(dirty.Left, content.Bottom, dirty.Right, dirty.Bottom);
            graphics.DrawImage(dimmedImage, bottom, bottom, GraphicsUnit.Pixel);
        }
        if (content.Left > dirty.Left)
        {
            var left = Rectangle.FromLTRB(dirty.Left, content.Top, content.Left, content.Bottom);
            graphics.DrawImage(dimmedImage, left, left, GraphicsUnit.Pixel);
        }
        if (content.Right < dirty.Right)
        {
            var right = Rectangle.FromLTRB(content.Right, content.Top, dirty.Right, content.Bottom);
            graphics.DrawImage(dimmedImage, right, right, GraphicsUnit.Pixel);
        }
    }

    private void DrawMarks(Graphics graphics)
    {
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        foreach (var mark in marks)
            if (mark != editingMark)
                mark.Draw(graphics);
        ink?.Draw(graphics);
        mosaic?.Draw(graphics);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var graphics = e.Graphics;
        Rectangle dirty = Rectangle.Intersect(ClientRectangle, e.ClipRectangle);
        if (dirty.Width <= 0 || dirty.Height <= 0)
            return;

        graphics.CompositingMode = CompositingMode.SourceCopy;
        graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
        graphics.PixelOffsetMode = PixelOffsetMode.None;
        graphics.SmoothingMode = SmoothingMode.None;

        if (selection.IsEmpty)
        {
            graphics.DrawImage(dimmedImage, dirty, dirty, GraphicsUnit.Pixel);
            graphics.CompositingMode = CompositingMode.SourceOver;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            if (gesture == null)
                DrawHint(graphics);
            lastPaintTimestamp = Stopwatch.GetTimestamp();
            return;
        }

        int previewRadius = selected ? Radius : 0;
        bool hasShadow = selected && ShadowPadding > 0;
        Rectangle content = Rectangle.Intersect(selection, dirty);

        if (previewRadius == 0 && !hasShadow)
        {
            DrawOutsideSelection(graphics, dirty, content);
            if (content.Width > 0 && content.Height > 0)
            {
                graphics.DrawImage(brightImage, content, content, GraphicsUnit.Pixel);
                if (marks.Count > 0 || ink != null || mosaic != null)
                {
                    var markClip = graphics.Save();
                    graphics.CompositingMode = CompositingMode.SourceOver;
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    graphics.SetClip(content, CombineMode.Intersect);
                    DrawMarks(graphics);
                    graphics.Restore(markClip);
                }
            }

            graphics.CompositingMode = CompositingMode.SourceOver;
            using var edge = new Pen(Color.FromArgb(119, 218, 164), Pixels(2)) { Alignment = PenAlignment.Inset };
            graphics.DrawRectangle(edge, selection);
        }
        else
        {
            graphics.DrawImage(dimmedImage, dirty, dirty, GraphicsUnit.Pixel);
            graphics.CompositingMode = CompositingMode.SourceOver;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;

            using var outline = ScreenshotRendering.RoundedBox(selection, previewRadius);
            if (hasShadow)
            {
                var shadowClip = graphics.Save();
                graphics.SetClip(outline, CombineMode.Exclude);
                ScreenshotRendering.DrawShadow(graphics, selection, previewRadius, ShadowPadding);
                graphics.Restore(shadowClip);
            }

            if (content.Width > 0 && content.Height > 0)
            {
                var markClip = graphics.Save();
                graphics.SetClip(outline, CombineMode.Intersect);
                graphics.SetClip(content, CombineMode.Intersect);
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.DrawImage(brightImage, content, content, GraphicsUnit.Pixel);
                if (marks.Count > 0 || ink != null || mosaic != null)
                {
                    graphics.CompositingMode = CompositingMode.SourceOver;
                    DrawMarks(graphics);
                }
                graphics.Restore(markClip);
            }

            using var edge = new Pen(Color.FromArgb(119, 218, 164), Pixels(2));
            graphics.DrawPath(edge, outline);
        }

        if (!draftArea.IsEmpty)
        {
            using var cropFill = new SolidBrush(Color.FromArgb(37, 119, 218, 164));
            using var cropEdge = new Pen(Color.White, Pixels(1)) { DashStyle = DashStyle.Dash };
            graphics.FillRectangle(cropFill, draftArea);
            graphics.DrawRectangle(cropEdge, draftArea);
        }
        if (editor != null)
        {
            using var textEdge = new Pen(Color.FromArgb(56, 161, 112), Pixels(1)) { DashStyle = DashStyle.Dot };
            graphics.DrawRectangle(textEdge, Rectangle.Inflate(editor.Bounds, 1, 1));
        }
        lastPaintTimestamp = Stopwatch.GetTimestamp();
    }

    private void DrawHint(Graphics graphics)
    {
        var monitor = Screen.FromPoint(Cursor.Position).Bounds;
        var corner = PointToClient(monitor.Location);
        var hint = new Rectangle(corner.X + Pixels(16), corner.Y + Pixels(16), Pixels(284), Pixels(34));
        using var panel = new SolidBrush(ScreenshotToolButton.Surface);
        using var box = ScreenshotRendering.RoundedBox(hint, Pixels(8));
        graphics.FillPath(panel, box);
        TextRenderer.DrawText(graphics, "点击选窗口，或拖动框选    Esc 取消", Font, hint, Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private Rectangle MonitorBoundsAt(Point clientPoint)
    {
        Rectangle monitor = Screen.FromPoint(PointToScreen(clientPoint)).Bounds;
        monitor.Location = PointToClient(monitor.Location);
        Rectangle bounds = Rectangle.Intersect(ClientRectangle, monitor);
        return bounds.IsEmpty ? ClientRectangle : bounds;
    }

    private Rectangle FindWindow(Point point)
    {
        foreach (var bounds in windows)
            if (bounds.Contains(point))
                return bounds;
        return MonitorBoundsAt(point);
    }

    private bool SetSelection(Rectangle bounds)
    {
        if (selection == bounds)
            return false;
        Rectangle previous = selection;
        selection = bounds;
        if (previous.IsEmpty || bounds.IsEmpty)
        {
            Invalidate();
            return true;
        }
        int pad = Pixels(2) + 2 + (selected && ShadowPadding > 0 ? ShadowPadding + 2 : 0);
        Rectangle prevDirty = Rectangle.Intersect(ClientRectangle, Rectangle.Inflate(previous, pad, pad));
        Rectangle nextDirty = Rectangle.Intersect(ClientRectangle, Rectangle.Inflate(bounds, pad, pad));
        if (!prevDirty.IsEmpty)
            Invalidate(prevDirty);
        if (!nextDirty.IsEmpty)
            Invalidate(nextDirty);
        return true;
    }

    private void FlushIfStale()
    {
        if (IsHandleCreated && lastPaintTimestamp != 0 && Stopwatch.GetTimestamp() - lastPaintTimestamp >= MinFrameTicks)
            Update();
    }

    private void SelectTool(Tool next)
    {
        EndText(save: true);
        tool = next;
        Cursor = tool == Tool.Text ? Cursors.IBeam : Cursors.Cross;
        foreach (var option in toolButtons)
        {
            option.Value.Active = option.Key == tool;
            option.Value.Invalidate();
        }
        LayoutBars();
    }

    private void ChooseColor()
    {
        choosingColor = true;
        try
        {
            using var dialog = new ColorDialog { Color = inkColor, FullOpen = true };
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                inkColor = dialog.Color;
                colorButton.Swatch = inkColor;
                colorButton.Invalidate();
                if (editor != null)
                    editor.TextColor = inkColor;
            }
        }
        finally { choosingColor = false; }
        editor?.FocusText();
    }

    private void CycleSize()
    {
        EndText(save: true);
        switch (tool)
        {
            case Tool.Pen: penSize = (penSize + 1) % 3; break;
            case Tool.Mosaic: mosaicSize = (mosaicSize + 1) % 3; break;
        }
        LayoutBars();
    }

    private void LayoutBars()
    {
        if (!selected)
        {
            controlsBar.Hide();
            cornersBar.Hide();
            return;
        }
        int inset = Pixels(6), button = Pixels(34), gap = Pixels(4), height = button + 2 * inset;
        bool hasColor = tool == Tool.Pen || tool == Tool.Text;
        bool hasSize = tool == Tool.Pen || tool == Tool.Mosaic;
        int size = tool == Tool.Mosaic ? mosaicSize : penSize;
        sizeButton.Text = size == 0 ? "小" : size == 1 ? "中" : "大";
        colorButton.Swatch = inkColor;
        undoButton.Enabled = undo.Count > 0;
        int x = inset;
        foreach (var item in toolButtons.Values)
        {
            item.SetBounds(x, inset, button, button);
            x += button;
        }
        colorButton.Visible = hasColor;
        sizeButton.Visible = hasSize;
        fontSizeInput.Visible = tool == Tool.Text;
        if (hasColor) { colorButton.SetBounds(x, inset, button, button); x += button; }
        if (hasSize) { sizeButton.SetBounds(x, inset, button, button); x += button; }
        if (tool == Tool.Text)
        {
            int width = Pixels(56);
            fontSizeInput.SetBounds(x, (height - fontSizeInput.Height) / 2, width, fontSizeInput.Height);
            x += width + gap;
        }
        x += gap;
        foreach (var item in new[] { undoButton, saveButton, cancelButton, doneButton })
        {
            item.SetBounds(x, inset, button, button);
            x += button;
        }
        int toolsWidth = x + inset;
        var toolsBounds = PlaceBar(toolsWidth, height, anchorTop: false);
        SetBar(controlsBar, toolsBounds);

        int cornersHeight = Pixels(26);
        var cornersBounds = PlaceBar(Pixels(226), cornersHeight, anchorTop: true);
        if (cornersBounds.IntersectsWith(toolsBounds))
        {
            int above = toolsBounds.Top - cornersHeight - inset;
            int below = toolsBounds.Bottom + inset;
            cornersBounds.Y = above >= barMonitor.Top + inset ? above
                : Math.Min(below, barMonitor.Bottom - cornersHeight - inset);
        }
        SetBar(cornersBar, cornersBounds);
        dimensions.SetBounds(Pixels(8), 0, Pixels(70), cornersHeight);
        dimensions.Text = $"{selection.Width} × {selection.Height}";
        radiusLabel.SetBounds(Pixels(81), 0, Pixels(47), cornersHeight);
        radius.SetBounds(Pixels(127), Pixels(2), Pixels(49), cornersHeight - Pixels(3));
        shadow.SetBounds(Pixels(177), 0, Pixels(46), cornersHeight);
        UpdateCorners();
    }

    private Rectangle PlaceBar(int width, int height, bool anchorTop)
    {
        int gap = Pixels(7);
        int x = anchorTop ? selection.Left : selection.Right - width;
        x = Math.Clamp(x, barMonitor.Left + gap, Math.Max(barMonitor.Left + gap, barMonitor.Right - width - gap));
        int y = anchorTop ? selection.Top - height - gap : selection.Bottom + gap;
        if (y < barMonitor.Top + gap || y + height > barMonitor.Bottom - gap)
            y = anchorTop ? selection.Top + gap : selection.Bottom - height - gap;
        y = Math.Clamp(y, barMonitor.Top + gap, Math.Max(barMonitor.Top + gap, barMonitor.Bottom - height - gap));
        return new Rectangle(x, y, width, height);
    }

    private void SetBar(Panel panel, Rectangle bounds)
    {
        if (panel.Size != bounds.Size || panel.Region == null)
        {
            using var shape = ScreenshotRendering.RoundedBox(new Rectangle(Point.Empty, bounds.Size), Math.Min(Pixels(11), bounds.Height / 4));
            var previous = panel.Region;
            panel.Region = new Region(shape);
            previous?.Dispose();
        }
        panel.Bounds = bounds;
        panel.Show();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right)
        {
            if (editor != null) { EndText(save: false); return; }
            if (tool != Tool.Select) { SelectTool(Tool.Select); return; }
            if (selected && undo.Count > 0) return;
            if (!selected) { Close(); return; }
            selected = false;
            LayoutBars();
            SetSelection(FindWindow(e.Location));
            return;
        }
        if (e.Button != MouseButtons.Left)
            return;

        if (selected && selection.Contains(e.Location))
        {
            if (tool == Tool.Select)
            {
                if (e.Clicks > 1) Confirm();
                return;
            }
            gesture = tool;
            start = last = e.Location;
            if (tool == Tool.Text)
                EndText(save: true);
            if (tool == Tool.Pen)
            {
                ink = new ScreenshotInk(inkColor, Pixels(2 + penSize * 3));
                ink.Add(start);
            }
            if (tool == Tool.Mosaic)
            {
                mosaic = new ScreenshotMosaic(image, selection, Pixels(12 + mosaicSize * 9));
                mosaic.Add(start, start);
            }
            Capture = true;
            InvalidateStroke(new Rectangle(start, new Size(1, 1)));
            return;
        }
        if (selected && (tool != Tool.Select || undo.Count > 0))
            return;

        selected = false;
        LayoutBars();
        gesture = Tool.Select;
        start = e.Location;
        dragged = false;
        Capture = true;
        SetSelection(FindWindow(start));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (gesture == null)
        {
            if (!selected && SetSelection(FindWindow(e.Location)))
                FlushIfStale();
            return;
        }
        if (gesture == Tool.Select)
        {
            Size threshold = SystemInformation.DragSize;
            dragged |= Math.Abs(e.X - start.X) >= Math.Max(2, threshold.Width / 2) ||
                Math.Abs(e.Y - start.Y) >= Math.Max(2, threshold.Height / 2);
            if (dragged && SetSelection(Rectangle.Intersect(ClientRectangle, Between(start, e.Location))))
                FlushIfStale();
            return;
        }
        var point = new Point(Math.Clamp(e.X, selection.Left, selection.Right - 1),
            Math.Clamp(e.Y, selection.Top, selection.Bottom - 1));
        if (gesture == Tool.Crop || gesture == Tool.Text)
        {
            Rectangle previous = draftArea;
            draftArea = Between(start, point);
            Invalidate(Rectangle.Inflate(Rectangle.Union(previous.IsEmpty ? draftArea : previous, draftArea), 2, 2));
            FlushIfStale();
        }
        else if (point != last)
        {
            ink?.Add(point);
            mosaic?.Add(last, point);
            InvalidateStroke(Between(last, point));
            FlushIfStale();
        }
        last = point;
    }

    private static Rectangle Between(Point a, Point b) => Rectangle.FromLTRB(
        Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X) + 1, Math.Max(a.Y, b.Y) + 1);

    private void InvalidateStroke(Rectangle bounds)
    {
        int margin = Pixels(40);
        Invalidate(Rectangle.Intersect(selection, Rectangle.Inflate(bounds, margin, margin)));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (gesture == null || e.Button != MouseButtons.Left)
            return;
        OnMouseMove(e);
        Tool completed = gesture.Value;
        gesture = null;
        Capture = false;
        switch (completed)
        {
            case Tool.Select:
                selected = selection.Width > 1 && selection.Height > 1;
                if (selected)
                {
                    barMonitor = Screen.FromPoint(PointToScreen(e.Location)).Bounds;
                    barMonitor.Location = PointToClient(barMonitor.Location);
                    LayoutBars();
                }
                else SetSelection(FindWindow(e.Location));
                break;
            case Tool.Crop:
                if (draftArea.Width > 1 && draftArea.Height > 1 && draftArea != selection)
                {
                    RememberEdit();
                    SetSelection(draftArea);
                    SelectTool(Tool.Select);
                }
                draftArea = Rectangle.Empty;
                Invalidate();
                break;
            case Tool.Text:
                Rectangle textArea = draftArea;
                draftArea = Rectangle.Empty;
                BeginText(start, textArea);
                break;
            case Tool.Pen:
            case Tool.Mosaic:
                RememberEdit();
                marks.Add((ScreenshotMark)ink ?? mosaic);
                ink = null;
                mosaic = null;
                undoButton.Enabled = true;
                break;
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (gesture == null || Capture)
            return;
        gesture = null;
        draftArea = Rectangle.Empty;
        ink = null;
        mosaic = null;
        Invalidate();
    }

    private void BeginText(Point point, Rectangle area)
    {
        bool definedArea = area.Width >= Pixels(4) && area.Height >= Pixels(4);
        if (!definedArea)
        {
            for (int i = marks.Count - 1; i >= 0; i--)
            {
                if (marks[i] is ScreenshotText text && text.Contains(point))
                {
                    editingMark = text;
                    break;
                }
            }
        }
        int width = Math.Min(selection.Width, Pixels(270));
        int height = Math.Min(selection.Height, Pixels(96));
        Rectangle bounds = area;
        if (editingMark != null)
        {
            fontSizeInput.Value = Math.Clamp(editingMark.FontSize, (int)fontSizeInput.Minimum, (int)fontSizeInput.Maximum);
            bounds = Rectangle.Intersect(selection, editingMark.Bounds);
        }
        else if (!definedArea)
        {
            bounds = new Rectangle(
                Math.Clamp(point.X, selection.Left, selection.Right - width),
                Math.Clamp(point.Y, selection.Top, selection.Bottom - height), width, height);
        }

        var visibleMarks = marks.FindAll(mark => mark != editingMark);
        using var backdrop = ScreenshotRendering.Render(image, bounds, visibleMarks, 0, 0);
        var box = new ScreenshotTextBox(backdrop)
        {
            Bounds = bounds, FontPixels = (int)fontSizeInput.Value, TextColor = editingMark?.Color ?? inkColor,
            AccessibleName = "截图标注文字", Value = editingMark?.Text ?? ""
        };
        editor = box;
        ClipEditor();
        box.CommitRequested += () => EndText(save: true);
        box.CancelRequested += () => EndText(save: false);
        box.SaveRequested += Save;
        Controls.Add(box);
        box.BringToFront();
        box.FocusText();
        Invalidate();
    }

    private void UpdateEditorFont()
    {
        if (editor == null)
            return;
        editor.FontPixels = (int)fontSizeInput.Value;
    }

    private void EndText(bool save)
    {
        if (editor == null)
            return;
        var box = editor;
        editor = null;
        var previous = editingMark;
        editingMark = null;
        string value = box.Value.TrimEnd();
        bool changed = previous != null
            ? value != previous.Text || box.TextColor != previous.Color || box.FontPixels != previous.FontSize
            : value.Length > 0;
        if (save && changed)
        {
            Rectangle bounds = Rectangle.Intersect(selection, box.Bounds);
            RememberEdit();
            int index = previous == null ? marks.Count : marks.IndexOf(previous);
            if (previous != null)
                marks.RemoveAt(index);
            if (value.Length > 0)
                marks.Insert(index, new ScreenshotText(bounds, value, box.TextColor, box.FontPixels));
            undoButton.Enabled = true;
        }
        box.Dispose();
        Invalidate();
    }

    private void RememberEdit() => undo.Push((selection, marks.ToArray()));

    private void Undo()
    {
        EndText(save: true);
        if (!undo.TryPop(out var previous))
            return;
        marks.Clear();
        marks.AddRange(previous.Marks);
        SetSelection(previous.Bounds);
        LayoutBars();
    }

    public Bitmap RenderResult() => ScreenshotRendering.Render(image, selection, marks, Radius, ShadowPadding);

    private void Confirm()
    {
        if (!selected || saving || gesture != null)
            return;
        EndText(save: true);
        DialogResult = DialogResult.OK;
    }

    private void Save()
    {
        if (!selected || saving || gesture != null)
            return;
        EndText(save: true);
        saving = true;
        try
        {
            using var dialog = new SaveFileDialog
            {
                Title = "保存截图", Filter = "PNG 图片 (*.png)|*.png", DefaultExt = "png",
                FileName = $"截图_{DateTime.Now:yyyyMMdd_HHmmss}.png",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
            };
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;
            using var result = RenderResult();
            SavePng(result, dialog.FileName);
            DialogResult = DialogResult.Yes;
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, "保存截图失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { saving = false; }
    }

    private static void SavePng(Bitmap result, string file)
    {
        string temp = Path.Combine(Path.GetDirectoryName(file), $".phonehub-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                result.Save(stream, ImageFormat.Png);
            }
            File.Move(temp, file, overwrite: true);
        }
        finally
        {
            if (created && File.Exists(temp))
                File.Delete(temp);
        }
    }

    protected override bool ProcessCmdKey(ref Message message, Keys key)
    {
        if (editor != null)
        {
            if (key == Keys.Escape || key == Keys.Enter) { EndText(save: key == Keys.Enter); return true; }
            if (key == (Keys.Control | Keys.S)) { Save(); return true; }
            return base.ProcessCmdKey(ref message, key);
        }
        switch (key)
        {
            case Keys.Escape: HandleEscape(); return true;
            case Keys.Enter:
            case Keys.Control | Keys.C: Confirm(); return true;
            case Keys.Control | Keys.S: Save(); return true;
            case Keys.Control | Keys.Z: Undo(); return true;
            default: return base.ProcessCmdKey(ref message, key);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            dimmedImage.Dispose();
            brightImage.Dispose();
            tips.Dispose();
            if (editor != null)
                EndText(save: false);
        }
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr handle);
}
