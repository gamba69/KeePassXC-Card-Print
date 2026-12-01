# Dot-sourced by test scripts. The caller holds the checkout build mutex.
$script:kpcTestCommonDirectory = $PSScriptRoot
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
}
