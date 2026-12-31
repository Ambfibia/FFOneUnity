# Windows x64, Visual Studio C++ tools, Windows SDK and the project's Unity Editor.
param([string] $EditorData)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$output = Join-Path $root 'Logs/FrameGeneration'
& "$PSScriptRoot/FetchAmd.ps1"
& "$PSScriptRoot/FetchNvidia.ps1"
if (!$EditorData) {
    $version = ((Get-Content "$root\ProjectSettings\ProjectVersion.txt" -First 1) -split ' ')[1]
    $EditorData = "$env:ProgramFiles\Unity\Hub\Editor\$version\Editor\Data"
}
$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
$vc = Join-Path $vs ('VC\Tools\MSVC\' + (Get-Content "$vs\VC\Auxiliary\Build\Microsoft.VCToolsVersion.default.txt" -Raw).Trim())
$kits = "${env:ProgramFiles(x86)}\Windows Kits\10"
$sdk = (Get-ChildItem "$kits\Include" -Directory | Where-Object { Test-Path "$kits\bin\$($_.Name)\x64\rc.exe" } |
    Sort-Object { [Version]$_.Name } -Descending | Select-Object -First 1).Name
$includes = @("$output/Streamline/include", "$output/FidelityFX-SDK/Kits/FidelityFX", "$EditorData\PluginAPI", "$vc\include", "$kits\Include\$sdk\um", "$kits\Include\$sdk\ucrt", "$kits\Include\$sdk\shared", "$kits\Include\$sdk\winrt")
$libs = @("$vc\lib\x64", "$kits\Lib\$sdk\um\x64", "$kits\Lib\$sdk\ucrt\x64")
$includeArgs = $includes | ForEach-Object { "/I$_" }
$libArgs = $libs | ForEach-Object { "/LIBPATH:$_" }
Push-Location $output
try {
    $name = 'GfxPluginFFOneFrameGeneration.dll'
    & "$vc/bin/Hostx64/x64/cl.exe" /nologo /std:c++20 /O2 /MT /EHsc /LD /Brepro @includeArgs `
        "$PSScriptRoot/Presenter.cpp" "$PSScriptRoot/Amd.cpp" "$PSScriptRoot/Nvidia.cpp" `
        /link /Brepro /INCREMENTAL:NO @libArgs d3d12.lib dxgi.lib wintrust.lib crypt32.lib user32.lib /OUT:$name
    if ($LASTEXITCODE) { throw 'Failed to build the frame generation plug-in.' }
    $target = "$root/Assets/Plugins/x86_64/$name"
    if (!(Test-Path -LiteralPath $target) -or (Get-FileHash $target).Hash -ne (Get-FileHash $name).Hash) {
        Copy-Item -LiteralPath $name -Destination $target
    }
    Get-FileHash $name
}
finally { Pop-Location }
