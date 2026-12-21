param([string]$Archive)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$destination=Join-Path $root 'RadioDecoder'
$sha='3FB0F39D042AA5AD724EC7B32286DC25154C1B7843FA973CC46458648CDC022F'
if(-not $Archive) {
    $Archive=Join-Path ([IO.Path]::GetTempPath()) 'AudioDrive-ffmpeg-8.1.zip'
    $release=Invoke-RestMethod 'https://api.github.com/repos/FFmpeg-Builds/FFmpeg-Builds/releases/tags/autobuild-2026-12-20-12-53'
    $asset=$release.assets | Where-Object name -Match '^ffmpeg-n8\.1-.*-win64-lgpl-shared-8\.1\.zip$' | Select-Object -First 1
    if(-not $asset) { throw 'The verified FFmpeg build was not found.' }
    Invoke-WebRequest $asset.browser_download_url -OutFile $Archive
}
if((Get-FileHash $Archive -Algorithm SHA256).Hash -ne $sha){throw 'FFmpeg archive hash mismatch.'}
New-Item -ItemType Directory -Force $destination | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip=[IO.Compression.ZipFile]::OpenRead((Resolve-Path $Archive))
try {
    foreach($entry in $zip.Entries) {
        if($entry.FullName -match '/bin/[^/]+\.dll$|/bin/ffmpeg\.exe$|/LICENSE\.txt$') {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,(Join-Path $destination $entry.Name),$true)
        }
    }
} finally { $zip.Dispose() }
