[CmdletBinding()]
param(
    [string]$Scrcpy = (Join-Path $PSScriptRoot '../work/oppo-research/scrcpy/scrcpy-win64-v5.0.1/scrcpy.exe'),
    [string]$Adb = (Join-Path $PSScriptRoot '../.build-tools/sdk/platform-tools/platform-tools/adb.exe'),
    [ValidatePattern('^[A-Za-z0-9]+$')][string]$WirelessDeviceSerial,
    [ValidateRange(0, 3600)][int]$Seconds = 0,
    [ValidateNotNullOrEmpty()][string]$ProbeText,
    [switch]$Reconnect,
    [guid]$TrayLifetime,
    [switch]$Stop
)

$ErrorActionPreference = 'Stop'
$signalName = 'Local\LanLink.PhoneClipboard.Stop'
if ($Stop) {
    $runningSignal = $null
    if ([Threading.EventWaitHandle]::TryOpenExisting($signalName, [ref]$runningSignal)) {
        try { $null = $runningSignal.Set() } finally { $runningSignal.Dispose() }
        '已请求停止手机剪贴板同步。'
    } else {
        '手机剪贴板同步未运行。'
    }
    return
}

. (Join-Path $PSScriptRoot 'PhoneHotspotSession.ps1')

$adbPath = (Resolve-Path -LiteralPath $Adb).ProviderPath
$scrcpyPath = (Resolve-Path -LiteralPath $Scrcpy).ProviderPath
$probe = $PSBoundParameters.ContainsKey('ProbeText')
if ($Reconnect -and (!$WirelessDeviceSerial -or $Seconds -or $probe)) {
    throw '自动重连适用于无线连接的常规运行模式。'
}
if ($probe -and !$Seconds) { throw '剪贴板探测需要指定 -Seconds。' }
if ($probe -and (Get-Clipboard -Raw) -ceq $ProbeText) {
    throw '测试词已在 Windows 剪贴板中，请换一个测试词。'
}

function Get-LocalWifiAddressForPeer($Network, [string]$PeerAddress) {
    if (!$Network -or !$PeerAddress) { return }
    $peerIp = $null
    if (![Net.IPAddress]::TryParse($PeerAddress, [ref]$peerIp)) { return }
    foreach ($address in $Network.addresses) {
        if ([Net.IPNetwork]::Parse("$($address.ip)/$($address.prefix)").Contains($peerIp)) {
            return [string]$address.ip
        }
    }
}

