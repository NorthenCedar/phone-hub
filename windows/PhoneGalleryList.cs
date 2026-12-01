using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Windows.Forms;

namespace NorthCedar.PhoneHub
{
    public sealed class GalleryRow
    {
        private readonly long date;
        private string detail;
        public string Name { get; }
        public bool Directory { get; }
        public bool Photo { get; }
        internal (string, long) Key { get; }
        internal string Detail => detail ??= Directory ? "文件夹" :
            date > 0 && date <= 253402300799999L
                ? DateTimeOffset.FromUnixTimeMilliseconds(date).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture)
                : Photo ? "" : "文件";

        public GalleryRow(string name, string path, long date, bool directory, bool photo)
        {
            Name = name;
            this.date = date;
            Directory = directory;
            Photo = photo;
            Key = (path, date);
        }
    }

    public sealed class GalleryList : Control
    {
        private const int CacheCapacity = 384;
        private readonly Font dateFont = new Font("Consolas", 9f);
        private readonly Font headerFont = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        private readonly GalleryScrollMotion motion;
        private readonly ToolTip tip = new ToolTip { InitialDelay = 780, ShowAlways = false };
        private readonly Dictionary<(string, long), LinkedListNode<Thumbnail>> thumbnails =
            new Dictionary<(string, long), LinkedListNode<Thumbnail>>();
        private readonly LinkedList<Thumbnail> recent = new LinkedList<Thumbnail>();
        private GalleryRow[] rows = Array.Empty<GalleryRow>();
        private Bitmap layer;
        private bool layerAcrylic, layerHighContrast;
        private int layerFirst, layerEnd, selected = -1, hover = -1, dragOrigin = -1;
        private double dragOffset;
        private string detailHeader = "照片时间";

        private sealed class Thumbnail
        {
            public readonly (string, long) Key;
            public readonly Bitmap Image;
            public Thumbnail((string, long) key, Bitmap image) { Key = key; Image = image; }
        }

        public GalleryList()
        {
            TabStop = true;
            AccessibleRole = AccessibleRole.List;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardDoubleClick, true);
            motion = new GalleryScrollMotion(this, () => Maximum);
        }

        public event EventHandler SelectedIndexChanged;
        public event EventHandler ItemActivated;
        public int SelectedIndex { get => selected; set => SelectRow(value, true); }
        public int RowCount => rows.Length;
        public int ThumbnailCount => thumbnails.Count;
        public double ScrollOffset => motion.Offset;
        public void PauseMotion(bool paused) => motion.SetPaused(paused);
        public int FirstVisibleIndex => RowsArea.Height > 0 && RowCount > 0 ? (int)Math.Round(motion.Offset) / RowHeight : -1;
        public int LastVisibleIndex => FirstVisibleIndex < 0 ? -1 :
            Math.Min(RowCount - 1, ((int)Math.Round(motion.Offset) + RowsArea.Height - 1) / RowHeight);
        public string DetailHeader
        {
            get => detailHeader;
            set { detailHeader = value; Invalidate(new Rectangle(0, 0, Width, HeaderHeight)); }
        }

        private int RowHeight => GalleryTheme.Pixels(this, 26);
        private int HeaderHeight => GalleryTheme.Pixels(this, 24);
        private int Maximum => Math.Max(0, RowCount * RowHeight - RowsArea.Height);
        private int BodyWidth => Math.Max(0, Width - GalleryTheme.Pixels(this, 13));
        private Rectangle RowsArea => new Rectangle(0, HeaderHeight, Width, Math.Max(0, Height - HeaderHeight));
        private int NameWidth => BodyWidth - Math.Min(GalleryTheme.Pixels(this, 154), BodyWidth * 46 / 100);

        public void SetRows(GalleryRow[] entries)
        {
            rows = entries;
            SetHover(-1);
            ResetLayer();
            motion.Reset(0);
            SelectRow(-1, false);
            AccessibilityNotifyClients(AccessibleEvents.Reorder, -1);
        }

        public bool HasThumbnail(int index) => thumbnails.ContainsKey(rows[index].Key);

        // The list owns the bitmap once cached.
        public void SetThumbnail(int index, Bitmap image)
        {
            var key = rows[index].Key;
            if (thumbnails.TryGetValue(key, out var existing))
            {
                recent.Remove(existing);
                existing.Value.Image.Dispose();
            }
            else if (thumbnails.Count == CacheCapacity)
            {
                thumbnails.Remove(recent.First.Value.Key);
                recent.First.Value.Image.Dispose();
                recent.RemoveFirst();
            }
            thumbnails[key] = recent.AddLast(new Thumbnail(key, image));
            if (layer != null && index >= layerFirst && index < layerEnd)
            {
                using Graphics graphics = Graphics.FromImage(layer);
                PaintRow(graphics, index, (index - layerFirst) * RowHeight, false, false);
            }
            Invalidate(RowBounds(index));
        }

        public void ClearThumbnails()
        {
            foreach (Thumbnail thumbnail in recent) thumbnail.Image.Dispose();
            recent.Clear();
            thumbnails.Clear();
            ResetLayer();
            Invalidate();
        }

        private Bitmap FindThumbnail(GalleryRow row)
        {
            if (!thumbnails.TryGetValue(row.Key, out var node)) return null;
            recent.Remove(node);
            recent.AddLast(node);
            return node.Value.Image;
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            bool highContrast = SystemInformation.HighContrast;
            bool acrylic = GalleryGlass.Enabled(this) && !highContrast;
            GalleryGlass.Fill(g, e.ClipRectangle, highContrast ? SystemColors.Window : GalleryGlass.Tint(acrylic, GalleryMaterial.Surface));
            using var edge = new Pen(highContrast ? SystemColors.ControlDark : Color.FromArgb(acrylic ? 205 : 255, GalleryTheme.Line));
            GalleryGlass.Fill(g, new Rectangle(0, 0, Width, HeaderHeight),
                highContrast ? SystemColors.Control : GalleryGlass.Tint(acrylic, GalleryMaterial.Mat));
            g.DrawLine(edge, 0, HeaderHeight - 1, Width, HeaderHeight - 1);
            g.DrawLine(edge, NameWidth, 0, NameWidth, HeaderHeight - 1);
            int pad = GalleryTheme.Pixels(this, 12);
            Color ink = highContrast ? SystemColors.ControlText : GalleryTheme.Muted;
            GalleryTheme.DrawLabel(g, "名称", headerFont, new Rectangle(pad, 0, NameWidth - pad, HeaderHeight), ink);
            GalleryTheme.DrawLabel(g, detailHeader, headerFont,
                new Rectangle(NameWidth + pad, 0, BodyWidth - NameWidth - pad, HeaderHeight), ink);
            if (FirstVisibleIndex < 0 || BodyWidth < 1) return;

            var state = g.Save();
            g.SetClip(RowsArea, CombineMode.Intersect);
            int first = FirstVisibleIndex, end = LastVisibleIndex + 1;
            if (layer == null || first < layerFirst || end > layerEnd || layerAcrylic != acrylic || layerHighContrast != highContrast)
                BuildLayer(first, end, acrylic, highContrast);
            int source = (int)Math.Round(motion.Offset) - layerFirst * RowHeight;
            int length = Math.Min(RowsArea.Height, layer.Height - source);
            if (length > 0)
            {
                CompositingMode previous = g.CompositingMode;
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImage(layer, new Rectangle(0, HeaderHeight, BodyWidth, length),
                    new Rectangle(0, source, BodyWidth, length), GraphicsUnit.Pixel);
                g.CompositingMode = previous;
            }
            if (hover >= first && hover < end && hover != selected) PaintRow(g, hover, RowBounds(hover).Top, false, true);
            if (selected >= first && selected < end) PaintRow(g, selected, RowBounds(selected).Top, true, false);
            g.Restore(state);
            if (Maximum > 0)
            {
                Rectangle thumb = Thumb;
                Color fill = highContrast ? SystemColors.ControlText : Color.FromArgb(dragOrigin >= 0 ? 193 : 144, 105, 111, 104);
                GalleryTheme.Rounded(g, thumb, thumb.Width / 2, fill, Color.Empty);
            }
        }

        private void BuildLayer(int first, int end, bool acrylic, bool highContrast)
        {
            ResetLayer();
            layerAcrylic = acrylic;
            layerHighContrast = highContrast;
            layerFirst = Math.Max(0, first - 8);
            layerEnd = Math.Min(RowCount, end + 8);
            layer = new Bitmap(BodyWidth, (layerEnd - layerFirst) * RowHeight, PixelFormat.Format32bppPArgb);
            layer.SetResolution(DeviceDpi, DeviceDpi);
            using Graphics graphics = Graphics.FromImage(layer);
            for (int i = layerFirst; i < layerEnd; i++) PaintRow(graphics, i, (i - layerFirst) * RowHeight, false, false);
        }

        private void PaintRow(Graphics g, int index, int y, bool active, bool hot)
        {
            GalleryRow row = rows[index];
            bool contrast = layerHighContrast;
            Color fill = contrast ? active ? SystemColors.Highlight : SystemColors.Window :
                active ? GalleryTheme.WashPressed : hot ? GalleryTheme.Wash : GalleryTheme.Surface;
            if (layerAcrylic) fill = Color.FromArgb(active || hot ? 211 : 170, fill);
            Color ink = contrast ? active ? SystemColors.HighlightText : SystemColors.WindowText :
                active ? GalleryTheme.Accent : GalleryTheme.Ink;
            Color subtle = contrast || active ? ink : GalleryTheme.Muted;
            int height = RowHeight;
            using var line = new Pen(contrast ? SystemColors.ControlDark : Color.FromArgb(layerAcrylic ? 180 : 255, GalleryTheme.Divider));
            GalleryGlass.Fill(g, new Rectangle(0, y, BodyWidth, height), fill);
            g.DrawLine(line, 0, y + height - 1, BodyWidth, y + height - 1);
            int pad = GalleryTheme.Pixels(this, 12);
            int iconWidth = GalleryTheme.Pixels(this, 32), iconHeight = (iconWidth * 34 + 24) / 48;
            var icon = new Rectangle(pad, y + (height - iconHeight) / 2, iconWidth, iconHeight);
            Bitmap image = row.Photo ? FindThumbnail(row) : null;
            if (image != null) g.DrawImage(image, icon, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
            else
            {
                int size = GalleryTheme.Pixels(this, 17);
                if (row.Photo)
                {
                    using var mat = new SolidBrush(contrast ? SystemColors.Control : GalleryTheme.Mat);
                    g.FillRectangle(mat, icon);
                }
                GalleryTheme.DrawIcon(g, row.Directory ? "folder" : row.Photo ? "image" : "file",
                    new Rectangle(icon.X + (iconWidth - size) / 2, icon.Y + (iconHeight - size) / 2, size, size), subtle);
            }
            int text = icon.Right + GalleryTheme.Pixels(this, 9);
            GalleryTheme.DrawLabel(g, row.Name, Font, new Rectangle(text, y, NameWidth - text - pad / 2, height), ink);
            GalleryTheme.DrawLabel(g, row.Detail, row.Detail.Length > 0 && char.IsAsciiDigit(row.Detail[0]) ? dateFont : Font,
                new Rectangle(NameWidth + pad, y, BodyWidth - NameWidth - pad, height), subtle);
            if (active && Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, new Rectangle(1, y + 1, Math.Max(1, BodyWidth - 2), height - 2), ink, fill);
        }

        private Rectangle Thumb
        {
            get
            {
                int height = RowsArea.Height;
                if (Maximum == 0 || height < 1) return Rectangle.Empty;
                int width = GalleryTheme.Pixels(this, 4);
                int length = Math.Clamp(height * height / (RowCount * RowHeight), Math.Min(height, GalleryTheme.Pixels(this, 30)), height);
                int top = HeaderHeight + (int)Math.Round(motion.Offset * (height - length) / Maximum);
                return new Rectangle(Width - width - GalleryTheme.Pixels(this, 3), top, width, length);
            }
        }

        private Rectangle RowBounds(int index) =>
            new Rectangle(0, HeaderHeight + index * RowHeight - (int)Math.Round(motion.Offset), BodyWidth, RowHeight);

        private int RowAt(Point point)
        {
            if (!RowsArea.Contains(point) || point.X >= BodyWidth) return -1;
            int index = (point.Y - HeaderHeight + (int)Math.Round(motion.Offset)) / RowHeight;
            return index < RowCount ? index : -1;
        }

        private void SelectRow(int index, bool bringIntoView)
        {
            if (index < -1 || index >= RowCount || index == selected) return;
            int old = selected;
            selected = index;
            if (old >= 0 && old < RowCount) Invalidate(RowBounds(old));
            if (index >= 0)
            {
                Rectangle rect = RowBounds(index);
                if (bringIntoView && rect.Top < HeaderHeight) motion.Reset(index * RowHeight);
                else if (bringIntoView && rect.Bottom > Height) motion.Reset((index + 1) * RowHeight - RowsArea.Height);
                Invalidate(RowBounds(index));
                AccessibilityNotifyClients(AccessibleEvents.Selection, index + 1);
            }
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }

        private void SetHover(int index)
        {
            if (index == hover) return;
            if (hover >= 0 && hover < RowCount) Invalidate(RowBounds(hover));
            tip.Hide(this);
            hover = index;
            if (index >= 0) Invalidate(RowBounds(index));
            tip.SetToolTip(this, index < 0 ? null : rows[index].Name);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            SetHover(-1);
            if (dragOrigin < 0) motion.Wheel(e, RowHeight, RowsArea.Height);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !RowsArea.Contains(e.Location)) return;
            Focus();
            motion.Reset(motion.Offset);
            if (Maximum > 0 && e.X >= BodyWidth)
            {
                Rectangle thumb = Thumb;
                if (e.Y < thumb.Top || e.Y >= thumb.Bottom)
                    motion.Reset((double)(e.Y - HeaderHeight - thumb.Height / 2) * Maximum /
                        Math.Max(1, RowsArea.Height - thumb.Height));
                dragOrigin = e.Y;
                dragOffset = motion.Offset;
                Capture = true;
                return;
            }
            SelectRow(RowAt(e.Location), false);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragOrigin >= 0)
                motion.Reset(dragOffset + (double)(e.Y - dragOrigin) * Maximum / Math.Max(1, RowsArea.Height - Thumb.Height));
            else if (!motion.IsAnimating) SetHover(RowAt(e.Location));
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && RowAt(e.Location) >= 0) ItemActivated?.Invoke(this, EventArgs.Empty);
        }

        protected override void OnMouseUp(MouseEventArgs e) { if (dragOrigin >= 0) Capture = false; base.OnMouseUp(e); }
        protected override void OnMouseCaptureChanged(EventArgs e) { if (!Capture) dragOrigin = -1; base.OnMouseCaptureChanged(e); }
        protected override void OnMouseLeave(EventArgs e) { SetHover(-1); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnSizeChanged(EventArgs e) { ResetLayer(); motion?.Reset(motion.Offset); base.OnSizeChanged(e); }
        protected override void OnFontChanged(EventArgs e) { ResetLayer(); base.OnFontChanged(e); }
        protected override void OnDpiChangedAfterParent(EventArgs e) { ResetLayer(); motion.Reset(motion.Offset); base.OnDpiChangedAfterParent(e); }

        private static bool NavigationKey(Keys key) =>
            key == Keys.Up || key == Keys.Down || key == Keys.Home || key == Keys.End || key == Keys.PageUp || key == Keys.PageDown;

        protected override bool IsInputKey(Keys keyData) =>
            NavigationKey(keyData & Keys.KeyCode) || (keyData & Keys.KeyCode) == Keys.Enter || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Enter && selected >= 0) ItemActivated?.Invoke(this, EventArgs.Empty);
            else if (RowCount > 0 && NavigationKey(e.KeyCode))
            {
                int page = Math.Max(1, RowsArea.Height / RowHeight - 1);
                int next = e.KeyCode == Keys.Home ? 0 : e.KeyCode == Keys.End ? RowCount - 1 :
                    selected + (e.KeyCode == Keys.Up ? -1 : e.KeyCode == Keys.Down ? 1 : e.KeyCode == Keys.PageUp ? -page : page);
                SelectRow(Math.Clamp(next, 0, RowCount - 1), true);
            }
            else return;
            e.Handled = true;
        }

        protected override AccessibleObject CreateAccessibilityInstance() => new ListAccessibility(this);

        private sealed class ListAccessibility : ControlAccessibleObject
        {
            private readonly GalleryList list;
            public ListAccessibility(GalleryList list) : base(list) { this.list = list; }
            public override int GetChildCount() => list.RowCount;
            public override AccessibleObject GetChild(int index) => index >= 0 && index < list.RowCount ? new RowAccessibility(this, list, index) : null;
            public override AccessibleObject GetSelected() => GetChild(list.selected);
            public override AccessibleObject GetFocused() => list.Focused ? GetSelected() : null;
        }

        private sealed class RowAccessibility : AccessibleObject
        {
            private readonly AccessibleObject parent;
            private readonly GalleryList list;
            private readonly int index;
            public RowAccessibility(AccessibleObject parent, GalleryList list, int index) { this.parent = parent; this.list = list; this.index = index; }
            public override AccessibleObject Parent => parent;
            public override string Name { get => index < list.RowCount ? list.rows[index].Name : ""; set { } }
            public override AccessibleRole Role => AccessibleRole.ListItem;
            public override Rectangle Bounds
            {
                get
                {
                    var clipped = Rectangle.Intersect(list.RowsArea, list.RowBounds(index));
                    return clipped.IsEmpty ? clipped : list.RectangleToScreen(clipped);
                }
            }
            public override AccessibleStates State => AccessibleStates.Selectable | AccessibleStates.Focusable |
                (index == list.selected ? AccessibleStates.Selected : 0) |
                (list.Focused && index == list.selected ? AccessibleStates.Focused : 0) |
                (Bounds.Height == 0 ? AccessibleStates.Offscreen : 0);
            public override void Select(AccessibleSelection flags)
            {
                if ((flags & AccessibleSelection.TakeFocus) != 0) list.Focus();
                if (list.Enabled) list.SelectRow(index, true);
            }
        }

        private void ResetLayer() { layer?.Dispose(); layer = null; }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                motion.Dispose();
                ClearThumbnails();
                tip.Dispose();
                dateFont.Dispose();
                headerFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
