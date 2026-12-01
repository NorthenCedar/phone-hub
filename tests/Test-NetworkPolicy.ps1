$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../windows/NetworkPolicy.ps1')

function Assert-Policy($Name, $Interfaces, $Adapters, $Addresses, $Routes, $ExpectedException, $ExpectedBlocked) {
    $result = Get-LanLinkForwardingState -Interfaces $Interfaces -Adapters $Adapters -Addresses $Addresses -Routes $Routes
    if ([string]$result.exception -cne $ExpectedException -or ($result.blocking -join ',') -cne $ExpectedBlocked) {
        throw "$Name unexpectedly produced $($result | ConvertTo-Json -Compress)"
    }
    if ($result.enabled.Count -ne @($Interfaces | Where-Object Forwarding -eq 'Enabled').Count) {
        throw "$Name did not preserve the raw forwarding count."
    }
    "PASS $Name"
}

$mihomo = [pscustomobject]@{ InterfaceAlias = 'Mihomo'; InterfaceIndex = 55; Forwarding = 'Enabled' }
$wifi = [pscustomobject]@{ InterfaceAlias = 'WLAN'; InterfaceIndex = 11; Forwarding = 'Enabled' }
$loopback = [pscustomobject]@{ InterfaceAlias = 'Loopback Pseudo-Interface 1'; InterfaceIndex = 1; Forwarding = 'Enabled' }
$adapter = [pscustomobject]@{
    Name = 'Mihomo'; ifIndex = 55; InterfaceDescription = 'Meta Tunnel'; DriverFileName = 'wintun.sys'
    Virtual = $true; HardwareInterface = $false; Status = 'Up'
}
$tunAddress = [pscustomobject]@{ InterfaceIndex = 55; IPAddress = '198.18.0.1'; PrefixLength = 30; AddressState = 'Preferred' }
$defaultRoute = [pscustomobject]@{ InterfaceIndex = 55; DestinationPrefix = '0.0.0.0/0'; NextHop = '198.18.0.2' }
$foreignRoute = [pscustomobject]@{ InterfaceIndex = 72; DestinationPrefix = '0.0.0.0/0'; NextHop = '198.18.0.2' }

Assert-Policy 'Only verified Mihomo TUN forwards' @($mihomo) @($adapter) @($tunAddress) @($defaultRoute) 'Mihomo' ''
Assert-Policy 'Physical Wi-Fi forwarding blocks even beside verified TUN' @($mihomo, $wifi) @($adapter) @($tunAddress) @($defaultRoute) 'Mihomo' 'WLAN'
Assert-Policy 'Loopback forwarding also blocks' @($mihomo, $loopback) @($adapter) @($tunAddress) @($defaultRoute) 'Mihomo' 'Loopback Pseudo-Interface 1'
Assert-Policy 'Default route for a different adapter cannot prove identity' @($mihomo) @($adapter) @($tunAddress) @($foreignRoute) '' 'Mihomo'
Assert-Policy 'Mihomo alias alone cannot prove identity' @($mihomo) @() @($tunAddress) @($defaultRoute) '' 'Mihomo'
$adapter.DriverFileName = 'different.sys'
Assert-Policy 'Adapter with different driver blocks even with matching address and route' @($mihomo) @($adapter) @($tunAddress) @($defaultRoute) '' 'Mihomo'
Assert-Policy 'TUN disabled accepts zero forwarding' @([pscustomobject]@{ Forwarding = 'Disabled' }) @() @() @() '' ''
