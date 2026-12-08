# Shared foreground native recipes; both use the Windows SDK only.
function Get-KpcNativeSpecs([string]$Root) {
    $prefix = 'source/keepassxccardprint/platforms/windows/native/'
    [pscustomobject]@{Name='video'; Inputs=@($prefix+'KpcVideoBridge.cpp'); Outputs=@('KpcVideoBridge.dll')}
    [pscustomobject]@{Name='xps'; Inputs=@($prefix+'KpcXpsBridge.cpp'); Outputs=@('KpcXpsBridge.dll')}
}

function Test-KpcNativeSpec($Spec, $Config) {
    $key = Get-KpcNativeKey $Spec.Name $Config.Root $Config.ToolchainKey (@('tools/native-cache.ps1','tools/native-components.ps1') + $Spec.Inputs)
    $entry = Join-Path (Join-Path (Join-Path $Config.Cache 'native') $Spec.Name) $key
    return (Test-KpcNativeCache $entry $Spec.Outputs)
}

function Invoke-KpcNativeSpec($Spec, $Config) {
    $sourceRoot = Join-Path $Config.Root 'source\keepassxccardprint'
    $tools = Join-Path $Config.Root 'tools'
    $argsForCache = @{Root=$Config.Root; Cache=$Config.Cache; Work=$Config.Work; ToolchainKey=$Config.ToolchainKey; Destination=$Config.Work}
    $recipe = switch ($Spec.Name) {
        'xps' {{
            param($work,$payload)
            Invoke-KpcMsvcBridge $Config.VcVars (Join-Path $sourceRoot 'platforms\windows\native\KpcXpsBridge.cpp') (Join-Path $payload 'KpcXpsBridge.dll') $work 'ole32.lib prntvpt.lib uuid.lib'
        }}
        'video' {{
            param($work,$payload)
            Invoke-KpcMsvcBridge $Config.VcVars (Join-Path $sourceRoot 'platforms\windows\native\KpcVideoBridge.cpp') (Join-Path $payload 'KpcVideoBridge.dll') $work 'ole32.lib mfplat.lib mf.lib mfuuid.lib uuid.lib d3d11.lib dxgi.lib'
        }}
        default { throw "Unknown native component: $($Spec.Name)" }
    }
    Invoke-KpcNativeComponent @argsForCache -Name $Spec.Name -Inputs $Spec.Inputs -Outputs $Spec.Outputs -Build $recipe
}
