[CmdletBinding()]
param(
    [ValidateSet('Baseline','P0-idle','P0-clipboard','P1-file','P2-notifications','A4-offline','A5-uninstalled')]
    [string]$Stage = 'Baseline',
    [string]$SaveBaseline,
    [string]$CompareBaseline,
    [ValidateRange(0, 600)][int]$SampleSeconds = 0,
    [switch]$TunProbe,
    [string]$AndroidAdb
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'NetworkPolicy.ps1')
$data = Join-Path $env:LOCALAPPDATA 'LanLinkWiFi'
$protected = @('0.0.0.0/0','0.0.0.0/1','128.0.0.0/1')
$routes = @(Get-NetRoute -AddressFamily IPv4 -PolicyStore ActiveStore |
    Where-Object DestinationPrefix -In $protected |
    Sort-Object DestinationPrefix, InterfaceIndex, NextHop, RouteMetric |
    Select-Object DestinationPrefix, InterfaceIndex, InterfaceAlias, NextHop, RouteMetric, Protocol)
$routeJson = ConvertTo-Json -InputObject $routes -Depth 4 -Compress

"LanLink $Stage $(Get-Date -Format o)"
'IPv4 forwarding interfaces (ActiveStore, current Windows network compartment)'
(Get-NetIPInterface -AddressFamily IPv4 -PolicyStore ActiveStore |
    Sort-Object InterfaceIndex | Format-Table InterfaceIndex, InterfaceAlias, Forwarding, ConnectionState | Out-String).TrimEnd()

'(Get-NetIPInterface -AddressFamily IPv4 | Where-Object Forwarding -eq ''Enabled'').Count'
$until = [DateTime]::UtcNow.AddSeconds($SampleSeconds)
$samples = 0
$peak = 0
$peakBlocked = 0
$exceptions = @()
do {
    $state = Read-LanLinkNetworkState
    $count = $state.enabled.Count
    $count
    $samples++
    $peak = [Math]::Max($peak, $count)
    $peakBlocked = [Math]::Max($peakBlocked, $state.blocking.Count)
    if ($state.exception -and $state.exception -notin $exceptions) { $exceptions += $state.exception }
    if ([DateTime]::UtcNow -ge $until) { break }
    Start-Sleep -Milliseconds 750
} while ($true)
"A1.snapshot_samples=$samples max_enabled=$peak max_disallowed=$peakBlocked exceptions=$($exceptions -join ',')"

'Get-NetRoute -DestinationPrefix ''0.0.0.0/0'''
($routes | Where-Object DestinationPrefix -eq '0.0.0.0/0' | Format-Table InterfaceAlias, InterfaceIndex, NextHop, RouteMetric | Out-String).TrimEnd()
'IPv4 default and split-default routes (ActiveStore, JSON)'
$routeJson
if ($SaveBaseline) {
    Set-Content -LiteralPath $SaveBaseline -Value $routeJson -Encoding utf8NoBOM
    "A2.baseline_saved=$SaveBaseline"
}
if ($CompareBaseline) {
    $baseline = (Get-Content -LiteralPath $CompareBaseline -Raw).Trim()
    $baselineRoutes = ConvertFrom-Json -InputObject $baseline -NoEnumerate
    $baselineJson = ConvertTo-Json -InputObject $baselineRoutes -Depth 4 -Compress
    "A2.same_TUN_baseline_equal=$($baselineJson -ceq $routeJson)"
    if ($baselineJson -cne $routeJson) { "A2.before=$baseline" }
}

$scripts = @((Join-Path $PSScriptRoot 'desktop.py'), (Join-Path $data 'app/desktop.py'))
$app = @(Get-CimInstance Win32_Process -Filter "Name='python.exe' OR Name='pythonw.exe'" | Where-Object {
    $command = $_.CommandLine
    @($scripts | Where-Object { $command -and $command.IndexOf($_, [StringComparison]::OrdinalIgnoreCase) -ge 0 }).Count -gt 0
})
$ids = @($app | ForEach-Object ProcessId)
"Windows installed user app=$(Test-Path -LiteralPath (Join-Path $data 'app/desktop.py'))"
"Windows app data=$(Test-Path -LiteralPath $data)"
"Source checkout=$(Test-Path -LiteralPath (Join-Path $PSScriptRoot 'desktop.py'))"
"Windows app process IDs=$($ids -join ',')"
if ($ids.Count) {
    'Windows app TCP connections and listeners'
    (Get-NetTCPConnection -ErrorAction SilentlyContinue | Where-Object OwningProcess -In $ids |
        Format-Table LocalAddress, LocalPort, RemoteAddress, RemotePort, State, OwningProcess | Out-String).TrimEnd()
    'Windows app UDP endpoints'
    (Get-NetUDPEndpoint -ErrorAction SilentlyContinue | Where-Object OwningProcess -In $ids |
        Format-Table LocalAddress, LocalPort, OwningProcess | Out-String).TrimEnd()
} else { 'Windows app TCP/UDP endpoints=none (app process absent)' }
$matchingServices = @(Get-CimInstance Win32_Service | Where-Object { $_.Name -like '*LanLinkWiFi*' -or $_.PathName -like '*LanLinkWiFi*' })
$matchingDrivers = @(Get-CimInstance Win32_SystemDriver | Where-Object { $_.Name -like '*LanLinkWiFi*' -or $_.PathName -like '*LanLinkWiFi*' })
$matchingAdapters = @(Get-NetAdapter -IncludeHidden | Where-Object { $_.Name -like '*LanLinkWiFi*' -or $_.InterfaceDescription -like '*LanLinkWiFi*' })
"LanLink services=$($matchingServices.Count) drivers=$($matchingDrivers.Count) adapters=$($matchingAdapters.Count)"
'Android package=org.lanlink.wifi; expected phone sockets=Wi-Fi IPv4 TCP/47810, UDP discovery/47811 while active; inspect on device'
if ($AndroidAdb) {
    $adb = (Resolve-Path -LiteralPath $AndroidAdb).ProviderPath
    $devices = @(& $adb devices | Where-Object { $_ -match '^\S+\s+device\s*$' })
    if ($LASTEXITCODE -or $devices.Count -ne 1) { throw 'Connect exactly one already-authorized Android device.' }
    $serial = ($devices[0] -split '\s+')[0]
    $package = @(& $adb -s $serial shell pm path org.lanlink.wifi | Where-Object { $_ -like 'package:*' })
    "Android installed=$($package.Count -gt 0)"
    if ($package.Count) {
        "Android release=$(& $adb -s $serial shell getprop ro.build.version.release)"
        $service = @(& $adb -s $serial shell dumpsys activity services org.lanlink.wifi)
        if ($LASTEXITCODE) { throw 'Could not inspect the Android app service.' }
        "Android foreground service=$(@($service | Where-Object { $_ -match 'isForeground=true' }).Count -gt 0)"
    }
}

