Add-Type -AssemblyName System.Windows.Forms, System.Drawing
. (Join-Path $PSScriptRoot 'PhoneHubCache.ps1')

if (!('PhoneHubIdentity' -as [type])) {
    Import-PhoneHubCachedAssembly -Name 'PhoneHubShell' -SourcePaths @((Join-Path $PSScriptRoot 'launcher/PhoneHubShell.cs'))
}

$null = [PhoneHubIdentity]::SetCurrentProcessExplicitAppUserModelID([PhoneHubIdentity]::AppId)
$null = [Windows.Forms.Application]::SetHighDpiMode([Windows.Forms.HighDpiMode]::PerMonitorV2)
[Windows.Forms.Application]::EnableVisualStyles()

$phoneHubIconPath = Join-Path $PSScriptRoot 'assets/PhoneHub.ico'
$phoneHubIdleIconPath = Join-Path $PSScriptRoot 'assets/PhoneHubIdle.ico'
$phoneHubExecutablePath = Join-Path $PSScriptRoot '手机互通.exe'
