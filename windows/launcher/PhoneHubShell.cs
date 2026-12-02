using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

public static class PhoneHubIdentity
{
    public const string AppId = "NorthCedar.PhoneHub";
    private static readonly Guid AppModel = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
    private static readonly Guid ShellLink = new Guid("00021401-0000-0000-C000-000000000046");

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid Format;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Type, Reserved1, Reserved2, Reserved3;
        public IntPtr Value, Extra;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SetCurrentProcessExplicitAppUserModelID(string id);

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr window, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern void SHChangeNotify(uint eventId, uint flags, string first, IntPtr second);

    public static void SetWindow(IntPtr window, string executable, string icon)
    {
        IPropertyStore store = WindowStore(window);
        try
        {
            Write(store, 2, "\"" + executable + "\"");
            Write(store, 3, icon + ",0");
            Write(store, 4, "手机互通");
            Write(store, 5, AppId);
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    public static void SetShortcut(string file)
    {
        object link = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellLink, true));
        try
        {
            var persistence = (IPersistFile)link;
            persistence.Load(file, 2);
            var store = (IPropertyStore)link;
            Write(store, 5, AppId);
            Marshal.ThrowExceptionForHR(store.Commit());
            persistence.Save(file, true);
        }
        finally { Marshal.ReleaseComObject(link); }
        SHChangeNotify(0x00002000, 5, file, IntPtr.Zero);
    }

    public static string ReadShortcutAppId(string file)
    {
        object link = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellLink, true));
        try
        {
            ((IPersistFile)link).Load(file, 0);
            return Read((IPropertyStore)link, 5);
        }
        finally { Marshal.ReleaseComObject(link); }
    }

    public static string ReadWindowProperty(IntPtr window, uint id)
    {
        IPropertyStore store = WindowStore(window);
        try { return Read(store, id); }
        finally { Marshal.ReleaseComObject(store); }
    }

    private static IPropertyStore WindowStore(IntPtr window)
    {
        Guid id = typeof(IPropertyStore).GUID;
        IPropertyStore store;
        Marshal.ThrowExceptionForHR(SHGetPropertyStoreForWindow(window, ref id, out store));
        return store;
    }

    private static void Write(IPropertyStore store, uint id, string text)
    {
        var key = new PropertyKey { Format = AppModel, Id = id };
        var value = new PropVariant { Type = 31, Value = Marshal.StringToCoTaskMemUni(text) };
        try { Marshal.ThrowExceptionForHR(store.SetValue(ref key, ref value)); }
        finally { PropVariantClear(ref value); }
    }

    private static string Read(IPropertyStore store, uint id)
    {
        var key = new PropertyKey { Format = AppModel, Id = id };
        PropVariant value;
        Marshal.ThrowExceptionForHR(store.GetValue(ref key, out value));
        try { return value.Type == 31 ? Marshal.PtrToStringUni(value.Value) : null; }
        finally { PropVariantClear(ref value); }
    }
}

public static class PhoneHubActivation
{
    private static readonly IntPtr HwndTopMost = new IntPtr(-1);
    private static readonly IntPtr HwndNoTopMost = new IntPtr(-2);
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpShowWindow = 0x0040;

    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint processId);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    public static void AllowForeground(int processId)
    {
        if (processId > 0) AllowSetForegroundWindow((uint)processId);
    }

    public static void AllowAnyForeground()
    {
        AllowSetForegroundWindow(0xFFFFFFFFu);
    }

    public static void BringForward(IntPtr window)
    {
        if (window == IntPtr.Zero) return;
        if (IsIconic(window)) ShowWindowAsync(window, 9);
        SetWindowPos(window, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
        SetWindowPos(window, HwndNoTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
        SetForegroundWindow(window);
    }
}
