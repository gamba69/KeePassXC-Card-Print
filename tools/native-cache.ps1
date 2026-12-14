# Dot-sourced by build.ps1 and clean.ps1. Windows PowerShell 5.1 compatible.
function Assert-KpcBuildScripts([string]$Directory) {
    foreach ($file in (Get-ChildItem -LiteralPath $Directory -File -Filter '*.ps1')) {
        $bytes = [IO.File]::ReadAllBytes($file.FullName)
        $bom = $bytes.Length -ge 3 -and $bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191
        if (-not $bom -and ($file.Name -in @('build.ps1','verify_fonts.ps1','verify_release_package.ps1','verify_repository_privacy.ps1') -or @($bytes | Where-Object { $_ -gt 127 }).Count -gt 0)) { throw "PowerShell script requires UTF-8 BOM: $($file.Name)" }
        $tokens = $null; $errors = $null
        [void][System.Management.Automation.Language.Parser]::ParseFile($file.FullName,[ref]$tokens,[ref]$errors)
        if ($errors.Count -ne 0) { throw "PowerShell syntax error in $($file.Name): $($errors[0].Message)" }
    }
    Write-Host '[PASS] PowerShell build script syntax and encoding.' -ForegroundColor Green
}

function Get-KpcTextHash([string]$Text) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($Text)))).Replace('-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
}

function Enter-KpcBuildLock([string]$Root) {
    $key = Get-KpcTextHash ([System.IO.Path]::GetFullPath($Root).TrimEnd('\').ToUpperInvariant())
    $mutex = [System.Threading.Mutex]::new($false, ('Local\KpcBuild-' + $key))
    try {
        try { $owned = $mutex.WaitOne(0) } catch [System.Threading.AbandonedMutexException] { $owned = $true }
        if (-not $owned) { throw 'Another build or clean is already running for this checkout.' }
        return $mutex
    } catch { $mutex.Dispose(); throw }
}

function Assert-KpcDirectory([string]$Path) {
    # Check every existing ancestor before creating or deleting a generated path.
    $current = [System.IO.Path]::GetFullPath($Path)
    while ($current) {
        if (Test-Path -LiteralPath $current) {
            $item = Get-Item -LiteralPath $current -Force -ErrorAction Stop
            if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "SAFETY: unexpected directory or reparse point: $current"
            }
        }
        $parent = [IO.Path]::GetDirectoryName($current)
        if ([string]::IsNullOrEmpty($parent) -or $parent -eq $current) { break }
        $current = $parent
    }
}

function New-KpcDirectory([string]$Path) {
    Assert-KpcDirectory $Path
    [void][IO.Directory]::CreateDirectory($Path)
}

function Get-KpcTreeBytes([string]$Path, [switch]$ProtectUserData) {
    Assert-KpcDirectory $Path
    [long]$bytes = 0
    if (-not (Test-Path -LiteralPath $Path)) { return $bytes }
    $queue = New-Object 'System.Collections.Generic.Queue[string]'
    $queue.Enqueue($Path)
    while ($queue.Count -gt 0) {
        $folder = $queue.Dequeue()
        foreach ($item in (Get-ChildItem -LiteralPath $folder -Force -ErrorAction Stop)) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "SAFETY: refusing to remove reparse point: $($item.FullName)" }
            if ($ProtectUserData -and ($item.Name -in @('data','backups','templates','print-tracking','ui-shell.json','vault-state.json','storage-mode.txt') -or
                $item.Extension -in @('.kdbx','.kdb','.keyx','.keyfile','.dpapi','.patch'))) {
                throw "SAFETY: move personal data out of the generated directory first: $($item.FullName)"
            }
            if ($item.PSIsContainer) { $queue.Enqueue($item.FullName) }
            else { $bytes += $item.Length }
        }
    }
    return $bytes
}

function Remove-KpcGeneratedDirectory([string]$Path, [switch]$ProtectUserData) {
    $bytes = Get-KpcTreeBytes $Path -ProtectUserData:$ProtectUserData
    if (Test-Path -LiteralPath $Path) {
        for ($attempt=1; $attempt -le 5; $attempt++) {
            try {
                Remove-Item -LiteralPath $Path -Force -Recurse -ErrorAction Stop
                if (Test-Path -LiteralPath $Path) { throw 'Directory still exists.' }
                break
            } catch {
                if ($attempt -eq 5) { throw }
                Start-Sleep -Seconds 1
            }
        }
    }
    return $bytes
}

