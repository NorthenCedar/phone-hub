using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace NorthCedar.PhoneHub
{
    public sealed class GalleryAlbumList : Control
    {
        private readonly GalleryScrollMotion motion;
        private readonly Font countFont = new Font("Consolas", 9f);
        private string[] labels = Array.Empty<string>();
        private string[] counts = Array.Empty<string>();
        private double offset => motion?.Offset ?? 0;
        private int selected = -1;
        private int dragOrigin = -1;
        private double offsetAtDrag;
        private Point mouse = new Point(-1, -1);
        private bool highlightSelection = true;
        private Bitmap textLayer;
        private int layerFirst, layerEnd;
        private bool layerGlass;

        public event EventHandler SelectedIndexChanged;
        public int SelectedIndex
        {
            get => selected;
            set => Choose(value);
        }
        public bool HighlightSelection
        {
            get => highlightSelection;
            set
            {
                if (highlightSelection == value) return;
                highlightSelection = value;
                ResetTextLayer();
                Invalidate();
            }
        }

        private int RowHeight => GalleryTheme.Pixels(this, 26);
        private int Maximum => Math.Max(0, labels.Length * RowHeight - ClientSize.Height);
        private int TrackWidth => GalleryTheme.Pixels(this, 12);
        private int ListWidth => Math.Max(0, ClientSize.Width - (Maximum > 0 ? TrackWidth : 0));
        public double ScrollOffset => offset;
        public void PauseMotion(bool paused) => motion.SetPaused(paused);
        public bool IsScrolling => motion.IsAnimating || dragOrigin >= 0;

        public GalleryAlbumList()
        {
            TabStop = true;
            AccessibleRole = AccessibleRole.List;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            motion = new GalleryScrollMotion(this, () => Maximum);
        }

        public void SetAlbums(string[] names, string[] numberLabels, int selection)
        {
            if (names.Length != numberLabels.Length) throw new ArgumentException("相册名称与照片数量必须对应。");
            labels = names;
            counts = numberLabels;
            ResetTextLayer();
            StopMotion(0);
            selected = -1;
            Choose(selection);
            AccessibilityNotifyClients(AccessibleEvents.Reorder, -1);
            Invalidate();
        }

        public void ClearSelected() => Choose(-1);

        private void Choose(int index)
        {
            if (index < -1 || index >= labels.Length) throw new ArgumentOutOfRangeException(nameof(index));
            if (index == selected) return;
            selected = index;
            ResetTextLayer();
            if (selected >= 0)
            {
                int y = selected * RowHeight;
                if (y < offset) StopMotion(y);
                else if (y + RowHeight > offset + ClientSize.Height) StopMotion(y + RowHeight - ClientSize.Height);
                AccessibilityNotifyClients(AccessibleEvents.Selection, selected + 1);
            }
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }

        private Rectangle Thumb
        {
            get
            {
                if (Maximum <= 0 || Height < 1) return Rectangle.Empty;
                int thumbWidth = GalleryTheme.Pixels(this, 4);
                int margin = GalleryTheme.Pixels(this, 2);
                int length = Math.Clamp((int)((double)Height * Height / (labels.Length * RowHeight)),
                    Math.Min(Height, GalleryTheme.Pixels(this, 30)), Height);
                int top = (int)Math.Round(offset * (Height - length) / Maximum);
                return new Rectangle(Width - thumbWidth - margin, top, thumbWidth, length);
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e) =>
            GalleryGlass.Paint(this, e.Graphics, e.ClipRectangle, GalleryMaterial.Rail);

        protected override void OnPaint(PaintEventArgs e)
        {
            int height = RowHeight;
            int yOffset = (int)Math.Round(offset);
            int radius = GalleryTheme.Pixels(this, 8);
            bool glass = GalleryGlass.Enabled(this);
            int width = ListWidth;
            int first = yOffset / height;
            int end = Math.Min(labels.Length, (yOffset + Height + height - 1) / height);
            int hover = mouse.X >= 0 && mouse.X < width && mouse.Y >= 0 ? (mouse.Y + yOffset) / height : -1;
            for (int i = first; i < end; i++)
            {
                int y = i * height - yOffset;
                bool active = HighlightSelection && i == selected;
                if (active || i == hover)
                {
                    var tile = new Rectangle(0, y + 1, width - 2, height - 3);
                    Color fill = active ? glass ? Color.FromArgb(56, 213, 241, 220) : GalleryTheme.RailSelected
                        : glass ? Color.FromArgb(28, 236, 244, 236) : GalleryTheme.RailHover;
                    Color line = active && Focused && ShowFocusCues ? GalleryTheme.RailAccent : Color.Empty;
                    GalleryTheme.Rounded(e.Graphics, tile, radius, fill, line);
                }
            }
            PaintTextLayer(e.Graphics, first, end, yOffset, width, glass);
            var thumb = Thumb;
            if (!thumb.IsEmpty)
            {
                Color tint = dragOrigin >= 0 || mouse.X >= width ? Color.FromArgb(205, 181, 195, 185) :
                    Color.FromArgb(150, 154, 170, 161);
                GalleryTheme.Rounded(e.Graphics, thumb, thumb.Width / 2, tint, Color.Empty);
            }
        }

        private void PaintTextLayer(Graphics graphics, int first, int end, int yOffset, int width, bool glass)
        {
            if (width < 1 || end <= first) return;
            int height = RowHeight;
            if (textLayer == null || first < layerFirst || end > layerEnd || textLayer.Width != width || glass != layerGlass)
            {
                // Cache nearby glyphs so each wheel frame moves one bitmap instead of measuring and drawing each label.
                ResetTextLayer();
                layerFirst = Math.Max(0, first - 10);
                layerEnd = Math.Min(labels.Length, end + 10);
                layerGlass = glass;
                textLayer = new Bitmap(width, (layerEnd - layerFirst) * height, PixelFormat.Format32bppPArgb);
                textLayer.SetResolution(DeviceDpi, DeviceDpi);
                using Graphics layer = Graphics.FromImage(textLayer);
                int pad = GalleryTheme.Pixels(this, 10);
                Color secondary = glass ? Color.FromArgb(214, 223, 214) : GalleryTheme.RailMuted;
                for (int i = layerFirst; i < layerEnd; i++)
                {
                    int y = (i - layerFirst) * height;
                    int countWidth = counts[i].Length == 0 ? 0 :
                        TextRenderer.MeasureText(counts[i], countFont).Width + GalleryTheme.Pixels(this, 5);
                    GalleryTheme.DrawLabel(layer, labels[i], Font,
                        new Rectangle(pad, y, Math.Max(1, width - countWidth - 2 * pad), height),
                        HighlightSelection && i == selected ? GalleryTheme.RailAccent : GalleryTheme.RailText);
                    if (countWidth > 0)
                        GalleryTheme.DrawLabel(layer, counts[i], countFont,
                            new Rectangle(width - countWidth - pad, y, countWidth, height), secondary, StringAlignment.Far);
                }
            }
            int sourceY = yOffset - layerFirst * height;
            int shownHeight = Math.Min(Height, textLayer.Height - sourceY);
            if (shownHeight > 0)
                graphics.DrawImage(textLayer, new Rectangle(0, 0, width, shownHeight),
                    new Rectangle(0, sourceY, width, shownHeight), GraphicsUnit.Pixel);
        }

        private void ResetTextLayer()
        {
            textLayer?.Dispose();
            textLayer = null;
        }

        private void StopMotion(double position) => motion?.Reset(position);

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (dragOrigin < 0) motion.Wheel(e, RowHeight, Height);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            if (motion.IsAnimating) StopMotion(offset);
            if (Maximum > 0 && e.X >= ListWidth)
            {
                var thumb = Thumb;
                if (e.Y < thumb.Top || e.Y >= thumb.Bottom)
                {
                    var travel = Math.Max(1, Height - thumb.Height);
                    StopMotion((double)(e.Y - thumb.Height / 2) * Maximum / travel);
                }
                else StopMotion(offset);
                dragOrigin = e.Y;
                offsetAtDrag = offset;
                Capture = true;
                return;
            }
            int index = (e.Y + (int)Math.Round(offset)) / RowHeight;
            if (index >= 0 && index < labels.Length) Choose(index);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragOrigin >= 0)
            {
                int travel = Math.Max(1, Height - Thumb.Height);
                StopMotion(offsetAtDrag + (double)(e.Y - dragOrigin) * Maximum / travel);
            }
            else if (mouse == e.Location) return;
            mouse = e.Location;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && dragOrigin >= 0) Capture = false;
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture) dragOrigin = -1;
            Invalidate();
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnMouseLeave(EventArgs e) { mouse = new Point(-1, -1); Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); StopMotion(offset); }
        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); ResetTextLayer(); StopMotion(offset); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); ResetTextLayer(); }

        private static bool NavigationKey(Keys key) => key == Keys.Up || key == Keys.Down || key == Keys.Home ||
            key == Keys.End || key == Keys.PageUp || key == Keys.PageDown;

        protected override bool IsInputKey(Keys keyData) => NavigationKey(keyData & Keys.KeyCode) || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (labels.Length == 0 || !NavigationKey(e.KeyCode)) return;
            int page = Math.Max(1, Height / RowHeight - 1);
            int index = e.KeyCode == Keys.Home ? 0 : e.KeyCode == Keys.End ? labels.Length - 1 :
                selected + (e.KeyCode == Keys.Up ? -1 : e.KeyCode == Keys.Down ? 1 : e.KeyCode == Keys.PageUp ? -page : page);
            Choose(Math.Clamp(index, 0, labels.Length - 1));
            e.Handled = true;
        }

        protected override AccessibleObject CreateAccessibilityInstance() => new AlbumAccessibility(this);

        private sealed class AlbumAccessibility : ControlAccessibleObject
        {
            private readonly GalleryAlbumList list;
            public AlbumAccessibility(GalleryAlbumList list) : base(list) { this.list = list; }
            public override int GetChildCount() => list.labels.Length;
            public override AccessibleObject GetChild(int index) => index >= 0 && index < list.labels.Length ? new AlbumItem(this, list, index) : null;
            public override AccessibleObject GetSelected() => GetChild(list.selected);
            public override AccessibleObject GetFocused() => list.Focused ? GetChild(list.selected) : null;
        }

        private sealed class AlbumItem : AccessibleObject
        {
            private readonly AccessibleObject parent;
            private readonly GalleryAlbumList list;
            private readonly int index;
            public AlbumItem(AccessibleObject parent, GalleryAlbumList list, int index) { this.parent = parent; this.list = list; this.index = index; }
            public override AccessibleObject Parent => parent;
            public override string Name { get => index < list.labels.Length ? list.labels[index] : ""; set { } }
            public override AccessibleRole Role => AccessibleRole.ListItem;
            public override string DefaultAction => "查看相册";
            public override Rectangle Bounds => list.RectangleToScreen(Rectangle.Intersect(list.ClientRectangle,
                new Rectangle(0, index * list.RowHeight - (int)Math.Round(list.offset), list.ListWidth, list.RowHeight)));
            public override AccessibleStates State => AccessibleStates.Selectable | AccessibleStates.Focusable |
                (index == list.selected ? AccessibleStates.Selected : AccessibleStates.None) |
                (index == list.selected && list.Focused ? AccessibleStates.Focused : AccessibleStates.None) |
                (Bounds.Height == 0 ? AccessibleStates.Offscreen : AccessibleStates.None);
            public override void DoDefaultAction() { if (list.Enabled && index < list.labels.Length) list.Choose(index); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { motion.Dispose(); countFont.Dispose(); ResetTextLayer(); }
            base.Dispose(disposing);
        }
    }
}
