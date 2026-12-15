param([ValidateSet('managed','aot','both')][string]$Mode = 'both', [switch]$ParentBuildLockHeld)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$buildLock = $null

# Merge successful reports by test name, not by position. A skipped test is
# explicit; a missing entry is never shown as a successful test.
function Show-KpcRegressionTable([string[]]$Kinds, [hashtable]$Reports, [hashtable]$Labels) {
    $names = New-Object 'System.Collections.Generic.List[string]'
    foreach ($kind in $Kinds) {
        foreach ($name in $Reports[$kind].Names) {
            if (-not $names.Contains($name)) { $names.Add($name) }
        }
    }
    $width = 4
    foreach ($name in $names) { $width = [Math]::Max($width, $name.Length) }
    Write-Host ''
    Write-Host 'Regression results' -ForegroundColor Cyan
    Write-Host ('Test'.PadRight($width + 2)) -NoNewline
    foreach ($kind in $Kinds) { Write-Host ($Labels[$kind].PadRight(13)) -NoNewline }
    Write-Host ''
    Write-Host ('-' * ($width + 2 + 13 * $Kinds.Count))
    foreach ($name in $names) {
        Write-Host ($name.PadRight($width + 2)) -NoNewline
        foreach ($kind in $Kinds) {
            $state = if ($Reports[$kind].Rows.ContainsKey($name)) { $Reports[$kind].Rows[$name] } else { '--' }
            $color = switch ($state) {
                'PASS' { 'Green' }
                'SKIP' { 'Yellow' }
                default { 'DarkGray' }
            }
            $cell = if ($state -eq '--') { '--' } else { '[' + $state + ']' }
            Write-Host ($cell.PadRight(13)) -ForegroundColor $color -NoNewline
        }
        Write-Host ''
    }
    Write-Host ''
}

