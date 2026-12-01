[CmdletBinding()]
param([ValidatePattern('^[A-Za-z0-9]{1,64}$')][string]$WirelessDeviceSerial)

$ErrorActionPreference = 'Stop'
Add-Type -Path (Join-Path $PSScriptRoot 'PhoneHubShell.cs')
$windows = Split-Path -Parent $PSScriptRoot
$exe = (Resolve-Path -LiteralPath (Join-Path $windows '手机互通.exe')).ProviderPath
$icon = (Resolve-Path -LiteralPath (Join-Path $windows 'assets/PhoneHub.ico')).ProviderPath
$desktop = [Environment]::GetFolderPath([Environment+SpecialFolder]::DesktopDirectory)
$programs = [Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)
$desktopLink = Join-Path $desktop '手机互通.lnk'
$startLink = Join-Path $programs '手机互通.lnk'
$shell = New-Object -ComObject WScript.Shell
$backupFolder = Join-Path (Split-Path -Parent $windows) 'work'

if (!$WirelessDeviceSerial -and (Test-Path -LiteralPath $desktopLink)) {
    $oldDesktop = $shell.CreateShortcut($desktopLink)
    if ($oldDesktop.TargetPath -ieq $exe -and $oldDesktop.Arguments -match '-WirelessDeviceSerial\s+(?<serial>[A-Za-z0-9]{1,64})(?=\s|$)') {
        $WirelessDeviceSerial = $Matches.serial
    }
}

foreach ($path in @($desktopLink, $startLink)) {
    $exists = Test-Path -LiteralPath $path
    $shortcut = $shell.CreateShortcut($path)
    if ($exists -and $shortcut.TargetPath -ine $exe) { throw "同名快捷方式指向其他应用，已停止：$path" }
}

foreach ($path in @($desktopLink, $startLink)) {
    $exists = Test-Path -LiteralPath $path
    $shortcut = $shell.CreateShortcut($path)
    $arguments = if ($WirelessDeviceSerial) { "-WirelessDeviceSerial $WirelessDeviceSerial" } else { '' }
    if ($exists -and [PhoneHubIdentity]::ReadShortcutAppId($path) -ceq [PhoneHubIdentity]::AppId -and
        $shortcut.IconLocation -ieq "$icon,0" -and $shortcut.Arguments -ceq $arguments) { continue }
    if ($exists) {
        $null = New-Item -ItemType Directory -Path $backupFolder -Force
        $backup = Join-Path $backupFolder ('手机互通-快捷方式备份-' + [Guid]::NewGuid().ToString('N') + '.lnk')
        Copy-Item -LiteralPath $path -Destination $backup
    }
    $shortcut.TargetPath = $exe
    $shortcut.Arguments = $arguments
    $shortcut.WorkingDirectory = $windows
    $shortcut.IconLocation = "$icon,0"
    $shortcut.Description = '手机照片、文件和剪贴板同步'
    $shortcut.Save()
    [PhoneHubIdentity]::SetShortcut($path)
}

foreach ($path in @($desktopLink, $startLink)) {
    if ([PhoneHubIdentity]::ReadShortcutAppId($path) -cne [PhoneHubIdentity]::AppId) { throw "快捷方式身份校验失败：$path" }
    $path
}
