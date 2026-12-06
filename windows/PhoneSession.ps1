. (Join-Path $PSScriptRoot 'NetworkPolicy.ps1')
. (Join-Path $PSScriptRoot 'PhoneHubCache.ps1')

$phoneSyncSignalName = 'Local\LanLink.PhoneClipboard.Stop'
$phoneTrayStopSignalPrefix = 'Local\LanLink.PhoneClipboard.TrayStop.'
$phoneAdbServerPort = 5038
$phoneAdbServerSocket = "tcp:127.0.0.1:$phoneAdbServerPort"
$phoneHotspotReadySignal = 'Local\LanLink.PhoneHub.HotspotReady'
$phoneHotspotProfilePath = Join-Path $env:LOCALAPPDATA 'NorthCedar.PhoneHub/hotspot.json'
$phoneWirelessEndpointPath = Join-Path $env:LOCALAPPDATA 'NorthCedar.PhoneHub/wireless-adb.json'
$phoneSessionStatePath = Join-Path $env:LOCALAPPDATA 'NorthCedar.PhoneHub/session.json'

function Get-PhoneHotspotProfile([string]$File = $phoneHotspotProfilePath) {
    if (Test-Path -LiteralPath $File -PathType Leaf) {
        Get-Content -LiteralPath $File -Raw | ConvertFrom-Json -AsHashtable
    }
}

function Get-PhoneWirelessEndpoint([string]$File = $phoneWirelessEndpointPath) {
    if (!(Test-Path -LiteralPath $File -PathType Leaf)) { return }
    try { Get-Content -LiteralPath $File -Raw | ConvertFrom-Json -AsHashtable }
    catch { $null }
}

function Save-PhoneWirelessEndpoint([string]$Serial, [string]$Endpoint, [string]$PeerAddress, [string]$NetworkKey,
        [string]$File = $phoneWirelessEndpointPath) {
    if (!$Serial -or !$Endpoint -or !$PeerAddress) { return }
    try {
        $dir = Split-Path -Parent $File
        if ($dir -and !(Test-Path -LiteralPath $dir -PathType Container)) {
            $null = New-Item -Path $dir -ItemType Directory -Force
        }
        $payload = [ordered]@{
            Serial = $Serial
            Endpoint = $Endpoint
            PeerAddress = $PeerAddress
            NetworkKey = $NetworkKey
            UpdatedAt = [DateTime]::UtcNow.ToString('o')
        } | ConvertTo-Json -Depth 3
        $temp = "$File." + [Guid]::NewGuid().ToString('N') + '.tmp'
        [IO.File]::WriteAllText($temp, $payload, [Text.UTF8Encoding]::new($false))
        [IO.File]::Move($temp, $File, $true)
    } catch {
        # Best-effort cache for fast wireless ADB reconnect; mDNS discovery remains the fallback.
    }
}

function Test-PhoneTcpEndpoint([string]$LocalAddress, [string]$PeerAddress, [int]$Port, [int]$TimeoutMs = 450) {
    if (!$LocalAddress -or !$PeerAddress -or $Port -lt 1 -or $Port -gt 65535) { return $false }
    $client = [Net.Sockets.TcpClient]::new([Net.Sockets.AddressFamily]::InterNetwork)
    $cts = [Threading.CancellationTokenSource]::new($TimeoutMs)
    try {
        $null = $client.Client.Bind([Net.IPEndPoint]::new([Net.IPAddress]::Parse($LocalAddress), 0))
        $null = $client.ConnectAsync([Net.IPAddress]::Parse($PeerAddress), $Port, $cts.Token).AsTask().GetAwaiter().GetResult()
        return $true
    } catch {
        return $false
    } finally {
        $cts.Dispose()
        $client.Dispose()
    }
}

function Ensure-PhoneMdnsBrowser {
    if (!('PhoneMdnsBrowser' -as [type])) {
        $browserSource = Join-Path $PSScriptRoot 'PhoneMdnsBrowser.cs'
        if (!(Test-Path -LiteralPath $browserSource -PathType Leaf)) { return $false }
        Import-PhoneHubCachedAssembly -Name 'PhoneMdnsBrowser' -SourcePaths @($browserSource)
    }
    return $true
}

