[CmdletBinding()]
param(
    [ValidatePattern('^[A-Za-z0-9]+$')][string]$WirelessDeviceSerial,
    [switch]$OpenWindow,
    [switch]$StatusOnly
)

$ErrorActionPreference = 'Stop'
$launcher = Join-Path $PSScriptRoot 'Start-PhoneClipboard.ps1'
$filesScript = Join-Path $PSScriptRoot 'PhoneFiles.ps1'
$sessionScript = Join-Path $PSScriptRoot 'PhoneSession.ps1'
$notificationScript = Join-Path $PSScriptRoot 'PhoneNotifications.ps1'
$hotspotSetupScript = Join-Path $PSScriptRoot 'Test-PhoneHotspot.ps1'
. $sessionScript

function Get-ClipboardStatus { (Get-PhoneSyncSession).Status }

if ($StatusOnly) { Get-ClipboardStatus; return }
if (!$WirelessDeviceSerial) { throw '请指定要连接的手机序列号。' }

. (Join-Path $PSScriptRoot 'PhoneHubAppearance.ps1')
$openRequest = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::AutoReset, 'Local\LanLink.PhoneHub.Open')
$created = $false
$instance = [Threading.Mutex]::new($true, 'Local\LanLink.PhoneClipboard.Tray', [ref]$created)
if (!$created) {
    if ($OpenWindow) { $null = $openRequest.Set() }
    $openRequest.Dispose()
    $instance.Dispose()
    return
}

$script:worker = $null
$script:filesWindow = $null
$trayLifetime = [guid]::NewGuid()
$trayStop = [Threading.EventWaitHandle]::new($false, 'ManualReset', ($phoneTrayStopSignalPrefix + $trayLifetime.ToString('N')))
$showFilesSignal = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::AutoReset, ('Local\LanLink.PhoneHub.ShowFiles.' + $trayLifetime.ToString('N')))
$script:quitRequested = $false
$script:connectAfterStop = $false

function Start-WirelessClipboard {
    $script:connectAfterStop = $false
    if ($script:worker -and !$script:worker.HasExited) { return }
    $runningSignal = $null
    if ([Threading.EventWaitHandle]::TryOpenExisting($phoneSyncSignalName, [ref]$runningSignal)) {
        try { $script:connectAfterStop = $runningSignal.WaitOne(0) }
        finally { $runningSignal.Dispose() }
        return
    }
    if ($script:worker) { $script:worker.Dispose(); $script:worker = $null }
    $start = [Diagnostics.ProcessStartInfo]::new([Environment]::ProcessPath)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    foreach ($argument in @('-NoLogo', '-NoProfile', '-File', $launcher, '-WirelessDeviceSerial', $WirelessDeviceSerial,
            '-Reconnect', '-TrayLifetime', $trayLifetime.ToString('D'))) {
        $start.ArgumentList.Add($argument)
    }
    $script:worker = [Diagnostics.Process]::Start($start)
    Set-TrayStatus '正在连接'
}

function Open-PhoneFiles {
    if ($script:filesWindow -and !$script:filesWindow.HasExited) {
        [PhoneHubActivation]::AllowForeground($script:filesWindow.Id)
        $null = $showFilesSignal.Set()
        $script:filesWindow.Refresh()
        if ($script:filesWindow.MainWindowHandle -ne [IntPtr]::Zero) {
            [PhoneHubActivation]::BringForward($script:filesWindow.MainWindowHandle)
        }
        return
    }
    if ($script:filesWindow) { $script:filesWindow.Dispose() }
    [PhoneHubActivation]::AllowAnyForeground()
    $start = [Diagnostics.ProcessStartInfo]::new([Environment]::ProcessPath)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    foreach ($argument in @('-NoLogo', '-NoProfile', '-STA', '-File', $filesScript,
            '-WirelessDeviceSerial', $WirelessDeviceSerial, '-TrayLifetime', $trayLifetime.ToString('D'))) {
        $start.ArgumentList.Add($argument)
    }
    $script:filesWindow = [Diagnostics.Process]::Start($start)
    if ($script:filesWindow) {
        [PhoneHubActivation]::AllowForeground($script:filesWindow.Id)
    }
}

