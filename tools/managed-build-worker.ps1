param([Parameter(Mandatory=$true)][string]$ConfigPath)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$OutputEncoding = [Console]::OutputEncoding
$ProgressPreference = 'SilentlyContinue'
$env:DOTNET_CLI_FORCE_UTF8_ENCODING = '1'
try {
    $config = Get-Content -LiteralPath $ConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $gate = $ConfigPath + '.go'
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    while (-not (Test-Path -LiteralPath $gate -PathType Leaf)) {
        if ([DateTime]::UtcNow -ge $deadline) { throw 'Managed worker launch was not authorized.' }
        Start-Sleep -Milliseconds 100
    }
    Set-Location -LiteralPath $config.Root
    $commandArgs = @($config.Arguments)
    & $config.Executable @commandArgs
    exit $LASTEXITCODE
} catch {
    [Console]::Error.WriteLine('[FAIL] MANAGED BUILD WORKER: ' + $_.Exception.Message)
    exit 1
}
