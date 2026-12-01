. (Join-Path $PSScriptRoot 'PhoneHotspotSession.ps1')

$phoneSharedRoot = '/storage/emulated/0'
$phoneBlockedPath = [regex]::new('\x00|(^|/)\.\.?(/|$)|//|/$|^/storage/emulated/0/Android/(data|obb)(/|$)', 'IgnoreCase,CultureInvariant')
$phoneAdb = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../.build-tools/sdk/platform-tools/platform-tools/adb.exe')).ProviderPath
$phonePhotoSuffixes = 'jpg','jpeg','jfif','jpe','png','bmp','gif','tif','tiff','heic','heif','webp','avif'
$phonePhotoPattern = '\.(?:' + ($phonePhotoSuffixes -join '|') + ')$'
$phonePhotoFind = ($phonePhotoSuffixes | ForEach-Object { "-iname '*.$_'" }) -join ' -o '
$phoneOpenFileLimit = 64MB

function Test-PhoneSharedPath([string]$Path) {
    if ($Path -cne $phoneSharedRoot -and !$Path.StartsWith("$phoneSharedRoot/", [StringComparison]::Ordinal)) { return $false }
    return !$phoneBlockedPath.IsMatch($Path)
}

function Quote-PhonePath([string]$Path) {
    if (!(Test-PhoneSharedPath $Path)) { throw '只能访问手机的共享存储。' }
    ConvertTo-PhoneLiteral $Path
}

function ConvertTo-PhoneLiteral([string]$Text) { "'" + $Text.Replace("'", "'\''") + "'" }

function Test-PhonePhotoName([string]$Name) {
    $Name -match $phonePhotoPattern
}

function ConvertFrom-PhoneAlbumIndex([byte[]]$Bytes) {
    if (!('PhoneAlbumIndex' -as [type])) {
        Import-PhoneHubCachedAssembly -Name 'PhoneAlbumIndex' -SourcePaths @((Join-Path $PSScriptRoot 'PhoneAlbumIndex.cs'))
    }
    $albums = [PhoneAlbumIndex]::Parse($Bytes, $phoneSharedRoot, $phoneBlockedPath)
    @{ Albums = $albums; PhotoDates = [PhoneAlbumIndex]::ByPath($albums[0]) }
}

function ConvertFrom-PhoneDirectory([byte[]]$Bytes, [string]$Path, $PhotoDates) {
    $records = [Text.Encoding]::UTF8.GetString($Bytes).Split([char]0)
    $dates = [Collections.Hashtable]::new([StringComparer]::Ordinal)
    $captureDates = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($line in ($records[-1] -split '\r?\n')) {
        if ($line -cmatch '^(?<time>\d+) (?<path>/.*)$') {
            if (!$captureDates.Contains($Matches.path)) { $dates[$Matches.path] = [long]$Matches.time * 1000L }
        } elseif ($line -cmatch '^Row: \d+ _data=(?<path>/.*), datetaken=(?<taken>\d+|NULL), date_added=(?<added>\d+|NULL), date_modified=(?<modified>\d+|NULL)$') {
            $photoPath = $Matches.path
            if ($Matches.taken -ne 'NULL' -and [long]$Matches.taken -gt 0) {
                $dates[$photoPath] = [long]$Matches.taken
                $null = $captureDates.Add($photoPath)
            }
            elseif ($Matches.modified -ne 'NULL' -and [long]$Matches.modified -gt 0) { $dates[$photoPath] = [long]$Matches.modified * 1000L }
            elseif (!$dates[$photoPath] -and $Matches.added -ne 'NULL') { $dates[$photoPath] = [long]$Matches.added * 1000L }
        }
    }
    $tagged = $records[0] -ceq 'LLDIR2'
    $first = if ($tagged) { 1 } else { 0 }
    $directory = $true
    $prefix = "$Path/"
    $album = $Path -match '^/storage/emulated/0/(DCIM|Pictures)(/|$)'
    $entries = @(for ($index = $first; $index -lt $records.Length - 1; $index++) {
        $entry = $records[$index]
        if (!$entry) { $directory = $false; continue }
        $modified = 0L
        if ($tagged) {
            $directory = $entry[0] -ceq 'D'
            if ($directory) { $entry = $entry.Substring(1) }
            elseif ($entry -cmatch '^F(?<time>\d+)(?:\.\d+)? (?<path>/[\s\S]+)$') {
                $modified = [long]$Matches.time * 1000L
                $entry = $Matches.path
            } else { continue }
        }
        if (!$entry.StartsWith($prefix, [StringComparison]::Ordinal) -or !(Test-PhoneSharedPath $entry)) { continue }
        $name = $entry.Substring($prefix.Length)
        if (!$name -or $name.Contains('/')) { continue }
        $isPhoto = !$directory -and (Test-PhonePhotoName $name)
        $indexed = $null
        if ($null -ne $PhotoDates -and !$directory) { $null = $PhotoDates.TryGetValue($entry, [ref]$indexed) }
        $date = if ($indexed.TakenMs -gt 0) { $indexed.TakenMs }
            elseif ($isPhoto -and $modified -gt 0 -and !$captureDates.Contains($entry)) { $modified }
            elseif ($dates.ContainsKey($entry)) { [long]$dates[$entry] }
            elseif ($indexed) { $indexed.DateMs }
            else { 0L }
        [pscustomobject]@{
            Name = $name; Path = $entry; Directory = $directory; Photo = $isPhoto
            DateMs = $date
            Rank = if ($album -and $isPhoto) { 0 } elseif ($directory) { 1 } elseif ($isPhoto) { 2 } else { 3 }
        }
    })
    $entries
}