try {
    $root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    $tools = Join-Path $root 'tools'
    . (Join-Path $tools 'native-cache.ps1')
    if (-not $ParentBuildLockHeld) { $buildLock = Enter-KpcBuildLock $root }
    Assert-KpcBuildScripts $PSScriptRoot
    Assert-KpcBuildScripts (Join-Path $root 'tests\common')
    & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $tools 'verify_repository_privacy.ps1') -Root $root
    if ($LASTEXITCODE -ne 0) { throw 'Repository privacy validation failed.' }
    . (Join-Path $root 'tests\common\build-test.ps1')
    $project = Join-Path $PSScriptRoot 'KeePassXCCardPrint.Regression.csproj'
    $modes = @(if ($Mode -eq 'both') { 'managed'; 'aot' } else { $Mode })
    $labels = @{ managed = 'Managed'; aot = 'Native AOT' }
    $reports = @{}
    $index = 0
    foreach ($kind in $modes) {
        $index++
        $label = $labels[$kind]
        $buildWatch = [Diagnostics.Stopwatch]::StartNew()
        Write-Host ''
        Write-Host ("[{0}/{1}] {2} regression: building test host ..." -f $index, $modes.Count, $label) -ForegroundColor Cyan
        $output = Join-Path (Join-Path $PSScriptRoot 'obj') $kind
        $publish = Join-Path $output 'publish'
        $artifacts = Join-Path $output 'artifacts'
        $exe = Join-Path $publish 'KeePassXCCardPrint.Regression.exe'
        if (Test-Path -LiteralPath $exe -PathType Leaf) { Remove-Item -LiteralPath $exe -Force }
        Publish-KpcTestHost -Project $project -Publish $publish -Artifacts $artifacts -Managed:($kind -eq 'managed')
        if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Regression executable missing ($kind)." }
        $buildWatch.Stop()
        Write-Host ("[BUILT] {0} test host ({1:F1} s)" -f $label, $buildWatch.Elapsed.TotalSeconds) -ForegroundColor Green
        $folder = Join-Path (Join-Path $output 'results') ([Guid]::NewGuid().ToString('N'))
        New-KpcDirectory $folder
        $report = Join-Path $folder 'regression.txt'
        Write-Host ("[{0}/{1}] {2} regression: running tests ..." -f $index, $modes.Count, $label) -ForegroundColor Cyan
        # Start-Process -NoNewWindow -PassThru can lose the Windows process
        # handle and report a null ExitCode even after successful completion.
        # Start directly via .NET so the original handle stays owned until Dispose.
        $startInfo = New-Object System.Diagnostics.ProcessStartInfo
        $startInfo.FileName = $exe
        $startInfo.Arguments = '--' + $kind + ' "' + $folder + '"'
        $startInfo.UseShellExecute = $false
        $process = New-Object System.Diagnostics.Process
        $process.StartInfo = $startInfo
        $exitCode = $null
        $testWatch = [Diagnostics.Stopwatch]::StartNew()
        try {
            if (-not $process.Start()) { throw "Regression process did not start ($kind)." }
            # Keep the handle alive before waiting, including for very short runs.
            $null = $process.Handle
            if (-not $process.WaitForExit(600000)) {
                try { $process.Kill() } catch { if (-not $process.HasExited) { throw } }
                [void]$process.WaitForExit(5000)
                throw "Regression timed out ($kind). Report: $report"
            }
            $exitCode = $process.ExitCode
        } finally { $process.Dispose() }
        $exitText = if ($null -eq $exitCode) { 'unavailable' } else { [string]$exitCode }
        if (-not (Test-Path -LiteralPath $report -PathType Leaf)) {
            throw "Regression report missing ($label, exit code: $exitText). Expected: $report"
        }
        $lines = @(Get-Content -LiteralPath $report -Encoding UTF8)
        # INFO rows carry measurements, not assertions. Accept only explicit,
        # nonempty diagnostic rows; unknown or malformed rows still fail closed.
        $info = @($lines | Where-Object { $_ -cmatch '^\[INFO\] .*\S' })
        $resultLines = @($lines | Where-Object { $_ -cmatch '^\[(PASS|FAIL|SKIP)\] ' })
        $passed = @($resultLines | Where-Object { $_ -cmatch '^\[PASS\] ' })
        $failed = @($resultLines | Where-Object { $_ -cmatch '^\[FAIL\] ' })
        $skipped = @($resultLines | Where-Object { $_ -cmatch '^\[SKIP\] ' })
        $testWatch.Stop()
        if ($failed.Count -gt 0 -or $null -eq $exitCode -or $exitCode -ne 0 -or
            $passed.Count -eq 0 -or ($resultLines.Count + $info.Count) -ne $lines.Count) {
            # Fail fast as before. Print failed assertions once and retain the
            # complete report even if the process exit code or format is invalid.
            foreach ($failure in $failed) { Write-Host $failure -ForegroundColor Red }
            foreach ($line in $lines) {
                if ($line -cnotmatch '^\[(PASS|FAIL|SKIP)\] ') { Write-Host $line -ForegroundColor Yellow }
            }
            Write-Host ("{0}: {1} passed, {2} failed, {3} skipped; exit code: {4}" -f $label, $passed.Count, $failed.Count, $skipped.Count, $exitText)
            Write-Host "Full report: $report"
            if ($failed.Count -gt 0) { throw "Regression tests failed ($label, exit code: $exitText)." }
            if ($null -eq $exitCode) { throw "Regression exit code unavailable ($label); test result cannot be verified." }
            if ($exitCode -ne 0) { throw "Regression process failed ($label, exit code: $exitText); no failed assertion in report." }
            throw "Regression report empty or invalid ($label)."
        }
        $rows = @{}
        $names = New-Object 'System.Collections.Generic.List[string]'
        foreach ($line in $resultLines) {
            $state = $line.Substring(1,4)
            $name = $line.Substring(7)
            if ([string]::IsNullOrWhiteSpace($name) -or $rows.ContainsKey($name)) {
                throw "Invalid or duplicate regression test name ($label). Report: $report"
            }
            $rows[$name] = $state
            $names.Add($name)
        }
        $reports[$kind] = @{ Rows = $rows; Names = $names }
        foreach ($detail in $info) { Write-Host $detail -ForegroundColor DarkGray }
        Write-Host ("[PASS] {0} tests: {1} passed, {2} skipped ({3:F1} s)" -f $label, $passed.Count, $skipped.Count, $testWatch.Elapsed.TotalSeconds) -ForegroundColor Green
        Write-Host "Full report: $report"
    }
    Show-KpcRegressionTable -Kinds $modes -Reports $reports -Labels $labels
    exit 0
} catch {
    [Console]::Error.WriteLine('[FAIL] REGRESSION: ' + $_.Exception.Message)
    exit 1
} finally {
    if ($null -ne $buildLock) { $buildLock.ReleaseMutex(); $buildLock.Dispose() }
}