function Find-PhoneMdnsEndpoints([int[]]$InterfaceIndices, [string]$Serial, [int]$WaitMs = 1600) {
    if (!$InterfaceIndices.Count -or !$Serial -or !(Ensure-PhoneMdnsBrowser)) { return @() }
    $found = [Collections.Generic.List[string]]::new()
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($ifIndex in ($InterfaceIndices | Sort-Object -Unique)) {
        if ($ifIndex -le 0) { continue }
        try {
            foreach ($endpoint in [PhoneMdnsBrowser]::FindAdbEndpoints([uint32]$ifIndex, $Serial, $WaitMs)) {
                if ($seen.Add($endpoint)) { $found.Add($endpoint) }
            }
        } catch {}
    }
    return ,$found.ToArray()
}

function Find-PhoneMdnsEndpointsUnicast([string]$LocalAddress, [string[]]$TargetIps, [string]$Serial, [int]$WaitMs = 900) {
    if (!$LocalAddress -or !$TargetIps.Count -or !$Serial -or !(Ensure-PhoneMdnsBrowser)) { return @() }
    try {
        return ,([PhoneMdnsBrowser]::FindAdbEndpointsUnicast($LocalAddress, [string[]]@($TargetIps), $Serial, $WaitMs))
    } catch {
        return @()
    }
}

function Get-PhoneOnLinkTargets($AddressInfo, [string[]]$ExcludeIps) {
    $skip = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    if ($AddressInfo.ip) { $null = $skip.Add([string]$AddressInfo.ip) }
    foreach ($ex in $ExcludeIps) { if ($ex) { $null = $skip.Add($ex) } }

    $neighbors = [Collections.Generic.List[string]]::new()
    try {
        $entries = Get-NetNeighbor -InterfaceIndex ([int]$AddressInfo.index) -AddressFamily IPv4 -ErrorAction SilentlyContinue |
            Where-Object { $_.State -in @('Reachable', 'Stale', 'Delay', 'Probe') }
        foreach ($entry in $entries) {
            $ip = [string]$entry.IPAddress
            if ($ip -and !$skip.Contains($ip) -and $ip -notmatch '^(224\.|225\.|239\.|255\.|169\.254\.)' -and !$ip.EndsWith('.255')) {
                $null = $skip.Add($ip)
                $neighbors.Add($ip)
            }
        }
    } catch {}

    $subnet = [Collections.Generic.List[string]]::new()
    $localObj = $null
    if ([Net.IPAddress]::TryParse([string]$AddressInfo.ip, [ref]$localObj)) {
        $bytes = $localObj.GetAddressBytes()
        if ($bytes.Length -eq 4) {
            $prefix = [Math]::Max(24, [Math]::Min(30, [int]$AddressInfo.prefix))
            $hostBits = 32 - $prefix
            $count = [int]([Math]::Pow(2, $hostBits)) - 2
            $ipInt = ([uint32]$bytes[0] -shl 24) -bor ([uint32]$bytes[1] -shl 16) -bor ([uint32]$bytes[2] -shl 8) -bor [uint32]$bytes[3]
            $mask = [uint32](0xFFFFFFFFu -shl $hostBits)
            $netInt = $ipInt -band $mask
            for ($offset = 1; $offset -le $count; $offset++) {
                $v = $netInt + [uint32]$offset
                $cand = "$(($v -shr 24) -band 0xFF).$(($v -shr 16) -band 0xFF).$(($v -shr 8) -band 0xFF).$($v -band 0xFF)"
                if (!$skip.Contains($cand)) { $subnet.Add($cand) }
            }
        }
    }
    return @{ Neighbors = $neighbors.ToArray(); Subnet = $subnet.ToArray() }
}

function Save-PhoneSyncSessionState([string]$Status, [int]$ProcessId, [string]$PeerAddress, [string[]]$Selector,
        [string]$File = $phoneSessionStatePath) {
    try {
        $dir = Split-Path -Parent $File
        if ($dir -and !(Test-Path -LiteralPath $dir -PathType Container)) {
            $null = New-Item -Path $dir -ItemType Directory -Force
        }
        $payload = [ordered]@{
            Status = $Status
            ProcessId = $ProcessId
            PeerAddress = $PeerAddress
            Selector = @($Selector)
            SessionId = [Diagnostics.Process]::GetCurrentProcess().SessionId
            UpdatedAt = [DateTime]::UtcNow.ToString('o')
        } | ConvertTo-Json -Depth 3 -Compress
        $temp = "$File." + [Guid]::NewGuid().ToString('N') + '.tmp'
        [IO.File]::WriteAllText($temp, $payload, [Text.UTF8Encoding]::new($false))
        [IO.File]::Move($temp, $File, $true)
    } catch {}
}

