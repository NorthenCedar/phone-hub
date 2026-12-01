. (Join-Path $PSScriptRoot 'PhoneHotspotSession.ps1')

$phoneNotificationAdb = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../.build-tools/sdk/platform-tools/platform-tools/adb.exe')).ProviderPath

function Read-PhoneNotificationsRaw($Session, [int]$TimeoutMs = 3500) {
    if (!$Session) { return $null }
    if ($Session.Hotspot) {
        if (!(Test-PhoneHotspotReady)) { return $null }
        $memory = [IO.MemoryStream]::new()
        try {
            Invoke-PhoneHotspotRead $Session.Hotspot 9 @() $memory 2MB ([Math]::Max(1.0, $TimeoutMs / 1000.0)) ([Threading.CancellationToken]::None) $null
            return [Text.Encoding]::UTF8.GetString($memory.ToArray())
        } catch {
            return $null
        } finally {
            $memory.Dispose()
        }
    }

    if (!$Session.ProcessId -or !$Session.Selector) { return $null }
    if (!(Get-Process -Id $Session.ProcessId -ErrorAction SilentlyContinue)) { return $null }

    $shellCmd = 'cmd notification list 2>/dev/null | while IFS= read -r k; do [ -n "$k" ] || continue; printf ''\000LLNTF:%s\n'' "$k"; cmd notification get "$k" 2>/dev/null; done'
    $start = [Diagnostics.ProcessStartInfo]::new($phoneNotificationAdb)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [Text.Encoding]::UTF8
    foreach ($arg in (@('-P', $phoneAdbServerPort) + @($Session.Selector) + @('exec-out', 'sh', '-c', $shellCmd))) {
        $start.ArgumentList.Add($arg)
    }

    $process = [Diagnostics.Process]::Start($start)
    try {
        $outputTask = $process.StandardOutput.ReadToEndAsync()
        $errorTask = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit($TimeoutMs)) {
            try { $process.Kill() } catch {}
            return $null
        }
        if ($process.ExitCode -ne 0) { return $null }
        $null = $errorTask.Wait(200)
        if ($outputTask.Wait(500)) { return $outputTask.Result }
        return $null
    } finally {
        if (!$process.HasExited) { try { $process.Kill() } catch {} }
        $process.Dispose()
    }
}
