using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace NorthCedar.PhoneHub
{
    public sealed class GalleryWindow : Form
    {
        private const int Caption = 0x00C00000;
        private const int SystemMenu = 0x00080000;
        private const int ResizableFrame = 0x00040000;
        private const int MaximizeBoxStyle = 0x00010000;
        private const int MinimizeBoxStyle = 0x00020000;
        private const int NcCalcSize = 0x0083;
        private const int NcHitTest = 0x0084;
        private const int NcLeftButtonDown = 0x00A1;
        private const int EnterSizeMove = 0x0231;
        private const int ExitSizeMove = 0x0232;
        private const int GetMinMaxInfo = 0x0024;
        private const int SettingChange = 0x001A;
        private const int CompositionChanged = 0x031E;
        private const int ClientHit = 1;
        private const int CaptionHit = 2;
        private const int TransparentHit = -1;
        private const int DwmBorderColor = 34;
        private const int NoDwmColor = unchecked((int)0xFFFFFFFE);
        private const int DwmSystemBackdropType = 38;
        private const int NoBackdrop = 1;
        private const int AcrylicBackdrop = 3;

        private readonly List<ChromeSurface> chromeSurfaces = new List<ChromeSurface>();
        private Control galleryContent, sidebarBrand;
        private Control[] captionButtons = Array.Empty<Control>();
        private bool backdropPending, compositionPending;
        private RegisteredWaitHandle showWait, exitWait;

        [StructLayout(LayoutKind.Sequential)]
        private struct Margins { public int Left, Right, Top, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public Rect Monitor, Work;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MinMaxInfo { public Point Reserved, MaximumSize, MaximumPosition, MinimumTrackSize, MaximumTrackSize; }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr window, ref Margins margins);
        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr window);
        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out Point point);
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessageW(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr window);
        [DllImport("user32.dll")]
        private static extern IntPtr SetActiveWindow(IntPtr window);
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")]
        private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimum, IntPtr maximum);
        public bool AcrylicEnabled { get; private set; }
        public bool IsMovingOrSizing { get; private set; }
        public event EventHandler MoveLoopChanged;

        public void RevealWindow()
        {
            if (IsDisposed) return;
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized || (IsHandleCreated && IsIconic(Handle)))
                WindowState = FormWindowState.Normal;
            if (IsHandleCreated)
            {
                const uint flags = 0x0001 | 0x0002 | 0x0040; // SWP_NOSIZE | SWP_NOMOVE | SWP_SHOWWINDOW
                ShowWindow(Handle, 9);
                SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, flags); // HWND_TOPMOST
                SetWindowPos(Handle, new IntPtr(-2), 0, 0, 0, 0, flags); // HWND_NOTOPMOST
                BringToFront();
                Activate();
                if (!SetForegroundWindow(Handle) || GetForegroundWindow() != Handle)
                {
                    IntPtr foreground = GetForegroundWindow();
                    uint currentThread = GetCurrentThreadId();
                    uint foreThread = foreground != IntPtr.Zero ? GetWindowThreadProcessId(foreground, out _) : 0;
                    bool attached = foreThread != 0 && foreThread != currentThread && AttachThreadInput(currentThread, foreThread, true);
                    try
                    {
                        SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, flags);
                        SetWindowPos(Handle, new IntPtr(-2), 0, 0, 0, 0, flags);
                        BringWindowToTop(Handle);
                        SetForegroundWindow(Handle);
                        SetActiveWindow(Handle);
                    }
                    finally
                    {
                        if (attached) AttachThreadInput(currentThread, foreThread, false);
                    }
                }
            }
            else
            {
                BringToFront();
                Activate();
            }
        }

        public static void TrimWorkingSet()
        {
            try { SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1)); }
            catch { }
        }

        public void WatchSignals(EventWaitHandle showSignal, EventWaitHandle exitSignal, Action onShow, Action onExit)
        {
            ClearSignals();
            if (showSignal != null)
            {
                showWait = ThreadPool.RegisterWaitForSingleObject(showSignal, (_, timedOut) =>
                {
                    if (timedOut || IsDisposed || !IsHandleCreated) return;
                    try
                    {
                        BeginInvoke((Action)(() =>
                        {
                            if (IsDisposed) return;
                            RevealWindow();
                            onShow?.Invoke();
                        }));
                    }
                    catch { }
                }, null, Timeout.Infinite, false);
            }
            if (exitSignal != null)
            {
                exitWait = ThreadPool.RegisterWaitForSingleObject(exitSignal, (_, timedOut) =>
                {
                    if (timedOut || IsDisposed || !IsHandleCreated) return;
                    try
                    {
                        BeginInvoke((Action)(() =>
                        {
                            if (IsDisposed) return;
                            onExit?.Invoke();
                            Close();
                        }));
                    }
                    catch { }
                }, null, Timeout.Infinite, true);
            }
        }

        private void ClearSignals()
        {
            showWait?.Unregister(null);
            showWait = null;
            exitWait?.Unregister(null);
            exitWait = null;
        }

        internal void BeginNativeAction(int hit)
        {
            if (!IsHandleCreated || IsMovingOrSizing) return;
            // Give WebView2's pointer handler back its message loop before entering Windows' move loop.
            BeginInvoke((Action)(() =>
            {
                if (IsDisposed || !IsHandleCreated || IsMovingOrSizing || GetAsyncKeyState(1) >= 0 ||
                    !GetCursorPos(out Point point)) return;
                var coordinates = new IntPtr((point.X & 0xFFFF) | (point.Y << 16));
                ReleaseCapture();
                SendMessageW(Handle, NcLeftButtonDown, new IntPtr(hit), coordinates);
            }));
        }

        internal void ToggleMaximized() =>
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (AcrylicEnabled) e.Graphics.Clear(Color.Black);
            else base.OnPaintBackground(e);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.Style = (parameters.Style | Caption | ResizableFrame | MinimizeBoxStyle | MaximizeBoxStyle) & ~SystemMenu;
                return parameters;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            backdropPending = compositionPending = false;
            IsMovingOrSizing = false;
            int rounded = 2;
            DwmSetWindowAttribute(Handle, 33, ref rounded, sizeof(int));
            int border = SystemInformation.HighContrast ? -1 : NoDwmColor;
            DwmSetWindowAttribute(Handle, DwmBorderColor, ref border, sizeof(int));
            ApplyBackdrop(true);
        }

        private void ApplyBackdrop(bool force)
        {
            // 写作台使用相同的 DWM 桌面亚克力与负边距。
            if (Environment.OSVersion.Version.Build < 22621) return;
            object setting = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "EnableTransparency", 1);
            bool wanted = !SystemInformation.HighContrast && !Equals(setting, 0);
            if (!force && wanted == AcrylicEnabled) return;
            int backdrop = wanted ? AcrylicBackdrop : NoBackdrop;
            var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            AcrylicEnabled = SetBackdrop(backdrop) &&
                wanted && DwmExtendFrameIntoClientArea(Handle, ref margins) == 0;
            if (!AcrylicEnabled)
            {
                margins = new Margins();
                DwmExtendFrameIntoClientArea(Handle, ref margins);
            }
            Invalidate(true);
        }

        private bool SetBackdrop(int type) =>
            DwmSetWindowAttribute(Handle, DwmSystemBackdropType, ref type, sizeof(int)) == 0;

        public void ConfigureChrome(Control content, Control brand, Control[] surfaces, Control[] buttons)
        {
            galleryContent = content;
            sidebarBrand = brand;
            captionButtons = buttons;
            foreach (Control surface in surfaces)
                chromeSurfaces.Add(new ChromeSurface(this, surface));
        }

        internal static Point HitPoint(IntPtr coordinate)
        {
            long xy = coordinate.ToInt64();
            return new Point(unchecked((short)xy), unchecked((short)(xy >> 16)));
        }

        private int ChromeHit(Point point)
        {
            if (!IsHandleCreated || !GetWindowRect(Handle, out Rect bounds) ||
                point.X < bounds.Left || point.X >= bounds.Right || point.Y < bounds.Top || point.Y >= bounds.Bottom)
                return ClientHit;

            if (!IsZoomed(Handle))
            {
                int edge = GalleryTheme.Pixels(this, 5);
                bool left = point.X < bounds.Left + edge, right = point.X >= bounds.Right - edge;
                bool top = point.Y < bounds.Top + edge, bottom = point.Y >= bounds.Bottom - edge;
                if (top) return left ? 13 : right ? 14 : 12;
                if (bottom) return left ? 16 : right ? 17 : 15;
                if (left || right) return left ? 10 : 11;
            }

            if (galleryContent == null || !galleryContent.IsHandleCreated) return ClientHit;
            bool isCaption = point.Y < galleryContent.PointToScreen(Point.Empty).Y;
            if (!isCaption && sidebarBrand != null && sidebarBrand.IsHandleCreated)
            {
                Point brandEnd = sidebarBrand.PointToScreen(new Point(sidebarBrand.Width, sidebarBrand.Height));
                isCaption = point.X < brandEnd.X && point.Y < brandEnd.Y;
            }
            if (!isCaption) return ClientHit;
            foreach (Control button in captionButtons)
                if (button.Visible && button.IsHandleCreated && (button is GalleryCaptionButton light
                    ? light.ContainsDot(button.PointToClient(point))
                    : button.RectangleToScreen(button.ClientRectangle).Contains(point)))
                    return ClientHit;
            return CaptionHit;
        }

        private sealed class ChromeSurface : NativeWindow, IDisposable
        {
            private readonly GalleryWindow window;
            private readonly Control surface;

            public ChromeSurface(GalleryWindow window, Control surface)
            {
                this.window = window;
                this.surface = surface;
                surface.HandleCreated += Attach;
                surface.HandleDestroyed += Detach;
                if (surface.IsHandleCreated) Attach(surface, EventArgs.Empty);
            }

            private void Attach(object sender, EventArgs e) => AssignHandle(surface.Handle);
            private void Detach(object sender, EventArgs e) { if (Handle != IntPtr.Zero) ReleaseHandle(); }

            protected override void WndProc(ref Message message)
            {
                // Let Windows find the top-level title bar/resize area through each passive child HWND.
                if (message.Msg == NcHitTest && window.ChromeHit(HitPoint(message.LParam)) != ClientHit)
                {
                    message.Result = new IntPtr(TransparentHit);
                    return;
                }
                base.WndProc(ref message);
            }

            public void Dispose()
            {
                surface.HandleCreated -= Attach;
                surface.HandleDestroyed -= Detach;
                Detach(surface, EventArgs.Empty);
            }
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            if (keyData == (Keys.Alt | Keys.F4))
            {
                Close();
                return true;
            }
            return base.ProcessCmdKey(ref message, keyData);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == NcCalcSize && message.WParam != IntPtr.Zero && message.LParam != IntPtr.Zero)
            {
                if (IsZoomed(message.HWnd) && TryMonitor(message.HWnd, out MonitorInfo info))
                    Marshal.StructureToPtr(info.Work, message.LParam, false);
                message.Result = IntPtr.Zero;
                return;
            }
            if (message.Msg == NcHitTest)
            {
                int hit = ChromeHit(HitPoint(message.LParam));
                if (hit != ClientHit)
                {
                    message.Result = new IntPtr(hit);
                    return;
                }
            }
            if (message.Msg == EnterSizeMove)
            {
                IsMovingOrSizing = true;
                MoveLoopChanged?.Invoke(this, EventArgs.Empty);
            }
            else if (message.Msg == ExitSizeMove)
            {
                IsMovingOrSizing = false;
                MoveLoopChanged?.Invoke(this, EventArgs.Empty);
                if (backdropPending)
                {
                    ApplyBackdrop(compositionPending);
                    backdropPending = compositionPending = false;
                }
            }
            base.WndProc(ref message);
            if (message.Msg == GetMinMaxInfo && message.LParam != IntPtr.Zero && TryMonitor(message.HWnd, out MonitorInfo monitor))
            {
                var size = Marshal.PtrToStructure<MinMaxInfo>(message.LParam);
                size.MaximumPosition = new Point(monitor.Work.Left - monitor.Monitor.Left, monitor.Work.Top - monitor.Monitor.Top);
                size.MaximumSize = new Point(monitor.Work.Right - monitor.Work.Left, monitor.Work.Bottom - monitor.Work.Top);
                Marshal.StructureToPtr(size, message.LParam, false);
            }
            if ((message.Msg == SettingChange || message.Msg == CompositionChanged) && IsHandleCreated)
            {
                if (IsMovingOrSizing)
                {
                    backdropPending = true;
                    compositionPending |= message.Msg == CompositionChanged;
                }
                else ApplyBackdrop(message.Msg == CompositionChanged);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ClearSignals();
                foreach (ChromeSurface surface in chromeSurfaces) surface.Dispose();
                chromeSurfaces.Clear();
            }
            base.Dispose(disposing);
        }

        private static bool TryMonitor(IntPtr window, out MonitorInfo info)
        {
            info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            return GetMonitorInfo(MonitorFromWindow(window, 2), ref info);
        }
    }

    public enum GalleryMaterial { Rail, Paper, Surface, Mat }

    public static class GalleryGlass
    {
        public static bool Enabled(Control view) => view.FindForm() is GalleryWindow window && window.AcrylicEnabled;

        public static void Paint(Control view, Graphics graphics, Rectangle bounds, GalleryMaterial material)
        {
            Fill(graphics, bounds, Tint(Enabled(view), material));
        }

        internal static Color Tint(bool acrylic, GalleryMaterial material) => material switch
        {
            GalleryMaterial.Rail => acrylic ? Color.FromArgb(148, 16, 20, 19) : GalleryTheme.Rail,
            GalleryMaterial.Paper => acrylic ? Color.FromArgb(112, GalleryTheme.Paper) : GalleryTheme.Paper,
            GalleryMaterial.Mat => acrylic ? Color.FromArgb(189, GalleryTheme.Mat) : GalleryTheme.Mat,
            _ => acrylic ? Color.FromArgb(170, GalleryTheme.Surface) : GalleryTheme.Surface
        };

        internal static void Fill(Graphics graphics, Rectangle bounds, Color fill)
        {
            var previous = graphics.CompositingMode;
            graphics.CompositingMode = CompositingMode.SourceCopy;
            using (var brush = new SolidBrush(fill)) graphics.FillRectangle(brush, bounds);
            graphics.CompositingMode = previous;
        }
    }

    public sealed class GalleryGlassLayout : TableLayoutPanel
    {
        public GalleryMaterial Material { get; set; }
        protected override void OnPaintBackground(PaintEventArgs e) => GalleryGlass.Paint(this, e.Graphics, e.ClipRectangle, Material);
    }

    public sealed class GallerySplit : SplitContainer
    {
        protected override void OnPaintBackground(PaintEventArgs e) =>
            GalleryGlass.Paint(this, e.Graphics, e.ClipRectangle, GalleryMaterial.Paper);
    }

    internal static class GalleryCorners
    {
        public static GraphicsPath Path(Rectangle box, int radius)
        {
            int diameter = Math.Min(radius * 2, Math.Min(box.Width, box.Height));
            var path = new GraphicsPath();
            path.AddArc(box.X, box.Y, diameter, diameter, 180, 90);
            path.AddArc(box.Right - diameter, box.Y, diameter, diameter, 270, 90);
            path.AddArc(box.Right - diameter, box.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(box.X, box.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void Clip(Control view, int radius)
        {
            if (view.Width < 2 || view.Height < 2) return;
            // Window regions include native non-client scrollbars as well as the client rectangle.
            using var path = Path(new Rectangle(Point.Empty, view.Size), GalleryTheme.Pixels(view, radius));
            Region previous = view.Region;
            view.Region = new Region(path);
            previous?.Dispose();
        }
    }

    public sealed class GalleryCard : Panel
    {
        protected override void OnControlAdded(ControlEventArgs e)
        {
            base.OnControlAdded(e);
            e.Control.SizeChanged += ClipContent;
            GalleryCorners.Clip(e.Control, 12);
        }

        protected override void OnControlRemoved(ControlEventArgs e)
        {
            e.Control.SizeChanged -= ClipContent;
            base.OnControlRemoved(e);
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            foreach (Control child in Controls) GalleryCorners.Clip(child, 12);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            GalleryGlass.Paint(this, e.Graphics, e.ClipRectangle, GalleryMaterial.Paper);
            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            GalleryTheme.Rounded(e.Graphics, bounds, GalleryTheme.Pixels(this, 13), Color.Empty, BackColor);
        }

        private static void ClipContent(object sender, EventArgs e) => GalleryCorners.Clip((Control)sender, 12);
    }

    public sealed class GalleryImageStage : Control
    {
        private Image image;
        private Bitmap scaled;

        public GalleryImageStage()
        {
            AccessibleRole = AccessibleRole.Graphic;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw, true);
        }

        // The caller owns the source image, including the copy-to-clipboard path.
        public Image Image
        {
            get => image;
            set
            {
                if (ReferenceEquals(image, value)) return;
                image = value;
                ResetScale();
                Invalidate();
            }
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            GalleryCorners.Clip(this, 9);
            ResetScale();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            GalleryCorners.Clip(this, 9);
            ResetScale();
        }

        protected override void OnPaintBackground(PaintEventArgs e) =>
            GalleryGlass.Fill(e.Graphics, e.ClipRectangle, BackColor);

        protected override void OnPaint(PaintEventArgs e)
        {
            if (image != null && ClientSize.Width > 0 && ClientSize.Height > 0)
            {
                if (scaled == null)
                {
                    double scale = Math.Min((double)ClientSize.Width / image.Width, (double)ClientSize.Height / image.Height);
                    scaled = new Bitmap(Math.Max(1, (int)(image.Width * scale)), Math.Max(1, (int)(image.Height * scale)),
                        PixelFormat.Format32bppPArgb);
                    using Graphics render = Graphics.FromImage(scaled);
                    render.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    using var edges = new ImageAttributes();
                    edges.SetWrapMode(WrapMode.TileFlipXY);
                    render.DrawImage(image, new Rectangle(Point.Empty, scaled.Size), 0, 0, image.Width, image.Height,
                        GraphicsUnit.Pixel, edges);
                }
                e.Graphics.DrawImageUnscaled(scaled, (ClientSize.Width - scaled.Width) / 2, (ClientSize.Height - scaled.Height) / 2);
            }
            base.OnPaint(e);
        }

        private void ResetScale() { scaled?.Dispose(); scaled = null; }

        protected override void Dispose(bool disposing)
        {
            if (disposing) ResetScale();
            base.Dispose(disposing);
        }
    }

    public sealed class GalleryCaptionButton : Button
    {
        private const int NcHitTest = 0x0084;
        private const int LeftButtonUp = 0x0202;
        private readonly Color tint;
        private readonly string command;

        private Rectangle Dot
        {
            get
            {
                int diameter = GalleryTheme.Pixels(this, 12);
                return new Rectangle((Width - diameter) / 2, (Height - diameter) / 2, diameter, diameter);
            }
        }

        internal bool ContainsDot(Point point)
        {
            Rectangle dot = Dot;
            double radius = dot.Width / 2.0;
            double x = point.X + 0.5 - dot.Left - radius;
            double y = point.Y + 0.5 - dot.Top - radius;
            return x * x + y * y <= radius * radius;
        }

        public GalleryCaptionButton(string command)
        {
            this.command = command;
            Cursor = Cursors.Hand;
            AccessibleName = command;
            AccessibleRole = AccessibleRole.PushButton;
            tint = command == "关闭窗口" ? Color.FromArgb(255, 95, 87) :
                command == "最小化" ? Color.FromArgb(255, 189, 46) : Color.FromArgb(40, 200, 64);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == NcHitTest && !ContainsDot(PointToClient(GalleryWindow.HitPoint(message.LParam))))
            {
                message.Result = new IntPtr(-1);
                return;
            }
            if (message.Msg == LeftButtonUp && Capture && !ContainsDot(GalleryWindow.HitPoint(message.LParam)))
                Capture = false;
            base.WndProc(ref message);
        }

        protected override void OnClick(EventArgs e)
        {
            Form window = FindForm();
            if (window == null) return;
            if (command == "关闭窗口") window.Close();
            else if (command == "最小化") window.WindowState = FormWindowState.Minimized;
            else window.WindowState = window.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            GalleryGlass.Paint(this, g, ClientRectangle, GalleryMaterial.Rail);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(tint)) g.FillEllipse(brush, Dot);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, ClientRectangle);
        }
    }
}
