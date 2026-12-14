# Dot-sourced by test scripts. The caller holds the checkout build mutex.
$script:kpcTestCommonDirectory = $PSScriptRoot
$script:kpcCliArchiveManifests = @{}

# Derive the reference manifest directly from the SHA-256-pinned ZIP, not from
# a mutable on-disk cache manifest. Decompress only once in memory per runner.
function Get-KpcCliArchiveManifest([string]$Archive) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($Archive)
    $hasher = [Security.Cryptography.SHA256]::Create()
    try {
        $entries = @($zip.Entries | Where-Object { -not [string]::IsNullOrEmpty($_.Name) } | ForEach-Object {
            [pscustomobject]@{ Relative=$_.FullName.Replace('\','/'); Entry=$_ }
        } | Sort-Object Relative)
        if (@($entries | Where-Object { $_.Relative -match '(^|/)keepassxc-cli[.]exe$' }).Count -ne 1) {
            throw 'Pinned KeePassXC ZIP must contain exactly one CLI executable.'
        }
        $seen = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        $lines = foreach ($entry in $entries) {
            if ($entry.Relative -match '(^/|:|(^|/)\.\.?(/|$))' -or -not $seen.Add($entry.Relative)) {
                throw 'Unsafe or duplicate entry in compatibility CLI archive.'
            }
            $stream = $entry.Entry.Open()
            try {
                $hash = ([BitConverter]::ToString($hasher.ComputeHash($stream))).Replace('-','').ToLowerInvariant()
                $hash + '  ' + $entry.Relative
            } finally { $stream.Dispose() }
        }
        return ($lines -join "`n")
    } finally { $hasher.Dispose(); $zip.Dispose() }
}

function Get-KpcCliTreeManifest([string]$Folder) {
    [void](Get-KpcTreeBytes $Folder)
    $files = @(Get-ChildItem -LiteralPath $Folder -File -Recurse -Force | ForEach-Object {
        [pscustomobject]@{ Relative=$_.FullName.Substring($Folder.Length + 1).Replace('\','/'); FullName=$_.FullName }
    } | Sort-Object Relative)
    $cli = @($files | Where-Object { $_.Relative -match '(^|/)keepassxc-cli[.]exe$' })
    if ($cli.Count -ne 1) { throw 'Pinned KeePassXC payload must contain exactly one CLI executable.' }
    $lines = foreach ($file in $files) {
        (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $file.Relative
    }
    return ($lines -join "`n")
}

function Test-KpcCliTree([string]$Folder, [string]$Expected) {
    if (-not (Test-Path -LiteralPath $Folder -PathType Container)) { return $false }
    try { return ((Get-KpcCliTreeManifest $Folder) -ceq $Expected) }
    catch { return $false }
}

# Test-only external implementation. Never use a user's installed KeePassXC,
# PATH lookup, an unpinned release, or the product's publish directory.
function Install-KpcCompatibilityCli([string]$Root, [string]$Publish) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $cache = Join-Path $Root '.build-cache\compat-cli'
    New-KpcDirectory $cache
    $name = 'KeePassXC-2.8.0-x64.zip'
    $archive = Join-Path $cache $name
    $url = 'https://github.com/keepassxreboot/keepassxc/releases/download/2.8.0/' + $name
    $sha = '48ff4f088e9ce70e241da1270e5081528dba77c38b17dae4aa6690ffc50fc828'
    Get-KpcVerifiedDownload $url $archive $sha
    $entry = Join-Path $cache ('expanded-' + $sha)
    $payload = Join-Path $entry 'payload'
    if (-not $script:kpcCliArchiveManifests.ContainsKey($sha)) {
        $script:kpcCliArchiveManifests[$sha] = Get-KpcCliArchiveManifest $archive
    }
    $expected = [string]$script:kpcCliArchiveManifests[$sha]
    if (-not (Test-KpcCliTree $payload $expected)) {
        if (Test-Path -LiteralPath $entry) { [void](Remove-KpcGeneratedDirectory $entry) }
        $stage = Join-Path $cache ('expand-' + [Guid]::NewGuid().ToString('N'))
        $stagePayload = Join-Path $stage 'payload'
        New-KpcDirectory $stagePayload
        try {
            Expand-Archive -LiteralPath $archive -DestinationPath $stagePayload -ErrorAction Stop
            if (-not (Test-KpcCliTree $stagePayload $expected)) { throw 'Expanded compatibility CLI failed verification.' }
            [IO.Directory]::Move($stage, $entry)
        } finally {
            if (Test-Path -LiteralPath $stage) { [void](Remove-KpcGeneratedDirectory $stage) }
        }
        Write-Host '[BUILT] Verified compatibility CLI extraction cache.' -ForegroundColor Green
    } else { Write-Host '[CACHED] Verified compatibility CLI extraction.' -ForegroundColor Green }

    # Hosts still run their own isolated, complete copy of the pinned payload.
    $destination = Join-Path $Publish 'compat-cli'
    if (-not (Test-KpcCliTree $destination $expected)) {
        if (Test-Path -LiteralPath $destination) { [void](Remove-KpcGeneratedDirectory $destination) }
        try {
            Copy-Item -LiteralPath $payload -Destination $destination -Recurse -Force -ErrorAction Stop
            if (-not (Test-KpcCliTree $destination $expected)) { throw 'Copied compatibility CLI failed verification.' }
        } catch {
            if (Test-Path -LiteralPath $destination) { [void](Remove-KpcGeneratedDirectory $destination) }
            throw
        }
    }
    Add-KpcTiming 'Verified compatibility CLI' 'PASS' $watch
    Write-Host '[PASS] Independent KeePassXC CLI 2.8.0 provisioned for test host.' -ForegroundColor Green
}

# The shared card renderer now uses portable fonts in archive headers/footers.
# Test hosts are isolated from product publish/ and must carry their own verified resources.
function Install-KpcTestFonts([string]$Root, [string]$Publish) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $tools = Join-Path $Root 'tools'
    . (Join-Path $tools 'build-modes.ps1')
    $source = Join-Path $Root 'fonts'
    & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $tools 'verify_fonts.ps1') -FontDirectory $source
    if ($LASTEXITCODE -ne 0) { throw 'Bundled font verification failed for test host.' }

    $destination = Join-Path $Publish 'fonts'
    $licenses = Join-Path $destination 'licenses'
    New-KpcDirectory $destination
    New-KpcDirectory $licenses
    foreach ($resource in @(
        @{ Manifest='PORTABLE_FONT_FILES.txt'; Source=$source; Destination=$destination },
        @{ Manifest='PORTABLE_FONT_LICENSES.txt'; Source=(Join-Path $source 'licenses'); Destination=$licenses }
    )) {
        $names = @(Get-Content -LiteralPath (Join-Path $source $resource.Manifest) -Encoding ASCII |
            Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        if ($names.Count -ne 8) { throw 'Unexpected test host font resource count.' }
        foreach ($name in $names) {
            if ($name -notmatch '^[A-Za-z0-9_-]+[.](ttf|txt)$') { throw 'Invalid test font resource name.' }
            $from = Join-Path $resource.Source $name
            $to = Join-Path $resource.Destination $name
            if (Test-Path -LiteralPath $to) {
                $item = Get-Item -LiteralPath $to -Force
                if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                    throw 'Unsafe test font resource destination.'
                }
            }
            Copy-KpcFileIfChanged $from $to
            if (-not (Test-Path -LiteralPath $to -PathType Leaf) -or
                (Get-FileHash -LiteralPath $from -Algorithm SHA256).Hash -cne (Get-FileHash -LiteralPath $to -Algorithm SHA256).Hash) {
                throw "Test host font resource verification failed: $name"
            }
        }
    }
    Add-KpcTiming 'Verified test host fonts' 'PASS' $watch
    Write-Host '[PASS] Eight bundled fonts and licenses provisioned for test host.' -ForegroundColor Green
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
    Install-KpcTestFonts $root $Publish
    Install-KpcCompatibilityCli $root $Publish
}
