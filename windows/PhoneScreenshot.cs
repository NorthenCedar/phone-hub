using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

public sealed class PhoneScreenshot : IDisposable
{
    private const int KeyboardLowLevel = 13;
    private const int KeyUpFlag = 0x80;
    private readonly NotifyIcon icon;
    private readonly Control dispatcher = new Control();
    private readonly HookProc keyboardCallback;
    private readonly int sessionId;
    private IntPtr hook;
    private bool handledA;
    private bool handledEscape;
    private bool pending;
    private volatile CaptureOverlay overlay;

    public PhoneScreenshot(NotifyIcon icon)
    {
        this.icon = icon;
        using (var process = Process.GetCurrentProcess())
            sessionId = process.SessionId;
        _ = dispatcher.Handle;
        keyboardCallback = OnKeyboard;
        hook = SetWindowsHookEx(KeyboardLowLevel, keyboardCallback, GetModuleHandle(null), 0);
        HotKeyError = hook == IntPtr.Zero ? $"无法启用截图快捷键（Windows 错误 {Marshal.GetLastWin32Error()}）" : null;
    }

    public string HotKeyError { get; }

    private bool IsQqRunning()
    {
        try
        {
            var processes = Process.GetProcessesByName("QQ");
            try
            {
                foreach (var process in processes)
                    if (process.SessionId == sessionId)
                        return true;
                return false;
            }
            finally
            {
                foreach (var process in processes)
                    process.Dispose();
            }
        }
        catch (Exception) { return true; }
    }

    private static bool IsDown(Keys key) => (GetAsyncKeyState((int)key) & 0x8000) != 0;

    private IntPtr OnKeyboard(int code, IntPtr message, IntPtr data)
    {
        if (code == 0)
        {
            int key = Marshal.ReadInt32(data);
            bool released = (Marshal.ReadInt32(data, 8) & KeyUpFlag) != 0;
            if (key == (int)Keys.Escape)
            {
                if (handledEscape)
                {
                    handledEscape = !released;
                    return (IntPtr)1;
                }
                var active = overlay;
                if (!released && active != null && !active.HasModalDialog)
                {
                    handledEscape = true;
                    dispatcher.BeginInvoke((Action)(() => overlay?.HandleEscape()));
                    return (IntPtr)1;
                }
            }
            else if (key == (int)Keys.A)
            {
                if (handledA)
                {
                    handledA = !released;
                    return (IntPtr)1;
                }
                if (!released && IsDown(Keys.ControlKey) && IsDown(Keys.Menu) && !IsDown(Keys.ShiftKey)
                    && !IsDown(Keys.LWin) && !IsDown(Keys.RWin) && !IsQqRunning())
                {
                    QueueCapture(fromShortcut: true);
                    handledA = true;
                    return (IntPtr)1;
                }
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    public void CaptureFromMenu() => QueueCapture(fromShortcut: false);

    private void QueueCapture(bool fromShortcut)
    {
        if (pending || overlay != null)
            return;

        pending = true;
        dispatcher.BeginInvoke((Action)(() =>
        {
            pending = false;
            if (!fromShortcut || !IsQqRunning())
                Capture();
        }));
    }

    private void Capture()
    {
        if (overlay != null)
            return;

        try
        {
            Screen[] screens = Screen.AllScreens;
            Rectangle desktop = SystemInformation.VirtualScreen;
            if (desktop.IsEmpty || (long)desktop.Width * desktop.Height > 80000000)
                throw new InvalidOperationException("当前屏幕范围无法截图。");

            using (var image = new Bitmap(desktop.Width, desktop.Height, PixelFormat.Format32bppRgb))
            {
                using (var graphics = Graphics.FromImage(image))
                {
                    foreach (var screen in screens)
                    {
                        var bounds = screen.Bounds;
                        graphics.CopyFromScreen(bounds.X, bounds.Y, bounds.X - desktop.X,
                            bounds.Y - desktop.Y, bounds.Size);
                    }
                }

                using (var picker = new CaptureOverlay(image, desktop, GetVisibleWindows(desktop)))
                {
                    overlay = picker;
                    if (picker.ShowDialog() == DialogResult.OK)
                    {
                        using (var region = picker.RenderResult())
                            CopyScreenshot(region);
                    }
                }
            }
        }
        catch (Exception error) { Report("截图未完成", error); }
        finally { overlay = null; }
    }

    private void CopyScreenshot(Bitmap image)
    {
        using var png = new MemoryStream();
        var clipboard = ScreenshotClipboardData(image, png);
        try
        {
            Clipboard.SetDataObject(clipboard, true, 6, 50);
        }
        catch (ExternalException error) { Report("无法复制截图", error); }
    }

    private static DataObject ScreenshotClipboardData(Bitmap image, MemoryStream png)
    {
        image.Save(png, ImageFormat.Png);
        png.Position = 0;
        var clipboard = new DataObject();
        clipboard.SetData("PNG", false, png);
        clipboard.SetImage(image);
        return clipboard;
    }

    private void Report(string title, Exception error)
    {
        if (icon.Visible)
            icon.ShowBalloonTip(3200, title, error.Message, ToolTipIcon.Warning);
    }

    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExLayered = 0x00080000;
    private const int WsExNoActivate = 0x08000000;
    private const uint LwaAlpha = 0x00000002;

    private static List<Rectangle> GetVisibleWindows(Rectangle desktop)
    {
        var windows = new List<Rectangle>();
        var name = new StringBuilder(64);
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || IsIconic(window))
                return true;
            if (GetWindowAttribute(window, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;
            int exStyle = GetWindowLong(window, GwlExStyle);
            if ((exStyle & WsExTransparent) != 0)
                return true;
            if ((exStyle & (WsExToolWindow | WsExNoActivate)) == (WsExToolWindow | WsExNoActivate))
                return true;
            if ((exStyle & WsExLayered) != 0 &&
                GetLayeredWindowAttributes(window, out uint _, out byte alpha, out uint flags) &&
                (flags & LwaAlpha) != 0 && alpha == 0)
                return true;
            name.Clear();
            GetClassName(window, name, name.Capacity);
            switch (name.ToString())
            {
                case "Progman":
                case "WorkerW":
                case "Shell_TrayWnd":
                case "Shell_SecondaryTrayWnd":
                case "tooltips_class32":
                    return true;
            }
            if (GetFrameBounds(window, 9, out var rect, 16) != 0 && !GetWindowRect(window, out rect))
                return true;
            var bounds = Rectangle.Intersect(desktop, Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom));
            if (bounds.Width > 0 && bounds.Height > 0)
            {
                bounds.Offset(-desktop.X, -desktop.Y);
                windows.Add(bounds);
            }
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    public void Dispose()
    {
        if (hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }
        overlay?.Close();
        dispatcher.Dispose();
    }

    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    private delegate bool EnumProc(IntPtr window, IntPtr data);
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowsHookExW")]
    private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect bounds);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint key, out byte alpha, out uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int size);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int GetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int GetFrameBounds(IntPtr hwnd, int attribute, out Rect bounds, int size);
}
