param([Parameter(Mandatory=$true)][string]$Destination)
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
