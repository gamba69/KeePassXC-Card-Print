# Dot-sourced by test scripts. The caller holds the checkout build mutex.
$script:kpcTestCommonDirectory = $PSScriptRoot

# Test-only external implementation. Never use a user's installed KeePassXC,
# PATH lookup, an unpinned release, or the product's publish directory.
function Install-KpcCompatibilityCli([string]$Root, [string]$Publish) {
    $cache = Join-Path $Root '.build-cache\compat-cli'
    New-KpcDirectory $cache
    $name = 'KeePassXC-2.8.0-x64.zip'
    $archive = Join-Path $cache $name
    $url = 'https://github.com/keepassxreboot/keepassxc/releases/download/2.8.0/' + $name
    $sha = '48ff4f088e9ce70e241da1270e5081528dba77c38b17dae4aa6690ffc50fc828'
    Get-KpcVerifiedDownload $url $archive $sha
    $destination = Join-Path $Publish 'compat-cli'
    if (Test-Path -LiteralPath $destination) {
        [void](Remove-KpcGeneratedDirectory $destination)
    }
    New-KpcDirectory $destination
    try {
        # The archive has just passed the pinned SHA-256 check. Extract a fresh
        # copy for each isolated host, including all of its adjacent DLLs.
        Expand-Archive -LiteralPath $archive -DestinationPath $destination -ErrorAction Stop
        $cli = @(Get-ChildItem -LiteralPath $destination -Filter 'keepassxc-cli.exe' -File -Recurse)
        if ($cli.Count -ne 1) { throw 'Pinned KeePassXC archive must contain exactly one CLI executable.' }
        Write-Host '[PASS] Independent KeePassXC CLI 2.8.0 provisioned for test host.' -ForegroundColor Green
    } catch {
        [void](Remove-KpcGeneratedDirectory $destination)
        throw
    }
}

function Publish-KpcTestHost {
    param([string]$Project, [string]$Publish, [string]$Artifacts, [switch]$Managed)
    New-KpcDirectory $Publish
    New-KpcDirectory $Artifacts
    $access = Join-Path $script:kpcTestCommonDirectory 'TestAccess.targets'
    $root = Split-Path -Parent (Split-Path -Parent $script:kpcTestCommonDirectory)
    $options = @('-p:KpcTestBuild=true', "-p:CustomAfterMicrosoftCommonTargets=$access")
    if ($Managed) { $options += @('-p:PublishAot=false', '-p:PublishTrimmed=false') }
    else { $options += '-p:PublishAot=true' }
    Push-Location $root
    try {
        & dotnet publish $Project -c Release -r win-x64 --self-contained true --artifacts-path $Artifacts -o $Publish @options
        if ($LASTEXITCODE -ne 0) { throw "Test host compilation failed: $([IO.Path]::GetFileName($Project))." }
    } finally { Pop-Location }
    Install-KpcCompatibilityCli $root $Publish
}
