param([Parameter(Mandatory=$true)][string]$BuildDirectory,
      [Parameter(Mandatory=$true)][string]$PublishDirectory,
      [Parameter(Mandatory=$true)][string]$VsInstall,
      [Parameter(Mandatory=$true)][string]$SourceRoot,
      [Parameter(Mandatory=$true)][string]$VcpkgCacheDirectory)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
# Pinned port tree: libsrt 1.5.7 (encrypted), OpenSSL 3.6.5. The ports verify
# upstream source hashes. Neither vcpkg nor the source tree enters publish/.
$commit = 'ed403b337098c6dab8fbdf4dfdba9ec89612eb27'
$work = Join-Path $BuildDirectory 'srt'
New-KpcDirectory $work
New-KpcDirectory $VcpkgCacheDirectory
$ports = Join-Path $VcpkgCacheDirectory ('ports-' + $commit)
$binaryCache = Join-Path $VcpkgCacheDirectory 'binaries'
$downloads = Join-Path $VcpkgCacheDirectory 'downloads'
New-KpcDirectory $binaryCache
New-KpcDirectory $downloads
$env:VCPKG_DISABLE_METRICS = '1'
$env:VCPKG_VISUAL_STUDIO_PATH = $VsInstall
$env:VCPKG_DOWNLOADS = $downloads
$env:VCPKG_MAX_CONCURRENCY = [string](Get-KpcCompileBudget)
$ProgressPreference = 'SilentlyContinue'
# Local repository-owned binary cache; only our explicit overlay triplet is allowed.
# vcpkg keys packages by ABI, toolchain, triplet and exact port contents.
$escapedCache = $binaryCache.Replace('`','``').Replace(',', '`,').Replace(';','`;')
$env:VCPKG_BINARY_SOURCES = 'clear;files,' + $escapedCache + ',readwrite'
$env:VCPKG_OVERLAY_PORTS = ''
$env:VCPKG_OVERLAY_TRIPLETS = ''
$treeReady = $false
if (Test-Path -LiteralPath $ports) {
    Assert-KpcDirectory $ports
    if (Test-Path -LiteralPath (Join-Path $ports '.git') -PathType Container) {
        $actual = (& git -C $ports rev-parse HEAD | Out-String).Trim()
        if ($LASTEXITCODE -eq 0 -and $actual -ceq $commit) {
            $changes = @(& git -C $ports status --porcelain --untracked-files=no)
            $treeReady = $LASTEXITCODE -eq 0 -and $changes.Count -eq 0
        }
    }
    if (-not $treeReady) { [void](Remove-KpcGeneratedDirectory $ports) }
}
$env:VCPKG_ROOT = $ports
if (-not $treeReady) {
    New-KpcDirectory $ports
    & git -C $ports init -q
    if ($LASTEXITCODE -ne 0) { throw 'vcpkg init failed.' }
    & git -C $ports -c fetch.fsckObjects=true fetch -q --depth=1 https://github.com/microsoft/vcpkg.git $commit
    if ($LASTEXITCODE -ne 0) { throw 'Pinned vcpkg fetch failed.' }
    & git -C $ports -c core.hooksPath=NUL checkout -q --detach $commit
    if ($LASTEXITCODE -ne 0) { throw 'Pinned vcpkg checkout failed.' }
    $actual = (& git -C $ports rev-parse HEAD | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or $actual -cne $commit) { throw 'vcpkg commit mismatch.' }
} else { Write-Host '[CACHED] Pinned vcpkg port checkout.' -ForegroundColor Green }

