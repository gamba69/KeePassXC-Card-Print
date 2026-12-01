# Delete generated project output only; never compile or invoke git clean.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$lock = $null
try {
    . (Join-Path $PSScriptRoot 'native-cache.ps1')
    $root = Split-Path -Parent $PSScriptRoot
    $lock = Enter-KpcBuildLock $root
    Clear-KpcBuildTree $root
} catch {
    [Console]::Error.WriteLine('[FAIL] CLEAN: ' + $_.Exception.Message)
    exit 1
} finally {
    if ($null -ne $lock) { $lock.ReleaseMutex(); $lock.Dispose() }
}
