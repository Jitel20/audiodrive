param([Parameter(Mandatory=$true)][string]$Destination,[string]$ArchiveDirectory)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
New-Item -ItemType Directory -Force $Destination | Out-Null
Copy-Item (Join-Path $root '../dist/publish/AudioDrive.exe') $Destination -Force
# README.txt is needed by updaters shipped before the bilingual documentation.
Copy-Item (Join-Path $root 'Readme-Ru.txt') (Join-Path $Destination 'README.txt') -Force
Copy-Item (Join-Path $root 'Readme-Ru.txt') $Destination -Force
Copy-Item (Join-Path $root 'Readme-eng.txt') $Destination -Force
Copy-Item (Join-Path $root 'Readme-pl.txt') $Destination -Force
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
    New-Item -ItemType Directory -Force -Path $ArchiveDirectory | Out-Null
    $archivePath=(Resolve-Path -LiteralPath $ArchiveDirectory).Path
    if ($archivePath.Equals($packagePath,[StringComparison]::OrdinalIgnoreCase) -or
        $archivePath.StartsWith($packagePath+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {
        throw 'The archive directory must be outside the packaged application.'
    }
    $stable=Join-Path $archivePath 'AudioDrive-Windows-x64.zip'
    Compress-Archive -LiteralPath $packagePath -DestinationPath $stable -Force
    Get-Item -LiteralPath $stable
}