$icon = [Windows.Forms.NotifyIcon]::new()
$trayReadyIcon = [Drawing.Icon]::new($phoneHubIconPath, [Windows.Forms.SystemInformation]::SmallIconSize)
$trayIdleIcon = [Drawing.Icon]::new($phoneHubIdleIconPath, [Windows.Forms.SystemInformation]::SmallIconSize)
$icon.Icon = $trayIdleIcon
$menu = [Windows.Forms.ContextMenuStrip]::new()
$status = $menu.Items.Add('正在检查连接')
$status.Enabled = $false
$browse = $menu.Items.Add('打开手机互通')
$connect = $menu.Items.Add('连接')
$screenshot = $null
try {
    $desktopRuntime = [IO.Path]::GetDirectoryName([Windows.Forms.Form].Assembly.Location)
    $screenshotReferences = @(
        'System.Runtime.dll', 'System.Collections.dll', 'System.Diagnostics.Process.dll',
        'System.ComponentModel.Primitives.dll', 'System.ComponentModel.TypeConverter.dll',
        'System.Windows.Forms.dll', 'System.Windows.Forms.Primitives.dll',
        'System.Drawing.Common.dll', 'System.Drawing.Primitives.dll', 'System.Private.Windows.Core.dll',
        'System.Private.Windows.GdiPlus.dll'
    ) | ForEach-Object {
        $reference = Join-Path $PSHOME "ref/$_"
        if (Test-Path -LiteralPath $reference -PathType Leaf) { $reference } else { Join-Path $desktopRuntime $_ }
    } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf }
    $screenshotReferences += @(
        'WindowsBase.dll', 'PresentationCore.dll', 'PresentationFramework.dll',
        'WindowsFormsIntegration.dll', 'System.Xaml.dll'
    ) | ForEach-Object { Join-Path $desktopRuntime $_ }
    $screenshotSources = @('PhoneScreenshot.cs', 'PhoneScreenshotOverlay.cs', 'PhoneScreenshotEdits.cs', 'PhoneScreenshotTools.cs') |
        ForEach-Object { Join-Path $PSScriptRoot $_ }
    Import-PhoneHubCachedAssembly -Name 'PhoneScreenshot' -SourcePaths $screenshotSources -ReferencedAssemblies $screenshotReferences
    $screenshot = [PhoneScreenshot]::new($icon)
    $capture = $menu.Items.Add('截图')
    $capture.Add_Click({ $screenshot.CaptureFromMenu() })
    $menu.Add_Opening({
        $capture.ToolTipText = if ($screenshot.HotKeyError) { $screenshot.HotKeyError } else { 'QQ 退出后可用 Ctrl+Alt+A' }
    })
} catch { Write-Warning "截图功能启动失败：$($_.Exception.Message)" }
$notificationHost = $null
$notificationTracker = $null
$notifyToggle = $null
try {
    $desktopRuntime = [IO.Path]::GetDirectoryName([Windows.Forms.Form].Assembly.Location)
    $notificationReferences = @(
        'System.Runtime.dll', 'System.Collections.dll', 'System.Text.RegularExpressions.dll',
        'System.Threading.Thread.dll', 'System.ComponentModel.Primitives.dll', 'System.ComponentModel.TypeConverter.dll',
        'System.Windows.Forms.dll', 'System.Windows.Forms.Primitives.dll',
        'System.Drawing.Common.dll', 'System.Drawing.Primitives.dll', 'System.Private.Windows.Core.dll',
        'System.Private.Windows.GdiPlus.dll'
    ) | ForEach-Object {
        $reference = Join-Path $PSHOME "ref/$_"
        if (Test-Path -LiteralPath $reference -PathType Leaf) { $reference } else { Join-Path $desktopRuntime $_ }
    } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf }
    $notificationSources = @('PhoneNotificationParser.cs', 'PhoneNotificationToast.cs') |
        ForEach-Object { Join-Path $PSScriptRoot $_ }
    Import-PhoneHubCachedAssembly -Name 'PhoneNotifications' -SourcePaths $notificationSources -ReferencedAssemblies $notificationReferences
    $notificationHost = [PhoneNotificationHost]::new()
    $notificationTracker = [PhoneNotificationTracker]::new()
    $notifyToggle = [Windows.Forms.ToolStripMenuItem]::new('消息弹窗同步')
    $notifyToggle.CheckOnClick = $true
    $notifyToggle.Checked = $true
    $notifyToggle.ToolTipText = '同步手机短信、验证码、微信和 QQ 等消息弹窗'
    $notifyToggle.Add_CheckedChanged({
        if ($notificationTracker) { $notificationTracker.Reset() }
    })
    $null = $menu.Items.Add($notifyToggle)
    $recentMenu = $menu.Items.Add('最近消息')
    $recentMenu.ToolTipText = '查看本次运行期间同步的最近 15 条消息（仅存内存）'
    $recentMenu.Add_Click({ $notificationHost.ShowHistory() })
    $notificationHost.add_HistoryChanged([Action]{
        $count = $notificationHost.HistoryCount
        $recentMenu.Text = if ($count -gt 0) { "最近消息 ($count)" } else { '最近消息' }
    })
} catch { Write-Warning "消息弹窗同步启动失败：$($_.Exception.Message)" }
$hotspotSetup = $menu.Items.Add('插 USB 一键拉起热点组件')
$hotspotSetup.ToolTipText = '电脑连手机热点并插上 USB 后点击，自动部署并配对手机端热点组件'
$quit = $menu.Items.Add('退出手机互通')
$icon.ContextMenuStrip = $menu
$context = [Windows.Forms.ApplicationContext]::new()
$timer = [Windows.Forms.Timer]::new()
$timer.Interval = 90
$statusSpace = [runspacefactory]::CreateRunspace()
$notificationSpace = [runspacefactory]::CreateRunspace()
$script:probe = $null
$script:nextProbe = [DateTime]::UtcNow
$script:currentSession = $null
$script:currentSessionKey = ''
$script:notifyJob = $null
$script:nextNotify = [DateTime]::UtcNow
$script:hotspotSetupJob = $null

