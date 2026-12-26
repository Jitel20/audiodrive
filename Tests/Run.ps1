$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$testRoot = Join-Path $root ('.test-output/ad-' + [Guid]::NewGuid().ToString('N').Substring(0,10))
New-Item -ItemType Directory -Force -Path $testRoot | Out-Null
$csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$exe = Join-Path $testRoot 'UpdaterSmoke.exe'
$source = Join-Path $root 'Game/Source/Updates.cs'
$test = Join-Path $PSScriptRoot 'UpdaterSmoke.cs'
& $csc /nologo /target:exe "/out:$exe" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll $source $test
if ($LASTEXITCODE) { throw 'Updater test compilation failed.' }
& $exe $testRoot
if ($LASTEXITCODE) { throw 'Updater test failed.' }

$speech = Get-ChildItem (Join-Path $env:WINDIR 'Microsoft.NET/assembly/GAC_MSIL/System.Speech') -Filter System.Speech.dll -Recurse | Select-Object -First 1 -ExpandProperty FullName
$gameSources = Get-ChildItem (Join-Path $root 'Game/Source') -Filter '*.cs' | Select-Object -ExpandProperty FullName
$laneTest = Join-Path $PSScriptRoot 'AutopilotLaneSmoke.cs'
$trainingTest = Join-Path $PSScriptRoot 'TrainingMapSmoke.cs'
$warningTest = Join-Path $PSScriptRoot 'RoadWarningAudioSmoke.cs'
$laneExe = Join-Path $testRoot 'AutopilotLaneSmoke.exe'
$currencyData = Join-Path $root 'Game/Currencies.tsv'
& $csc "/resource:$root/Game/Source/GeofabrikMaps.tsv,GeofabrikMaps.tsv" "/resource:$root/Game/Source/GeofabrikAreas.json.gz,GeofabrikAreas.json.gz" "/resource:$root/Game/Audio.dat,Audio.dat" "/resource:$root/Game/RadioStations.tsv,RadioStations.tsv" "/resource:$root/Game/Source/ChangeLog.txt,ChangeLog.txt" "/resource:$root/Game/Source/CitizenshipQuestions.tsv,CitizenshipQuestions.tsv" "/resource:$root/Game/Source/TaxiDescriptions.tsv,TaxiDescriptions.tsv" "/resource:$currencyData,Currencies.tsv" "/resource:$root/Game/Economy.tsv,Economy.tsv" "/resource:$root/Game/Source/GroceryBrands.tsv,GroceryBrands.tsv" /reference:System.Numerics.dll /nologo /platform:x64 /optimize+ /main:AutopilotLaneSmoke "/out:$laneExe" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /reference:Accessibility.dll "/reference:$speech" $gameSources $laneTest $trainingTest $warningTest
if ($LASTEXITCODE) { throw 'Autopilot test compilation failed.' }
& $laneExe (Join-Path $root 'Game/junction-course.osm')
if ($LASTEXITCODE) { throw 'Autopilot test failed.' }
