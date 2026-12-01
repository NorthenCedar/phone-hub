[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path -Parent $PSScriptRoot
$tools = Join-Path $root '.build-tools'
$android = Join-Path $root 'android/companion'
$sdk = Join-Path $tools 'phone-companion-sdk'
$platform = (Resolve-Path -LiteralPath (Join-Path $sdk 'android-35/android.jar')).ProviderPath
$buildTools = Join-Path $sdk 'android-15'
$jdk = Get-ChildItem -LiteralPath (Join-Path $tools 'hotspot-java') -Directory |
    Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'bin/keytool.exe') -PathType Leaf } |
    Sort-Object Name -Descending | Select-Object -First 1 -ExpandProperty FullName
$d8 = Get-ChildItem -LiteralPath (Join-Path $tools 'hotspot-d8') -Filter 'r8-*.jar' -File |
    Sort-Object Name -Descending | Select-Object -First 1 -ExpandProperty FullName
if (!$jdk -or !$d8) { throw '需要使用本项目的 OpenJDK 和 Google D8 构建依赖。' }
$build = Join-Path $tools ('phone-companion-build-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $build
$keystoreFolder = Join-Path $env:LOCALAPPDATA 'NorthCedar.PhoneHub/AndroidSigning'
$keystore = Join-Path $keystoreFolder 'companion.p12'
$passwordFile = Join-Path $keystoreFolder 'companion.protected'
$scope = [Security.Cryptography.DataProtectionScope]::CurrentUser
$oldPassword = [Environment]::GetEnvironmentVariable('PHONEHUB_APK_SIGNING_PASSWORD', 'Process')

function Copy-DesktopIcon([string]$Source, [string]$Target) {
    $container = [IO.File]::ReadAllBytes($Source)
    $count = [BitConverter]::ToUInt16($container, 4)
    $selected = $null
    for ($i = 0; $i -lt $count; $i++) {
        $entry = 6 + 16 * $i
        $length = [BitConverter]::ToInt32($container, $entry + 8)
        $offset = [BitConverter]::ToInt32($container, $entry + 12)
        $width = if ($container[$entry]) { [int]$container[$entry] } else { 256 }
        if ($length -lt 8 -or $offset -lt 0 -or $offset + $length -gt $container.Length -or
            [BitConverter]::ToUInt32($container, $offset) -ne 0x474e5089) { continue }
        if (!$selected -or $width -gt $selected.Width) {
            $selected = @{ Width = $width; Offset = $offset; Length = $length }
        }
    }
    if (!$selected) { throw 'Windows 手机互通图标缺少 PNG 图层。' }
    $image = [byte[]]::new($selected.Length)
    [Array]::Copy($container, $selected.Offset, $image, 0, $image.Length)
    [IO.File]::WriteAllBytes($Target, $image)
}

try {
    $java = Join-Path $jdk 'bin/java.exe'
    $javac = Join-Path $jdk 'bin/javac.exe'
    $aapt2 = Join-Path $buildTools 'aapt2.exe'
    $classes = Join-Path $build 'classes'
    $dex = Join-Path $build 'dex'
    $null = New-Item -ItemType Directory -Path $classes, $dex
    $sources = @(Get-ChildItem -LiteralPath (Join-Path $android 'src') -Filter '*.java' -File -Recurse |
        Select-Object -ExpandProperty FullName)
    $sources += Join-Path $root 'android/shared/io/northcedar/phonehub/PanelProtocol.java'
    & $javac --release 11 -encoding UTF-8 -classpath $platform -d $classes @sources
    $javaClasses = @(Get-ChildItem -LiteralPath $classes -Filter '*.class' -File -Recurse | Select-Object -ExpandProperty FullName)
    & $java -cp $d8 com.android.tools.r8.D8 --min-api 31 --lib $platform --output $dex @javaClasses

    $resources = Join-Path $build 'resources.zip'
    $resourceRoot = Join-Path $build 'res'
    $drawable = Join-Path $resourceRoot 'drawable-nodpi'
    $null = [IO.Directory]::CreateDirectory($drawable)
    foreach ($folder in Get-ChildItem -LiteralPath (Join-Path $android 'res') -Directory) {
        Copy-Item -LiteralPath $folder.FullName -Destination $resourceRoot -Recurse
    }
    Copy-DesktopIcon (Join-Path $PSScriptRoot 'assets/PhoneHub.ico') (Join-Path $drawable 'phonehub_icon.png')
    $unaligned = Join-Path $build 'unaligned.apk'
    $aligned = Join-Path $build 'aligned.apk'
    & $aapt2 compile --no-crunch --dir $resourceRoot -o $resources
    & $aapt2 link -o $unaligned -I $platform --manifest (Join-Path $android 'AndroidManifest.xml') $resources
    & (Join-Path $jdk 'bin/jar.exe') uf $unaligned -C $dex classes.dex
    & (Join-Path $buildTools 'zipalign.exe') -f 4 $unaligned $aligned

    if (!(Test-Path -LiteralPath $keystore)) {
        if (Test-Path -LiteralPath $passwordFile) { throw '找不到现有签名密钥，请从备份恢复。' }
        $null = [IO.Directory]::CreateDirectory($keystoreFolder)
        $secret = [Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
        try {
            $env:PHONEHUB_APK_SIGNING_PASSWORD = [Convert]::ToHexString($secret)
            $tempKey = Join-Path $build 'new-companion.p12'
            & (Join-Path $jdk 'bin/keytool.exe') -genkeypair -storetype PKCS12 -keystore $tempKey -alias phonehub `
                -keyalg RSA -keysize 3072 -validity 9125 -dname 'CN=NorthCedar PhoneHub' `
                -storepass:env PHONEHUB_APK_SIGNING_PASSWORD
            [IO.File]::Move($tempKey, $keystore)
            [IO.File]::WriteAllBytes($passwordFile, [Security.Cryptography.ProtectedData]::Protect($secret, $null, $scope))
        } finally { [Array]::Clear($secret) }
    } else {
        $secret = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($passwordFile), $null, $scope)
        try { $env:PHONEHUB_APK_SIGNING_PASSWORD = [Convert]::ToHexString($secret) }
        finally { [Array]::Clear($secret) }
    }
    $signer = Join-Path $buildTools 'lib/apksigner.jar'
    $signed = Join-Path $build 'PhoneHubCompanion.apk'
    & $java -jar $signer sign --ks $keystore --ks-key-alias phonehub --ks-pass env:PHONEHUB_APK_SIGNING_PASSWORD --out $signed $aligned
    & $java -jar $signer verify --verbose $signed
    $output = Join-Path $PSScriptRoot 'helpers/PhoneHubCompanion.apk'
    [IO.File]::Move($signed, $output, $true)
    Get-Item -LiteralPath $output
} finally {
    [Environment]::SetEnvironmentVariable('PHONEHUB_APK_SIGNING_PASSWORD', $oldPassword, 'Process')
    if ([IO.Path]::GetDirectoryName($build) -ne [IO.Path]::GetFullPath($tools) -or
        [IO.Path]::GetFileName($build) -notmatch '^phone-companion-build-[0-9a-f]{32}$') { throw 'Unexpected build directory.' }
    Remove-Item -LiteralPath $build -Recurse -Force
}
