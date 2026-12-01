$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../windows/PhoneSession.ps1')

$policy = @{ addresses = @(@{ ip = '192.168.10.2'; prefix = 24; index = 11 }) }
$script:router = '192.168.10.1'
$script:wlanProfile = 'Home'
$script:blocked = $false

function Get-NetRoute($AddressFamily, $PolicyStore) {
    if ($script:router) {
        [pscustomobject]@{ InterfaceIndex = 11; DestinationPrefix = '0.0.0.0/0'; NextHop = $script:router }
    }
    [pscustomobject]@{ InterfaceIndex = 55; DestinationPrefix = '0.0.0.0/0'; NextHop = '198.18.0.2' }
}

function Get-NetConnectionProfile {
    [pscustomobject]@{ InterfaceIndex = 11; Name = $script:wlanProfile }
}

function Read-ClipboardNetworkState([string]$PeerAddress) {
    if ($script:blocked) { Wait-ForClipboardConnection 'Blocked forwarding' }
    if ($PeerAddress -and $PeerAddress -notlike '192.168.10.*') { Wait-ForClipboardConnection 'Not on the local WLAN' }
    $policy
}

function Assert-Retry([string]$Name, [scriptblock]$Action) {
    try { & $Action }
    catch {
        if (!$_.Exception.Data['ClipboardRetry']) { throw }
        "PASS $Name"
        return
    }
    throw "Expected an automatic reconnect for $Name."
}

$baseline = Get-PhoneWirelessNetwork $policy
Confirm-PhoneWirelessNetwork $baseline $policy
Confirm-PhoneWirelessDebuggingPeer $baseline '192.168.10.3'
if ($baseline.Gateways.Count -ne 1 -or $baseline.Gateways[0] -cne '192.168.10.1') {
    throw 'The WLAN gateways must exclude the TUN default route.'
}
'PASS Stable WLAN and same-subnet ADB peer'
Assert-Retry 'ADB cannot take over the phone hotspot gateway when synchronization is paused' {
    Confirm-PhoneWirelessDebuggingPeer $baseline '192.168.10.1'
}
$script:wlanProfile = 'Phone hotspot on an overlapping subnet'
Assert-Retry 'Different network profile on the same subnet triggers reselection' { Confirm-PhoneWirelessNetwork $baseline $policy }
$script:wlanProfile = 'Home'
$script:router = '192.168.10.254'
Assert-Retry 'Changed hotspot gateway triggers reselection' { Confirm-PhoneWirelessNetwork $baseline $policy }
$script:router = $null
if (Get-PhoneHotspotEndpoint -Optional) { throw 'A WLAN without a physical default route must skip the hotspot probe.' }
Confirm-PhoneWirelessDebuggingPeer (Get-PhoneWirelessNetwork $policy) '192.168.10.3'
'PASS Wireless debugging can use an isolated WLAN without a default route'
$script:blocked = $true
Assert-Retry 'Blocked forwarding still stops hotspot selection' { Get-PhoneHotspotEndpoint -Optional }
