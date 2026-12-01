param([ValidateSet('managed','aot','both')][string]$Mode = 'both', [switch]$ParentBuildLockHeld)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$buildLock = $null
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
    $modes = if ($Mode -eq 'both') { @('managed','aot') } else { @($Mode) }
    foreach ($kind in $modes) {
        $output = Join-Path (Join-Path $PSScriptRoot 'obj') $kind
        $publish = Join-Path $output 'publish'
        $artifacts = Join-Path $output 'artifacts'
        $exe = Join-Path $publish 'KeePassXCCardPrint.Regression.exe'
        if (Test-Path -LiteralPath $exe -PathType Leaf) { Remove-Item -LiteralPath $exe -Force }
        Publish-KpcTestHost -Project $project -Publish $publish -Artifacts $artifacts -Managed:($kind -eq 'managed')
        if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Regression executable missing ($kind)." }
        $folder = Join-Path (Join-Path $output 'results') ([Guid]::NewGuid().ToString('N'))
        New-KpcDirectory $folder
        $report = Join-Path $folder 'regression.txt'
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
        Write-Host "Regression report ($kind): $report"
        Write-Host "Regression process exit code ($kind): $exitText"
        if (-not (Test-Path -LiteralPath $report -PathType Leaf)) {
            throw "Regression report missing ($kind, exit code: $exitText)."
        }
        $lines = @(Get-Content -LiteralPath $report -Encoding UTF8)
        foreach ($line in $lines) { Write-Host $line }
        $passed = @($lines | Where-Object { $_ -match '^\[PASS\] ' })
        $failed = @($lines | Where-Object { $_ -match '^\[FAIL\] ' })
        $skipped = @($lines | Where-Object { $_ -match '^\[SKIP\] ' })
        Write-Host ("Regression summary ({0}): {1} passed, {2} failed, {3} skipped" -f $kind, $passed.Count, $failed.Count, $skipped.Count)
        if ($failed.Count -gt 0) {
            foreach ($failure in $failed) { Write-Host $failure -ForegroundColor Red }
            throw "Regression tests failed ($kind, exit code: $exitText)."
        }
        if ($null -eq $exitCode) { throw "Regression exit code unavailable ($kind); test result cannot be verified." }
        if ($exitCode -ne 0) { throw "Regression process failed ($kind, exit code: $exitText); no failed assertion in report." }
        if ($passed.Count -eq 0 -or ($passed.Count + $skipped.Count) -ne $lines.Count) {
            throw "Regression report empty or invalid ($kind)."
        }
        Write-Host "[PASS] $kind regression: $report" -ForegroundColor Green
    }
    exit 0
} catch {
    [Console]::Error.WriteLine('[FAIL] REGRESSION: ' + $_.Exception.Message)
    exit 1
} finally {
    if ($null -ne $buildLock) { $buildLock.ReleaseMutex(); $buildLock.Dispose() }
}