function Confirm-PhoneFileSession($Session, $StopSignal) {
    $running = if ($Session.Hotspot) { Test-PhoneHotspotReady }
        else { Get-Process -Id $Session.ProcessId -ErrorAction SilentlyContinue }
    if ($StopSignal.WaitOne(0) -or !$running) {
        throw '手机连接已断开，请重新连接后重试。'
    }
    $null = Read-ClipboardNetworkState $Session.PeerAddress
}

function Stop-PhoneFileReadForSize {
    $failure = [IO.IOException]::new('要读取的内容太大。可以选择保存原文件。')
    $failure.Data['PhoneFileReadLimit'] = $true
    throw $failure
}

function Write-PhoneFileToDisk([string]$Destination, $Session, $Signal, [Threading.CancellationToken]$Cancel,
        [scriptblock]$Read) {
    $finalPath = [IO.Path]::GetFullPath($Destination)
    $stage = [IO.Path]::Combine([IO.Path]::GetDirectoryName($finalPath), '.phone-file-' + [Guid]::NewGuid().ToString('N') + '.tmp')
    $file = [IO.File]::Open($stage, 'CreateNew', 'ReadWrite', 'None')
    try {
        try { & $Read $file } finally { $file.Dispose() }
        $Cancel.ThrowIfCancellationRequested()
        Confirm-PhoneFileSession $Session $Signal
        [IO.File]::Move($stage, $finalPath, $true)
        @{ SavedPath = $finalPath }
    } finally { if ([IO.File]::Exists($stage)) { [IO.File]::Delete($stage) } }
}