if ($TunProbe) {
    function Start-CurlProbe([string]$Url, [string[]]$Routing) {
        $start = [Diagnostics.ProcessStartInfo]::new((Get-Command curl.exe).Source)
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        foreach ($argument in (@('-q','--ipv4','--silent','--show-error','--output','NUL','--write-out',"http=%{http_code}`n",'--connect-timeout','3','--max-time','7') + $Routing + $Url)) {
            $start.ArgumentList.Add($argument)
        }
        [Diagnostics.Process]::Start($start)
    }

    $tun = @($routes | Where-Object InterfaceAlias -eq 'Mihomo')
    "A3.Mihomo_route_detected=$($tun.Count -gt 0)"
    $cpuBefore = @(Get-Process -Name verge-mihomo -ErrorAction SilentlyContinue | Sort-Object Id | Select-Object Id, CPU)
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $direct = Start-CurlProbe 'https://www.baidu.com' @('--noproxy','*')
    $proxy = Start-CurlProbe 'https://www.gstatic.com/generate_204' @('--noproxy','none','--proxy','http://127.0.0.1:7897')
    Start-Sleep -Milliseconds ([Math]::Max(0, 5000 - $watch.ElapsedMilliseconds))
    $cpuAfter = @(Get-Process -Name verge-mihomo -ErrorAction SilentlyContinue | Sort-Object Id | Select-Object Id, CPU)
    $watch.Stop()
    foreach ($probe in @(@{ process = $direct; label = 'curl direct https://www.baidu.com' },
                         @{ process = $proxy; label = 'curl proxy http://127.0.0.1:7897 https://www.gstatic.com/generate_204' })) {
        $probe.label
        $process = $probe.process
        $process.WaitForExit()
        $process.StandardOutput.ReadToEnd().TrimEnd()
        $stderr = $process.StandardError.ReadToEnd().TrimEnd()
        if ($stderr) { $stderr }
        "curl_exit=$($process.ExitCode)"
        $process.Dispose()
    }
    if ($cpuBefore.Count -eq 0 -or ($cpuBefore.Id -join ',') -ne ($cpuAfter.Id -join ',') -or
        @(@($cpuBefore + $cpuAfter) | Where-Object { $null -eq $_.CPU }).Count) {
        'A3.mihomo_CPU_delta=unavailable (process absent, changed, or access restricted)'
    } else {
        $elapsed = $watch.Elapsed.TotalSeconds
        $delta = ($cpuAfter.CPU | Measure-Object -Sum).Sum - ($cpuBefore.CPU | Measure-Object -Sum).Sum
        "A3.mihomo_CPU_delta_seconds={0:F3} wall_seconds={1:F3} pid={2}" -f $delta, $elapsed, ($cpuBefore.Id -join ',')
    }

    $logFolder = Join-Path $env:APPDATA 'io.github.clash-verge-rev.clash-verge-rev/logs/sidecar'
    $latest = Get-ChildItem -LiteralPath $logFolder -Filter '*.log' -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
    if (!$latest) {
        'A3.reject_loopback=unavailable (no readable sidecar log found)'
    } else {
        try {
            $share = [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete
            $stream = [IO.File]::Open($latest.FullName, [IO.FileMode]::Open, [IO.FileAccess]::Read, $share)
            try {
                $reader = [IO.StreamReader]::new($stream)
                $hits = 0
                while ($null -ne ($line = $reader.ReadLine())) {
                    if ($line.Contains('reject loopback', [StringComparison]::OrdinalIgnoreCase)) { $hits++ }
                }
                "A3.reject_loopback=$hits latest_sidecar=$($latest.Name)"
            } finally { $stream.Dispose() }
        } catch { 'A3.reject_loopback=unavailable (latest log could not be read)' }
    }
}