function Find-PhoneWirelessAdbEndpoint($Network, $Wireless) {
    if (!$WirelessDeviceSerial -or !$Network -or !$Network.addresses.Count) { return }
    $gateways = if ($Wireless) { @($Wireless.Gateways) } else { @() }
    $serial = [regex]::Escape($WirelessDeviceSerial)
    $pattern = "^adb-$serial-[^.\s]+\s+_adb-tls-connect\._tcp\.?\s+(?<ip>\d{1,3}(?:\.\d{1,3}){3}):(?<port>\d{1,5})\s*$"
    $services = @(& $adbPath -P $phoneAdbServerPort mdns services | Select-String -Pattern $pattern -CaseSensitive)
    if ($LASTEXITCODE) { throw '无法读取 ADB 的无线发现服务。' }

    $candidates = @(foreach ($service in $services) {
        $match = $service.Matches[0]
        $ip = $match.Groups['ip'].Value
        $port = [int]$match.Groups['port'].Value
        if ($port -lt 1 -or $port -gt 65535) { continue }
        if ($Wireless -and $ip -in $gateways) { continue }
        @{ Endpoint = "${ip}:$port"; PeerAddress = $ip; Port = $port }
    })

    if ($candidates.Count -eq 1) {
        Confirm-PhoneWirelessDebuggingPeer $Wireless $candidates[0].PeerAddress
        return @{ Endpoint = $candidates[0].Endpoint; PeerAddress = $candidates[0].PeerAddress; VerifySerial = $false }
    }

    $known = @(& $adbPath -P $phoneAdbServerPort devices | Select-String '^(?<endpoint>(?<ip>\d{1,3}(?:\.\d{1,3}){3}):\d{1,5})\s+device\s*$')
    $knownEndpoints = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    if (!$LASTEXITCODE) {
        foreach ($item in $known) { $null = $knownEndpoints.Add($item.Matches[0].Groups['endpoint'].Value) }
    }

    if ($candidates.Count -gt 1) {
        $ordered = @($candidates | Where-Object { $knownEndpoints.Contains($_.Endpoint) }) +
            @($candidates | Where-Object { !$knownEndpoints.Contains($_.Endpoint) })
        foreach ($candidate in $ordered) {
            $localIp = Get-LocalWifiAddressForPeer $Network $candidate.PeerAddress
            if (!$localIp) { continue }
            if ($knownEndpoints.Contains($candidate.Endpoint) -or (Test-PhoneTcpEndpoint $localIp $candidate.PeerAddress $candidate.Port 450)) {
                Confirm-PhoneWirelessDebuggingPeer $Wireless $candidate.PeerAddress
                return @{ Endpoint = $candidate.Endpoint; PeerAddress = $candidate.PeerAddress; VerifySerial = $false }
            }
        }
    }

    if (!$LASTEXITCODE -and $known.Count -gt 0) {
        foreach ($item in $known) {
            $match = $item.Matches[0]
            $endpoint = $match.Groups['endpoint'].Value
            $ip = $match.Groups['ip'].Value
            if ($Wireless -and $ip -in $gateways) { continue }
            if (!(Get-LocalWifiAddressForPeer $Network $ip)) { continue }
            Confirm-PhoneWirelessDebuggingPeer $Wireless $ip
            $attachedSerial = [string](& $adbPath -P $phoneAdbServerPort -s $endpoint shell -n -T 'getprop ro.serialno')
            if (!$LASTEXITCODE -and $attachedSerial.Trim() -ceq $WirelessDeviceSerial) {
                return @{ Endpoint = $endpoint; PeerAddress = $ip; VerifySerial = $false }
            }
        }
    }

    $cached = Get-PhoneWirelessEndpoint
    $cachedIpChecked = $null
    if ($cached -and $cached.Serial -ceq $WirelessDeviceSerial -and
        $cached.Endpoint -match '^(?<ip>\d{1,3}(?:\.\d{1,3}){3}):(?<port>\d{1,5})$') {
        $ip = $Matches['ip']
        $port = [int]$Matches['port']
        if ($port -ge 1 -and $port -le 65535 -and (!$Wireless -or $ip -notin $gateways)) {
            $localIp = Get-LocalWifiAddressForPeer $Network $ip
            if ($localIp) {
                try { Confirm-PhoneWirelessDebuggingPeer $Wireless $ip }
                catch { if ($_.Exception.Data['ClipboardRetry']) { return }; throw }
                if (Test-PhoneTcpEndpoint $localIp $ip $port 450) {
                    return @{ Endpoint = $cached.Endpoint; PeerAddress = $ip; VerifySerial = $true }
                }
                # Same Wi-Fi subnet but ADB port rotated: send a direct unicast mDNS QU query to the phone's IP.
                $cachedIpChecked = $ip
                foreach ($uEndpoint in (Find-PhoneMdnsEndpointsUnicast $localIp @($ip) $WirelessDeviceSerial 600)) {
                    if ($uEndpoint -notmatch '^(?<uip>\d{1,3}(?:\.\d{1,3}){3}):(?<uport>\d{1,5})$') { continue }
                    $uip = $Matches['uip']; $uport = [int]$Matches['uport']
                    if ($uport -ge 1 -and $uport -le 65535 -and (!$Wireless -or $uip -notin $gateways)) {
                        Confirm-PhoneWirelessDebuggingPeer $Wireless $uip
                        if (Test-PhoneTcpEndpoint $localIp $uip $uport 450) {
                            return @{ Endpoint = $uEndpoint; PeerAddress = $uip; VerifySerial = $false }
                        }
                    }
                }
            }
        }
    }

    # On Windows with TUN/virtual adapters, adb's own mDNS query may not go out the physical WLAN interface.
    # Query Windows native DnsServiceBrowse pinned directly to the verified physical WLAN interface index.
    $wifiIndices = @($Network.addresses | ForEach-Object { [int]$_.index } | Sort-Object -Unique)
    foreach ($mdnsEndpoint in (Find-PhoneMdnsEndpoints $wifiIndices $WirelessDeviceSerial 900)) {
        if ($mdnsEndpoint -notmatch '^(?<ip>\d{1,3}(?:\.\d{1,3}){3}):(?<port>\d{1,5})$') { continue }
        $ip = $Matches['ip']
        $port = [int]$Matches['port']
        if ($port -lt 1 -or $port -gt 65535) { continue }
        if ($Wireless -and $ip -in $gateways) { continue }
        $localIp = Get-LocalWifiAddressForPeer $Network $ip
        if (!$localIp) { continue }
        Confirm-PhoneWirelessDebuggingPeer $Wireless $ip
        if (Test-PhoneTcpEndpoint $localIp $ip $port 450) {
            return @{ Endpoint = $mdnsEndpoint; PeerAddress = $ip; VerifySerial = $false }
        }
    }

    # Fallback for routers (e.g. Xiaomi Wi-Fi) that drop/throttle multicast 224.0.0.251:
    # Send RFC 6762 unicast-response (QU) mDNS queries strictly on-link via the physical WLAN address.
    $excludeIps = @($gateways)
    if ($cachedIpChecked) { $excludeIps += $cachedIpChecked }
    foreach ($addr in $Network.addresses) {
        $localIp = [string]$addr.ip
        if (!$localIp) { continue }
        $targets = Get-PhoneOnLinkTargets $addr $excludeIps
        foreach ($batch in @(@($targets.Neighbors, 550), @($targets.Subnet, 950))) {
            $ips = $batch[0]
            $wait = [int]$batch[1]
            if (!$ips -or !$ips.Count) { continue }
            foreach ($uEndpoint in (Find-PhoneMdnsEndpointsUnicast $localIp $ips $WirelessDeviceSerial $wait)) {
                if ($uEndpoint -notmatch '^(?<uip>\d{1,3}(?:\.\d{1,3}){3}):(?<uport>\d{1,5})$') { continue }
                $uip = $Matches['uip']; $uport = [int]$Matches['uport']
                if ($uport -lt 1 -or $uport -gt 65535) { continue }
                if ($Wireless -and $uip -in $gateways) { continue }
                if (!(Get-LocalWifiAddressForPeer $Network $uip)) { continue }
                Confirm-PhoneWirelessDebuggingPeer $Wireless $uip
                if (Test-PhoneTcpEndpoint $localIp $uip $uport 450) {
                    return @{ Endpoint = $uEndpoint; PeerAddress = $uip; VerifySerial = $false }
                }
            }
        }
    }
}

