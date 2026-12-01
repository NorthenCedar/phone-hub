function Get-LanLinkForwardingState {
    param([object[]]$Interfaces, [object[]]$Adapters, [object[]]$Addresses, [object[]]$Routes)

    if (!$Interfaces.Count -or @($Interfaces | Where-Object Forwarding -NotIn @('Enabled', 'Disabled')).Count) {
        throw 'Incomplete IPv4 forwarding inventory.'
    }

    $enabled = @($Interfaces | Where-Object Forwarding -EQ 'Enabled' | Sort-Object InterfaceIndex, InterfaceAlias)
    $candidate = @($enabled | Where-Object InterfaceAlias -CEQ 'Mihomo')
    $exception = $null
    $exceptionIndex = $null
    if ($candidate.Count -eq 1) {
        $index = $candidate[0].InterfaceIndex
        $adapter = @($Adapters | Where-Object {
            $_.ifIndex -eq $index -and $_.Name -ceq 'Mihomo' -and $_.InterfaceDescription -ceq 'Meta Tunnel' -and
            $_.DriverFileName -ieq 'wintun.sys' -and $_.Virtual -eq $true -and $_.HardwareInterface -eq $false -and $_.Status -eq 'Up'
        })
        $address = $Addresses | Where-Object {
            $_.InterfaceIndex -eq $index -and $_.IPAddress -eq '198.18.0.1' -and $_.PrefixLength -eq 30 -and $_.AddressState -eq 'Preferred'
        } | Select-Object -First 1
        $route = $Routes | Where-Object {
            $_.InterfaceIndex -eq $index -and $_.DestinationPrefix -eq '0.0.0.0/0' -and $_.NextHop -eq '198.18.0.2'
        } | Select-Object -First 1
        if ($adapter.Count -eq 1 -and $address -and $route) {
            $exception = 'Mihomo'
            $exceptionIndex = $index
        }
    }

    @{
        enabled = @($enabled | ForEach-Object InterfaceAlias)
        blocking = @($enabled | Where-Object {
            !$exception -or $_.InterfaceIndex -ne $exceptionIndex -or $_.InterfaceAlias -cne $exception
        } | ForEach-Object InterfaceAlias)
        exception = $exception
    }
}

function Read-LanLinkNetworkState {
    $interfaces = @(Get-NetIPInterface -AddressFamily IPv4 -PolicyStore ActiveStore)
    $adapters = @(Get-NetAdapter)
    $addresses = @(Get-NetIPAddress -AddressFamily IPv4 -PolicyStore ActiveStore)
    $routes = @(Get-NetRoute -AddressFamily IPv4 -PolicyStore ActiveStore)
    $policy = Get-LanLinkForwardingState -Interfaces $interfaces -Adapters $adapters -Addresses $addresses -Routes $routes
    $policy.addresses = @()

    if (!$policy.blocking.Count) {
        $wifiIndices = @($adapters | Where-Object {
            $_.HardwareInterface -eq $true -and $_.Status -eq 'Up' -and $_.NdisPhysicalMedium -eq 9
        } | ForEach-Object ifIndex)
        $policy.addresses = @(foreach ($address in $addresses | Where-Object {
            $_.InterfaceIndex -in $wifiIndices -and $_.AddressState -eq 'Preferred' -and
            $_.PrefixLength -in 1..30 -and $_.IPAddress -notlike '169.254.*'
        } | Sort-Object InterfaceIndex, IPAddress) {
            $onLink = $routes | Where-Object {
                $_.InterfaceIndex -eq $address.InterfaceIndex -and $_.NextHop -eq '0.0.0.0' -and
                $_.DestinationPrefix.EndsWith("/$($address.PrefixLength)") -and
                ([System.Net.IPNetwork]::Parse($_.DestinationPrefix)).Contains([System.Net.IPAddress]$address.IPAddress)
            } | Select-Object -First 1
            if ($onLink) {
                @{ ip = $address.IPAddress; prefix = [int]$address.PrefixLength; index = [int]$address.InterfaceIndex }
            }
        })
    }
    $policy
}
