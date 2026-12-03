param([Parameter(Mandatory=$true)][string]$ConfigPath)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$script:kpcTimings = New-Object 'System.Collections.Generic.List[object]'
try {
    $config = Get-Content -LiteralPath $ConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json
    # Wait until the parent has assigned this process to its kill-on-close job.
    # No compiler or downloader may start before that assignment.
    $gate = $ConfigPath + '.go'
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    while (-not (Test-Path -LiteralPath $gate -PathType Leaf)) {
        if ([DateTime]::UtcNow -ge $deadline) { throw 'Native worker launch was not authorized.' }
        Start-Sleep -Milliseconds 100
    }
    . (Join-Path $PSScriptRoot 'native-cache.ps1')
    . (Join-Path $PSScriptRoot 'native-components.ps1')
    [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
    $OutputEncoding = [Console]::OutputEncoding
    $env:KPC_WORKER_THREADS = [string]$config.Threads
    $env:DOTNET_PROCESSOR_COUNT = [string]$config.Threads
    $env:MSBUILDDISABLENODEREUSE = '1'
    $env:CMAKE_BUILD_PARALLEL_LEVEL = [string]$config.Threads
    $ProgressPreference = 'SilentlyContinue'
    Write-Host "NATIVE WORKER: $($config.Names -join ', '); threads=$($config.Threads)"
    $specs = @(Get-KpcNativeSpecs $config.Root)
    foreach ($name in $config.Names) {
        $spec = @($specs | Where-Object { $_.Name -ceq $name })
        if ($spec.Count -ne 1) { throw "Invalid worker component: $name" }
        Invoke-KpcNativeSpec $spec[0] $config
    }
    $json = ConvertTo-Json -InputObject @($script:kpcTimings.ToArray()) -Depth 4
    [IO.File]::WriteAllText(($ConfigPath + '.result'), $json, [Text.UTF8Encoding]::new($false))
    exit 0
} catch {
    [Console]::Error.WriteLine('[FAIL] NATIVE WORKER: ' + $_.Exception.Message)
    exit 1
}
