[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9]+$')][string]$WirelessDeviceSerial,
    [string]$InitialFolder,
    [guid]$TrayLifetime,
    [switch]$NativeWindow
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'PhoneHubAppearance.ps1')
$desktopRuntime = [IO.Path]::GetDirectoryName([Windows.Forms.ListView].Assembly.Location)
$galleryReferences = @(
    'System.Windows.Forms.dll', 'System.Windows.Forms.Primitives.dll',
    'System.Drawing.Common.dll', 'System.Drawing.Primitives.dll',
    'System.ComponentModel.Primitives.dll', 'System.ComponentModel.TypeConverter.dll',
    'System.Collections.dll', 'System.Threading.dll', 'System.Threading.ThreadPool.dll', 'System.Threading.Timer.dll',
    'System.Runtime.dll', 'System.Private.Windows.GdiPlus.dll', 'System.Private.Windows.Core.dll', 'Microsoft.Win32.Registry.dll'
) | ForEach-Object {
    $reference = Join-Path $PSHOME "ref/$_"
    if (Test-Path -LiteralPath $reference -PathType Leaf) { $reference } else { Join-Path $desktopRuntime $_ }
} | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf }
$gallerySources = @('PhoneGalleryControls.cs', 'PhoneGalleryWindow.cs', 'PhoneGalleryAlbumList.cs', 'PhoneGalleryScrollMotion.cs', 'PhoneGalleryList.cs') |
    ForEach-Object { Join-Path $PSScriptRoot $_ }