# The old tls12-download bootstrap can fail on a stale GitHub asset redirect.
# Pin the executable to the official release asset digest, not a local marker.
$toolTag = '2026-11-30'
$metadata = ConvertFrom-StringData (Get-Content -LiteralPath (Join-Path $ports 'scripts\vcpkg-tool-metadata.txt') -Raw)
if ($metadata.VCPKG_TOOL_RELEASE_TAG -cne $toolTag) { throw 'Pinned vcpkg tool tag does not match the port checkout.' }
if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64' -or $env:PROCESSOR_IDENTIFIER -match 'ARMv[8,9] \(64-bit\)') {
    $asset = 'vcpkg-arm64.exe'; $arch = 'arm64'; $assetId = '812344659'
    $toolSha = '24812d9349972037c5cb5c21d535a7a86904845463eb16041bfbe6165dbc3ecf'; $toolBytes = 7102816
} else {
    $asset = 'vcpkg.exe'; $arch = 'x64'; $assetId = '812345796'
    $toolSha = '7c4019759e715731e068fe689b91e3c95c0dd2d3e64da80300c0e90cc3ca565b'; $toolBytes = 6832480
}
$toolUrl = "https://github.com/microsoft/vcpkg-tool/releases/download/$toolTag/$asset"
$toolCache = Join-Path $downloads "vcpkg-tool-$toolTag-$arch.exe"
$toolExe = Join-Path $ports 'vcpkg.exe'
function Test-KpcPinnedVcpkg([string]$File) {
    if (-not (Test-Path -LiteralPath $File)) { return $false }
    $item = Get-Item -LiteralPath $File -Force
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Unsafe vcpkg executable path: $File" }
    return ($item.Length -eq $toolBytes -and (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash -ieq $toolSha)
}
if (-not (Test-KpcPinnedVcpkg $toolExe)) {
    if (-not (Test-KpcPinnedVcpkg $toolCache)) {
        $curl = Get-Command curl.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        $downloaded = $false
        for ($attempt = 1; $attempt -le 4; $attempt++) {
            $nonce = [Guid]::NewGuid().ToString('N')
            $temp = Join-Path $downloads ("vcpkg-tool-$nonce.tmp")
            $url = $toolUrl + '?kpc=' + $nonce
            # A separate official asset endpoint can bypass a stale browser-download redirect.
            if ($attempt -eq 3) { $url = "https://api.github.com/repos/microsoft/vcpkg-tool/releases/assets/${assetId}?kpc=$nonce" }
            try {
                Write-Host "Downloading pinned vcpkg $toolTag ($arch), attempt $attempt/4 ..."
                if ($null -ne $curl -and $attempt -ne 2) {
                    & $curl.Source --fail --location --silent --show-error --proto '=https' --proto-redir '=https' --connect-timeout 20 --max-time 120 --header 'Cache-Control: no-cache' --header 'Accept: application/octet-stream' --user-agent 'KeePassXC-Card-Print-Build' --output $temp $url
                    if ($LASTEXITCODE -ne 0) { throw "curl download failed (exit $LASTEXITCODE)." }
                } else {
                    $previousTls = [Net.ServicePointManager]::SecurityProtocol
                    try {
                        [Net.ServicePointManager]::SecurityProtocol = $previousTls -bor [Net.SecurityProtocolType]::Tls12
                        Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $temp -TimeoutSec 120 -Headers @{'Cache-Control'='no-cache'; 'Accept'='application/octet-stream'} -UserAgent 'KeePassXC-Card-Print-Build' -ErrorAction Stop
                    } finally { [Net.ServicePointManager]::SecurityProtocol = $previousTls }
                }
                if (-not (Test-KpcPinnedVcpkg $temp)) { throw 'Downloaded vcpkg executable size or SHA-256 mismatch.' }
                # Promote only after verification; never execute the temporary file.
                Move-Item -LiteralPath $temp -Destination $toolCache -Force
                $downloaded = $true
                break
            } catch {
                # Do not print exception URLs (redirects can contain signed query strings).
                Write-Warning "Pinned vcpkg download attempt $attempt failed or failed verification."
                if ($attempt -lt 4) { Start-Sleep -Seconds $attempt }
            } finally {
                if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force }
            }
        }
        if (-not $downloaded) {
            Write-Host "Manual download (exact release): $toolUrl"
            Write-Host "Save the executable as: $toolCache"
            Write-Host "Expected SHA-256: $toolSha"
            throw 'Pinned vcpkg download failed. Cached native components and ports are retained; retry or use the verified manual download.'
        }
    } else { Write-Host '[CACHED] Verified vcpkg tool download.' -ForegroundColor Green }
    Copy-Item -LiteralPath $toolCache -Destination $toolExe -Force
}
if (-not (Test-KpcPinnedVcpkg $toolExe)) { throw 'Pinned vcpkg executable verification failed.' }
# Disable metrics without invoking the upstream bootstrap downloader.
& $toolExe version --disable-metrics
if ($LASTEXITCODE -ne 0) { throw 'Pinned vcpkg executable failed to start.' }
Write-Host '[PASS] Pinned vcpkg executable verified.' -ForegroundColor Green
$installed = Join-Path $work 'installed'
$tripletName = 'x64-windows-static-release'
$overlayTriplets = Join-Path $PSScriptRoot 'triplets'
Push-Location $ports
try {
    & (Join-Path $ports 'vcpkg.exe') install "libsrt:$tripletName" --classic --host-triplet=x64-windows "--overlay-triplets=$overlayTriplets" --x-install-root=$installed --disable-metrics --clean-buildtrees-after-build --clean-packages-after-build
    if ($LASTEXITCODE -ne 0) { throw 'Encrypted libsrt/OpenSSL build failed.' }
} finally { Pop-Location }
$cmake = Join-Path $VsInstall 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe'
if (-not (Test-Path -LiteralPath $cmake)) { $cmake = (Get-Command cmake.exe -ErrorAction Stop).Source }
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$instances = @(& $vswhere -all -products '*' -format json | Out-String | ConvertFrom-Json)
$instance = $instances | Where-Object { $_.installationPath -eq $VsInstall } | Select-Object -First 1
if ($null -eq $instance) { throw 'Unable to determine Visual Studio generator for SRT.' }
$generator = switch (([version]$instance.installationVersion).Major) { 17 { 'Visual Studio 17 2022' } 18 { 'Visual Studio 18 2026' } default { throw 'Unsupported Visual Studio generator.' } }
$source = Join-Path $SourceRoot 'platforms\windows\native\srt'
$compiled = Join-Path $work 'bridge'
$triplet = Join-Path $installed $tripletName
& $cmake -S $source -B $compiled -G $generator -A x64 "-DCMAKE_GENERATOR_INSTANCE=$VsInstall" "-DCMAKE_PREFIX_PATH=$triplet" "-DOPENSSL_ROOT_DIR=$triplet" '-DOPENSSL_USE_STATIC_LIBS=ON' '-DOPENSSL_MSVC_STATIC_RT=ON'
if ($LASTEXITCODE -ne 0) { throw 'SRT bridge configuration failed.' }
Invoke-KpcCmakeCompile $cmake $compiled @('KpcSrtBridge','KpcSrtBridgeSmoke')
$dll = Join-Path $compiled 'Release\KpcSrtBridge.dll'
if (-not (Test-Path -LiteralPath $dll -PathType Leaf)) { throw 'SRT bridge DLL missing.' }
Copy-Item -LiteralPath $dll -Destination (Join-Path $PublishDirectory 'KpcSrtBridge.dll') -Force
$notices = [System.Collections.Generic.List[string]]::new()
foreach ($name in @('libsrt','openssl')) {
    $notice = Join-Path $triplet "share\$name\copyright"
    if (-not (Test-Path -LiteralPath $notice -PathType Leaf)) { throw "Missing SRT dependency license: $name" }
    $license = [System.IO.File]::ReadAllText($notice)
    if ([string]::IsNullOrWhiteSpace($license)) { throw "Empty SRT dependency license: $name" }
    $notices.Add("## SRT dependency - $name`n`n$license")
}
[System.IO.File]::WriteAllText((Join-Path $BuildDirectory 'srt-notices.txt'), ($notices -join "`n`n"), [System.Text.UTF8Encoding]::new($false))
Write-Host '[PASS] Native encrypted SRT transport and consolidated notices prepared.' -ForegroundColor Green