function Clear-KpcBuildTree([string]$Root) {
    # Only these exact project-owned output roots. No git clean, global caches,
    # fonts, local settings, or arbitrary recursive search for bin/obj folders.
    $relative = @('publish','dist','source/keepassxccardprint/bin','source/keepassxccardprint/obj','.build-cache',
        'tests/regression/obj/managed/artifacts','tests/regression/obj/aot/artifacts')
    if (Test-Path -LiteralPath (Join-Path $Root '.git')) {
        $tracked = @(& git -C $Root ls-files -- @relative)
        if ($LASTEXITCODE -ne 0) { throw 'Cannot verify tracked paths before cleanup.' }
        if ($tracked.Count -gt 0) { throw 'SAFETY: one or more cleanup paths contain Git-tracked files.' }
    }
    # Validate all roots before removing anything. Native dependency source trees
    # may legitimately contain data/ and patch files; portable outputs may not.
    foreach ($name in $relative) {
        $path = Join-Path $Root $name
        $protect = $name -in @('publish','dist','source/keepassxccardprint/bin')
        [void](Get-KpcTreeBytes $path -ProtectUserData:$protect)
    }
    [long]$total = 0
    foreach ($name in $relative) {
        $path = Join-Path $Root $name
        if (-not (Test-Path -LiteralPath $path)) { continue }
        $protect = $name -in @('publish','dist','source/keepassxccardprint/bin')
        $bytes = Remove-KpcGeneratedDirectory $path -ProtectUserData:$protect
        $total += $bytes
        Write-Host ('[CLEAN] {0,-35} {1,10:N1} MiB' -f $name, ($bytes / 1MB))
    }
    Write-Host ('[PASS] Cleaned generated files: {0:N1} MiB (logical size).' -f ($total / 1MB)) -ForegroundColor Green
}

$script:KpcTimingRows = New-Object 'System.Collections.Generic.List[object]'
function Add-KpcTiming([string]$Name, [string]$Status, [System.Diagnostics.Stopwatch]$Watch) {
    $Watch.Stop()
    $script:KpcTimingRows.Add([pscustomobject]@{ Name=$Name; Status=$Status; Seconds=[Math]::Round($Watch.Elapsed.TotalSeconds, 3) })
    Write-Host ('[{0}] {1} ({2:N1} s)' -f $Status, $Name, $Watch.Elapsed.TotalSeconds)
}

# Windows PowerShell 5.1 emits a JSON array as one pipeline object. Assign
# first, then enumerate with foreach; wrapping the pipeline in @() can nest it.
function ConvertFrom-KpcTimingHistory([string]$Json) {
    $previous = @{}
    $stored = ConvertFrom-Json -InputObject $Json -ErrorAction Stop
    foreach ($row in $stored) {
        if ($null -eq $row -or $row.Name -isnot [string] -or
            [string]::IsNullOrWhiteSpace($row.Name) -or $null -eq $row.Seconds -or
            $row.Seconds -is [array] -or $row.Seconds -is [bool]) {
            throw 'Invalid timing history row.'
        }
        $seconds = [double]$row.Seconds
        if ([double]::IsNaN($seconds) -or [double]::IsInfinity($seconds) -or $seconds -lt 0) {
            throw 'Invalid timing history duration.'
        }
        $previous[$row.Name] = $seconds
    }
    return $previous
}

function Show-KpcTimings([System.Diagnostics.Stopwatch]$Total, [string]$Root, [string]$Mode, [switch]$Success) {
    $Total.Stop()
    Write-Host ('Total elapsed: {0:N1} s' -f $Total.Elapsed.TotalSeconds)
    if (-not $Success -or [string]::IsNullOrEmpty($Root) -or $Mode -notin @('dev','fast','release','clean')) { return }
    try {
        $folder = Join-Path $Root '.build-cache\timings'
        New-KpcDirectory $folder
        $path = Join-Path $folder ($Mode + '.json')
        $previous = @{}
        if (Test-Path -LiteralPath $path -PathType Leaf) {
            $item = Get-Item -LiteralPath $path -Force
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unsafe timing record.' }
            try {
                $previous = ConvertFrom-KpcTimingHistory ([IO.File]::ReadAllText($path))
            } catch {
                # A stale or malformed history must not prevent a fresh summary
                # or the successful build from saving a new baseline.
                $previous = @{}
                Write-Warning 'Previous build timing history ignored; recording a fresh baseline.'
            }
        }
        $rows = @($script:KpcTimingRows.ToArray()) + @([pscustomobject]@{ Name='TOTAL'; Status='PASS'; Seconds=[Math]::Round($Total.Elapsed.TotalSeconds,3) })
        Write-Host ''
        Write-Host 'Build timing summary (wall-clock stages; overlapping stages are not additive):' -ForegroundColor Cyan
        foreach ($row in $rows) {
            $delta = if ($previous.ContainsKey($row.Name)) { '{0:+0.0;-0.0;0.0} s' -f ($row.Seconds - $previous[$row.Name]) } else { '-' }
            Write-Host ('{0,-55} {1,9:N1} s  {2,12}  {3}' -f $row.Name,$row.Seconds,$delta,$row.Status)
        }
        $temp = $path + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
        try {
            [IO.File]::WriteAllText($temp, (ConvertTo-Json -InputObject $rows -Depth 3), [Text.UTF8Encoding]::new($false))
            Move-Item -LiteralPath $temp -Destination $path -Force
        } finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force } }
    } catch { Write-Warning ('Build timing history unavailable: ' + $_.Exception.Message) }
}

