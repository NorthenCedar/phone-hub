using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("手机互通")]
[assembly: AssemblyProduct("手机互通")]
[assembly: AssemblyDescription("打开手机图库、文件和剪贴板同步")]

internal static class PhoneHubLauncher
{
    private static readonly Regex SerialPattern = new Regex(@"\A[A-Za-z0-9]{1,64}\z", RegexOptions.CultureInvariant);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            Mutex existingTray;
            if (args.Length == 0 && Mutex.TryOpenExisting("Local\\LanLink.PhoneClipboard.Tray", out existingTray))
            {
                existingTray.Dispose();
                EventWaitHandle openRequest;
                if (EventWaitHandle.TryOpenExisting("Local\\LanLink.PhoneHub.Open", out openRequest))
                {
                    try
                    {
                        AllowSetForegroundWindow(0xFFFFFFFFu);
                        openRequest.Set();
                    }
                    finally { openRequest.Dispose(); }
                    return 0;
                }
            }

            string root = AppDomain.CurrentDomain.BaseDirectory;
            string tray = Path.Combine(root, "PhoneClipboardTray.ps1");
            if (!File.Exists(tray))
                throw new InvalidOperationException("请将手机互通和它的程序文件放在同一目录。");

            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string serial = ReadPhone(args, Path.Combine(local, "NorthCedar.PhoneHub", "phone.serial"));
            string powerShell = Path.Combine(local, "Microsoft", "WindowsApps", "Microsoft.PowerShell_8wekyb3d8bbwe", "pwsh.exe");
            if (!File.Exists(powerShell))
                powerShell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe");
            if (!File.Exists(powerShell))
                throw new InvalidOperationException("手机互通需要 PowerShell 7。请安装后再打开。");

            var start = new ProcessStartInfo
            {
                FileName = powerShell,
                Arguments = "-NoLogo -NoProfile -STA -File \"" + tray + "\" -WirelessDeviceSerial " + serial + " -OpenWindow",
                WorkingDirectory = root,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (Process child = Process.Start(start))
            {
                if (child == null)
                    throw new InvalidOperationException("无法打开手机互通。");
            }
            return 0;
        }
        catch (Exception failure)
        {
            MessageBox.Show(failure.Message, "手机互通", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
    }

    private static string ReadPhone(string[] args, string settings)
    {
        string serial;
        if (args.Length == 0)
        {
            serial = File.Exists(settings) ? File.ReadAllText(settings).Trim() : "";
        }
        else if (args.Length == 2 && args[0].Equals("-WirelessDeviceSerial", StringComparison.OrdinalIgnoreCase))
        {
            serial = args[1];
        }
        else
        {
            throw new InvalidOperationException("启动参数无效，请使用手机互通的桌面图标。");
        }
        if (!SerialPattern.IsMatch(serial))
            throw new InvalidOperationException("请先完成手机配对，再从已设置的桌面图标打开。");

        if (!File.Exists(settings))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settings));
            try
            {
                using (var file = new FileStream(settings, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                using (var text = new StreamWriter(file))
                    text.WriteLine(serial);
            }
            catch (IOException)
            {
                if (!File.Exists(settings)) throw;
            }
        }
        return serial;
    }
}