function Read-HotspotFileOperation($Session, $Signal, [string]$Action, $Path, [string]$SavePath,
        [Threading.CancellationToken]$Cancel, $ThumbnailQueue, $DirectoryPhotoDates) {
    $memory = [IO.MemoryStream]::new()
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $guard = @{ At = 1000L }
    try {
        Confirm-PhoneFileSession $Session $Signal
        $checkConnection = {
            $Cancel.ThrowIfCancellationRequested()
            if ($Signal.WaitOne(0) -or !(Test-PhoneHotspotReady)) { throw '手机连接已断开。' }
            if ($watch.ElapsedMilliseconds -ge $guard.At) {
                Confirm-PhoneFileSession $Session $Signal
                $guard.At = $watch.ElapsedMilliseconds + 1000
            }
        }
        if ($Action -eq 'Albums') {
            Invoke-PhoneHotspotRead $Session.Hotspot 5 @() $memory 24MB 45 $Cancel $checkConnection
            return ConvertFrom-PhoneAlbumIndex ($memory.ToArray())
        }
        if ($Action -eq 'List') {
            $dates = if ($Path -cne $phoneSharedRoot -and $null -eq $DirectoryPhotoDates) { '1' } else { '0' }
            Invoke-PhoneHotspotRead $Session.Hotspot 6 @($Path, $dates) $memory 16MB 30 $Cancel $checkConnection
            $entries = @(ConvertFrom-PhoneDirectory ($memory.ToArray()) $Path $DirectoryPhotoDates)
            return @{ Entries = @($entries | Sort-Object Rank, @{ Expression = { if ($_.Photo) { $_.DateMs } else { 0 } }; Descending = $true }, Name) }
        }
        if ($Action -eq 'Thumbnails') {
            . (Join-Path $PSScriptRoot 'PhonePhoto.ps1')
            $paths = @($Path)
            if (!$paths.Count -or $paths.Count -gt 40 -or @($paths | Where-Object { !(Test-PhoneSharedPath $_) }).Count) {
                throw '缩略图文件路径或批次大小无效。'
            }
            $frameState = @{ Offset = 0L; Seen = [Collections.Generic.HashSet[int]]::new(); Items = [object[]]::new($paths.Count) }
            try {
                Invoke-PhoneHotspotRead $Session.Hotspot 8 $paths $memory 4MB 25 $Cancel {
                    & $checkConnection
                    Read-PhoneThumbnailFrames $memory $frameState $paths $ThumbnailQueue $Cancel $true
                }
                if ($frameState.Offset -ne $memory.Length -or $frameState.Seen.Count -ne $paths.Count) { throw '缩略图响应不完整。' }
                return @{ Items = $frameState.Items; GeneratedOnPhone = $true; ReceivedBytes = $memory.Length }
            } catch {
                foreach ($item in $frameState.Items) { if ($item.Bitmap) { $item.Bitmap.Dispose() } }
                throw
            }
        }
        if ($Action -eq 'Upload') {
            if (!(Test-Path -LiteralPath $SavePath -PathType Leaf)) { throw '找不到要上传的本地文件。' }
            $source = [IO.File]::OpenRead($SavePath)
            try {
                Invoke-PhoneHotspotWrite $Session.Hotspot 11 @($Path) $source ([long]::MaxValue) 900 $Cancel $checkConnection
            } finally { $source.Dispose() }
            return @{ UploadedPath = $Path }
        }
        if ($Action -in @('Save', 'Open')) {
            $limit = if ($Action -eq 'Open') { $phoneOpenFileLimit } else { [long]::MaxValue }
            return Write-PhoneFileToDisk $SavePath $Session $Signal $Cancel {
                param($Target)
                Invoke-PhoneHotspotRead $Session.Hotspot 7 @($Path) $Target $limit 900 $Cancel $checkConnection
            }
        }
        if ($Action -notin @('ThumbnailFull', 'Photo', 'Preview')) { throw '不支持此文件操作。' }
        $limit = if ($Action -eq 'ThumbnailFull') { 24MB } else { 64MB }
        Invoke-PhoneHotspotRead $Session.Hotspot 7 @($Path) $memory $limit 90 $Cancel $checkConnection
        $bytes = $memory.ToArray()
        if ($Action -eq 'Photo') { return @{ Bytes = $bytes } }
        . (Join-Path $PSScriptRoot 'PhonePhoto.ps1')
        if ($Action -eq 'ThumbnailFull') { return @{ Items = @(@{ Path = $Path; Bitmap = (New-PhoneThumbnail $bytes) }) } }
        @{ PreviewBitmap = (New-PhoneBitmap $bytes); PreviewSource = $bytes }
    } finally { $memory.Dispose() }
}