function Set-TrayStatus([string]$Label) {
    if ($script:worker -and $script:worker.HasExited) {
        if ($Label -eq '未连接' -and $script:worker.ExitCode) { $Label = '未连接，请检查手机的无线调试' }
        $script:worker.Dispose()
        $script:worker = $null
    }
    if ($Label -eq '未连接' -and $script:worker) { $Label = '正在连接' }
    $connected = $Label -like '*已连接'
    $status.Text = $Label
    $icon.Text = "手机互通 · $Label"
    $icon.Icon = if ($connected) { $trayReadyIcon } else { $trayIdleIcon }
    $connect.Enabled = $Label -like '未连接*'
}

function Update-TrayStatus {
    if ($script:probe) {
        if (!$script:probe.Ticket.IsCompleted) { return }
        $done = $script:probe
        $script:probe = $null
        try {
            $result = $done.Worker.EndInvoke($done.Ticket)
            $session = $result[0]
            $label = if ($session -is [Collections.IDictionary]) { [string]$session.Status } else { [string]$session }
            Set-TrayStatus $label
            if ($session -is [Collections.IDictionary] -and ($session.ProcessId -or $session.Hotspot)) {
                $key = "$label|$($session.ProcessId)|$(if ($session.Hotspot) { $session.PeerAddress } else { '' })"
                if ($key -cne $script:currentSessionKey) {
                    $script:currentSessionKey = $key
                    if ($notificationTracker) { $notificationTracker.Reset() }
                }
                $script:currentSession = $session
            } else {
                if ($script:currentSessionKey) {
                    $script:currentSessionKey = ''
                    if ($notificationTracker) { $notificationTracker.Reset() }
                }
                $script:currentSession = $null
            }
        } catch {
            Set-TrayStatus '暂时无法读取连接状态'
            $script:currentSession = $null
        }
        finally { $done.Worker.Dispose() }
    }
    if ([DateTime]::UtcNow -lt $script:nextProbe) { return }

    # CIM and TCP queries can take seconds, so only publish results on the menu thread.
    $job = [PowerShell]::Create()
    $job.Runspace = $statusSpace
    $null = $job.AddScript(@'
param($SessionScript)
$ErrorActionPreference = 'Stop'
. $SessionScript
Get-PhoneSyncSession
'@).AddArgument($sessionScript)
    try { $script:probe = @{ Worker = $job; Ticket = $job.BeginInvoke() } }
    catch { $job.Dispose(); throw }
    $pollDelay = if ($status.Text -in @('正在检查连接', '正在连接', '等待连接')) { 800 } else { 2500 }
    $script:nextProbe = [DateTime]::UtcNow.AddMilliseconds($pollDelay)
}

function Update-PhoneNotifications {
    if (!$notificationHost -or !$notificationTracker) { return }
    if ($script:notifyJob) {
        if (!$script:notifyJob.Ticket.IsCompleted) { return }
        $done = $script:notifyJob
        $script:notifyJob = $null
        try {
            $result = $done.Worker.EndInvoke($done.Ticket)
            if ($notifyToggle.Checked -and $script:currentSessionKey -ceq $done.SessionKey -and $result.Count -gt 0 -and $null -ne $result[0]) {
                $parsed = [PhoneNotificationParser]::ParseBatch([string]$result[0])
                $fresh = $notificationTracker.Update($parsed)
                foreach ($item in $fresh) {
                    $notificationHost.Show($item)
                }
            }
        } catch {}
        finally { $done.Worker.Dispose() }
    }
    if (!$notifyToggle.Checked -or !$script:currentSession -or [DateTime]::UtcNow -lt $script:nextNotify) { return }

    $sessionSnapshot = $script:currentSession
    $sessionKey = $script:currentSessionKey
    $job = [PowerShell]::Create()
    $job.Runspace = $notificationSpace
    $null = $job.AddScript(@'
param($NotificationScript, $Session)
$ErrorActionPreference = 'Stop'
. $NotificationScript
Read-PhoneNotificationsRaw $Session 3000
'@).AddArgument($notificationScript).AddArgument($sessionSnapshot)
    try { $script:notifyJob = @{ Worker = $job; Ticket = $job.BeginInvoke(); SessionKey = $sessionKey } }
    catch { $job.Dispose(); return }
    $script:nextNotify = [DateTime]::UtcNow.AddMilliseconds(1200)
}

function Start-HotspotSetup {
    if ($script:hotspotSetupJob) { return }
    if (!(Test-Path -LiteralPath $hotspotSetupScript -PathType Leaf)) {
        [Windows.Forms.MessageBox]::Show('找不到热点部署脚本 Test-PhoneHotspot.ps1。', '手机互通', 'OK', 'Warning') | Out-Null
        return
    }
    $start = [Diagnostics.ProcessStartInfo]::new([Environment]::ProcessPath)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [Text.Encoding]::UTF8
    $start.StandardErrorEncoding = [Text.Encoding]::UTF8
    $cmd = "[Console]::OutputEncoding = [Text.Encoding]::UTF8; & '$($hotspotSetupScript.Replace("'", "''"))' -Mode Setup"
    foreach ($argument in @('-NoLogo', '-NoProfile', '-Command', $cmd)) {
        $start.ArgumentList.Add($argument)
    }
    try {
        $proc = [Diagnostics.Process]::Start($start)
        $script:hotspotSetupJob = @{
            Process = $proc
            OutTask = $proc.StandardOutput.ReadToEndAsync()
            ErrTask = $proc.StandardError.ReadToEndAsync()
        }
        $hotspotSetup.Enabled = $false
        $hotspotSetup.Text = '正在通过 USB 拉起热点组件…'
        $icon.ShowBalloonTip(3000, '手机互通', '正在通过 USB 拉起手机端热点组件，请稍候…', [Windows.Forms.ToolTipIcon]::Info)
    } catch {
        [Windows.Forms.MessageBox]::Show("无法启动热点组件部署：$($_.Exception.Message)", '手机互通', 'OK', 'Warning') | Out-Null
    }
}

function Update-HotspotSetup {
    $job = $script:hotspotSetupJob
    if (!$job -or !$job.Process.HasExited) { return }
    $script:hotspotSetupJob = $null
    $hotspotSetup.Enabled = $true
    $hotspotSetup.Text = '插 USB 一键拉起热点组件'
    $code = $job.Process.ExitCode
    $stdout = ''
    $stderr = ''
    try {
        if ($job.OutTask.Wait(500)) { $stdout = $job.OutTask.Result }
        if ($job.ErrTask.Wait(500)) { $stderr = $job.ErrTask.Result }
    } catch {}
    finally { $job.Process.Dispose() }

    if ($code -eq 0) {
        $icon.ShowBalloonTip(4000, '手机互通', '手机端热点组件已就绪并完成配对，现在可以拔掉 USB 线。', [Windows.Forms.ToolTipIcon]::Info)
        $script:nextProbe = [DateTime]::UtcNow
        Start-WirelessClipboard
    } else {
        $raw = ($stderr + "`n" + $stdout).Trim()
        $lines = @($raw -split '\r?\n' | Where-Object { $_ -and $_ -notmatch '^\s*(At line:|所在位置|\+|CategoryInfo|FullyQualifiedErrorId)' })
        $detail = if ($lines.Count) { ($lines | Select-Object -First 4) -join "`n" } else { "退出码 $code" }
        [Windows.Forms.MessageBox]::Show(
            "拉起热点组件失败，请确认电脑已连接手机热点且手机已插上 USB 并开启 USB 调试：`n`n$detail",
            '手机互通', 'OK', 'Warning') | Out-Null
    }
}

function Open-Hub {
    Open-PhoneFiles
    Start-WirelessClipboard
}

$timer.Add_Tick({
    if ($openRequest.WaitOne(0)) { Open-Hub }
    if ($script:connectAfterStop) { Start-WirelessClipboard }
    Update-TrayStatus
    Update-PhoneNotifications
    Update-HotspotSetup
})
$browse.Add_Click({ Open-Hub })
$icon.Add_MouseClick({
    param($sender, $mouse)
    if ($mouse.Button -eq [Windows.Forms.MouseButtons]::Left) { Open-Hub }
})
$connect.Add_Click({ Start-WirelessClipboard })
$hotspotSetup.Add_Click({ Start-HotspotSetup })
$quit.Add_Click({
    $script:quitRequested = $true
    $context.ExitThread()
})

try {
    $statusSpace.Open()
    $notificationSpace.Open()
    Set-TrayStatus '正在检查连接'
    $icon.Visible = $true
    if ($OpenWindow) { Open-PhoneFiles }
    Start-WirelessClipboard
    Update-TrayStatus
    $timer.Start()
    [Windows.Forms.Application]::Run($context)
} finally {
    $timer.Stop()
    if ($screenshot) { $screenshot.Dispose() }
    if ($notificationHost) { $notificationHost.Dispose() }
    $menu.Close()
    $icon.Visible = $false
    $icon.ContextMenuStrip = $null
    $icon.Dispose()
    $menu.Dispose()
    $timer.Dispose()
    $openRequest.Dispose()
    $trayReadyIcon.Dispose()
    $trayIdleIcon.Dispose()
    $context.Dispose()
    if ($script:quitRequested) {
        $null = $trayStop.Set()
        & $launcher -Stop | Out-Null
    }
    $trayStop.Dispose()
    $showFilesSignal.Dispose()
    if ($script:filesWindow) {
        if (!$script:filesWindow.HasExited -and !$script:filesWindow.WaitForExit(1200)) {
            if (!$script:filesWindow.CloseMainWindow()) { $script:filesWindow.Kill() }
        }
        $script:filesWindow.Dispose()
    }
    if ($script:worker) { $script:worker.Dispose() }
    if ($script:hotspotSetupJob) {
        if (!$script:hotspotSetupJob.Process.HasExited) { try { $script:hotspotSetupJob.Process.Kill() } catch {} }
        $script:hotspotSetupJob.Process.Dispose()
    }
    if ($script:probe) { $script:probe.Worker.Dispose() }
    if ($script:notifyJob) { $script:notifyJob.Worker.Dispose() }
    $statusSpace.Dispose()
    $notificationSpace.Dispose()
    $instance.Dispose()
}