function Clear-PhoneSyncSessionState([string]$File = $phoneSessionStatePath) {
    try { if (Test-Path -LiteralPath $File -PathType Leaf) { Remove-Item -LiteralPath $File -Force } }
    catch {}
}

function Test-PhoneHotspotReady {
    $hotspot = $null
    if (![Threading.EventWaitHandle]::TryOpenExisting($phoneHotspotReadySignal, [ref]$hotspot)) { return $false }
    try { $hotspot.WaitOne(0) }
    finally { $hotspot.Dispose() }
}

function Wait-ForClipboardConnection([string]$Message) {
    $failure = [InvalidOperationException]::new($Message)
    $failure.Data['ClipboardRetry'] = $true
    throw $failure
}

function Read-ClipboardNetworkState([string]$PeerAddress) {
    $state = Read-LanLinkNetworkState
    if ($state.blocking.Count) {
        Wait-ForClipboardConnection ('发现例外范围外的 IPv4 转发已开启：' + ($state.blocking -join ', '))
    }
    if ($PeerAddress) {
        if (!$state.addresses.Count) { Wait-ForClipboardConnection '正在等待电脑的物理 Wi-Fi 连接。' }
        $route = Find-NetRoute -RemoteIPAddress $PeerAddress | Where-Object DestinationPrefix | Select-Object -First 1
        $wifi = $state.addresses | Where-Object {
            $_.index -eq $route.InterfaceIndex -and
            [System.Net.IPNetwork]::Parse("$($_.ip)/$($_.prefix)").Contains([System.Net.IPAddress]$PeerAddress)
        }
        if (!$wifi -or $route.NextHop -ne '0.0.0.0') {
            Wait-ForClipboardConnection '手机地址没有经物理 Wi-Fi 的同网段直连路由。'
        }
    }
    $state
}

function Get-PhoneHotspotEndpoint([switch]$Optional) {
    $network = Read-ClipboardNetworkState
    $route = @(Get-NetRoute -AddressFamily IPv4 -PolicyStore ActiveStore |
        Where-Object { $_.DestinationPrefix -eq '0.0.0.0/0' -and $_.InterfaceIndex -in $network.addresses.index })
    if ($route.Count -ne 1) {
        if ($Optional) { return }
        Wait-ForClipboardConnection '正在等待电脑连接手机热点。'
    }
    $peer = [string]$route[0].NextHop
    $local = @($network.addresses | Where-Object {
        $_.index -eq $route[0].InterfaceIndex -and
        [Net.IPNetwork]::Parse("$($_.ip)/$($_.prefix)").Contains([Net.IPAddress]::Parse($peer))
    })
    if ($local.Count -ne 1) {
        if ($Optional) { return }
        Wait-ForClipboardConnection '手机热点上缺少唯一的本机同网段地址。'
    }
    $null = Read-ClipboardNetworkState $peer
    @{ Local = $local[0].ip; Peer = $peer }
}

function Get-PhoneWirelessNetwork($Policy) {
    $indices = @($Policy.addresses.index | Sort-Object -Unique)
    if (!$indices.Count) { Wait-ForClipboardConnection '正在等待电脑的物理 Wi-Fi 连接。' }
    $gateways = @(Get-NetRoute -AddressFamily IPv4 -PolicyStore ActiveStore |
        Where-Object { $_.DestinationPrefix -eq '0.0.0.0/0' -and $_.InterfaceIndex -in $indices } | Sort-Object InterfaceIndex, NextHop |
        Select-Object InterfaceIndex, NextHop)
    $profiles = @(Get-NetConnectionProfile | Where-Object { $_.InterfaceIndex -in $indices } | Sort-Object InterfaceIndex |
        Select-Object InterfaceIndex, Name)
    $key = [ordered]@{
        addresses = @($Policy.addresses | ForEach-Object { "$($_.index):$($_.ip)/$($_.prefix)" } | Sort-Object)
        gateways = $gateways
        profiles = $profiles
    } | ConvertTo-Json -Depth 4 -Compress
    @{ Key = $key; Gateways = @($gateways.NextHop) }
}