function Read-PhoneCommand($Session, [string]$Command, [IO.Stream]$Target, [long]$Limit,
        [int]$TimeoutSeconds, [Threading.CancellationToken]$Cancel, $StopSignal, [scriptblock]$OnChunk) {
    Confirm-PhoneFileSession $Session $StopSignal
    $Cancel.ThrowIfCancellationRequested()
    $start = [Diagnostics.ProcessStartInfo]::new($phoneAdb)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardErrorEncoding = [Text.Encoding]::UTF8
    # On Windows adb shell changes LF to CRLF. exec-out preserves bytes but carries no remote exit code.
    $trailerLength = 11
    $wrapped = "( $Command ) 2>/dev/null; toybox printf '\000LLSTAT:%03d' " + '$?'
    foreach ($arg in (@('-P', $phoneAdbServerPort) + $Session.Selector + @('exec-out', $wrapped))) { $start.ArgumentList.Add($arg) }

    $process = [Diagnostics.Process]::Start($start)
    try {
        $errors = $process.StandardError.ReadToEndAsync()
        $source = $process.StandardOutput.BaseStream
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $verifyAt = 1000
        $total = 0L
        $buffer = [byte[]]::new(65536)
        do {
            $read = $source.ReadAsync($buffer, 0, $buffer.Length, $Cancel)
            do {
                $done = $read.Wait(250)
                $Cancel.ThrowIfCancellationRequested()
                if ($timer.Elapsed.TotalSeconds -gt $TimeoutSeconds) { throw '读取手机超时，请检查连接后重试。' }
                if ($timer.ElapsedMilliseconds -ge $verifyAt) {
                    Confirm-PhoneFileSession $Session $StopSignal
                    $verifyAt = $timer.ElapsedMilliseconds + 1000
                }
            } until ($done)
            $length = $read.GetAwaiter().GetResult()
            $total += $length
            if ($total - $trailerLength -gt $Limit) { Stop-PhoneFileReadForSize }
            $Target.Write($buffer, 0, $length)
            if ($length -and $OnChunk) { & $OnChunk }
        } while ($length)
        if (!$process.WaitForExit(2500)) { throw '手机未确认读取完成。' }
        if ($process.ExitCode) {
            $reason = $errors.GetAwaiter().GetResult()
            if ($reason -match 'Permission denied|not permitted') { throw 'Android 未允许读取这个目录或文件。' }
            throw '读取失败，请确认手机仍在线且文件存在。'
        }
        if ($total -lt $trailerLength) { throw '手机连接中断，未确认读取完成。' }
        $trailer = [byte[]]::new($trailerLength)
        $null = $Target.Seek(-$trailerLength, [IO.SeekOrigin]::End)
        $Target.ReadExactly($trailer, 0, $trailer.Length)
        if ([Text.Encoding]::ASCII.GetString($trailer) -cnotmatch '^\x00LLSTAT:(?<status>\d{3})$') {
            throw '手机连接中断，未确认读取完成。'
        }
        switch ([int]$Matches['status']) {
            0 { $Target.SetLength($total - $trailerLength) }
            64 { throw '当前连接的手机与托盘配对设备不一致。' }
            66 { throw '手机上的目录或文件已不存在，请刷新。' }
            67 {
                $error = [InvalidOperationException]::new('这台手机无法启动缩略图组件。')
                $error.Data['PhoneThumbnailUnavailable'] = $true
                throw $error
            }
            68 { Stop-PhoneFileReadForSize }
            default { throw '手机无法读取这个目录或文件，请核对访问权限。' }
        }
    } finally {
        if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
        $process.Dispose()
    }
}

function Read-PhoneMetadata($Session, [string]$Command, [IO.MemoryStream]$Memory, [long]$Limit,
        [int]$TimeoutSeconds, [Threading.CancellationToken]$Cancel, $StopSignal) {
    Read-PhoneCommand $Session "set -o pipefail; ( $Command ) | toybox gzip -1 -c" $Memory $Limit $TimeoutSeconds $Cancel $StopSignal
    $Memory.Position = 0
    $gzip = [IO.Compression.GZipStream]::new($Memory, [IO.Compression.CompressionMode]::Decompress, $true)
    $output = [IO.MemoryStream]::new()
    try {
        $buffer = [byte[]]::new(65536)
        while (($length = $gzip.Read($buffer, 0, $buffer.Length)) -gt 0) {
            $Cancel.ThrowIfCancellationRequested()
            if ($output.Length + $length -gt $Limit) { throw '手机返回的列表过大。' }
            $output.Write($buffer, 0, $length)
        }
        return ,$output.ToArray()
    } finally {
        $gzip.Dispose()
        $output.Dispose()
    }
}

function Read-PhoneGeneratedThumbnails($Session, [string]$Identity, [string]$Literals,
        [IO.MemoryStream]$Memory, [Threading.CancellationToken]$Cancel, $Signal, $FrameState, [scriptblock]$OnChunk) {
    $helper = Join-Path $PSScriptRoot 'helpers/PhoneThumbnails.dex'
    if (!(Test-Path -LiteralPath $helper -PathType Leaf)) { return $false }
    $dex = [Convert]::ToBase64String([IO.File]::ReadAllBytes($helper))
    $remote = '/data/local/tmp/phonegallery-' + [Guid]::NewGuid().ToString('N') + '.dex'
    $loader = @'
t='__TEMP__'
trap 'toybox rm -f "$t"' 0 1 2 15
umask 077
toybox printf '%s' '__DEX__' | toybox base64 -d >"$t" || exit 67
toybox chmod 400 "$t" || exit 67
CLASSPATH="$t" /system/bin/app_process /system/bin PhoneThumbnails __FILES__ || exit 67
'@
    $command = $Identity + $loader.Replace('__TEMP__', $remote).Replace('__DEX__', $dex).Replace('__FILES__', $Literals)
    try {
        Read-PhoneCommand $Session $command $Memory 4MB 25 $Cancel $Signal $OnChunk
        return $true
    } catch {
        if (!$_.Exception.Data['PhoneThumbnailUnavailable'] -or $FrameState.Seen.Count) { throw }
        $Memory.SetLength(0)
        $Memory.Position = 0
        return $false
    }
}

