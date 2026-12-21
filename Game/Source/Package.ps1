param([Parameter(Mandatory=$true)][string]$Destination)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
New-Item -ItemType Directory -Force $Destination | Out-Null
$files='AudioDrive.exe','nvdaControllerClient.dll','NVDA-LICENSE.txt','README.txt','Countries.tsv','Regions.tsv','demo.osm','junction-course.osm','RadioSources.txt','Audio','RadioDecoder'
foreach($file in $files) { Copy-Item (Join-Path $root $file) $Destination -Recurse -Force }
# One transitional marker: older updaters require this entry in an archive.
Set-Content (Join-Path $Destination 'UpdateRepository.txt') 'Jitel20/audiodrive' -Encoding ascii
