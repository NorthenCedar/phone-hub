[CmdletBinding()]
param([string]$Jdk, [string]$D8)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path -Parent $PSScriptRoot
$tools = Join-Path $root '.build-tools'
if (!$Jdk) {
    $Jdk = Get-ChildItem -LiteralPath (Join-Path $tools 'hotspot-java') -Directory |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'bin/javac.exe') -PathType Leaf } |
        Sort-Object Name -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (!$D8) {
    $D8 = Get-ChildItem -LiteralPath (Join-Path $tools 'hotspot-d8') -Filter 'r8-*.jar' -File |
        Sort-Object Name -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (!$Jdk -or !$D8) { throw '需要指定 OpenJDK 和 Google D8 的路径。' }

$build = Join-Path $tools ('hotspot-build-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $build
try {
    $sources = @(Get-ChildItem -LiteralPath (Join-Path $root 'android/hotspot') -Filter '*.java' -File |
        Select-Object -ExpandProperty FullName)
    $sources += Join-Path $root 'android/shared/io/northcedar/phonehub/PanelProtocol.java'
    $sources += Join-Path $PSScriptRoot 'helpers/PhoneThumbnails.java'
    & (Join-Path $Jdk 'bin/javac.exe') --release 11 -d $build @sources
    $classes = @(Get-ChildItem -LiteralPath $build -Filter '*.class' -File -Recurse | Select-Object -ExpandProperty FullName)
    & (Join-Path $Jdk 'bin/java.exe') -cp $D8 com.android.tools.r8.D8 --min-api 31 --output $build @classes
    $output = Join-Path $PSScriptRoot 'helpers/PhoneHubHotspot.dex'
    [IO.File]::Move((Join-Path $build 'classes.dex'), $output, $true)
    Get-Item -LiteralPath $output
} finally {
    if ([IO.Path]::GetDirectoryName($build) -ne [IO.Path]::GetFullPath($tools) -or
        [IO.Path]::GetFileName($build) -notmatch '^hotspot-build-[0-9a-f]{32}$') { throw 'Unexpected build directory.' }
    Remove-Item -LiteralPath $build -Recurse -Force
}