$sdk = Join-Path $PSScriptRoot 'vendor/webview2'
$useWebView = $false
if (!$NativeWindow) {
    try {
        $core = Join-Path $sdk 'Microsoft.Web.WebView2.Core.dll'
        $ui = Join-Path $sdk 'Microsoft.Web.WebView2.WinForms.dll'
        $architecture = [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString().ToLowerInvariant()
        $loader = Join-Path $sdk "runtimes/win-$architecture/native/WebView2Loader.dll"
        if (!(Test-Path -LiteralPath $loader -PathType Leaf)) { throw '缺少对应架构的 WebView2 加载器。' }
        $null = [Runtime.InteropServices.NativeLibrary]::Load($loader)
        Add-Type -Path $core, $ui
        $null = [Microsoft.Web.WebView2.Core.CoreWebView2Environment]::GetAvailableBrowserVersionString()
        $useWebView = $true
    } catch {
        Write-Warning ('无法启动 WebView2，正在打开兼容界面。' + $_.Exception.GetBaseException().Message)
    }
}
if (!('NorthCedar.PhoneHub.GalleryWindow' -as [type])) {
    if ($useWebView) {
        $sources = $gallerySources + (Join-Path $PSScriptRoot 'PhoneGalleryWeb.cs')
        $references = @($galleryReferences) + @($core, $ui,
            (Join-Path $PSHOME 'ref/System.Text.Json.dll'), (Join-Path $PSHOME 'ref/System.Memory.dll'),
            (Join-Path $PSHOME 'ref/mscorlib.dll'))
        Import-PhoneHubCachedAssembly -Name 'PhoneGalleryWeb' -SourcePaths $sources -ReferencedAssemblies $references -IgnoreWarnings
    } else {
        Import-PhoneHubCachedAssembly -Name 'PhoneGalleryNative' -SourcePaths $gallerySources -ReferencedAssemblies $galleryReferences
    }
}
. (Join-Path $PSScriptRoot 'PhonePhoto.ps1')
$transport = Join-Path $PSScriptRoot 'PhoneFileTransport.ps1'
$root = '/storage/emulated/0'
$script:folder = $root
$script:job = $null
$script:batch = $null
$script:saveDialogOpen = $false
$script:thumbnailJob = $null
$script:previewJob = $null
$script:pendingPreview = $null
$script:attemptedThumbs = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$script:fallbackThumbs = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$script:lastPhotoTop = -1
$script:photoScrollDirection = 1
$script:previewCache = [Collections.Specialized.OrderedDictionary]::new([StringComparer]::Ordinal)
$script:previewCacheBytes = 0L
$script:visibleEntries = @()
$script:albumIndex = @()
$script:directoryPhotoDates = $null
$script:photoDatesAt = [DateTime]::MinValue
$script:recentFolders = [Collections.Specialized.OrderedDictionary]::new([StringComparer]::Ordinal)
$script:photoView = !$InitialFolder
$script:fillingAlbums = $false
$script:viewGeneration = 0
$script:nextAlbumRetry = $null
$script:shownImage = $null
$script:syncJob = $null
$script:lastSyncAt = [DateTime]::MinValue
$script:nextAutoRefresh = [DateTime]::UtcNow.AddSeconds(4)
$runspace = [runspacefactory]::CreateRunspace()
$runspace.Open()
$thumbnailSpace = [runspacefactory]::CreateRunspace()
$thumbnailSpace.Open()
$previewSpace = [runspacefactory]::CreateRunspace()
$previewSpace.Open()
$syncSpace = [runspacefactory]::CreateRunspace()
$syncSpace.Open()
$openPhotoExtension = '^\.(jpe?g|jfif|jpe|png|bmp|gif|tiff?|heic|heif|webp|avif|dng|raw|jxl|ico)$'
$openFileExtension = '^\.(mp3|m4a|aac|wav|flac|ogg|opus|mp4|m4v|mov|mkv|avi|wmv|webm|pdf|docx?|xlsx?|pptx?|wps|et|dps|odt|ods|odp|rtf|txt|md|csv|tsv)$'


$theme = [NorthCedar.PhoneHub.GalleryTheme]
$form = [NorthCedar.PhoneHub.GalleryWindow]::new()
$form.SuspendLayout()
$form.Text = '手机互通'
$windowIcon = [Drawing.Icon]::new($phoneHubIconPath)
$form.Icon = $windowIcon
$form.Add_HandleCreated({
    if (Test-Path -LiteralPath $phoneHubExecutablePath -PathType Leaf) {
        [PhoneHubIdentity]::SetWindow($form.Handle, $phoneHubExecutablePath, $phoneHubIconPath)
    }
})
$form.StartPosition = 'CenterScreen'
$form.Size = [Drawing.Size]::new(1210, 720)
$form.MinimumSize = [Drawing.Size]::new(860, 500)
$form.AutoScaleMode = 'Dpi'
$form.AutoScaleDimensions = [Drawing.SizeF]::new(96, 96)

$form.BackColor = $theme::Paper
$form.ForeColor = $theme::Ink
$form.KeyPreview = $true

$web = $null
$script:webInit = $null
$script:openNativeFallback = $false
$script:allowExit = !$TrayLifetime
$script:showSignal = $null
$script:trayStopSignal = $null
if ($TrayLifetime) {
    $null = [Threading.EventWaitHandle]::TryOpenExisting(('Local\LanLink.PhoneHub.ShowFiles.' + $TrayLifetime.ToString('N')), [ref]$script:showSignal)
    $null = [Threading.EventWaitHandle]::TryOpenExisting(('Local\LanLink.PhoneClipboard.TrayStop.' + $TrayLifetime.ToString('N')), [ref]$script:trayStopSignal)
}
if ($useWebView) {
    $shellFolder = Join-Path $PSScriptRoot 'ui'
    $profile = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'NorthCedar.PhoneHub/WebView2'
    $web = [NorthCedar.PhoneHub.GalleryWebFrontend]::new($form, $shellFolder, $profile, $windowIcon)
    $pathLabel = $web.PathLabel
    $pathLabel.Text = if ($InitialFolder) { '手机文件' } else { '所有照片' }
    $message = $web.Message
    $previewHeading = $web.PreviewHeading
    $previewTitle = $web.PreviewTitle
    $preview = $web.Preview
    $bar = $web.Bar
    $up = $web.Up
    $copy = $web.Copy
    $view = $web.Open
    $save = $web.Save
    $files = $web.Entries
    $albumSelector = $web.Albums
    $albumSelector.SetAlbums([string[]]@('所有照片'), [string[]]@(''), -1)
    $web.FilesFolder.Tag = $root
    $web.Downloads.Tag = "$root/Download"
    $folderButtons = @($web.FilesFolder, $web.Downloads)
} else {
    . (Join-Path $PSScriptRoot 'PhoneGalleryNativeUi.ps1')
}
function Get-SelectedEntry {
    $index = $files.SelectedIndex
    if ($index -ge 0 -and $index -lt $script:visibleEntries.Count) { $script:visibleEntries[$index] }
}

function Test-Photo($Entry) {
    $Entry -and $Entry.Photo
}

function Get-OpenExtension($Entry) {
    if (!$Entry -or $Entry.Directory) { return }
    $extension = [IO.Path]::GetExtension($Entry.Name)
    if ($extension -match $openPhotoExtension -or $extension -match $openFileExtension) {
        $extension.ToLowerInvariant()
    }
}

function Update-Actions {
    $entry = Get-SelectedEntry
    $busy = [bool]$script:job -or [bool]$script:batch
    $bar.Enabled = !$busy
    $up.Visible = !$script:photoView -and $script:folder -cne $root
    $up.Enabled = !$busy -and !$script:photoView -and $script:folder -cne $root
    $albumSelector.Enabled = !$busy
    $albumSelector.HighlightSelection = $script:photoView
    $files.Enabled = !$busy
    $view.Enabled = !$busy -and [bool](Get-OpenExtension $entry)
    $copy.Enabled = !$busy -and (Test-Photo $entry)
    $save.Enabled = !$busy -and $entry -and !$entry.Directory
    if ($web) {
        $web.Upload.Enabled = !$busy
        $web.PhotoView = $script:photoView
    }
    foreach ($button in $folderButtons) {
        $button.Enabled = !$busy
        $active = !$script:photoView -and ($script:folder -ceq $button.Tag -or ($button.Tag -cne $root -and $script:folder.StartsWith("$($button.Tag)/", [StringComparison]::Ordinal)))
        $button.Current = $active
    }
}

function Show-Photo([Drawing.Bitmap]$Image, [string]$Path) {
    $old = $preview.Image
    $preview.Image = $Image
    if ($old) { $old.Dispose() }
    $script:shownImage = $Path
    $previewTitle.Text = if ($Image) { "$($Image.Width) × $($Image.Height)" } else { '' }
    if (!$Image) { $previewHeading.Text = '预览' }
    if (!$web) { $preview.Invalidate() }
}

function Cancel-PhotoPreview {
    $script:pendingPreview = $null
    if ($script:previewJob) { $script:previewJob.Cancel.Cancel() }
}

function Get-PhotoCacheKey($Entry) { "$($Entry.DateMs):$($Entry.Path)" }

function Add-PreviewCacheEntry([string]$Key, [byte[]]$Bytes) {
    if (!$Bytes -or $Bytes.Length -gt 8MB -or $script:previewCache.Contains($Key)) { return }
    while ($script:previewCache.Count -ge 6 -or $script:previewCacheBytes + $Bytes.Length -gt 24MB) {
        $script:previewCacheBytes -= $script:previewCache[0].Length
        $script:previewCache.RemoveAt(0)
    }
    $script:previewCache.Add($Key, $Bytes)
    $script:previewCacheBytes += $Bytes.Length
}

function Clear-PhotoCaches {
    $files.ClearThumbnails()
    $script:previewCache.Clear()
    $script:previewCacheBytes = 0
}

function Queue-SelectedPhotoPreview {
    $entry = Get-SelectedEntry
    if ((Test-Photo $entry) -and ($script:shownImage -ceq $entry.Path -or $script:pendingPreview.Path -ceq $entry.Path -or
        ($script:previewJob.Path -ceq $entry.Path -and !$script:previewJob.Cancel.IsCancellationRequested))) { return }
    Cancel-PhotoPreview
    Show-Photo $null $null
    if ($entry -and !$entry.Directory) { $previewHeading.Text = $entry.Name }
    if (Test-Photo $entry) {
        $previewTitle.Text = '正在读取预览…'
        $key = Get-PhotoCacheKey $entry
        $earliest = [DateTime]::UtcNow
        if (!$script:previewCache.Contains($key)) { $earliest = $earliest.AddMilliseconds(170) }
        $script:pendingPreview = @{ Path = $entry.Path; CacheKey = $key; Earliest = $earliest }
    }
}

function Get-AlbumListSignature($Albums) {
    if (!$Albums -or !$Albums.Count) { return '' }
    $sb = [Text.StringBuilder]::new(1024)
    $null = $sb.Append($Albums.Count).Append('|')
    foreach ($a in $Albums) {
        $null = $sb.Append($a.Key).Append(':').Append($a.Photos.Count).Append(';')
    }
    $null = $sb.Append('#')
    foreach ($p in $Albums[0].Photos) {
        $null = $sb.Append($p.Path).Append('|').Append($p.DateMs).Append("`n")
    }
    $sb.ToString()
}

function Get-EntryListSignature($Entries) {
    if (!$Entries -or !$Entries.Count) { return '' }
    $sb = [Text.StringBuilder]::new(512)
    $null = $sb.Append($Entries.Count).Append('|')
    foreach ($e in $Entries) {
        $null = $sb.Append($e.Path).Append('|').Append($e.DateMs).Append('|').Append($e.Directory).Append("`n")
    }
    $sb.ToString()
}

function Cancel-AutoRefresh {
    if ($script:syncJob) { $script:syncJob.Cancel.Cancel() }
}

function Set-FileRows([Collections.IList]$Rows, [switch]$Soft) {
    $prevSelectedPath = if ($Soft) { (Get-SelectedEntry)?.Path } else { $null }
    if ($script:thumbnailJob) { $script:thumbnailJob.Cancel.Cancel() }
    if (!$Soft) {
        Cancel-PhotoPreview
        Show-Photo $null $null
    }
    $script:viewGeneration++
    $script:visibleEntries = $Rows
    $script:attemptedThumbs.Clear()
    $script:fallbackThumbs.Clear()
    $displayRows = [NorthCedar.PhoneHub.GalleryRow[]]::new($Rows.Count)
    $restoredIndex = -1
    for ($i = 0; $i -lt $Rows.Count; $i++) {
        $entry = $Rows[$i]
        $displayRows[$i] = [NorthCedar.PhoneHub.GalleryRow]::new($entry.Name, $entry.Path, $entry.DateMs, $entry.Directory, $entry.Photo)
        if ($prevSelectedPath -and $restoredIndex -lt 0 -and $entry.Path -ceq $prevSelectedPath) {
            $restoredIndex = $i
        }
    }
    if ($web) { $files.SetRows($displayRows, $Soft.IsPresent) } else { $files.SetRows($displayRows) }
    if ($Soft) {
        if ($restoredIndex -ge 0) {
            $files.SelectedIndex = $restoredIndex
        } else {
            Cancel-PhotoPreview
            Show-Photo $null $null
        }
    }
    $script:lastPhotoTop = -1
    $script:photoScrollDirection = 1
}

function Show-SelectedAlbum([switch]$Soft) {
    $index = $albumSelector.SelectedIndex
    if ($index -lt 0 -or $index -ge $script:albumIndex.Count) { return }
    $script:photoView = $true
    $files.DetailHeader = '照片时间'
    $album = $script:albumIndex[$index]
    $pathLabel.Text = if ($index -eq 0) { '所有照片' } else { $album.Label }
    Set-FileRows $album.Photos -Soft:$Soft
    $message.Text = if ($album.Photos.Count) { "$($album.Photos.Count) 张照片" } else { '没有可显示的共享照片' }
    Update-Actions
}

function Set-AlbumChoices($Albums, [switch]$Soft) {
    $oldKey = ''
    if ($script:photoView -and $albumSelector.SelectedIndex -ge 0 -and $albumSelector.SelectedIndex -lt $script:albumIndex.Count) {
        $oldKey = $script:albumIndex[$albumSelector.SelectedIndex].Key
    }
    $script:albumIndex = $Albums
    $script:fillingAlbums = $true
    try {
        $index = 0
        for ($i = 0; $i -lt $Albums.Count; $i++) {
            if ($Albums[$i].Key -ceq $oldKey) { $index = $i; break }
        }
        $labels = [string[]]@($Albums | ForEach-Object Label)
        $numbers = [string[]]@($Albums | ForEach-Object { $_.Photos.Count.ToString('N0') })
        $albumSelector.SetAlbums($labels, $numbers, $index)
    } finally {
        $script:fillingAlbums = $false
    }
    Show-SelectedAlbum -Soft:$Soft
}

function Copy-Preview {
    $png = [IO.MemoryStream]::new()
    try {
        $clip = New-PhonePhotoClipboardData $preview.Image $png
        [Windows.Forms.Clipboard]::SetDataObject($clip, $true, 8, 75)
        $message.Text = '图片已复制。可到支持图片的应用按 Ctrl+V。'
    } finally { $png.Dispose() }
}

function New-FileJob([string]$Action, $Path, [string]$Destination, $JobRunspace, [byte[]]$PreviewSource, $PhotoDates) {
    $token = [Threading.CancellationTokenSource]::new()
    $progress = $null
    if ($Action -eq 'Thumbnails') { $progress = [Collections.Concurrent.ConcurrentQueue[object]]::new() }
    $worker = [PowerShell]::Create()
    $worker.Runspace = $JobRunspace
    $workerScript = @'
param($Transport, $RequestedAction, $RemotePath, $Serial, $LocalPath, $Token, $CachedPreview, $ThumbnailProgress, $PhotoDates)
$ErrorActionPreference = 'Stop'
if ($CachedPreview) {
    $Token.ThrowIfCancellationRequested()
    . (Join-Path (Split-Path -Parent $Transport) 'PhonePhoto.ps1')
    return @{ PreviewBitmap = (New-PhoneBitmap $CachedPreview) }
}
. $Transport
Read-PhoneFileOperation $RequestedAction $RemotePath $Serial $LocalPath $Token $ThumbnailProgress $PhotoDates
'@
    $nativeAction = switch ($Action) {
        'Copy' { 'Photo' }
        'Open' { if ([IO.Path]::GetExtension($Path) -match $openPhotoExtension) { 'Save' } else { 'Open' } }
        default { $Action }
    }
    $null = $worker.AddScript($workerScript)
    foreach ($argument in @($transport, $nativeAction, $Path, $WirelessDeviceSerial, $Destination, $token.Token, $PreviewSource, $progress, $PhotoDates)) {
        $null = $worker.AddArgument($argument)
    }
    @{ Worker = $worker; Ticket = $worker.BeginInvoke(); Cancel = $token; Action = $Action; Path = $Path; Progress = $progress }
}

function Show-PhoneFolder([string]$Path, $Entries, [switch]$Soft) {
    $script:photoView = $false
    $files.DetailHeader = '时间 / 类型'
    $albumSelector.ClearSelected()
    $script:folder = $Path
    $relative = $Path.Substring($root.Length)
    $pathLabel.Text = "手机共享存储$($relative.Replace('/', '  /  '))"
    Set-FileRows $Entries -Soft:$Soft
    $message.Text = "$($Entries.Count) 个项目"
}

function Start-FileOperation([string]$Action, [string]$Path, [string]$Destination, [switch]$Fresh) {
    if ($script:job) { return }
    Cancel-AutoRefresh
    $script:nextAlbumRetry = $null
    Cancel-PhotoPreview
    if ($script:thumbnailJob) { $script:thumbnailJob.Cancel.Cancel() }
    $dates = $null
    if ($Action -eq 'List' -and !$Fresh) {
        $now = [DateTime]::UtcNow
        $cached = $script:recentFolders[$Path]
        if ($cached -and ($now - $cached.ReadAt).TotalSeconds -lt 3) {
            Show-PhoneFolder $Path $cached.Entries
            Update-Actions
            return
        }
        if ($Path -cne $root -and ($now - $script:photoDatesAt).TotalMinutes -lt 5) {
            $dates = $script:directoryPhotoDates
        }
    }
    $script:job = New-FileJob $Action $Path $Destination $runspace -PhotoDates $dates
    $message.Text = switch ($Action) {
        'Albums' { '正在读取手机相册…' }
        'List' { '正在读取目录…' }
        'Save' { '正在保存文件…' }
        'Upload' { '正在上传文件到手机…' }
        'Open' { '正在读取文件，准备在电脑上打开…' }
        default { '正在读取图片…' }
    }
    Update-Actions
}

function Step-BatchQueue {
    $batch = $script:batch
    if (!$batch -or $script:job) { return }
    if ($batch.Index -ge $batch.Items.Count) {
        $script:batch = $null
        if ($batch.Action -eq 'Save') {
            $summary = "已批量保存 $($batch.Succeeded) 个文件到 $($batch.TargetLabel)"
            if ($batch.Failed -gt 0) { $summary += "（失败 $($batch.Failed) 个）" }
            $message.Text = $summary
        } elseif ($batch.Action -eq 'Upload') {
            $summary = "已传到手机：$($batch.Succeeded) 个文件（$($batch.TargetLabel)）"
            if ($batch.Failed -gt 0) { $summary += "，失败 $($batch.Failed) 个" }
            $script:recentFolders.Clear()
            if (!$script:photoView -and $script:folder -ceq $batch.RemoteDir -and $batch.Succeeded -gt 0) {
                Start-FileOperation 'List' $script:folder -Fresh
            } elseif ($batch.Succeeded -gt 0) {
                $script:nextAutoRefresh = [DateTime]::UtcNow.AddMilliseconds(900)
            }
            $message.Text = $summary
        }
        Update-Actions
        return
    }
    $item = $batch.Items[$batch.Index]
    $current = $batch.Index + 1
    $total = $batch.Items.Count
    $script:job = New-FileJob $batch.Action $item.Remote $item.Local $runspace
    $verb = if ($batch.Action -eq 'Upload') { '正在上传' } else { '正在批量保存' }
    $message.Text = "$verb ($current/$total)：$($item.Name)"
    Update-Actions
}

function Complete-FileOperation {
    $done = $script:job
    if (!$done -or $done.Completing -or !$done.Ticket.IsCompleted) { return }
    $done.Completing = $true
    try {
        $result = $done.Worker.EndInvoke($done.Ticket)[0]
        if ($done.Action -eq 'Albums') {
            $script:directoryPhotoDates = $result.PhotoDates
            $script:photoDatesAt = [DateTime]::UtcNow
            $script:lastSyncAt = [DateTime]::UtcNow
            $script:nextAutoRefresh = [DateTime]::UtcNow.AddMilliseconds(4000)
            Set-AlbumChoices $result.Albums
        } elseif ($done.Action -eq 'List') {
            if ($script:recentFolders.Contains($done.Path)) { $script:recentFolders.Remove($done.Path) }
            if ($script:recentFolders.Count -ge 8) { $script:recentFolders.RemoveAt(0) }
            $script:recentFolders.Add($done.Path, @{ Entries = $result.Entries; ReadAt = [DateTime]::UtcNow })
            $script:lastSyncAt = [DateTime]::UtcNow
            $script:nextAutoRefresh = [DateTime]::UtcNow.AddMilliseconds(4000)
            Show-PhoneFolder $done.Path $result.Entries
        } elseif ($done.Action -eq 'Save') {
            if ($script:batch -and $script:batch.Action -eq 'Save') {
                $script:batch.Succeeded++
                $script:batch.Index++
            } else {
                $message.Text = "已保存到 $($result.SavedPath)"
            }
        } elseif ($done.Action -eq 'Upload') {
            if ($script:batch -and $script:batch.Action -eq 'Upload') {
                $script:batch.Succeeded++
                $script:batch.Index++
            } else {
                $message.Text = "已上传到 $($result.UploadedPath)"
            }
        } elseif ($done.Action -eq 'Open') {
            try { Start-Process -FilePath $result.SavedPath -ErrorAction Stop }
            catch { throw 'Windows 无法打开此文件，请检查此格式的默认应用。' }
            $entry = Get-SelectedEntry
            if ((Test-Photo $entry) -and $entry.Path -ceq $done.Path -and $script:shownImage -cne $done.Path) {
                $previewTitle.Text = '已交给 Windows 图片应用打开'
                try {
                    $local = Get-Item -LiteralPath $result.SavedPath
                    if ($local.Length -le 64MB) { Show-Photo (New-PhoneBitmap ([IO.File]::ReadAllBytes($local.FullName))) $done.Path }
                } catch {
                    # Windows may have a viewer for formats the built-in preview decoder cannot read.
                }
            }
            $message.Text = '已用 Windows 默认应用打开。'
        } else {
            Show-Photo (New-PhoneBitmap $result.Bytes) $done.Path
            Copy-Preview
        }
    } catch {
        $failure = $_.Exception.GetBaseException()
        if ($script:batch -and $done.Action -eq $script:batch.Action) {
            $script:batch.Failed++
            $script:batch.Index++
        } else {
            $message.Text = if ($done.Action -eq 'Open' -and $failure.Data['PhoneFileReadLimit']) {
                '文件超过 64 MiB，请先保存到电脑再打开。'
            } else { $failure.Message }
            if ($done.Action -eq 'Albums' -and $failure.Data['WaitingForPhone']) {
                $script:nextAlbumRetry = [DateTime]::UtcNow.AddMilliseconds(1000)
            }
        }
    } finally {
        $done.Worker.Dispose()
        $done.Cancel.Dispose()
        $script:job = $null
        if ($script:batch) { Step-BatchQueue }
        else {
            if ($previewTitle.Text -ceq '正在读取预览…') { Queue-SelectedPhotoPreview }
            Update-Actions
        }
    }
}

function Update-PhotoPreview {
    $work = $script:previewJob
    if ($work) {
        if (!$work.Ticket.IsCompleted) { return }
        $script:previewJob = $null
        $entry = Get-SelectedEntry
        $current = !$work.Cancel.IsCancellationRequested -and $entry.Path -ceq $work.Path -and $work.Generation -eq $script:viewGeneration
        $bitmap = $null
        try {
            $result = $work.Worker.EndInvoke($work.Ticket)[0]
            $bitmap = $result.PreviewBitmap
            if ($current) {
                if ($bitmap) {
                    Add-PreviewCacheEntry $work.CacheKey $result.PreviewSource
                    Show-Photo $bitmap $work.Path
                    $bitmap = $null
                } else { $previewTitle.Text = '无法在这里预览，可双击用电脑打开' }
            }
        } catch { if ($current) { $previewTitle.Text = '无法在这里预览，可双击用电脑打开' } }
        finally {
            if ($bitmap) { $bitmap.Dispose() }
            $work.Worker.Dispose()
            $work.Cancel.Dispose()
        }
    }
    $pending = $script:pendingPreview
    if ($script:job -or !$pending -or [DateTime]::UtcNow -lt $pending.Earliest) { return }
    $script:pendingPreview = $null
    $cachedPreview = $script:previewCache[$pending.CacheKey]
    $script:previewJob = New-FileJob 'Preview' $pending.Path '' $previewSpace $cachedPreview
    $script:previewJob.Generation = $script:viewGeneration
    $script:previewJob.CacheKey = $pending.CacheKey
}

function Publish-RowThumbnail($Pending, $Result) {
    if (!$Result) { return }
    $index = $Pending.Indices[$Result.Path]
    if ($Pending.Generation -ne $script:viewGeneration -or $Pending.Cancel.IsCancellationRequested -or $null -eq $index) {
        if ($Result.Bitmap) { $Result.Bitmap.Dispose() }
        return
    }
    $null = $Pending.Received.Add($Result.Path)
    if ($Result.Bitmap) {
        $files.SetThumbnail($index, $Result.Bitmap)
    } else {
        $null = $script:attemptedThumbs.Add($Result.Path)
        if ($Result.CanRetry) { $null = $script:fallbackThumbs.Add($Result.Path) }
    }
}

function Update-Thumbnails {
    $first = $files.FirstVisibleIndex
    $last = $files.LastVisibleIndex
    if ($first -ge 0 -and $script:lastPhotoTop -ge 0 -and $first -ne $script:lastPhotoTop) {
        $script:photoScrollDirection = [Math]::Sign($first - $script:lastPhotoTop)
    }
    $script:lastPhotoTop = $first
    $pending = $script:thumbnailJob
    if ($pending) {
        if (!$pending.Ticket.IsCompleted -and $first -ge 0 -and ($last -lt $pending.Min -or $first -gt $pending.Max)) {
            $pending.Cancel.Cancel()
        }
        if ($null -ne $pending.Progress) {
            $progressItem = $null
            # Keep the UI queue responsive when multiple compressed thumbnails arrive at once.
            for ($i = 0; $i -lt 5 -and $pending.Progress.TryDequeue([ref]$progressItem); $i++) {
                Publish-RowThumbnail $pending $progressItem
            }
            if (!$pending.Progress.IsEmpty) { return }
        }
        if (!$pending.Ticket.IsCompleted) { return }
        # Completion and enqueue happen on the same worker, so check the queue after observing completion.
        if ($null -ne $pending.Progress -and !$pending.Progress.IsEmpty) { return }
        $script:thumbnailJob = $null
        try {
            foreach ($result in $pending.Worker.EndInvoke($pending.Ticket)[0].Items) {
                Publish-RowThumbnail $pending $result
            }
        } catch {
            if (!$pending.Cancel.IsCancellationRequested -and $pending.Generation -eq $script:viewGeneration) {
                foreach ($unavailable in $pending.Indices.Keys) {
                    if (!$pending.Received.Contains($unavailable)) { $null = $script:attemptedThumbs.Add($unavailable) }
                }
            }
        } finally {
            if ($pending.Cancel.IsCancellationRequested -and $pending.Generation -eq $script:viewGeneration -and
                $pending.Action -eq 'ThumbnailFull' -and !$pending.Received.Contains($pending.Path)) {
                $null = $script:fallbackThumbs.Add($pending.Path)
            }
            $pending.Worker.Dispose()
            $pending.Cancel.Dispose()
        }
    }
    if ($first -lt 0 -or $script:job -or $script:batch -or $script:previewJob -or $script:pendingPreview) { return }
    $explicitVisible = if ($web -and $files.VisibleIndices -and $files.VisibleIndices.Length -gt 0) { @($files.VisibleIndices) } else { $null }
    $candidateIndices = if ($explicitVisible) {
        $explicitVisible
    } else {
        $screen = $last - $first + 1
        $nearby = if ($script:photoScrollDirection -lt 0) {
            if ($first -gt 0) { ($first - 1)..([Math]::Max(0, $first - $screen)) }
        } elseif ($last -lt $files.RowCount - 1) {
            ($last + 1)..([Math]::Min($files.RowCount - 1, $last + $screen))
        }
        @($first..$last) + @($nearby | Where-Object { $null -ne $_ })
    }
    $indices = [Collections.Hashtable]::new([StringComparer]::Ordinal)
    $paths = [Collections.Generic.List[string]]::new()
    $max = $min = $null
    $pathBudget = 0
    $action = 'Thumbnails'
    foreach ($index in $candidateIndices) {
        if ($index -lt 0 -or $index -ge $script:visibleEntries.Count) { continue }
        $entry = $script:visibleEntries[$index]
        if (!$entry.Photo -or $files.HasThumbnail($index) -or $script:attemptedThumbs.Contains($entry.Path)) { continue }
        $cost = $entry.Path.Length * 4 + 3
        if ($paths.Count -ge 40 -or $pathBudget + $cost -gt 16000) { break }
        $pathBudget += $cost
        $indices[$entry.Path] = $index
        $paths.Add($entry.Path)
        $min = if ($null -eq $min) { $index } else { [Math]::Min($min, $index) }
        $max = if ($null -eq $max) { $index } else { [Math]::Max($max, $index) }
    }
    if (!$paths.Count) {
        $fallbackRange = if ($explicitVisible) { $explicitVisible } else { @($first..$last) }
        foreach ($index in $fallbackRange) {
            if ($index -lt 0 -or $index -ge $script:visibleEntries.Count) { continue }
            $entry = $script:visibleEntries[$index]
            if (!$entry.Photo -or $files.HasThumbnail($index) -or !$script:fallbackThumbs.Remove($entry.Path)) { continue }
            $action = 'ThumbnailFull'
            $indices[$entry.Path] = $index
            $paths.Add($entry.Path)
            $min = $max = $index
            break
        }
    }
    if (!$paths.Count) { return }
    $request = if ($action -eq 'ThumbnailFull') { $paths[0] } else { ,$paths.ToArray() }
    $script:thumbnailJob = New-FileJob $action $request '' $thumbnailSpace
    $script:thumbnailJob.Indices = $indices
    $script:thumbnailJob.Received = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $script:thumbnailJob.Generation = $script:viewGeneration
    $script:thumbnailJob.Min = $min
    $script:thumbnailJob.Max = $max
}

function Copy-SelectedPhoto {
    $entry = Get-SelectedEntry
    if ($script:job -or !(Test-Photo $entry)) { return }
    if ($preview.Image -and $script:shownImage -ceq $entry.Path) {
        try { Copy-Preview } catch { $message.Text = '剪贴板正忙，请再试一次。' }
    } else { Start-FileOperation 'Copy' $entry.Path }
}

function Open-SelectedFile {
    $entry = Get-SelectedEntry
    if ($script:job -or !$entry -or $entry.Directory) { return }
    $extension = Get-OpenExtension $entry
    if (!$extension) {
        $message.Text = '这种文件格式请先保存，再用支持它的应用打开。'
        return
    }
    try {
        $photo = $extension -match $openPhotoExtension
        $cacheName = if ($photo) { 'NorthCedar.PhoneHub.OpenedPhotos' } else { 'NorthCedar.PhoneHub.OpenedFiles' }
        $cache = Join-Path ([IO.Path]::GetTempPath()) $cacheName
        $prefix = if ($photo) { 'photo-' } else { 'file-' }
        $allowed = if ($photo) { $openPhotoExtension } else { $openFileExtension }
        $null = New-Item -Path $cache -ItemType Directory -Force
        if ((Get-Item -LiteralPath $cache -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw '打开文件用的临时目录无法验证。'
        }
        $expiry = [DateTime]::UtcNow.AddDays(-1)
        foreach ($item in (Get-ChildItem -LiteralPath $cache -File)) {
            if ($item.BaseName -cmatch ('^' + $prefix + '[a-f0-9]{32}$') -and $item.Extension -match $allowed -and
                $item.LastWriteTimeUtc -lt $expiry -and !$item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
                try { [IO.File]::Delete($item.FullName) } catch [IO.IOException] {}
            }
        }
        $local = Join-Path $cache ($prefix + [Guid]::NewGuid().ToString('N') + $extension)
        Start-FileOperation 'Open' $entry.Path $local
    } catch { $message.Text = $_.Exception.GetBaseException().Message }
}

$files.Add_SelectedIndexChanged({
    Queue-SelectedPhotoPreview
    Update-Actions
})
$files.Add_ItemActivated({
    $entry = Get-SelectedEntry
    if ($entry.Directory) { Start-FileOperation 'List' $entry.Path }
    elseif ($entry) { Open-SelectedFile }
})

$albumSelector.Add_SelectedIndexChanged({
    if ($script:fillingAlbums -or $albumSelector.SelectedIndex -lt 0) { return }
    if (!$script:albumIndex.Count) { Start-FileOperation 'Albums'; return }
    Show-SelectedAlbum
})
function Refresh-Gallery {
    Clear-PhotoCaches
    $script:recentFolders.Clear()
    if ($script:photoView) { Start-FileOperation 'Albums' } else { Start-FileOperation 'List' $script:folder -Fresh }
}
function Save-SelectedFile {
    $entry = Get-SelectedEntry
    if ($script:job -or $script:batch -or $script:saveDialogOpen -or !$entry -or $entry.Directory) { return }
    $dialog = [Windows.Forms.SaveFileDialog]::new()
    $script:saveDialogOpen = $true
    try {
        $dialog.Title = '保存手机文件'
        $dialog.AddExtension = $false
        $dialog.OverwritePrompt = $true
        $dialog.FileName = $entry.Name -replace '[\\/:*?"<>|\x00-\x1F]', '_'
        if ($dialog.ShowDialog($form) -eq 'OK') { Start-FileOperation 'Save' $entry.Path $dialog.FileName }
    } finally {
        $dialog.Dispose()
        $script:saveDialogOpen = $false
    }
}

function Save-SelectedFiles([int[]]$Indices) {
    if ($script:job -or $script:batch -or $script:saveDialogOpen -or !$Indices -or !$Indices.Count) { return }
    $targets = [Collections.Generic.List[object]]::new()
    foreach ($idx in $Indices) {
        if ($idx -lt 0 -or $idx -ge $script:visibleEntries.Count) { continue }
        $entry = $script:visibleEntries[$idx]
        if ($entry -and !$entry.Directory) { $targets.Add(@{ Index = $idx; Entry = $entry }) }
    }
    if (!$targets.Count) { return }
    if ($targets.Count -eq 1) {
        $files.SelectedIndex = $targets[0].Index
        Save-SelectedFile
        return
    }
    $dialog = [Windows.Forms.FolderBrowserDialog]::new()
    $script:saveDialogOpen = $true
    try {
        $dialog.Description = "选择批量保存 $($targets.Count) 个文件的目标文件夹"
        $dialog.UseDescriptionForTitle = $true
        if ($dialog.ShowDialog($form) -ne 'OK' -or !$dialog.SelectedPath) { return }
        $destDir = $dialog.SelectedPath
        $used = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        $items = [Collections.Generic.List[object]]::new()
        foreach ($target in $targets) {
            $safe = $target.Entry.Name -replace '[\\/:*?"<>|\x00-\x1F]', '_'
            if (!$safe) { $safe = 'file' }
            $base = [IO.Path]::GetFileNameWithoutExtension($safe)
            $ext = [IO.Path]::GetExtension($safe)
            $candidate = Join-Path $destDir $safe
            $n = 1
            while ($used.Contains($candidate) -or (Test-Path -LiteralPath $candidate)) {
                $candidate = Join-Path $destDir "$base ($n)$ext"
                $n++
            }
            $null = $used.Add($candidate)
            $items.Add(@{ Remote = $target.Entry.Path; Local = $candidate; Name = $target.Entry.Name })
        }
        Cancel-PhotoPreview
        if ($script:thumbnailJob) { $script:thumbnailJob.Cancel.Cancel() }
        $script:batch = @{ Action = 'Save'; Items = $items; Index = 0; Succeeded = 0; Failed = 0; TargetLabel = $destDir }
        Step-BatchQueue
    } finally {
        $dialog.Dispose()
        $script:saveDialogOpen = $false
    }
}

function Start-UploadFiles([string[]]$LocalPaths) {
    if ($script:job -or $script:batch -or !$LocalPaths -or !$LocalPaths.Count) { return }
    $remoteDir = if ($script:photoView) { "$root/Download" } else { $script:folder }
    $label = if ($script:photoView) { '手机「下载」目录' } else { $remoteDir.Substring($root.Length).TrimStart('/') }
    if (!$label) { $label = '手机共享存储根目录' }
    $items = [Collections.Generic.List[object]]::new()
    foreach ($local in $LocalPaths) {
        if (!$local -or !(Test-Path -LiteralPath $local -PathType Leaf)) { continue }
        $name = [IO.Path]::GetFileName($local) -replace '[\x00/\\]', '_'
        if (!$name -or $name -eq '.' -or $name -eq '..') { continue }
        $items.Add(@{ Remote = "$remoteDir/$name"; Local = $local; Name = $name })
    }
    if (!$items.Count) { return }
    Cancel-PhotoPreview
    if ($script:thumbnailJob) { $script:thumbnailJob.Cancel.Cancel() }
    $script:batch = @{ Action = 'Upload'; Items = $items; Index = 0; Succeeded = 0; Failed = 0; TargetLabel = $label; RemoteDir = $remoteDir }
    Step-BatchQueue
}

function Pick-UploadFiles {
    if ($script:job -or $script:batch -or $script:saveDialogOpen) { return }
    $dialog = [Windows.Forms.OpenFileDialog]::new()
    $script:saveDialogOpen = $true
    try {
        $dialog.Title = if ($script:photoView) { '选择要传到手机「下载」的文件' } else { '选择要传到当前手机目录的文件' }
        $dialog.Multiselect = $true
        if ($dialog.ShowDialog($form) -eq 'OK' -and $dialog.FileNames.Count -gt 0) {
            Start-UploadFiles $dialog.FileNames
        }
    } finally {
        $dialog.Dispose()
        $script:saveDialogOpen = $false
    }
}

if ($web) {
    $web.Add_Command({
        param($sender, $eventArgs)
        switch ($eventArgs.Name) {
            'all-files' { Start-FileOperation 'List' $root }
            'downloads' { Start-FileOperation 'List' "$root/Download" }
            'refresh' { Refresh-Gallery }
            'parent' { Start-FileOperation 'List' $script:folder.Substring(0, $script:folder.LastIndexOf('/')) }
            'copy' { Copy-SelectedPhoto }
            'open' { Open-SelectedFile }
            'save' { Save-SelectedFile }
            'save-many' { Save-SelectedFiles $eventArgs.Indices }
            'upload' { Pick-UploadFiles }
            'drop-files' { Start-UploadFiles $eventArgs.FilePaths }
        }
    })
    $web.Add_PageReady({
        if ($InitialFolder) { Start-FileOperation 'List' $InitialFolder } else { Start-FileOperation 'Albums' }
        $web.Flush()
    })
} else {
    $view.Add_Click({ Open-SelectedFile })
    $copy.Add_Click({ Copy-SelectedPhoto })
    $form.Add_KeyDown({
        param($sender, $eventArgs)
        if ($eventArgs.Control -and !$eventArgs.Alt -and !$eventArgs.Shift -and $eventArgs.KeyCode -eq 'C') {
            $eventArgs.Handled = $eventArgs.SuppressKeyPress = $true
            Copy-SelectedPhoto
        }
    })
    $refresh.Add_Click({ Refresh-Gallery })
    $up.Add_Click({ Start-FileOperation 'List' $script:folder.Substring(0, $script:folder.LastIndexOf('/')) })
    $save.Add_Click({ Save-SelectedFile })
}
$timer = [Windows.Forms.Timer]::new()
$timer.Interval = 40
$form.Add_MoveLoopChanged({
    $moving = $form.IsMovingOrSizing
    if ($web) { $web.SetMoving($moving) }
    else {
        $files.PauseMotion($moving)
        $albumSelector.PauseMotion($moving)
    }
    if ($moving) { $timer.Stop() }
    else { $timer.Start() }
})
function Update-AutoRefresh {
    $done = $script:syncJob
    if ($done) {
        if (!$done.Ticket.IsCompleted) { return }
        $script:syncJob = $null
        $cancelled = $done.Cancel.IsCancellationRequested
        try {
            $result = $done.Worker.EndInvoke($done.Ticket)[0]
            if (!$cancelled -and !$script:job -and !$script:batch -and $form.Visible) {
                if ($done.Action -eq 'Albums' -and $script:photoView) {
                    $oldSig = Get-AlbumListSignature $script:albumIndex
                    $newSig = Get-AlbumListSignature $result.Albums
                    $script:directoryPhotoDates = $result.PhotoDates
                    $script:photoDatesAt = [DateTime]::UtcNow
                    if ($oldSig -cne $newSig) {
                        $script:recentFolders.Clear()
                        Set-AlbumChoices $result.Albums -Soft
                    }
                } elseif ($done.Action -eq 'List' -and !$script:photoView -and $script:folder -ceq $done.Path) {
                    if ($script:recentFolders.Contains($done.Path)) { $script:recentFolders.Remove($done.Path) }
                    if ($script:recentFolders.Count -ge 8) { $script:recentFolders.RemoveAt(0) }
                    $script:recentFolders.Add($done.Path, @{ Entries = $result.Entries; ReadAt = [DateTime]::UtcNow })
                    $oldSig = Get-EntryListSignature $script:visibleEntries
                    $newSig = Get-EntryListSignature $result.Entries
                    if ($oldSig -cne $newSig) {
                        Show-PhoneFolder $done.Path $result.Entries -Soft
                        Update-Actions
                    }
                }
            }
        } catch {
            # Silent background sync ignores transient disconnects and retries on the next cycle.
        } finally {
            $done.Worker.Dispose()
            $done.Cancel.Dispose()
            $script:lastSyncAt = [DateTime]::UtcNow
            $script:nextAutoRefresh = [DateTime]::UtcNow.AddMilliseconds(4000)
        }
        return
    }
    if ($script:job -or $script:batch -or $script:saveDialogOpen -or !$form.Visible -or
        $form.WindowState -eq [Windows.Forms.FormWindowState]::Minimized -or
        [DateTime]::UtcNow -lt $script:nextAutoRefresh) { return }
    if ($script:photoView) {
        $script:syncJob = New-FileJob 'Albums' '' '' $syncSpace
    } elseif ($script:folder) {
        $script:syncJob = New-FileJob 'List' $script:folder '' $syncSpace
    }
}

$timer.Add_Tick({
    if ($form.IsMovingOrSizing) { return }
    if ($web) {
        if ($script:webInit.IsFaulted -or $web.Failure -or
            (!$web.Ready -and $script:webDeadline -and [DateTime]::UtcNow -gt $script:webDeadline)) {
            $failure = if ($web.Failure) { $web.Failure } elseif ($script:webInit.IsFaulted) {
                $script:webInit.Exception.GetBaseException().Message
            } else { 'WebView2 启动超时。' }
            Write-Warning ('正在打开兼容界面。' + $failure)
            $script:openNativeFallback = $true
            $script:allowExit = $true
            $form.Close()
            return
        }
        if (!$web.Ready) { return }
    }
    Complete-FileOperation
    Update-AutoRefresh
    Update-PhotoPreview
    if (!$script:job -and $script:nextAlbumRetry -and [DateTime]::UtcNow -ge $script:nextAlbumRetry) {
        Start-FileOperation 'Albums'
    }
    Update-Thumbnails
    if ($web) { $web.Flush() }
})
$form.Add_Activated({
    if ($form.Visible -and (!$web -or $web.Ready) -and ([DateTime]::UtcNow - $script:lastSyncAt).TotalSeconds -ge 2) {
        $script:nextAutoRefresh = [DateTime]::UtcNow
    }
})
$form.Add_Shown({
    if ($script:showSignal -or $script:trayStopSignal) {
        $form.WatchSignals($script:showSignal, $script:trayStopSignal, [Action]{
            $timer.Start()
            if (!$script:job -and (!$web -or $web.Ready)) {
                if ($script:photoView -and !$script:albumIndex.Count) {
                    Start-FileOperation 'Albums'
                } else {
                    $script:nextAutoRefresh = [DateTime]::UtcNow
                }
            }
        }, [Action]{
            $script:allowExit = $true
        })
    }
    if ($web) {
        $script:webDeadline = [DateTime]::UtcNow.AddSeconds(15)
        $script:webInit = $web.InitializeAsync()
    } else {
        Update-GalleryLayout
        $form.Add_ClientSizeChanged({ Update-GalleryLayout })
        if ($InitialFolder) { Start-FileOperation 'List' $InitialFolder } else { Start-FileOperation 'Albums' }
    }
})
$form.Add_FormClosing({
    param($sender, $eventArgs)
    if ($TrayLifetime -and !$script:allowExit -and $eventArgs.CloseReason -eq [Windows.Forms.CloseReason]::UserClosing) {
        $eventArgs.Cancel = $true
        $timer.Stop()
        Cancel-AutoRefresh
        Cancel-PhotoPreview
        if ($script:thumbnailJob) { $script:thumbnailJob.Cancel.Cancel() }
        $form.Hide()
        [NorthCedar.PhoneHub.GalleryWindow]::TrimWorkingSet()
    }
})

try {
    if (!$web) {
        $form.ConfigureChrome($split, $brandRow,
            [Windows.Forms.Control[]]@($appLayout, $sidebar, $layout, $lights, $brandRow, $mark, $brand, $heading, $bar, $pathLabel),
            [Windows.Forms.Control[]]@($lights.Controls[0], $lights.Controls[1], $lights.Controls[2], $up, $refresh))
    }
    Update-Actions
    $form.ResumeLayout($true)
    $timer.Start()
    [Windows.Forms.Application]::Run($form)
} finally {
    $timer.Dispose()
    foreach ($unfinished in @($script:job, $script:syncJob, $script:thumbnailJob, $script:previewJob)) {
        if (!$unfinished) { continue }
        $unfinished.Cancel.Cancel()
        try {
            $result = $unfinished.Worker.EndInvoke($unfinished.Ticket)[0]
            if ($result.PreviewBitmap) { $result.PreviewBitmap.Dispose() }
            foreach ($item in $result.Items) { if ($item.Bitmap) { $item.Bitmap.Dispose() } }
        } catch {} finally {
            if ($null -ne $unfinished.Progress) {
                $undisplayed = $null
                while ($unfinished.Progress.TryDequeue([ref]$undisplayed)) {
                    if ($undisplayed.Bitmap) { $undisplayed.Bitmap.Dispose() }
                }
            }
            $unfinished.Worker.Dispose()
            $unfinished.Cancel.Dispose()
        }
    }
    Show-Photo $null $null
    $form.Dispose()
    if ($web) { $web.Dispose() }
    else {
        $tips.Dispose()
        $brandBitmap.Dispose()
        foreach ($font in @($bodyFont, $captionFont, $brandFont, $headingFont, $sectionFont)) { $font.Dispose() }
    }
    $windowIcon.Dispose()
    $runspace.Dispose()
    $syncSpace.Dispose()
    $thumbnailSpace.Dispose()
    $previewSpace.Dispose()
    if ($script:showSignal) { $script:showSignal.Dispose() }
    if ($script:trayStopSignal) { $script:trayStopSignal.Dispose() }
}
if ($script:openNativeFallback) {
    $fallbackArgs = @{ WirelessDeviceSerial = $WirelessDeviceSerial; NativeWindow = $true }
    if ($InitialFolder) { $fallbackArgs.InitialFolder = $InitialFolder }
    if ($TrayLifetime) { $fallbackArgs.TrayLifetime = $TrayLifetime }
    & $PSCommandPath @fallbackArgs
}
