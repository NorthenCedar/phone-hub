function Import-PhoneHubCachedAssembly {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string[]]$SourcePaths,
        [string[]]$ReferencedAssemblies = @(),
        [switch]$IgnoreWarnings
    )
    $cacheDir = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'NorthCedar.PhoneHub/cache'
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $sb = [Text.StringBuilder]::new()
        $null = $sb.Append($PSVersionTable.PSVersion.ToString()).Append('|')
        $null = $sb.Append([Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture).Append('|')
        $null = $sb.Append($Name).Append('|')
        foreach ($path in $SourcePaths) {
            $bytes = [IO.File]::ReadAllBytes($path)
            $null = $sb.Append([IO.Path]::GetFileName($path)).Append(':')
            $null = $sb.Append([Convert]::ToHexString($sha.ComputeHash($bytes))).Append('|')
        }
        $tag = [Convert]::ToHexString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($sb.ToString()))).Substring(0, 16)
    } finally { $sha.Dispose() }

    $dllPath = Join-Path $cacheDir "$Name-$tag.dll"
    if (Test-Path -LiteralPath $dllPath -PathType Leaf) {
        try {
            Add-Type -Path $dllPath
            return
        } catch {
            # Recompile cleanly if the cached assembly is incompatible or corrupted.
        }
    }

    try {
        if (!(Test-Path -LiteralPath $cacheDir -PathType Container)) {
            $null = New-Item -Path $cacheDir -ItemType Directory -Force
        }
        $tempDll = Join-Path $cacheDir "$Name-$tag.$([Guid]::NewGuid().ToString('N')).tmp.dll"
        $compileArgs = @{ Path = $SourcePaths; OutputAssembly = $tempDll }
        if ($ReferencedAssemblies.Count) { $compileArgs.ReferencedAssemblies = $ReferencedAssemblies }
        if ($IgnoreWarnings) { $compileArgs.IgnoreWarnings = $true; $compileArgs.WarningAction = 'SilentlyContinue' }
        Add-Type @compileArgs
        try { [IO.File]::Move($tempDll, $dllPath, $true) }
        catch { if (Test-Path -LiteralPath $tempDll) { Remove-Item -LiteralPath $tempDll -Force -ErrorAction SilentlyContinue } }
        foreach ($old in (Get-ChildItem -LiteralPath $cacheDir -Filter "$Name-*.dll" -File -ErrorAction SilentlyContinue)) {
            if ($old.FullName -ine $dllPath) {
                Remove-Item -LiteralPath $old.FullName -Force -ErrorAction SilentlyContinue
            }
        }
        Add-Type -Path $(if (Test-Path -LiteralPath $dllPath -PathType Leaf) { $dllPath } else { $tempDll })
        return
    } catch {
        $fallbackArgs = @{ Path = $SourcePaths }
        if ($ReferencedAssemblies.Count) { $fallbackArgs.ReferencedAssemblies = $ReferencedAssemblies }
        if ($IgnoreWarnings) { $fallbackArgs.IgnoreWarnings = $true; $fallbackArgs.WarningAction = 'SilentlyContinue' }
        Add-Type @fallbackArgs
    }
}