function Get-KpcVerifiedDownload([string]$Url, [string]$Path, [string]$Sha256) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    if (Test-Path -LiteralPath $Path) {
        $item = Get-Item -LiteralPath $Path -Force
        if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Unsafe cached archive: $Path"
        }
        if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() -ceq $Sha256) {
            Write-Host "[CACHED] Download: $([IO.Path]::GetFileName($Path))"
            return
        }
        Remove-Item -LiteralPath $Path -Force
    }
    $temp = $Path + '.' + [Guid]::NewGuid().ToString('N') + '.download'
    $oldProgress = $ProgressPreference
    try {
        $ProgressPreference = 'SilentlyContinue'
        Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $temp -TimeoutSec 180
        if ((Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash.ToLowerInvariant() -cne $Sha256) {
            throw "Source archive checksum mismatch: $Url"
        }
        [IO.File]::Move($temp, $Path)
        Write-Host ('[DOWNLOADED] {0} ({1:N1} s)' -f [IO.Path]::GetFileName($Path), $watch.Elapsed.TotalSeconds)
    } finally {
        $ProgressPreference = $oldProgress
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force }
    }
}

function Get-KpcToolchainKey([string]$VsInstall, [string]$VcVars, [string]$VsWhere, [string]$Work) {
    $probe = Join-Path $Work 'toolchain.cmd'
    $env:KPC_TOOLCHAIN_VCVARS = $VcVars
    @'
@echo off
call "%KPC_TOOLCHAIN_VCVARS%" >NUL
if errorlevel 1 exit /b 1
echo KPC_VCTOOLS=%VCToolsVersion%
echo KPC_VCDIR=%VCToolsInstallDir%
echo KPC_SDK=%WindowsSDKVersion%
echo KPC_UCRT=%UCRTVersion%
exit /b 0
'@ | Set-Content -LiteralPath $probe -Encoding Ascii
    $lines = @(& cmd.exe /d /c $probe)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot determine the selected native toolchain.' }
    $values = @{}
    foreach ($line in $lines) {
        if ($line -match '^KPC_([^=]+)=(.+)$') { $values[$Matches[1]] = $Matches[2].Trim() }
    }
    foreach ($name in @('VCTOOLS','VCDIR','SDK','UCRT')) {
        if (-not $values.ContainsKey($name)) { throw "Missing native toolchain identity: $name" }
    }
    $instances = @(& $VsWhere -all -products '*' -format json | Out-String | ConvertFrom-Json)
    $instance = $instances | Where-Object { $_.installationPath -eq $VsInstall } | Select-Object -First 1
    if ($null -eq $instance) { throw 'Cannot determine Visual Studio installation version.' }
    $parts = @('win-x64', [string]$instance.installationVersion, $values['VCTOOLS'], $values['SDK'], $values['UCRT'])
    foreach ($tool in @('cl.exe','link.exe','lib.exe')) {
        $path = Join-Path $values['VCDIR'] ('bin\Hostx64\x64\' + $tool)
        $parts += (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
    }
    # Do not reuse artifacts if extra compiler/linker flags change.
    foreach ($name in @('CL','_CL_','LINK','_LINK_','CFLAGS','CXXFLAGS','LDFLAGS')) {
        $parts += $name + '=' + [Environment]::GetEnvironmentVariable($name)
    }
    return (Get-KpcTextHash ($parts -join "`n"))
}

function Get-KpcNativeKey([string]$Name, [string]$Root, [string]$ToolchainKey, [string[]]$Inputs) {
    $parts = @('kpc-native-v1', $Name, $ToolchainKey)
    foreach ($relative in @($Inputs | Sort-Object -Unique)) {
        $path = Join-Path $Root $relative
        $parts += $relative + '=' + (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    return (Get-KpcTextHash ($parts -join "`n"))
}

function Test-KpcNativeCache([string]$Entry, [string[]]$Outputs) {
    if (-not (Test-Path -LiteralPath $Entry -PathType Container)) { return $false }
    Assert-KpcDirectory $Entry
    $manifest = Join-Path $Entry 'sha256.txt'
    try {
        $items = @(Get-ChildItem -LiteralPath $Entry -Force -ErrorAction Stop)
        if ($items.Count -ne ($Outputs.Count + 1) -or @($items | Where-Object { $_.PSIsContainer -or ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) }).Count -gt 0) { return $false }
        $actual = @()
        foreach ($name in $Outputs) {
            $path = Join-Path $Entry $name
            if (-not (Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) { return $false }
            $actual += (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $name
        }
        return (([IO.File]::ReadAllText($manifest)).TrimEnd() -ceq ($actual -join "`n"))
    } catch { return $false }
}

function Invoke-KpcNativeComponent {
    param([string]$Name, [string[]]$Inputs, [string[]]$Outputs, [scriptblock]$Build,
          [string]$Root, [string]$Cache, [string]$Work, [string]$ToolchainKey, [string]$Destination)
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $key = Get-KpcNativeKey $Name $Root $ToolchainKey (@('tools/native-cache.ps1','tools/native-components.ps1') + $Inputs)
    $parent = Join-Path (Join-Path $Cache 'native') $Name
    New-KpcDirectory $parent
    $entry = Join-Path $parent $key
    $status = 'CACHED'
    if (-not (Test-KpcNativeCache $entry $Outputs)) {
        $reason = 'no matching source/toolchain cache entry'
        if (Test-Path -LiteralPath $entry) {
            $reason = 'existing cache failed validation'
            [void](Remove-KpcGeneratedDirectory $entry)
        }
        $status = 'BUILT'
        Write-Host "[BUILD] $Name ($($key.Substring(0,12))): $reason" -ForegroundColor Cyan
        $componentWork = Join-Path $Work $Name
        $payload = Join-Path $componentWork 'payload'
        New-KpcDirectory $payload
        & $Build $componentWork $payload | Out-Host
        $lines = @()
        foreach ($artifact in $Outputs) {
            $path = Join-Path $payload $artifact
            if (-not (Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) { throw "Missing native output: $artifact" }
            $lines += (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $artifact
        }
        [IO.File]::WriteAllText((Join-Path $payload 'sha256.txt'), (($lines -join "`n") + "`n"), [Text.Encoding]::ASCII)
        if (-not (Test-KpcNativeCache $payload $Outputs)) { throw "Invalid native component output: $Name" }
        # Commit only complete output sets; interrupted builds leave no valid entry.
        [IO.Directory]::Move($payload,$entry)
    } else { Write-Host "[CACHED] $Name ($($key.Substring(0,12)))" -ForegroundColor Green }
    foreach ($artifact in $Outputs) { Copy-Item -LiteralPath (Join-Path $entry $artifact) -Destination (Join-Path $Destination $artifact) -Force }
    Add-KpcTiming $Name $status $watch
}

function Invoke-KpcMsvcBridge([string]$VcVars,[string]$Source,[string]$Dll,[string]$Work,[string]$Libraries) {
    $cmd = Join-Path $Work 'compile.cmd'
    # MSVC creates an import library and export file beside the output DLL.
    # Build in the work directory; only the finished DLL belongs in payload/.
    $compiledDll = Join-Path $Work ([IO.Path]::GetFileName($Dll))
    $env:KPC_NATIVE_VCVARS = $VcVars
    $env:KPC_NATIVE_SOURCE = $Source
    $env:KPC_NATIVE_DLL = $compiledDll
    $env:KPC_NATIVE_LIBRARIES = $Libraries
    @'
@echo off
call "%KPC_NATIVE_VCVARS%" >NUL
if errorlevel 1 exit /b 1
cl /nologo /std:c++17 /EHsc /O2 /MT /LD /Fe:"%KPC_NATIVE_DLL%" "%KPC_NATIVE_SOURCE%" /link %KPC_NATIVE_LIBRARIES%
exit /b %errorlevel%
'@ | Set-Content -LiteralPath $cmd -Encoding Ascii
    Push-Location $Work
    try {
        & cmd.exe /d /c $cmd
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $compiledDll -PathType Leaf) -or
            (Get-Item -LiteralPath $compiledDll).Length -eq 0) { throw 'Native bridge compilation failed.' }
    } finally { Pop-Location }
    Copy-Item -LiteralPath $compiledDll -Destination $Dll -Force -ErrorAction Stop
}
