. (Join-Path $PSScriptRoot 'PhoneSession.ps1')

function Import-PhoneHotspotTransport {
    if (!('PhoneHotspotTransport' -as [type])) {
        Import-PhoneHubCachedAssembly -Name 'PhoneHotspotTransport' -SourcePaths @((Join-Path $PSScriptRoot 'PhoneHotspotTransport.cs'))
    }
}

function Invoke-PhoneHotspotRead($Profile, [byte]$Operation, [string[]]$Arguments, [IO.Stream]$Target,
        [long]$Limit, [double]$Timeout, [Threading.CancellationToken]$Cancel, [Action]$Progress) {
    Import-PhoneHotspotTransport
    $null = Read-ClipboardNetworkState $Profile.Peer
    $pin = [Convert]::FromHexString($Profile.Pin)
    $encrypted = [Convert]::FromBase64String($Profile.ProtectedToken)
    $token = [Security.Cryptography.ProtectedData]::Unprotect($encrypted, $null, 'CurrentUser')
    try {
        [PhoneHotspotTransport]::Transfer($Profile.Local, $Profile.Peer, $Profile.Port, $pin, $token,
            $Operation, $Arguments, $Target, $Limit, [TimeSpan]::FromSeconds($Timeout), $Cancel, $Progress)
    } finally { [Array]::Clear($token) }
}

function Invoke-PhoneHotspotWrite($Profile, [byte]$Operation, [string[]]$Arguments, [IO.Stream]$Source,
        [long]$Limit, [double]$Timeout, [Threading.CancellationToken]$Cancel, [Action]$Progress) {
    Import-PhoneHotspotTransport
    $null = Read-ClipboardNetworkState $Profile.Peer
    $pin = [Convert]::FromHexString($Profile.Pin)
    $encrypted = [Convert]::FromBase64String($Profile.ProtectedToken)
    $token = [Security.Cryptography.ProtectedData]::Unprotect($encrypted, $null, 'CurrentUser')
    try {
        [PhoneHotspotTransport]::Upload($Profile.Local, $Profile.Peer, $Profile.Port, $pin, $token,
            $Operation, $Arguments, $Source, $Limit, [TimeSpan]::FromSeconds($Timeout), $Cancel, $Progress)
    } finally { [Array]::Clear($token) }
}
