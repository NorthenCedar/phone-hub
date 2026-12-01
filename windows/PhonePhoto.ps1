$phoneThumbWidth = 240
$phoneThumbHeight = 180

function New-PhoneBitmap([byte[]]$Bytes) {
    $source = [IO.MemoryStream]::new($Bytes, $false)
    $converted = $null
    $image = $null
    try {
        try { $image = [Drawing.Image]::FromStream($source, $true, $true) } catch {
            try {
                Add-Type -AssemblyName PresentationCore
                $source.Position = 0
                $decoder = [Windows.Media.Imaging.BitmapDecoder]::Create($source, 'DelayCreation', 'OnDemand')
                $frame = $decoder.Frames[0]
            } catch { throw 'Windows 无法解码这张图片。可以把原文件保存到电脑。' }
            if ([long]$frame.PixelWidth * $frame.PixelHeight -gt 80000000L) { throw '图片分辨率过大，可以保存原文件。' }
            $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
            $encoder.Frames.Add($frame)
            $converted = [IO.MemoryStream]::new()
            $encoder.Save($converted)
            $converted.Position = 0
            $image = [Drawing.Image]::FromStream($converted)
        }
        if ([long]$image.Width * $image.Height -gt 80000000L) { throw '图片分辨率过大，可以保存原文件。' }
        $orientation = if ($image.PropertyIdList -contains 274) { [BitConverter]::ToUInt16($image.GetPropertyItem(274).Value, 0) }
        $bitmap = [Drawing.Bitmap]::new($image)
        switch ($orientation) {
            2 { $bitmap.RotateFlip('RotateNoneFlipX') }
            3 { $bitmap.RotateFlip('Rotate180FlipNone') }
            4 { $bitmap.RotateFlip('Rotate180FlipX') }
            5 { $bitmap.RotateFlip('Rotate90FlipX') }
            6 { $bitmap.RotateFlip('Rotate90FlipNone') }
            7 { $bitmap.RotateFlip('Rotate270FlipX') }
            8 { $bitmap.RotateFlip('Rotate270FlipNone') }
        }
        $bitmap
    } finally {
        if ($image) { $image.Dispose() }
        if ($converted) { $converted.Dispose() }
        $source.Dispose()
    }
}

function New-PhonePhotoClipboardData([Drawing.Bitmap]$Bitmap, [IO.MemoryStream]$Png) {
    $Bitmap.Save($Png, [Drawing.Imaging.ImageFormat]::Png)
    $Png.Position = 0
    $data = [Windows.Forms.DataObject]::new()
    $data.SetImage($Bitmap)
    $data.SetData('PNG', $false, $Png)
    $data
}

function Get-PhoneExifThumbnail([byte[]]$Bytes) {
    if ($Bytes.Length -lt 4 -or $Bytes[0] -ne 255 -or $Bytes[1] -ne 216) { return }
    if (!('PhoneEmbeddedThumbnail' -as [type])) {
        Add-Type -TypeDefinition @'
using System;

public static class PhoneEmbeddedThumbnail {
    private static int Read16(byte[] b, int p, bool little) => little
        ? b[p] | (b[p + 1] << 8) : (b[p] << 8) | b[p + 1];
    private static uint Read32(byte[] b, int p, bool little) => little
        ? (uint)(Read16(b, p, true) | (Read16(b, p + 2, true) << 16))
        : (uint)((Read16(b, p, false) << 16) | Read16(b, p + 2, false));

    public static byte[] Extract(byte[] b) {
        for (int p = 2; p + 4 <= b.Length && b[p] == 255;) {
            int marker = b[p + 1];
            if (marker == 255) { p++; continue; }
            if (marker == 218 || marker == 217) break;
            int length = Read16(b, p + 2, false);
            if (length < 2 || p + 2 + length > b.Length) break;
            int end = p + 2 + length;
            if (marker == 225 && length >= 16 && b[p + 4] == 69 && b[p + 5] == 120 &&
                b[p + 6] == 105 && b[p + 7] == 102 && b[p + 8] == 0 && b[p + 9] == 0) {
                int tiff = p + 10;
                bool little = b[tiff] == 73 && b[tiff + 1] == 73;
                bool big = b[tiff] == 77 && b[tiff + 1] == 77;
                if ((!little && !big) || Read16(b, tiff + 2, little) != 42) return null;
                long first = tiff + (long)Read32(b, tiff + 4, little);
                if (first < tiff + 8 || first + 2 > end) return null;
                long next = first + 2 + 12L * Read16(b, (int)first, little);
                if (next + 4 > end) return null;
                uint ifdOffset = Read32(b, (int)next, little);
                long ifd = tiff + (long)ifdOffset;
                if (ifdOffset < 8 || ifd + 2 > end) return null;
                int count = Read16(b, (int)ifd, little);
                if (ifd + 2 + 12L * count > end) return null;
                long offset = 0, size = 0;
                for (int j = 0, item = (int)ifd + 2; j < count; j++, item += 12) {
                    if (Read16(b, item + 2, little) != 4 || Read32(b, item + 4, little) != 1) continue;
                    int tag = Read16(b, item, little);
                    if (tag == 513) offset = Read32(b, item + 8, little);
                    if (tag == 514) size = Read32(b, item + 8, little);
                }
                if (offset < 8 || size < 4 || tiff + offset + size > end) return null;
                int start = (int)(tiff + offset);
                if (b[start] != 255 || b[start + 1] != 216) return null;
                var data = new byte[(int)size];
                Buffer.BlockCopy(b, start, data, 0, data.Length);
                return data;
            }
            p = end;
        }
        return null;
    }
}
'@
    }
    $small = [PhoneEmbeddedThumbnail]::Extract($Bytes)
    if ($small) { return ,$small }
}

function New-PhoneThumbnail([byte[]]$Bytes, [switch]$PrefixOnly) {
    Add-Type -AssemblyName System.Drawing
    $embedded = Get-PhoneExifThumbnail $Bytes
    if ($PrefixOnly -and !$embedded) { return }
    $raw = if ($embedded) { $embedded } else { $Bytes }
    $bitmap = $null
    try {
        $bitmap = New-PhoneBitmap $raw
        $thumb = [Drawing.Bitmap]::new($phoneThumbWidth, $phoneThumbHeight)
        $gfx = [Drawing.Graphics]::FromImage($thumb)
        try {
            $gfx.InterpolationMode = 'HighQualityBicubic'
            $ratio = $phoneThumbWidth / $phoneThumbHeight
            $cropWidth = [Math]::Min([double]$bitmap.Width, $bitmap.Height * $ratio)
            $cropHeight = [Math]::Min([double]$bitmap.Height, $bitmap.Width / $ratio)
            $dest = [Drawing.Rectangle]::new(0, 0, $phoneThumbWidth, $phoneThumbHeight)
            $attrs = [Drawing.Imaging.ImageAttributes]::new()
            try {
                $attrs.SetWrapMode([Drawing.Drawing2D.WrapMode]::TileFlipXY)
                $gfx.DrawImage($bitmap, $dest, [single](($bitmap.Width - $cropWidth) / 2),
                    [single](($bitmap.Height - $cropHeight) / 2), [single]$cropWidth, [single]$cropHeight,
                    [Drawing.GraphicsUnit]::Pixel, $attrs)
            } finally { $attrs.Dispose() }
        } finally { $gfx.Dispose() }
        $thumb
    } catch {
        if ($thumb) { $thumb.Dispose() }
    } finally { if ($bitmap) { $bitmap.Dispose() } }
}
