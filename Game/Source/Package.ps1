param([Parameter(Mandatory=$true)][string]$Destination)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
New-Item -ItemType Directory -Force $Destination | Out-Null
$files='AudioDrive.exe','nvdaControllerClient.dll','NVDA-LICENSE.txt','README.txt','Countries.tsv','Regions.tsv','demo.osm','junction-course.osm','RadioSources.txt','RadioDecoder'
foreach($file in $files) { Copy-Item (Join-Path $root $file) $Destination -Recurse -Force }
New-Item -ItemType Directory -Force (Join-Path $Destination 'Audio') | Out-Null
Copy-Item (Join-Path $root 'Audio/SOURCES.txt') (Join-Path $Destination 'Audio/SOURCES.txt') -Force
# Releases through 0.118 require a wave entry in the update archive. The new
# executable uses its authenticated audio resource and removes this marker.
[IO.File]::WriteAllBytes((Join-Path $Destination 'Audio/engine-idle.wav'),[byte[]](82,73,70,70,38,0,0,0,87,65,86,69,102,109,116,32,16,0,0,0,1,0,1,0,34,86,0,0,68,172,0,0,2,0,16,0,100,97,116,97,2,0,0,0,0,0))
# One transitional marker: older updaters require this entry in an archive.
Set-Content (Join-Path $Destination 'UpdateRepository.txt') 'Jitel20/audiodrive' -Encoding ascii
