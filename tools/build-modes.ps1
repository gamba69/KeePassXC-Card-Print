# Fixed output paths; native modes package, only release/clean run the full test suite.
function Get-KpcBuildPlan([string]$Mode) {
    switch ($Mode) {
        'dev' { return @{ Key='dev'; Managed=$true; Release=$false; Package=$false; Output='source\keepassxccardprint\bin\local-dev' } }
        'fast' { return @{ Key='fast'; Managed=$false; Release=$false; Package=$true; Output='source\keepassxccardprint\bin\local-fast' } }
        { $_ -in @('release','clean') } { return @{ Key='release'; Managed=$false; Release=$true; Package=$true; Output='publish' } }
        default { throw "Unknown build mode: $Mode" }
    }
}

function Assert-KpcBuildModeContract {
    $dev = Get-KpcBuildPlan 'dev'
    $fast = Get-KpcBuildPlan 'fast'
    $release = Get-KpcBuildPlan 'release'
    $clean = Get-KpcBuildPlan 'clean'
    if (-not $dev.Managed -or $dev.Release -or $dev.Package -or
        $fast.Managed -or $fast.Release -or -not $fast.Package -or
        $release.Managed -or -not $release.Release -or -not $release.Package -or
        $clean.Managed -or -not $clean.Release -or -not $clean.Package -or
        $dev.Output -eq $fast.Output -or $dev.Output -eq $release.Output -or $fast.Output -eq $release.Output -or
        $release.Output -cne 'publish' -or $clean.Output -cne 'publish' -or $clean.Key -cne $release.Key) {
        throw 'Build mode isolation contract failed.'
    }
    Write-Host '[PASS] Managed DEV / packaged FAST / fully tested release mode contract.' -ForegroundColor Green

    # Exercise the exact history parser under the Windows PowerShell host used
    # by build.bat, including its single-object JSON array pipeline behavior.
    $history = ConvertFrom-KpcTimingHistory '[{"Name":"Restore","Seconds":1.25},{"Name":"TOTAL","Seconds":39.8}]'
    if ($history.Count -ne 2 -or $history['Restore'] -ne 1.25 -or $history['TOTAL'] -ne 39.8) {
        throw 'Multi-row timing history contract failed.'
    }
    $single = ConvertFrom-KpcTimingHistory '[{"Name":"TOTAL","Seconds":0}]'
    if ($single.Count -ne 1 -or $single['TOTAL'] -ne 0) { throw 'Single-row timing history contract failed.' }
    $empty = ConvertFrom-KpcTimingHistory '[]'
    if ($empty.Count -ne 0) { throw 'Empty timing history contract failed.' }
    $rejected = $false
    try { [void](ConvertFrom-KpcTimingHistory '[{"Name":"TOTAL","Seconds":[1,2]}]') } catch { $rejected = $true }
    if (-not $rejected) { throw 'Invalid timing history must be rejected.' }
    Write-Host '[PASS] Build timing history JSON contract.' -ForegroundColor Green
}

function Get-KpcReadyPath([string]$Root, [string]$Key) {
    if ($Key -notin @('dev','fast','release')) { throw 'Invalid build completion key.' }
    return (Join-Path (Join-Path $Root '.build-cache\launch') ($Key + '.ready'))
}

function Clear-KpcBuildReady([string]$Root, [string]$Key) {
    $marker = Get-KpcReadyPath $Root $Key
    Assert-KpcDirectory (Split-Path -Parent $marker)
    if (Test-Path -LiteralPath $marker) {
        $item = Get-Item -LiteralPath $marker -Force
        if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe build completion marker.' }
        Remove-Item -LiteralPath $marker -Force
    }
}

function Set-KpcBuildReady([string]$Root, [string]$Key, [string]$Version) {
    if ($Version -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') { throw 'Invalid build completion version.' }
    $plan = Get-KpcBuildPlan $Key
    $output = Join-Path $Root $plan.Output
    Assert-KpcDirectory $output
    $exe = Join-Path $output 'KeePassXCCardPrint.exe'
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Cannot mark a missing executable as ready.' }
    $marker = Get-KpcReadyPath $Root $Key
    New-KpcDirectory (Split-Path -Parent $marker)
    Clear-KpcBuildReady $Root $Key
    $temp = $marker + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        [IO.File]::WriteAllText($temp, $Version, [Text.Encoding]::ASCII)
        Move-Item -LiteralPath $temp -Destination $marker -ErrorAction Stop
    } finally {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force }
    }
}

