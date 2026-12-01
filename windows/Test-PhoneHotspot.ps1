[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Start','Setup','Ping','CheckClipboard','Stop')][string]$Mode,
    [switch]$Installed,
    [string]$ProbeText
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'PhoneHotspotSession.ps1')
Import-PhoneHotspotTransport
$root = Split-Path -Parent $PSScriptRoot
$build = Join-Path $root '.build-tools/hotspot-session'
$setup = $Mode -eq 'Setup'
$stateFile = if ($setup -or $Installed) { $phoneHotspotProfilePath } else { Join-Path $build 'state.json' }
$dpapi = [Security.Cryptography.DataProtectionScope]::CurrentUser

function Invoke-PhoneShell([string]$Command) {
    $answer = @(& $adb -P $phoneAdbServerPort -d shell -n -T $Command)
    if ($LASTEXITCODE) { throw "USB 调试命令失败，退出码 $LASTEXITCODE。" }
    $answer
}

function Write-PhoneBootstrapFile([string]$Path, [byte[]]$Bytes) {
    $start = [Diagnostics.ProcessStartInfo]::new($adb)
    $start.UseShellExecute = $false
    $start.RedirectStandardInput = $true
    $start.StandardInputEncoding = [Text.UTF8Encoding]::new($false)
    # The Windows adb shell client treats 0x1A on stdin as EOF. exec-in preserves binary data.
    foreach ($argument in @('-P', [string]$phoneAdbServerPort, '-d', 'exec-in', "umask 077; cat > '$Path'")) {
        $start.ArgumentList.Add($argument)
    }
    $transfer = [Diagnostics.Process]::Start($start)
    try {
        $transfer.StandardInput.BaseStream.Write($Bytes, 0, $Bytes.Length)
        $transfer.StandardInput.Close()
        if (!$transfer.WaitForExit(10000) -or $transfer.ExitCode) { throw '向手机写入临时组件文件失败。' }
    } finally {
        if (!$transfer.HasExited) { $transfer.Kill() }
        $transfer.Dispose()
    }
    $written = [string](Invoke-PhoneShell "toybox sha256sum '$Path'")
    $expected = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($Bytes))
    if (($written -split '\s+', 2)[0] -ine $expected) { throw '手机临时组件文件校验失败。' }
}

$endpoint = Get-PhoneHotspotEndpoint
if ($Mode -notin @('Start','Setup')) {
    if (!(Test-Path -LiteralPath $stateFile -PathType Leaf)) { throw '尚未启动热点验证会话。' }
    $state = Get-Content -LiteralPath $stateFile -Raw | ConvertFrom-Json
    if (!$state.ManagedByPhone -and ($endpoint.Local -cne $state.Local -or $endpoint.Peer -cne $state.Peer)) {
        throw '当前热点地址发生变化。'
    }
    $pin = [Convert]::FromHexString($state.Pin)
    $token = [Security.Cryptography.ProtectedData]::Unprotect([Convert]::FromBase64String($state.ProtectedToken), $null, $dpapi)
    try {
        if ($Mode -eq 'CheckClipboard') {
            $matched = [PhoneHotspotTransport]::ClipboardMatches($endpoint.Local, $endpoint.Peer, $state.Port, $pin, $token, $ProbeText)
            "HotspotClipboardMarkerMatched=$matched"
            return
        }
        $version = [PhoneHotspotTransport]::Ping($endpoint.Local, $endpoint.Peer, $state.Port, $pin, $token, ($Mode -eq 'Stop'))
        if ($Mode -eq 'Stop' -and !$Installed) { [IO.File]::Delete($stateFile) }
        "Hotspot $Mode $version local=$($endpoint.Local) phone=$($endpoint.Peer) port=$($state.Port)"
    } finally { [Array]::Clear($token) }
    return
}

