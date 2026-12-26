param([Parameter(Mandatory=$true)][string]$Destination,[string]$ArchiveDirectory)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
New-Item -ItemType Directory -Force $Destination | Out-Null
foreach($file in 'AudioDrive.exe','README.txt') { Copy-Item (Join-Path $root $file) $Destination -Force }
$support=Join-Path $Destination 'Support'
New-Item -ItemType Directory -Force $support | Out-Null
Copy-Item (Join-Path $root 'Support/Leg.txt') $support -Force
Copy-Item (Join-Path $root 'nvdaControllerClient.dll') $support -Force
Get-ChildItem (Join-Path $root 'RadioDecoder') -File | Where-Object {
    $_.Name -eq 'ffmpeg.exe' -or $_.Name -match '^(avcodec|avdevice|avfilter|avformat|avutil|swresample|swscale)-[0-9]+\.dll$'
} | Copy-Item -Destination $support -Force

if ($ArchiveDirectory) {
    $packagePath=(Resolve-Path -LiteralPath $Destination).Path
    if ((Split-Path $packagePath -Leaf) -ne 'AudioDrive') {
        throw 'The archive must contain a top-level AudioDrive directory.'
    }
    $versionText=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Updates.cs') -Raw
    if ($versionText -notmatch 'VersionText="([0-9]+(?:\.[0-9]+){1,3})"') {
        throw 'Unable to determine the release version.'
    }
    $version=$Matches[1]
    New-Item -ItemType Directory -Force -Path $ArchiveDirectory | Out-Null
    $archivePath=(Resolve-Path -LiteralPath $ArchiveDirectory).Path
    if ($archivePath.Equals($packagePath,[StringComparison]::OrdinalIgnoreCase) -or
        $archivePath.StartsWith($packagePath+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {
        throw 'The archive directory must be outside the packaged application.'
    }
    $stable=Join-Path $archivePath 'AudioDrive-Windows-x64.zip'
    $legacy=Join-Path $archivePath "AudioDrive-$version-Windows-x64.zip"
    Compress-Archive -LiteralPath $packagePath -DestinationPath $stable -Force
    # The old updater requires a versioned asset. Publish both names with identical bytes.
    Copy-Item -LiteralPath $stable -Destination $legacy -Force
    Get-Item -LiteralPath $stable,$legacy
}