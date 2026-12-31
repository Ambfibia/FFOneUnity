# Windows x64, Visual Studio C++ tools, Windows SDK and the project's Unity Editor.
param([string] $EditorData, [switch] $Check)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$output = Join-Path $root 'Logs\NvidiaLatency'
$revision = '51e5aae4bc40c3ccd3fb7d4dfd94256e7bfc496e'
$archive = Join-Path $root "Logs\nvapi-$revision.zip"
$nvapi = Join-Path $output "nvapi-$revision"
New-Item -ItemType Directory -Force -Path $output | Out-Null
if (!(Test-Path -LiteralPath $archive)) {
    Invoke-WebRequest "https://codeload.github.com/NVIDIA/nvapi/zip/$revision" -OutFile $archive
}
if ((Get-FileHash $archive).Hash -ne '7F3B786C35734DF2572EF92F1346A5459C180446B32850026E0208A5EEFA6CD5') {
    throw 'Unexpected NVAPI SDK archive. Check the pinned NVIDIA release.'
}
Expand-Archive -LiteralPath $archive -DestinationPath $output -Force
if (!$EditorData) {
    $version = ((Get-Content "$root\ProjectSettings\ProjectVersion.txt" -First 1) -split ' ')[1]
    $EditorData = "$env:ProgramFiles\Unity\Hub\Editor\$version\Editor\Data"
}
$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
$vc = Join-Path $vs ('VC\Tools\MSVC\' + (Get-Content "$vs\VC\Auxiliary\Build\Microsoft.VCToolsVersion.default.txt" -Raw).Trim())
$kits = "${env:ProgramFiles(x86)}\Windows Kits\10"
$sdk = (Get-ChildItem "$kits\Include" -Directory | Where-Object { Test-Path "$kits\bin\$($_.Name)\x64\rc.exe" } |
    Sort-Object { [Version]$_.Name } -Descending | Select-Object -First 1).Name
$includes = @($nvapi, "$EditorData\PluginAPI", "$vc\include", "$kits\Include\$sdk\um", "$kits\Include\$sdk\ucrt", "$kits\Include\$sdk\shared")
$libs = @("$vc\lib\x64", "$kits\Lib\$sdk\um\x64", "$kits\Lib\$sdk\ucrt\x64")
$includeArgs = $includes | ForEach-Object { "/I$_" }
$libArgs = $libs | ForEach-Object { "/LIBPATH:$_" }
Push-Location $output
try {
    & "$kits\bin\$sdk\x64\rc.exe" /nologo /i $nvapi /fo Notice.res "$PSScriptRoot\Notice.rc"
    if ($LASTEXITCODE) { throw 'Failed to embed the NVAPI license.' }
    & "$vc\bin\Hostx64\x64\cl.exe" /nologo /std:c++17 /O2 /MT /EHsc /LD /Brepro @includeArgs `
        "$PSScriptRoot\FFOneNvidiaLatency.cpp" /link /Brepro /INCREMENTAL:NO @libArgs `
        "$nvapi\amd64\nvapi64.lib" Notice.res user32.lib advapi32.lib /OUT:FFOneNvidiaLatency.dll
    if ($LASTEXITCODE) { throw 'Failed to build FFOneNvidiaLatency.' }
    if ($Check) {
        & "$vc\bin\Hostx64\x64\cl.exe" /nologo /std:c++17 /O2 /MT /EHsc @includeArgs "/I$kits\Include\$sdk\winrt" `
            "$PSScriptRoot\Check.cpp" /link @libArgs "$nvapi\amd64\nvapi64.lib" d3d11.lib d3d12.lib dxgi.lib user32.lib advapi32.lib /OUT:Check.exe
        if ($LASTEXITCODE) { throw 'Failed to build the NVAPI test.' }
        & .\Check.exe
        if ($LASTEXITCODE) { throw 'NVAPI test failed. The primary GPU must support NVIDIA low latency.' }
    }
    $target = "$root\Assets\Plugins\x86_64\FFOneNvidiaLatency.dll"
    if (!(Test-Path -LiteralPath $target) -or (Get-FileHash $target).Hash -ne (Get-FileHash FFOneNvidiaLatency.dll).Hash) {
        Copy-Item -LiteralPath FFOneNvidiaLatency.dll -Destination $target
    }
    Get-FileHash FFOneNvidiaLatency.dll
}
finally { Pop-Location }
