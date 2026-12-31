# Official x64 Streamline release. Keep headers and non-redistributable tools outside Assets.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$version = 'v2.14.16'
$cache = Join-Path $root 'Logs\FrameGeneration'
$sdk = Join-Path $cache 'Streamline'
$archive = Join-Path $cache "streamline-sdk-$version.zip"
$plugins = Join-Path $root 'Assets\Plugins\x86_64'
$licenses = Join-Path $root 'Assets\StreamingAssets\Licenses\NVIDIA'
New-Item -ItemType Directory -Force -Path $cache, "$sdk\include", $plugins, $licenses | Out-Null
if (!(Test-Path -LiteralPath $archive)) {
    Invoke-WebRequest -UseBasicParsing -Uri "https://github.com/NVIDIA-RTX/Streamline/releases/download/$version/streamline-sdk-$version.zip" -OutFile $archive
}
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne '32041E51DB0CAB709A271B72A352281B690C2ABBD669A827809401A5DD23956B') {
    throw "Invalid Streamline SDK checksum. Check $archive against the pinned NVIDIA release."
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($archive)
try {
    function Install-StreamlineFile([string] $entry, [string] $destination) {
        $file = $zip.GetEntry($entry)
        if (!$file) { throw "Missing Streamline SDK entry $entry" }
        if (Test-Path -LiteralPath $destination) {
            $stream = $file.Open()
            try { $expected = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
            finally { $stream.Dispose() }
            if ((Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash -eq $expected) { return }
        }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($file, $destination, $true)
    }

    foreach ($header in $zip.Entries | Where-Object { $_.FullName -match '^include/[^/]+\.h$' }) {
        Install-StreamlineFile $header.FullName "$sdk\include\$($header.Name)"
    }
    foreach ($dll in 'sl.interposer.dll', 'sl.common.dll', 'sl.pcl.dll', 'sl.reflex.dll', 'sl.dlss_g.dll', 'nvngx_dlssg.dll') {
        Install-StreamlineFile "bin/x64/$dll" "$plugins\$dll"
    }
    Install-StreamlineFile 'license.txt' "$licenses\Streamline.txt"
    Install-StreamlineFile '3rd-party-licenses.md' "$licenses\Streamline-ThirdParty.txt"
    Install-StreamlineFile 'bin/x64/nvngx_dlss.license.txt' "$licenses\DLSS.txt"
    Install-StreamlineFile 'bin/x64/reflex.license.txt' "$licenses\Reflex.txt"
}
finally { $zip.Dispose() }