function Invoke-HotspotClipboardSession($Wireless) {
    if (!$Reconnect) { return }
    $profile = Get-PhoneHotspotProfile
    if (!$profile -or $profile.Serial -cne $WirelessDeviceSerial) { return }
    if ($profile.ManagedByPhone) {
        $hotspot = Get-PhoneHotspotEndpoint -Optional
        if (!$hotspot) { return }
        $profile.Local = $hotspot.Local
        $profile.Peer = $hotspot.Peer
    }
    $wireless = if ($Wireless) { $Wireless } else { Get-PhoneWirelessNetwork (Read-ClipboardNetworkState $profile.Peer) }
    $nextNetworkCheck = [DateTime]::UtcNow.AddSeconds(3)
    $memory = [IO.MemoryStream]::new()
    $ready = $null
    $previousText = $null
    $lastWindowsText = $null
    try {
        while (!$stopSignal.WaitOne(0)) {
            if ([DateTime]::UtcNow -ge $nextNetworkCheck) {
                Confirm-PhoneWirelessNetwork $wireless (Read-ClipboardNetworkState $profile.Peer)
                $nextNetworkCheck = [DateTime]::UtcNow.AddSeconds(3)
            }
            $memory.SetLength(0)
            $timeout = if ($ready) { 5.0 } else { 0.9 }
            Invoke-PhoneHotspotRead $profile 4 @() $memory 1MB $timeout ([Threading.CancellationToken]::None) $null
            $text = [Text.Encoding]::UTF8.GetString($memory.ToArray())
            if (!$ready) {
                $ready = [Threading.EventWaitHandle]::new($true, 'ManualReset', $phoneHotspotReadySignal)
                $null = $ready.Set()
                $script:lastSessionConnected = $true
                try { $lastWindowsText = Get-Clipboard -Raw -ErrorAction SilentlyContinue } catch {}
                'clipboard_transport=Hotspot/TLS'
            } elseif ($text -and $text -cne $previousText) {
                try {
                    Set-Clipboard -Value $text -ErrorAction Stop
                    $lastWindowsText = $text
                } catch [System.Runtime.InteropServices.ExternalException] { continue }
            } else {
                try {
                    $winText = Get-Clipboard -Raw -ErrorAction SilentlyContinue
                    if ($winText -and $winText.Length -le 65536 -and $winText -cne $lastWindowsText -and $winText -cne $previousText) {
                        $winBytes = [Text.Encoding]::UTF8.GetBytes($winText)
                        if ($winBytes.Length -le 262144) {
                            $src = [IO.MemoryStream]::new($winBytes, $false)
                            try {
                                Invoke-PhoneHotspotWrite $profile 10 @() $src 262144 3.0 ([Threading.CancellationToken]::None) $null
                                $lastWindowsText = $winText
                                $previousText = $winText
                            } catch {
                                # Older hotspot dex without SET_CLIPBOARD keeps phone -> PC sync running.
                                $lastWindowsText = $winText
                            } finally { $src.Dispose() }
                        }
                    }
                } catch [System.Runtime.InteropServices.ExternalException] {}
            }
            $previousText = $text
            if ($stopSignal.WaitOne(600)) { return }
        }
    } catch [Net.Sockets.SocketException], [IO.IOException], [OperationCanceledException], [Security.Authentication.AuthenticationException] {
        # When the phone's hotspot component is unavailable, the USB and wireless-debugging entry points still work.
        return
    } finally {
        if ($ready) { $null = $ready.Reset(); $ready.Dispose() }
        $memory.Dispose()
    }
}

