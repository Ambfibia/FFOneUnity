$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$sdk = Join-Path $root 'Logs/FrameGeneration/FidelityFX-SDK'
$plugins = Join-Path $root 'Assets/Plugins/x86_64'
$licenses = Join-Path $root 'Assets/StreamingAssets/Licenses/AMD'
# Official AMD FSR SDK v2.4.0. Only the DX12 Frame Generation API and runtime are needed.
$source = 'https://raw.githubusercontent.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/7539ae8b6568ad29ed78a753404351daf3b5cca7'
$files = @{
    '3rdpartynotice.md' = '3B69B1A1011622557A81B55A9A211DD797D01B8160924A5EC51B4C3432D33A4F'
    'docs/license.md' = '410F9C138E766E846ACF2DC93DB768198DEF0293A017D7E3296815B451688DBE'
    'Kits/FidelityFX/docs/license.md' = '32357259B965D6A8001E9E508BA60EDA6034027C5923A7D226FFBAFF813C2BFB'
    'Kits/FidelityFX/signedbin/amd_fidelityfx_framegeneration_dx12.dll' = 'E6843252F58B0341A0D80F6A20BC0D840643EE95BC48C22CAC08745344577BB6'
    'Kits/FidelityFX/signedbin/amd_fidelityfx_loader_dx12.dll' = 'E2191D3C0828BE45EB8AFFD4E3EC0378F2293ADC345B772A7170EDCF3B021ECB'
    'Kits/FidelityFX/api/include/ffx_api.h' = '4D9DCF243EF5EFBF03340A02F16B51A22053243A22E8A9A0B3CE91C26982B4BF'
    'Kits/FidelityFX/api/include/ffx_api_loader.h' = '18D1901DBBC881E8131B91C65AD44BB3B4A1DE6C31435D5B75236F16727BA80E'
    'Kits/FidelityFX/api/include/ffx_api_types.h' = '53F07C113A9BA493F297656E4481B6539AED0AFC9F3CC8DA682AA477D270C46C'
    'Kits/FidelityFX/api/include/dx12/ffx_api_dx12.h' = 'C9AFBC3C4C673723E9E5369A666F0FF54560543B5A93537F8FF453BF1C3BF530'
    'Kits/FidelityFX/framegeneration/include/ffx_framegeneration.h' = 'BC78A18AA95F5157B4699B0602700592B624788C5BC55D1762CB46A1B6557CA1'
    'Kits/FidelityFX/framegeneration/include/ffx_framegeneration_api_types.h' = '396596AF3DF63310674E8036ABD2AD0FCD061E61334E7A2C76653A2BE3C686B4'
    'Kits/FidelityFX/framegeneration/include/dx12/ffx_api_framegeneration_dx12.h' = '8DDB1CB78F83CAF3598509DF4968E84C851504CD6C00D9923261A5FC2C7EF0ED'
}

foreach ($file in $files.GetEnumerator()) {
    $path = Join-Path $sdk $file.Key
    if ((Test-Path -LiteralPath $path) -and (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -eq $file.Value) { continue }
    New-Item -ItemType Directory -Force -Path (Split-Path $path) | Out-Null
    Invoke-WebRequest -UseBasicParsing -Uri "$source/$($file.Key)" -OutFile "$path.partial"
    if ((Get-FileHash -LiteralPath "$path.partial" -Algorithm SHA256).Hash -ne $file.Value) {
        throw "Unexpected SHA256 for $($file.Key)"
    }
    Move-Item -LiteralPath "$path.partial" -Destination $path -Force
}

New-Item -ItemType Directory -Force -Path $plugins,$licenses | Out-Null
foreach ($file in $files.Keys) {
    if ($file.EndsWith('.dll')) {
        $target = Join-Path $plugins (Split-Path $file -Leaf)
        if (!(Test-Path -LiteralPath $target) -or (Get-FileHash -LiteralPath $target).Hash -ne $files[$file]) {
            Copy-Item -LiteralPath (Join-Path $sdk $file) -Destination $target
        }
    }
}
Copy-Item -LiteralPath "$sdk/3rdpartynotice.md" -Destination "$licenses/3rdpartynotice.txt"
Copy-Item -LiteralPath "$sdk/docs/license.md" -Destination "$licenses/License.txt"
Copy-Item -LiteralPath "$sdk/Kits/FidelityFX/docs/license.md" -Destination "$licenses/FidelityFX-License.txt"