$adb = (Resolve-Path -LiteralPath (Join-Path $root '.build-tools/sdk/platform-tools/platform-tools/adb.exe')).ProviderPath
$dex = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'helpers/PhoneHubHotspot.dex')).ProviderPath
$scrcpy = (Resolve-Path -LiteralPath (Join-Path $root 'work/oppo-research/scrcpy/scrcpy-win64-v5.0.1/scrcpy-server')).ProviderPath
$serialFile = Join-Path $env:LOCALAPPDATA 'NorthCedar.PhoneHub/phone.serial'
$serial = (Get-Content -LiteralPath $serialFile -Raw).Trim()
if (!$serial -or ([string](Invoke-PhoneShell 'getprop ro.serialno')).Trim() -cne $serial) {
    throw 'USB 上的手机与现有配对记录不一致。'
}
$phoneAddresses = Invoke-PhoneShell 'ip -o -4 addr show'
$hotspotAddress = [regex]::Escape($endpoint.Peer)
$hotspotAdapter = @($phoneAddresses | Select-String -Pattern "^\d+:\s+(?<adapter>ap[A-Za-z0-9_]*)\s+inet\s+$hotspotAddress/\d+\s")
if ($hotspotAdapter.Count -ne 1) {
    throw 'Windows 的 WLAN 网关与手机热点接口不一致。'
}
$hotspotInterface = $hotspotAdapter[0].Matches[0].Groups['adapter'].Value
$apk = Join-Path $PSScriptRoot 'helpers/PhoneHubCompanion.apk'
$usePanel = $setup -and (Test-Path -LiteralPath $apk -PathType Leaf)
$panelUri = 'content://io.northcedar.phonehub.setup'
$panelPort = 0
$panelKey = $null
if ($usePanel) {
    $installedResult = @(& $adb -P $phoneAdbServerPort -d install -r $apk)
    if ($LASTEXITCODE -or $installedResult -cnotcontains 'Success') {
        throw ('手机控制面板安装失败。 ' + ($installedResult -join ' '))
    }
    $keyResult = (Invoke-PhoneShell "content call --uri $panelUri --method key") -join "`n"
    if ($keyResult -cnotmatch '\bkey=(?<key>[A-Za-z0-9+/]+={0,2})(?=[},])') {
        throw '无法读取手机控制面板的公开密钥。'
    }
    $panelKey = [Convert]::FromBase64String($Matches.key)
    $panelPort = [Security.Cryptography.RandomNumberGenerator]::GetInt32(55000, 65000)
}