function Start-AdbClipboardHelper([string[]]$DeviceArgs) {
    $dexLocal = Join-Path $PSScriptRoot 'helpers/PhoneHubHotspot.dex'
    $jarLocal = Join-Path (Split-Path -Parent $scrcpyPath) 'scrcpy-server'
    if (!(Test-Path -LiteralPath $dexLocal -PathType Leaf) -or !(Test-Path -LiteralPath $jarLocal -PathType Leaf)) {
        return $null
    }
    $tag = [Guid]::NewGuid().ToString('N').Substring(0, 12)
    $remoteDex = "/data/local/tmp/phonehub-clip-$tag.dex"
    $remoteJar = "/data/local/tmp/phonehub-clip-$tag.jar"
    $null = & $adbPath -P $phoneAdbServerPort @DeviceArgs push $dexLocal $remoteDex 2>&1
    if ($LASTEXITCODE) { return $null }
    $null = & $adbPath -P $phoneAdbServerPort @DeviceArgs push $jarLocal $remoteJar 2>&1
    if ($LASTEXITCODE) {
        $null = & $adbPath -P $phoneAdbServerPort @DeviceArgs shell "toybox rm -f '$remoteDex'" 2>&1
        return $null
    }
    $shellCmd = "d='$remoteDex'; j='$remoteJar'; trap 'toybox rm -f `"`$d`" `"`$j`"' 0 1 2 15; chmod 400 `"`$d`" `"`$j`" && CLASSPATH=`"`$d:`$j`" /system/bin/app_process /system/bin PhoneHotspotClipboard --stdin"
    $psi = [Diagnostics.ProcessStartInfo]::new($adbPath)
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardInputEncoding = [Text.Encoding]::ASCII
    $psi.StandardOutputEncoding = [Text.Encoding]::ASCII
    foreach ($arg in (@('-P', [string]$phoneAdbServerPort) + @($DeviceArgs) + @('shell', '-T', $shellCmd))) {
        $psi.ArgumentList.Add($arg)
    }
    $proc = [Diagnostics.Process]::Start($psi)
    try {
        $readyTask = $proc.StandardOutput.ReadLineAsync()
        if ($readyTask.Wait(5000) -and $readyTask.Result -and $readyTask.Result.Trim() -ceq 'READY') {
            return @{ Process = $proc; RemoteDex = $remoteDex; RemoteJar = $remoteJar }
        }
    } catch {}
    try { if (!$proc.HasExited) { $proc.Kill() } } catch {}
    $proc.Dispose()
    $null = & $adbPath -P $phoneAdbServerPort @DeviceArgs shell "toybox rm -f '$remoteDex' '$remoteJar'" 2>&1
    return $null
}

function Send-AdbClipboardText($Helper, [string]$Text) {
    if (!$Helper -or !$Helper.Process -or $Helper.Process.HasExited) { return $false }
    try {
        $encoded = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($Text))
        $Helper.Process.StandardInput.Write("SET:$encoded`n")
        $Helper.Process.StandardInput.Flush()
        $replyTask = $Helper.Process.StandardOutput.ReadLineAsync()
        if ($replyTask.Wait(2500) -and $null -ne $replyTask.Result) {
            $reply = $replyTask.Result.Trim()
            return ($reply -ceq 'OK' -or $reply -ceq 'SAME')
        }
    } catch {}
    return $false
}