function Confirm-PhoneWirelessNetwork($Expected, $Policy) {
    if ($Expected.Key -cne (Get-PhoneWirelessNetwork $Policy).Key) {
        Wait-ForClipboardConnection '电脑已切换 Wi-Fi，正在重新选择手机连接方式。'
    }
}

function Confirm-PhoneWirelessDebuggingPeer($Wireless, [string]$PeerAddress) {
    if ($Wireless -and $PeerAddress -in $Wireless.Gateways) {
        Wait-ForClipboardConnection '检测到手机热点，请在手机端启用同步。'
    }
    $null = Read-ClipboardNetworkState $PeerAddress
}

function Update-PhoneHotspotEndpoint($Profile) {
    if ($Profile.ManagedByPhone) {
        $endpoint = Get-PhoneHotspotEndpoint
        $Profile.Local = $endpoint.Local
        $Profile.Peer = $endpoint.Peer
    }
}

function Get-PhoneSyncSession([switch]$SkipSocketProbe) {
    $handle = $null
    if (![Threading.EventWaitHandle]::TryOpenExisting($phoneSyncSignalName, [ref]$handle)) {
        return @{ Status = '未连接' }
    }
    try {
        if ($handle.WaitOne(0)) { return @{ Status = '正在退出' } }
    } finally { $handle.Dispose() }

    if (Test-PhoneHotspotReady) {
        $profile = Get-PhoneHotspotProfile
        if ($profile) {
            try { Update-PhoneHotspotEndpoint $profile }
            catch { if ($_.Exception.Data['ClipboardRetry']) { return @{ Status = '等待连接' } }; throw }
            return @{ Status = '热点已连接'; Hotspot = $profile; PeerAddress = $profile.Peer }
        }
    }

    $sessionId = [Diagnostics.Process]::GetCurrentProcess().SessionId
    if (Test-Path -LiteralPath $phoneSessionStatePath -PathType Leaf) {
        try {
            $fast = Get-Content -LiteralPath $phoneSessionStatePath -Raw | ConvertFrom-Json -AsHashtable
            if ($fast -and [int]$fast.SessionId -eq $sessionId -and [int]$fast.ProcessId -gt 0 -and $fast.Selector) {
                $proc = [Diagnostics.Process]::GetProcessById([int]$fast.ProcessId)
                try {
                    if (!$proc.HasExited -and $proc.SessionId -eq $sessionId -and $proc.ProcessName -ieq 'scrcpy') {
                        $result = @{
                            Status = [string]$fast.Status
                            ProcessId = [int]$fast.ProcessId
                            Selector = [string[]]@($fast.Selector)
                        }
                        if ($fast.PeerAddress) { $result.PeerAddress = [string]$fast.PeerAddress }
                        return $result
                    }
                } finally { $proc.Dispose() }
            }
        } catch {}
    }

    $scrcpyPath = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../work/oppo-research/scrcpy/scrcpy-win64-v5.0.1/scrcpy.exe')).ProviderPath
    $candidates = Get-CimInstance Win32_Process -Filter "Name='scrcpy.exe' AND SessionId=$sessionId" |
        Where-Object {
            $_.ExecutablePath -eq $scrcpyPath -and $_.CommandLine -match '--no-window\b' -and
            $_.CommandLine -match '--keyboard=disabled\b' -and $_.CommandLine -match '--gamepad=disabled\b'
        }
    foreach ($candidate in $candidates) {
        if (!$SkipSocketProbe) {
            $socket = Get-NetTCPConnection -OwningProcess $candidate.ProcessId -State Established -ErrorAction SilentlyContinue |
                Where-Object { $_.LocalAddress -eq '127.0.0.1' -and $_.RemoteAddress -eq '127.0.0.1' } |
                Select-Object -First 1
            if (!$socket) { continue }
        }
        if ($candidate.CommandLine -match '--select-usb\b') {
            return @{ Status = 'USB 已连接'; ProcessId = $candidate.ProcessId; Selector = @('-d') }
        }
        if ($candidate.CommandLine -match '--serial=(?<endpoint>(?<ip>\d{1,3}(?:\.\d{1,3}){3}):\d{1,5})(?=\s|"|$)') {
            return @{
                Status = '无线调试已连接'; ProcessId = $candidate.ProcessId
                PeerAddress = $Matches['ip']; Selector = @('-s', $Matches['endpoint'])
            }
        }
    }
    @{ Status = '等待连接' }
}