$directory = [string](Invoke-PhoneShell 'umask 077; mktemp -d /data/local/tmp/phonehub-hotspot.XXXXXXXX')
if ($directory -cnotmatch '^/data/local/tmp/phonehub-hotspot\.[A-Za-z0-9]{8}$') { throw '手机临时目录无效。' }
$port = [Security.Cryptography.RandomNumberGenerator]::GetInt32(45000, 55000)
$token = [Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
$rsa = [Security.Cryptography.RSA]::Create(2048)
$certificate = $null
$pin = $null
$cleanup = "if test -d $directory; then rm -f $directory/identity.p12 $directory/token.bin $directory/classes.dex $directory/scrcpy.jar $directory/panel.der $directory/run.sh $directory/result; rmdir $directory; fi"
$ready = $false
$old = $null
try {
    $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
        'CN=PhoneHub Hotspot', $rsa, [Security.Cryptography.HashAlgorithmName]::SHA256,
        [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $now = [DateTimeOffset]::UtcNow
    $expires = if ($setup) { $now.AddYears(1) } else { $now.AddHours(1) }
    $certificate = $request.CreateSelfSigned($now.AddMinutes(-5), $expires)
    $pin = $certificate.GetCertHash([Security.Cryptography.HashAlgorithmName]::SHA256)
    $pfx = $certificate.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pkcs12, 'phonehub-hotspot')
    try { Write-PhoneBootstrapFile "$directory/identity.p12" $pfx }
    finally { [Array]::Clear($pfx) }
    Write-PhoneBootstrapFile "$directory/token.bin" $token
    Write-PhoneBootstrapFile "$directory/classes.dex" ([IO.File]::ReadAllBytes($dex))
    Write-PhoneBootstrapFile "$directory/scrcpy.jar" ([IO.File]::ReadAllBytes($scrcpy))
    if ($usePanel) { Write-PhoneBootstrapFile "$directory/panel.der" $panelKey }

    $launch = "CLASSPATH=$directory/classes.dex:$directory/scrcpy.jar /system/bin/app_process /system/bin --nice-name=phonehub-hotspot PhoneHubHotspot $($endpoint.Peer) $($endpoint.Local) $port $directory"
    if ($setup) { $launch += ' installed' }
    if ($usePanel) { $launch += " $panelPort $hotspotInterface" }
    $wrapper = "$launch || { echo APP_PROCESS_FAILED; sleep 12; }`n$cleanup`n"
    Write-PhoneBootstrapFile "$directory/run.sh" ([Text.Encoding]::UTF8.GetBytes($wrapper))
    $boot = @(Invoke-PhoneShell "chmod 400 $directory/classes.dex $directory/scrcpy.jar || exit 40; umask 077; toybox nohup sh $directory/run.sh </dev/null >$directory/result 2>&1 & echo `$!; sleep 0.2")
    for ($attempt = 0; $attempt -lt 6; $attempt++) {
        Start-Sleep -Milliseconds 750
        $status = @(Invoke-PhoneShell "if test -f '$directory/result'; then head -n 12 '$directory/result'; fi")
        if ($status -ccontains 'READY' -or $status -ccontains 'APP_PROCESS_FAILED') { break }
    }
    if ($status -cnotcontains 'READY') { throw ("手机临时组件未就绪 (PID $boot)。" + ($status -join ' ')) }

    $version = [PhoneHotspotTransport]::Ping($endpoint.Local, $endpoint.Peer, $port, $pin, $token, $false)
    foreach ($invalid in @('Token','Certificate')) {
        $rejected = $false
        try {
            $testPin = if ($invalid -eq 'Certificate') { [Security.Cryptography.RandomNumberGenerator]::GetBytes(32) } else { $pin }
            $testToken = if ($invalid -eq 'Token') { [Security.Cryptography.RandomNumberGenerator]::GetBytes(32) } else { $token }
            $null = [PhoneHotspotTransport]::Ping($endpoint.Local, $endpoint.Peer, $port, $testPin, $testToken, $false)
        } catch [Security.Authentication.AuthenticationException], [IO.EndOfStreamException], [IO.IOException] {
            $rejected = $true
        }
        if (!$rejected) { throw "测试凭据被错误接受：$invalid" }
        "RejectedInvalid$invalid=True"
    }
    $version = [PhoneHotspotTransport]::Ping($endpoint.Local, $endpoint.Peer, $port, $pin, $token, $false)
    if ($setup) {
        $sample = [IO.MemoryStream]::new()
        try {
            [PhoneHotspotTransport]::Transfer($endpoint.Local, $endpoint.Peer, $port, $pin, $token, 4, @(), $sample,
                1MB, 5, [Threading.CancellationToken]::None, $null)
        } finally { $sample.Dispose() }
        if (Test-Path -LiteralPath $stateFile -PathType Leaf) {
            $old = Get-PhoneHotspotProfile
            $backup = Join-Path $root ('work/phonehub-hotspot-' + [Guid]::NewGuid().ToString('N') + '.json.bak')
            Copy-Item -LiteralPath $stateFile -Destination $backup
        }
    }
    $fingerprint = [Convert]::ToHexString($pin)
    $newState = [ordered]@{ Local = $endpoint.Local; Peer = $endpoint.Peer; Port = $port; Serial = $serial
        Pin = $fingerprint; ManagedByPhone = $usePanel
        ProtectedToken = [Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Protect($token, $null, $dpapi))
    } | ConvertTo-Json -Compress
    $null = [IO.Directory]::CreateDirectory((Split-Path -Parent $stateFile))
    $pending = $stateFile + '.' + [Guid]::NewGuid().ToString('N')
    try {
        [IO.File]::WriteAllText($pending, $newState)
        if ($usePanel) {
            $paired = (Invoke-PhoneShell "content call --uri $panelUri --method pair --extra port:i:$panelPort --extra fingerprint:s:$fingerprint") -join "`n"
            if ($paired -cnotmatch '\bready=true(?=[},])') { throw '手机控制面板未确认配对。' }
            'PhonePanelPaired=True'
        }
        [IO.File]::Move($pending, $stateFile, $true)
    } finally { if ([IO.File]::Exists($pending)) { [IO.File]::Delete($pending) } }
    $ready = $true
    if ($old -and ($old.ManagedByPhone -or $old.Peer -ceq $endpoint.Peer)) {
        try {
            $oldToken = [Security.Cryptography.ProtectedData]::Unprotect([Convert]::FromBase64String($old.ProtectedToken), $null, $dpapi)
            try { $null = [PhoneHotspotTransport]::Ping($endpoint.Local, $endpoint.Peer, $old.Port, [Convert]::FromHexString($old.Pin), $oldToken, $true) }
            finally { [Array]::Clear($oldToken) }
        } catch [Net.Sockets.SocketException], [IO.IOException], [OperationCanceledException], [Security.Authentication.AuthenticationException] {}
    }
    if ($usePanel) {
        $null = Invoke-PhoneShell 'am start -W -n io.northcedar.phonehub/.MainActivity'
    }
    "Hotspot $Mode $version local=$($endpoint.Local) phone=$($endpoint.Peer) port=$port"
} finally {
    if (!$ready) {
        if ($pin -and $token) {
            try { $null = [PhoneHotspotTransport]::Ping($endpoint.Local, $endpoint.Peer, $port, $pin, $token, $true) } catch {}
        }
        try { $null = Invoke-PhoneShell $cleanup } catch {}
    }
    if ($certificate) { $certificate.Dispose() }
    $rsa.Dispose()
    [Array]::Clear($token)
}
