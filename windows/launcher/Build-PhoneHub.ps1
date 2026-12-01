[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$windows = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $windows 'assets'
New-Item -Path $assets -ItemType Directory -Force | Out-Null

function New-RoundedPath([float]$X, [float]$Y, [float]$Width, [float]$Height, [float]$Radius) {
    $diameter = $Radius * 2
    $shape = [Drawing.Drawing2D.GraphicsPath]::new()
    $shape.AddArc($X, $Y, $diameter, $diameter, 180, 90)
    $shape.AddArc($X + $Width - $diameter, $Y, $diameter, $diameter, 270, 90)
    $shape.AddArc($X + $Width - $diameter, $Y + $Height - $diameter, $diameter, $diameter, 0, 90)
    $shape.AddArc($X, $Y + $Height - $diameter, $diameter, $diameter, 90, 90)
    $shape.CloseFigure()
    $shape
}

function New-IconFrame([int]$Size, [switch]$Idle) {
    $image = [Drawing.Bitmap]::new($Size, $Size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [Drawing.Graphics]::FromImage($image)
    $graphics.SmoothingMode = 'AntiAlias'
    $graphics.PixelOffsetMode = 'HighQuality'
    $scale = [float]($Size / 128.0)
    $graphics.ScaleTransform($scale, $scale)

    $background = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#0B0D0C'))
    $face = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#17402A'))
    $ink = if ($Idle) { '#B8C8BE' } else { '#F7F6EC' }
    $mint = if ($Idle) { '#81978B' } else { '#80D295' }
    $device = [Drawing.Pen]::new([Drawing.ColorTranslator]::FromHtml($ink), [float]6.7)
    $link = [Drawing.Pen]::new([Drawing.ColorTranslator]::FromHtml($mint), [float]6)
    $device.StartCap = $device.EndCap = $link.StartCap = $link.EndCap = 'Round'
    $badge = New-RoundedPath 4 4 120 120 24
    $monitor = New-RoundedPath 20 30 70 52 7
    $phone = New-RoundedPath 81 45 28 61 6
    $mark = [Drawing.Drawing2D.GraphicsPath]::new()
    $mark.AddBezier(51, 55, 47, 50, 44, 46, 39, 46)
    $mark.AddBezier(39, 46, 29, 46, 29, 64, 39, 64)
    $mark.AddBezier(39, 64, 44, 64, 47, 60, 51, 55)
    $mark.AddBezier(51, 55, 55, 50, 58, 46, 63, 46)
    $mark.AddBezier(63, 46, 73, 46, 73, 64, 63, 64)
    $mark.AddBezier(63, 64, 58, 64, 55, 60, 51, 55)
    $frame = [IO.MemoryStream]::new()
    try {
        $graphics.FillPath($background, $badge)
        $graphics.FillPath($face, $monitor)
        $graphics.DrawPath($device, $monitor)
        $graphics.DrawLine($device, 54, 84, 54, 96)
        $graphics.DrawLine($device, 39, 97, 70, 97)
        $graphics.DrawPath($link, $mark)
        $graphics.FillPath($background, $phone)
        $graphics.DrawPath($device, $phone)
        $graphics.DrawLine($link, 91, 95, 99, 95)
        $image.Save($frame, [Drawing.Imaging.ImageFormat]::Png)
        @{ Size = $Size; Bytes = $frame.ToArray() }
    } finally {
        $frame.Dispose()
        $mark.Dispose(); $phone.Dispose(); $monitor.Dispose(); $badge.Dispose()
        $link.Dispose(); $device.Dispose(); $face.Dispose(); $background.Dispose()
        $graphics.Dispose(); $image.Dispose()
    }
}

function Write-HubIcon([string]$Path, [int[]]$Sizes, [switch]$Idle) {
    $frames = @(foreach ($size in $Sizes) { New-IconFrame $size -Idle:$Idle })
    $writer = [IO.BinaryWriter]::new([IO.File]::Create($Path))
    try {
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]$frames.Count)
        $offset = 6 + 16 * $frames.Count
        foreach ($frame in $frames) {
            $dimension = [byte]($frame.Size % 256)
            $writer.Write($dimension); $writer.Write($dimension)
            $writer.Write([byte]0); $writer.Write([byte]0)
            $writer.Write([uint16]1); $writer.Write([uint16]32)
            $writer.Write([uint32]$frame.Bytes.Length)
            $writer.Write([uint32]$offset)
            $offset += $frame.Bytes.Length
        }
        foreach ($frame in $frames) { $writer.Write([byte[]]$frame.Bytes) }
    } finally { $writer.Dispose() }
}

$mainIcon = Join-Path $assets 'PhoneHub.ico'
Write-HubIcon $mainIcon @(16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
Write-HubIcon (Join-Path $assets 'PhoneHubIdle.ico') @(16, 20, 24, 32, 48) -Idle

$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw '未找到 Windows .NET Framework 编译器。' }
$app = Join-Path $windows '手机互通.exe'
& $compiler '/nologo' '/target:winexe' '/optimize+' '/codepage:65001' '/reference:System.Windows.Forms.dll' "/out:$app" "/win32icon:$mainIcon" (Join-Path $PSScriptRoot 'PhoneHubLauncher.cs')
if ($LASTEXITCODE) { throw '手机互通启动程序编译失败。' }
$app
