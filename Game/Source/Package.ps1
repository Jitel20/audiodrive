param([Parameter(Mandatory=$true)][string]$Destination)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
New-Item -ItemType Directory -Force $Destination | Out-Null
$files='AudioDrive.exe','nvdaControllerClient.dll','NVDA-LICENSE.txt','README.txt'
foreach($file in $files) { Copy-Item (Join-Path $root $file) $Destination -Force }
$decoder=Join-Path $Destination 'RadioDecoder'
New-Item -ItemType Directory -Force $decoder | Out-Null
Get-ChildItem (Join-Path $root 'RadioDecoder') -File | Where-Object {
    $_.Name -in 'ffmpeg.exe','LICENSE.txt' -or $_.Name -match '^(avcodec|avdevice|avfilter|avformat|avutil|swresample|swscale)-[0-9]+\.dll$'
} | Copy-Item -Destination $decoder -Force
New-Item -ItemType Directory -Force (Join-Path $Destination 'Audio') | Out-Null
# Preserve only required sound attribution in the public package.
$credits = @'
Sound attribution (recordings edited for the game):
belt-fastened / belt-released: dobroide, 20150712_car.seat.belt.click.01.wav, CC BY 4.0, https://freesound.org/people/dobroide/sounds/315736/ (excerpts, fades and low-frequency noise reduction).
alarm-clock: Geckoerer, Alarmclock-bleeps.ogg (2020), CC BY-SA 4.0, https://commons.wikimedia.org/wiki/File:Alarmclock-bleeps.ogg (excerpt, level and fades adjusted; derivative under the same license).
rough-road: FreqMan, crossing tracks.wav, CC BY 4.0, https://freesound.org/people/FreqMan/sounds/20530/ (cropped and filtered).
rank-up: rhodesmas, Success 01, CC BY 3.0, https://freesound.org/people/rhodesmas/sounds/320653/ (cropped and processed).
metal-road: JFBSAUVE, Under the bridge.wav, CC BY 4.0, https://freesound.org/people/JFBSAUVE/sounds/19935/ (cropped and processed).
radio-static: IcedPhoenix49, Fm Radio Static White Noise, CC BY 4.0, https://freesound.org/people/IcedPhoenix49/sounds/732435/ (excerpt, resampled, adjusted level).
Licences: https://creativecommons.org/licenses/by/4.0/ ; https://creativecommons.org/licenses/by/3.0/ ; https://creativecommons.org/licenses/by-sa/4.0/
'@
Set-Content (Join-Path $Destination 'Audio/SOURCES.txt') $credits -Encoding utf8
# Releases through 0.118 require a wave entry in the update archive. The new
# executable uses its authenticated audio resource and removes this marker.
[IO.File]::WriteAllBytes((Join-Path $Destination 'Audio/engine-idle.wav'),[byte[]](82,73,70,70,38,0,0,0,87,65,86,69,102,109,116,32,16,0,0,0,1,0,1,0,34,86,0,0,68,172,0,0,2,0,16,0,100,97,116,97,2,0,0,0,0,0))
# Transitional empty entries for updaters through version 0.127.
foreach($name in 'Countries.tsv','Regions.tsv','demo.osm','junction-course.osm') {
    [IO.File]::WriteAllBytes((Join-Path $Destination $name),[byte[]]@())
}
# Old updaters also expected this entry.
Set-Content (Join-Path $Destination 'UpdateRepository.txt') 'Jitel20/audiodrive' -Encoding ascii
