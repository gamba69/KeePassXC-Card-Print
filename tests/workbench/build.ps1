$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$buildLock = $null
$nativeBuildDir = $null
$totalWatch = [Diagnostics.Stopwatch]::StartNew()
$script:kpcTimings = New-Object 'System.Collections.Generic.List[object]'
try {
    $root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    $tools = Join-Path $root 'tools'
    . (Join-Path $tools 'native-cache.ps1')
    $buildLock = Enter-KpcBuildLock $root
    Assert-KpcBuildScripts $PSScriptRoot
    Assert-KpcBuildScripts (Join-Path $root 'tests\common')
    & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $tools 'verify_repository_privacy.ps1') -Root $root
    if ($LASTEXITCODE -ne 0) { throw 'Repository privacy validation failed.' }
    $sourceRoot = Join-Path $root 'source\keepassxccardprint'
    . (Join-Path $root 'tests\common\build-test.ps1')
    $project = Join-Path $PSScriptRoot 'KeePassXCCardPrint.Workbench.csproj'
    $artifacts = Join-Path $PSScriptRoot 'obj\artifacts'
    $publish = Join-Path $PSScriptRoot 'obj\publish'
    $exe = Join-Path $publish 'KeePassXCCardPrint.Workbench.exe'
    Write-Host "Workbench output: $publish" -ForegroundColor Cyan
    New-KpcDirectory $publish
    if (Test-Path -LiteralPath $exe -PathType Leaf) { Remove-Item -LiteralPath $exe -Force }
    # Reuse the production build's pinned recipes and verified native cache,
    # without rebuilding or modifying the normal publish/dist directories.
    $cacheRoot = Join-Path $root '.build-cache'
    $nativeBuildDir = Join-Path (Join-Path $cacheRoot 'w') ([Guid]::NewGuid().ToString('N').Substring(0,12))
    New-KpcDirectory $nativeBuildDir
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (-not (Test-Path -LiteralPath $vswhere)) { throw 'Visual Studio Build Tools are required.' }
    $vsInstall = (& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | Select-Object -First 1)
    if (-not $vsInstall) { throw 'MSVC C++ compiler was not found.' }
    $vcvars = Join-Path $vsInstall 'VC\Auxiliary\Build\vcvars64.bat'
    if (-not (Test-Path -LiteralPath $vcvars)) { throw 'MSVC vcvars64.bat is unavailable.' }
    $toolchainKey = Get-KpcToolchainKey $vsInstall $vcvars $vswhere $nativeBuildDir
    $componentArgs = @{Root=$root; Cache=$cacheRoot; Work=$nativeBuildDir; ToolchainKey=$toolchainKey; Destination=$nativeBuildDir}
    $nativePrefix = 'source/keepassxccardprint/platforms/windows/native/'
    Invoke-KpcNativeComponent @componentArgs -Name 'video' -Inputs @($nativePrefix + 'KpcVideoBridge.cpp') -Outputs @('KpcVideoBridge.dll') -Build {
        param($work,$payload)
        Invoke-KpcMsvcBridge $vcvars (Join-Path $sourceRoot 'platforms\windows\native\KpcVideoBridge.cpp') (Join-Path $payload 'KpcVideoBridge.dll') $work 'ole32.lib mfplat.lib mf.lib mfuuid.lib uuid.lib d3d11.lib dxgi.lib'
    }
    Invoke-KpcNativeComponent @componentArgs -Name 'libde265' -Inputs @('tools/build-libde265.ps1') -Outputs @('libde265.dll','libde265-notices.txt') -Build {
        param($work,$payload)
        & (Join-Path $tools 'build-libde265.ps1') -BuildDirectory $work -PublishDirectory $payload -VsInstall $vsInstall
        Copy-Item -LiteralPath (Join-Path $work 'libde265-notices.txt') -Destination $payload
    }
    Invoke-KpcNativeComponent @componentArgs -Name 'vendor-video' -Inputs @('tools/build-vendor-video.ps1', ($nativePrefix + 'KpcVendorVideo.cpp')) -Outputs @('KpcVendorVideo.dll','libvpl.dll','vendor-video-notices.txt') -Build {
        param($work,$payload)
        & (Join-Path $tools 'build-vendor-video.ps1') -BuildDirectory $work -PublishDirectory $payload -VsInstall $vsInstall -VcVars $vcvars -SourceRoot $sourceRoot
        Copy-Item -LiteralPath (Join-Path $work 'vendor-video-notices.txt') -Destination $payload
    }
    $srtInputs = @('tools/build-srt.ps1') + @(Get-ChildItem -LiteralPath (Join-Path $sourceRoot 'platforms\windows\native\srt') -File -Recurse | ForEach-Object {
        $_.FullName.Substring($root.Length + 1).Replace('\','/')
    })
    Invoke-KpcNativeComponent @componentArgs -Name 'srt-openssl' -Inputs $srtInputs -Outputs @('KpcSrtBridge.dll','KpcSrtBridgeSmoke.exe','srt-notices.txt') -Build {
        param($work,$payload)
        & (Join-Path $tools 'build-srt.ps1') -BuildDirectory $work -PublishDirectory $payload -VsInstall $vsInstall -SourceRoot $sourceRoot -VcpkgCacheDirectory (Join-Path $cacheRoot 'vcpkg')
        Copy-Item -LiteralPath (Join-Path $work 'srt-notices.txt') -Destination $payload
        Copy-Item -LiteralPath (Join-Path $work 'srt\bridge\Release\KpcSrtBridgeSmoke.exe') -Destination $payload
    }
    Publish-KpcTestHost -Project $project -Publish $publish -Artifacts $artifacts
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Workbench executable missing.' }
    foreach ($name in @('KpcVideoBridge.dll','libde265.dll','KpcVendorVideo.dll','libvpl.dll','KpcSrtBridge.dll','libde265-notices.txt','vendor-video-notices.txt','srt-notices.txt')) {
        Copy-Item -LiteralPath (Join-Path $nativeBuildDir $name) -Destination (Join-Path $publish $name) -Force
    }
    Write-Host "[PASS] Workbench: $exe" -ForegroundColor Green
    Write-Host "Results: $(Join-Path $publish 'results') (created on first run)"
    Write-Host 'Start run.bat in tests/workbench. Normal publish/dist were not changed.'
    try { Start-Process explorer.exe -ArgumentList ('"' + $publish + '"') }
    catch { Write-Warning 'Could not open Explorer; use the output path shown above.' }
    exit 0
} catch {
    Write-Host "[FAIL] $($_.Exception.Message)" -ForegroundColor Red
    exit 1
} finally {
    if ($null -ne $buildLock) {
        try {
            if ($null -ne $nativeBuildDir -and (Test-Path -LiteralPath $nativeBuildDir)) {
                try { [void](Remove-KpcGeneratedDirectory $nativeBuildDir) }
                catch { Write-Warning "Temporary work retained: $nativeBuildDir" }
            }
            Show-KpcTimings $totalWatch
        } finally { $buildLock.ReleaseMutex(); $buildLock.Dispose() }
    }
}
