# Run after checkout on the Windows runner. No package restore or downloads.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'native-cache.ps1')
$root = Split-Path -Parent $PSScriptRoot
$project = 'source/keepassxccardprint/KeePassXCCardPrint.csproj'
$paths = @(& git -C $root -c core.quotepath=false ls-files)
if ($LASTEXITCODE -ne 0) { throw 'Cannot enumerate NuGet cache inputs.' }
$inputs = @($paths | Where-Object { $_ -match '(?i)(?:^|/)(?:global\.json|nuget\.config|packages\.lock\.json)$|\.(?:csproj|props|targets)$' } | Sort-Object -Unique)
$hashes = foreach ($relative in $inputs) {
    $path = Join-Path $root $relative
    if ($relative -ceq $project) {
        $text = [IO.File]::ReadAllText($path)
        $text = [regex]::Replace($text,'<Version>\s*\d+\.\d+\.\d+\s*</Version>','<Version>PRODUCT_VERSION</Version>')
        $hash = Get-KpcTextHash $text
    } else { $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() }
    $relative + '=' + $hash
}
if ($inputs -notcontains $project) { throw 'Missing product project in cache inputs.' }
"nuget=$(Get-KpcTextHash ($hashes -join "`n"))" | Out-File -FilePath $env:GITHUB_OUTPUT -Append -Encoding utf8