function Stop-AdbClipboardHelper($Helper) {
    if (!$Helper -or !$Helper.Process) { return }
    try {
        if (!$Helper.Process.HasExited) {
            try {
                $Helper.Process.StandardInput.Write("QUIT`n")
                $Helper.Process.StandardInput.Flush()
                $Helper.Process.StandardInput.Close()
            } catch {}
            if (!$Helper.Process.WaitForExit(600)) {
                $Helper.Process.Kill()
                $Helper.Process.WaitForExit(500) | Out-Null
            }
        }
    } catch {}
    finally {
        $Helper.Process.Dispose()
    }
}

function Invoke-ClipboardSession($Discovered, $Network, $Wireless) {
    $network = if ($Network) { $Network } else { Read-ClipboardNetworkState }
    $peerAddress = $null
    $endpoint = $null
    $verifySerial = $false
    $transport = 'USB'
    $selector = '--select-usb'
    $wireless = $Wireless
    if ($WirelessDeviceSerial) {
        $transport = 'Wi-Fi/TLS'
        if (!$network.addresses.Count) { Wait-ForClipboardConnection '正在等待电脑的物理 Wi-Fi 连接。' }
        if ($Reconnect -and !$wireless) { $wireless = Get-PhoneWirelessNetwork $network }
        $target = if ($Discovered) { $Discovered } else { Find-PhoneWirelessAdbEndpoint $network $wireless }
        if (!$target) {
            Wait-ForClipboardConnection '正在等待已配对手机的无线调试服务。'
        }
        $endpoint = $target.Endpoint
        $peerAddress = $target.PeerAddress
        $verifySerial = [bool]$target.VerifySerial
        $selector = "--serial=$endpoint"
        $deviceArgs = @('-s', $endpoint)
    } else {
        $deviceArgs = @('-d')
    }

    $start = [Diagnostics.ProcessStartInfo]::new($scrcpyPath)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.Environment['ADB'] = $adbPath
    $start.Environment['ADB_SERVER_SOCKET'] = $phoneAdbServerSocket
    foreach ($argument in @($selector, '--no-window', '--no-video', '--no-audio', '--no-power-on',
            '--keyboard=disabled', '--mouse=disabled', '--gamepad=disabled')) {
        $start.ArgumentList.Add($argument)
    }
    if ($Seconds) { $start.ArgumentList.Add("--time-limit=$Seconds") }
    if (!$probe) { $start.ArgumentList.Add('--verbosity=warn') }

    $process = $null
    $clipHelper = $null
    $openedTransport = $false
    $reply = ''
    try {
        $deviceState = @(& $adbPath -P $phoneAdbServerPort @deviceArgs get-state 2>&1)
        $ready = !$LASTEXITCODE -and $deviceState -ccontains 'device'
        if (!$ready -and $endpoint -and !$stopSignal.WaitOne(0)) {
            $reply = (& $adbPath -P $phoneAdbServerPort connect $endpoint 2>&1) -join "`n"
            if ($reply -match 'authenticat|unauthorized|permission denied|access (?:is )?denied|not permitted') {
                throw 'Android 无线调试授权失败，请在手机上核对配对。'
            }
            $openedTransport = $reply -match '(?m)^connected to '
            $deviceState = @(& $adbPath -P $phoneAdbServerPort @deviceArgs get-state 2>&1)
            $ready = !$LASTEXITCODE -and $deviceState -ccontains 'device'
        }
        if ($stopSignal.WaitOne(0)) { return }
        if (!$ready) {
            if ($endpoint -and $reply -match 'refused|timed out|timeout|unreachable|no route|offline|forcibly closed|reset by peer') {
                Wait-ForClipboardConnection '正在等待手机的无线调试连接恢复。'
            }
            throw 'Android 调试连接未就绪，请在手机上完成系统授权。'
        }
        if ($verifySerial -and $endpoint) {
            $attachedSerial = [string](& $adbPath -P $phoneAdbServerPort -s $endpoint shell -n -T 'getprop ro.serialno')
            if ($LASTEXITCODE -or $attachedSerial.Trim() -cne $WirelessDeviceSerial) {
                Wait-ForClipboardConnection '正在等待已配对手机的无线调试服务。'
            }
        }
        if ($endpoint -and $WirelessDeviceSerial) {
            Save-PhoneWirelessEndpoint $WirelessDeviceSerial $endpoint $peerAddress $(if ($wireless) { $wireless.Key } else { '' })
        }

        $network = Read-ClipboardNetworkState $peerAddress
        "IPv4_forwarding_raw_count=$($network.enabled.Count) disallowed_count=$($network.blocking.Count) exception=$($network.exception)"
        $process = [Diagnostics.Process]::Start($start)
        $sessionStatus = if ($endpoint) { '无线调试已连接' } else { 'USB 已连接' }
        Save-PhoneSyncSessionState $sessionStatus $process.Id $peerAddress $deviceArgs
        "clipboard_process_started pid=$($process.Id) transport=$transport"
        $nextCheck = [DateTime]::UtcNow
        $nextNetworkCheck = [DateTime]::UtcNow.AddSeconds(3)
        $arrived = $false
        Import-PhoneHotspotTransport
        $lastClipSeq = [PhoneHotspotTransport]::GetClipboardSequenceNumber()
        $lastWinText = $null
        if (!$probe) {
            try { $lastWinText = Get-Clipboard -Raw -ErrorAction SilentlyContinue } catch {}
        }
        $nextHelperRetry = [DateTime]::MinValue
        while (!$process.HasExited -and !$stopSignal.WaitOne(0)) {
            if ([DateTime]::UtcNow -ge $nextCheck) {
                $network = Read-ClipboardNetworkState $peerAddress
                if ($wireless -and [DateTime]::UtcNow -ge $nextNetworkCheck) {
                    Confirm-PhoneWirelessNetwork $wireless $network
                    $nextNetworkCheck = [DateTime]::UtcNow.AddSeconds(3)
                }
                $nextCheck = [DateTime]::UtcNow.AddMilliseconds(750)
            }
            if (!$probe) {
                $seq = [PhoneHotspotTransport]::GetClipboardSequenceNumber()
                if ($seq -ne $lastClipSeq) {
                    $lastClipSeq = $seq
                    $winText = $null
                    try { $winText = Get-Clipboard -Raw -ErrorAction SilentlyContinue }
                    catch [System.Runtime.InteropServices.ExternalException] { $lastClipSeq = 0 }
                    if ($winText -and $winText.Length -le 65536 -and $winText -cne $lastWinText) {
                        $utf8Len = [Text.Encoding]::UTF8.GetByteCount($winText)
                        if ($utf8Len -le 262144) {
                            $lastWinText = $winText
                            if ((!$clipHelper -or $clipHelper.Process.HasExited) -and [DateTime]::UtcNow -ge $nextHelperRetry) {
                                if ($clipHelper) { Stop-AdbClipboardHelper $clipHelper; $clipHelper = $null }
                                $clipHelper = Start-AdbClipboardHelper $deviceArgs
                                if (!$clipHelper) { $nextHelperRetry = [DateTime]::UtcNow.AddSeconds(5) }
                            }
                            if ($clipHelper -and !(Send-AdbClipboardText $clipHelper $winText)) {
                                Stop-AdbClipboardHelper $clipHelper
                                $clipHelper = $null
                                $nextHelperRetry = [DateTime]::UtcNow.AddSeconds(2)
                            }
                        }
                    }
                }
            }
            if ($probe -and !$arrived) {
                try {
                    $arrived = (Get-Clipboard -Raw) -ceq $ProbeText
                } catch [System.Runtime.InteropServices.ExternalException] {
                    # Another Windows process can briefly hold the clipboard open.
                }
                if ($arrived) { 'clip_probe_received=True' }
            }
            if ($stopSignal.WaitOne(150)) { break }
        }
        if ($probe -and !$arrived) { 'clip_probe_received=False' }
        if ($process.HasExited -and $process.ExitCode) {
            if ($Reconnect -and $process.ExitCode -eq 2) { Wait-ForClipboardConnection '剪贴板连接已断开，正在等待恢复。' }
            throw "scrcpy 已退出，代码为 $($process.ExitCode)。"
        }
    } finally {
        Clear-PhoneSyncSessionState
        if ($clipHelper) { Stop-AdbClipboardHelper $clipHelper }
        if ($process) {
            if (!$process.HasExited) {
                $process.Kill()
                $process.WaitForExit()
            }
            $process.Dispose()
        }
        if ($openedTransport) { $null = & $adbPath -P $phoneAdbServerPort disconnect $endpoint }
    }
}