function Read-ThumbnailNumber([IO.Stream]$Stream, [switch]$AllowTrailer) {
    $value = 0L
    for ($i = 0; $i -lt 12; $i++) {
        $b = $Stream.ReadByte()
        if ($b -eq -1 -or ($i -eq 0 -and $b -eq 0 -and $AllowTrailer)) { return -1L }
        if ($b -eq 0 -and $i -gt 0) { return $value }
        if ($b -lt 48 -or $b -gt 57) { break }
        $value = $value * 10 + $b - 48
    }
    throw '缩略图响应不完整，请刷新。'
}

function Read-PhoneThumbnailFrames([IO.MemoryStream]$Stream, $State, [string[]]$Paths, $Queue,
        [Threading.CancellationToken]$Cancel, [bool]$Generated) {
    $writePosition = $Stream.Position
    try {
        $Stream.Position = $State.Offset
        while ($State.Seen.Count -lt $Paths.Count) {
            $Cancel.ThrowIfCancellationRequested()
            $index = Read-ThumbnailNumber $Stream -AllowTrailer
            if ($index -lt 0) { break }
            $length = Read-ThumbnailNumber $Stream
            $size = Read-ThumbnailNumber $Stream
            if ($length -lt 0 -or $size -lt 0) { break }
            if ($index -ge $Paths.Count -or $State.Seen.Contains([int]$index) -or
                $length -gt 98304 -or (!$Generated -and $length -gt $size)) { throw '缩略图响应无效。' }
            if ($Stream.Length - $Stream.Position -lt $length) { break }
            $bitmap = $null
            if ($length) {
                $bytes = [byte[]]::new([int]$length)
                $Stream.ReadExactly($bytes, 0, $bytes.Length)
                $bitmap = New-PhoneThumbnail $bytes -PrefixOnly:(!$Generated -and $length -ne $size)
            }
            $result = @{ Path = $Paths[$index]; Bitmap = $bitmap; CanRetry = !$bitmap -and $size -gt $length -and $size -le 24MB }
            if ($null -ne $Queue) { $Queue.Enqueue($result) } else { $State.Items[$index] = $result }
            $null = $State.Seen.Add([int]$index)
            $State.Offset = $Stream.Position
        }
    } finally { $Stream.Position = $writePosition }
}

