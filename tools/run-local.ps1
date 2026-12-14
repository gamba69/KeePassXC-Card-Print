# Output exactly one fixed relative executable path for run.bat.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$lock = $null
try {
    $root = Split-Path -Parent $PSScriptRoot
    . (Join-Path $PSScriptRoot 'native-cache.ps1')
    . (Join-Path $PSScriptRoot 'build-modes.ps1')
    $lock = Enter-KpcBuildLock $root
    Get-KpcReadyBuild $root
} catch {
    [Console]::Error.WriteLine('[FAIL] LAUNCH: ' + $_.Exception.Message)
    exit 1
} finally {
    if ($null -ne $lock) { $lock.ReleaseMutex(); $lock.Dispose() }
}