$trayStop = $null
if ($TrayLifetime) {
    $traySignalName = $phoneTrayStopSignalPrefix + $TrayLifetime.ToString('N')
    if (![Threading.EventWaitHandle]::TryOpenExisting($traySignalName, [ref]$trayStop)) { return }
}

$stopSignal = $null
try {
    $created = $false
    $stopSignal = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::ManualReset, $signalName, [ref]$created)
    if ($trayStop -and $trayStop.WaitOne(0)) { return }
    if (!$created) { throw '手机剪贴板同步已在当前 Windows 会话运行。' }
    $previousReason = $null
    $retryCount = 0
    while (!$stopSignal.WaitOne(0)) {
        try {
            if ($Reconnect -and $WirelessDeviceSerial) {
                $network = Read-ClipboardNetworkState
                if (!$network.addresses.Count) { Wait-ForClipboardConnection '正在等待电脑的物理 Wi-Fi 连接。' }
                $wireless = Get-PhoneWirelessNetwork $network
                $discovered = Find-PhoneWirelessAdbEndpoint $network $wireless
                if ($discovered) {
                    Invoke-ClipboardSession $discovered $network $wireless
                    $retryCount = 0
                } else {
                    $script:lastSessionConnected = $false
                    Invoke-HotspotClipboardSession $wireless
                    if ($script:lastSessionConnected) { $retryCount = 0 }
                    elseif (!$stopSignal.WaitOne(0)) {
                        Wait-ForClipboardConnection '正在等待已配对手机的连接。'
                    }
                }
            } else {
                Invoke-ClipboardSession
                $retryCount = 0
            }
            $previousReason = $null
        } catch {
            if (!$Reconnect -or !$_.Exception.Data['ClipboardRetry']) { throw }
            $retryCount++
            if ($previousReason -cne $_.Exception.Message) {
                $previousReason = $_.Exception.Message
                "clipboard_waiting=$previousReason"
            }
        }
        $waitMs = if ($retryCount -le 8) { 1000 } else { 2500 }
        if (!$Reconnect -or $stopSignal.WaitOne($waitMs)) { break }
    }
} finally {
    if ($stopSignal) { $stopSignal.Dispose() }
    if ($trayStop) { $trayStop.Dispose() }
}