function Read-PhoneFileOperation([string]$Action, $Path, [ValidatePattern('^[A-Za-z0-9]+$')][string]$ExpectedSerial,
        [string]$SavePath, [Threading.CancellationToken]$Cancel = [Threading.CancellationToken]::None, $ThumbnailQueue,
        $DirectoryPhotoDates) {
    if ($Action -notin @('Albums', 'Thumbnails')) { $q = Quote-PhonePath $Path }
    $session = Get-PhoneSyncSession -SkipSocketProbe
    if (!$session.ProcessId -and !$session.Hotspot) {
        $error = [InvalidOperationException]::new('正在等待手机连接。请让手机和电脑连接同一 Wi-Fi，并开启无线调试。')
        $error.Data['WaitingForPhone'] = $true
        throw $error
    }
    $signal = $null
    if (![Threading.EventWaitHandle]::TryOpenExisting($phoneSyncSignalName, [ref]$signal)) {
        throw '手机连接已断开，请重新连接后重试。'
    }
    $memory = [IO.MemoryStream]::new()
    $checkIdentity = 'test "$(getprop ro.serialno)" = ' + "'$ExpectedSerial' || exit 64; "
    try {
        if ($session.Hotspot) {
            if ($session.Hotspot.Serial -cne $ExpectedSerial) { throw '当前热点配对设备与页面设置不一致。' }
            return Read-HotspotFileOperation $session $signal $Action $Path $SavePath $Cancel $ThumbnailQueue $DirectoryPhotoDates
        }
        if ($Action -eq 'Thumbnails') {
            . (Join-Path $PSScriptRoot 'PhonePhoto.ps1')
            $paths = @($Path)
            if (!$paths.Count -or $paths.Count -gt 40) { throw '缩略图批次大小无效。' }
            $literals = ($paths | ForEach-Object { Quote-PhonePath $_ }) -join ' '
            if ($literals.Length -gt 16000) { throw '缩略图批次路径过长。' }
            $frameState = @{ Offset = 0L; Seen = [Collections.Generic.HashSet[int]]::new(); Items = [object[]]::new($paths.Count) }
            try {
                $generated = Read-PhoneGeneratedThumbnails $session $checkIdentity $literals $memory $Cancel $signal $frameState {
                    Read-PhoneThumbnailFrames $memory $frameState $paths $ThumbnailQueue $Cancel $true
                }
                if (!$generated) {
                    $body = @"
; do
    size=0
    if [ -f "`$p" ] && ! test -L "`$p"; then size=`$(toybox stat -c %s "`$p") || size=0; fi
    bytes="`$size"
    if [ "`$bytes" -gt 98304 ]; then bytes=98304; fi
    toybox printf '%s\000%s\000%s\000' "`$i" "`$bytes" "`$size" || exit 1
    if [ "`$bytes" -gt 0 ]; then toybox head -c "`$bytes" "`$p" || exit 1; fi
    i=`$((i + 1))
done
"@
                    Read-PhoneCommand $session "${checkIdentity}i=0; for p in $literals$body" $memory 4MB 25 $Cancel $signal {
                        Read-PhoneThumbnailFrames $memory $frameState $paths $ThumbnailQueue $Cancel $false
                    }
                }
                if ($frameState.Offset -ne $memory.Length -or $frameState.Seen.Count -ne $paths.Count) { throw '缩略图响应不完整。' }
                return @{ Items = $frameState.Items; GeneratedOnPhone = $generated; ReceivedBytes = $memory.Length }
            } catch {
                foreach ($item in $frameState.Items) { if ($item.Bitmap) { $item.Bitmap.Dispose() } }
                throw
            }
        }
        if ($Action -eq 'Albums') {
            $command = "${checkIdentity}content query --uri content://media/external/images/media --projection _data:bucket_display_name:datetaken:date_added:date_modified"
            $bytes = Read-PhoneMetadata $session $command $memory 24MB 45 $Cancel $signal
            return ConvertFrom-PhoneAlbumIndex $bytes
        }
        if ($Action -eq 'List') {
            $find = "toybox find $q -mindepth 1 -maxdepth 1"
            $command = "${checkIdentity}test -d $q || exit 66; "
            $command += "if toybox find $q -maxdepth 0 -printf '' >/dev/null 2>&1; then " +
                "list_format=tagged; toybox printf 'LLDIR2\000'; $find -type d -printf 'D%p\000' -o -type f -printf 'F%T@ %p\000' || exit 1; " +
                "else list_format=legacy; $find -type d -print0 && toybox printf '\000' && $find -type f -print0 || exit 1; fi; toybox printf '\000'"
            if ($Path -cne $phoneSharedRoot -and $null -eq $DirectoryPhotoDates) {
                $relative = ($Path.Substring($phoneSharedRoot.Length + 1) + '/').Replace("'", "''")
                $where = ConvertTo-PhoneLiteral "relative_path='$relative'"
                $command += "; content query --uri content://media/external/images/media --projection _data:datetaken:date_added:date_modified --where $where || true"
            }
            $command += '; if [ "$list_format" = legacy ]; then ' +
                "$find -type f \( $phonePhotoFind \) -exec toybox stat -c '%Y %n' '{}' + || true; fi"
            $bytes = Read-PhoneMetadata $session $command $memory 16MB 30 $Cancel $signal
            $entries = @(ConvertFrom-PhoneDirectory $bytes $Path $DirectoryPhotoDates)
            return @{ Entries = @($entries | Sort-Object Rank, @{ Expression = { if ($_.Photo) { $_.DateMs } else { 0 } }; Descending = $true }, Name) }
        }
        if ($Action -eq 'Upload') {
            if (!(Test-Path -LiteralPath $SavePath -PathType Leaf)) { throw '找不到要上传的本地文件。' }
            Confirm-PhoneFileSession $session $signal
            $Cancel.ThrowIfCancellationRequested()
            $null = Read-PhoneCommand $session "${checkIdentity}test -d $(Quote-PhonePath ($Path.Substring(0, $Path.LastIndexOf('/')))) || exit 66" $memory 4096 15 $Cancel $signal
            $start = [Diagnostics.ProcessStartInfo]::new($phoneAdb)
            $start.UseShellExecute = $false
            $start.CreateNoWindow = $true
            $start.RedirectStandardOutput = $true
            $start.RedirectStandardError = $true
            $start.StandardOutputEncoding = [Text.Encoding]::UTF8
            $start.StandardErrorEncoding = [Text.Encoding]::UTF8
            foreach ($arg in (@('-P', $phoneAdbServerPort) + $session.Selector + @('push', $SavePath, $Path))) {
                $start.ArgumentList.Add($arg)
            }
            $proc = [Diagnostics.Process]::Start($start)
            try {
                $outTask = $proc.StandardOutput.ReadToEndAsync()
                $errTask = $proc.StandardError.ReadToEndAsync()
                $timer = [Diagnostics.Stopwatch]::StartNew()
                $verifyAt = 1000
                while (!$proc.WaitForExit(200)) {
                    $Cancel.ThrowIfCancellationRequested()
                    if ($timer.Elapsed.TotalSeconds -gt 900) { throw '上传超时，请检查手机连接后重试。' }
                    if ($timer.ElapsedMilliseconds -ge $verifyAt) {
                        Confirm-PhoneFileSession $session $signal
                        $verifyAt = $timer.ElapsedMilliseconds + 1000
                    }
                }
                if ($proc.ExitCode -ne 0) {
                    $msg = ($errTask.GetAwaiter().GetResult() + ' ' + $outTask.GetAwaiter().GetResult()).Trim()
                    throw "上传到手机失败：$msg"
                }
            } finally {
                if (!$proc.HasExited) { try { $proc.Kill() } catch {} }
                $proc.Dispose()
            }
            Confirm-PhoneFileSession $session $signal
            try {
                $memory.SetLength(0)
                $fileUri = [Uri]::new('file://' + $Path).AbsoluteUri
                $null = Read-PhoneCommand $session "toybox touch $q; am broadcast -a android.intent.action.MEDIA_SCANNER_SCAN_FILE -d $(ConvertTo-PhoneLiteral $fileUri) >/dev/null 2>&1 || true" $memory 4096 15 $Cancel $signal
            } catch {}
            return @{ UploadedPath = $Path }
        }
        $command = "${checkIdentity}test -f $q && ! test -L $q || exit 66; toybox cat $q"
        if ($Action -eq 'ThumbnailFull') {
            . (Join-Path $PSScriptRoot 'PhonePhoto.ps1')
            Read-PhoneCommand $session $command $memory 24MB 30 $Cancel $signal
            return @{ Items = @(@{ Path = $Path; Bitmap = (New-PhoneThumbnail $memory.ToArray()) }) }
        }
        if ($Action -in @('Photo', 'Preview')) {
            Read-PhoneCommand $session $command $memory 64MB 90 $Cancel $signal
            if ($Action -eq 'Preview') {
                . (Join-Path $PSScriptRoot 'PhonePhoto.ps1')
                $bytes = $memory.ToArray()
                return @{ PreviewBitmap = (New-PhoneBitmap $bytes); PreviewSource = $bytes }
            }
            return @{ Bytes = $memory.ToArray() }
        }
        if ($Action -notin @('Save', 'Open')) { throw '不支持此文件操作。' }
        $limit = if ($Action -eq 'Open') { $phoneOpenFileLimit } else { [long]::MaxValue }
        if ($Action -eq 'Open') {
            $command = "${checkIdentity}test -f $q && ! test -L $q || exit 66; " +
                "size=`$(toybox stat -c %s $q) || exit 1; test `"`$size`" -le $limit || exit 68; toybox cat $q"
        }
        Write-PhoneFileToDisk $SavePath $session $signal $Cancel {
            param($Target)
            Read-PhoneCommand $session $command $Target $limit 900 $Cancel $signal
        }
    } finally {
        $memory.Dispose()
        $signal.Dispose()
    }
}