# Never execute a path read from a marker. A marker only authorizes a fixed output
# after its compilation and all checks required by its mode completed.
function Get-KpcReadyBuild([string]$Root) {
    $ready = @(
        foreach ($key in @('dev','fast','release')) {
            $plan = Get-KpcBuildPlan $key
            $marker = Get-KpcReadyPath $Root $key
            $relative = Join-Path $plan.Output 'KeePassXCCardPrint.exe'
            $exe = Join-Path $Root $relative
            Assert-KpcDirectory (Split-Path -Parent $marker)
            Assert-KpcDirectory (Split-Path -Parent $exe)
            if (-not (Test-Path -LiteralPath $marker -PathType Leaf) -or -not (Test-Path -LiteralPath $exe -PathType Leaf)) { continue }
            $item = Get-Item -LiteralPath $marker -Force
            $exeItem = Get-Item -LiteralPath $exe -Force
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or ($exeItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) { continue }
            if ([IO.File]::ReadAllText($marker) -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') { continue }
            [pscustomobject]@{ Relative=$relative; Completed=$item.LastWriteTimeUtc }
        }
    )
    if ($ready.Count -eq 0) { throw 'No completed build found. Run build.bat first.' }
    return (($ready | Sort-Object Completed -Descending | Select-Object -First 1).Relative)
}

# Synthetic files only, never execute them. The parent deletes this disposable
# fixture together with its normal per-invocation work directory.
function Assert-KpcBuildLaunchContract([string]$Fixture) {
    $keys = @('dev','fast','release')
    for ($i=0; $i -lt $keys.Count; $i++) {
        $key = $keys[$i]
        $plan = Get-KpcBuildPlan $key
        $folder = Join-Path $Fixture $plan.Output
        New-KpcDirectory $folder
        [IO.File]::WriteAllText((Join-Path $folder 'KeePassXCCardPrint.exe'), 'synthetic', [Text.Encoding]::ASCII)
        Set-KpcBuildReady $Fixture $key '0.0.0'
        [IO.File]::SetLastWriteTimeUtc((Get-KpcReadyPath $Fixture $key), [DateTime]::UtcNow.AddMinutes($i - 10))
    }
    $release = Get-KpcBuildPlan 'release'
    $fast = Get-KpcBuildPlan 'fast'
    $dev = Get-KpcBuildPlan 'dev'
    if ((Get-KpcReadyBuild $Fixture) -cne (Join-Path $release.Output 'KeePassXCCardPrint.exe')) { throw 'Newest release launch test failed.' }
    Clear-KpcBuildReady $Fixture 'release'
    if ((Get-KpcReadyBuild $Fixture) -cne (Join-Path $fast.Output 'KeePassXCCardPrint.exe')) { throw 'Failed release must not be launched.' }
    Remove-Item -LiteralPath (Join-Path (Join-Path $Fixture $fast.Output) 'KeePassXCCardPrint.exe') -Force
    if ((Get-KpcReadyBuild $Fixture) -cne (Join-Path $dev.Output 'KeePassXCCardPrint.exe')) { throw 'Missing FAST executable must not be launched.' }
    Clear-KpcBuildReady $Fixture 'dev'
    $rejected = $false
    try { [void](Get-KpcReadyBuild $Fixture) } catch { $rejected = $true }
    if (-not $rejected) { throw 'Launcher must reject incomplete outputs.' }
    Write-Host '[PASS] Build launcher selection, failed-build invalidation and missing executable contracts.' -ForegroundColor Green
}

function Copy-KpcFileIfChanged([string]$Source, [string]$Destination) {
    Assert-KpcDirectory (Split-Path -Parent $Destination)
    if (Test-Path -LiteralPath $Destination -PathType Leaf) {
        $item = Get-Item -LiteralPath $Destination -Force
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unsafe resource destination.' }
        if ($item.Length -eq (Get-Item -LiteralPath $Source).Length -and
            (Get-FileHash -LiteralPath $Source -Algorithm SHA256).Hash -ceq (Get-FileHash -LiteralPath $Destination -Algorithm SHA256).Hash) { return }
    }
    Copy-Item -LiteralPath $Source -Destination $Destination -Force
}
