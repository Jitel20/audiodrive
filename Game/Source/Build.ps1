$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$speech = Get-ChildItem (Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL\System.Speech') -Filter System.Speech.dll -Recurse | Select-Object -First 1 -ExpandProperty FullName
if (-not $speech) { throw 'System.Speech.dll is required.' }
$destination = Join-Path (Split-Path $PSScriptRoot -Parent) 'AudioDrive.exe'
$source = 'Maps.cs', 'Transit.cs', 'TransitRun.cs', 'TransitInformer.cs', 'TransitUi.cs', 'TrafficRules.cs', 'Traffic.cs', 'LaneSituations.cs', 'DriveLaneSituations.cs', 'DriveRoadGeometry.cs', 'RoadAccess.cs', 'DriveAccess.cs', 'RoadExtras.cs', 'RoadExtrasUi.cs', 'RoadToll.cs', 'Ferry.cs', 'RoadScene.cs', 'RoadFeatures.cs', 'Environment.cs', 'AmbientAudio.cs', 'Screens.cs', 'Driving.cs', 'Autopilot.cs', 'Audio.cs', 'AudioArchive.cs', 'Radio.cs', 'Navigation.cs', 'RouteBounds.cs', 'MapManager.cs', 'MapTransport.cs', 'AddressDialog.cs', 'AddressStore.cs', 'PreparedMap.cs', 'WorldCache.cs', 'RoadTagStore.cs', 'Roadside.cs', 'PlaceSearchIndex.cs', 'IndexBuilder.cs', 'SpatialCellStore.cs', 'TextSearchIndex.cs', 'Speech.cs', 'FastSapiSpeech.cs', 'Landmarks.cs', 'LandmarkCatalog.cs', 'Lessons.cs', 'JourneyAnnouncements.cs', 'Updates.cs', 'Program.cs', 'AccessKey.cs', 'DriverProfiles.cs', 'Skills.cs', 'SkillsUi.cs', 'DriverNeeds.cs', 'Radar.cs', 'Inventory.cs', 'FuelPrices.cs', 'InventoryUi.cs', 'CountryAccess.cs', 'Citizenship.cs', 'Government.cs', 'GovernmentPhone.cs', 'Border.cs', 'PermitPlaces.cs', 'GameCurrencies.cs', 'GameClock.cs', 'PointInteraction.cs', 'TaxiService.cs', 'FoodService.cs', 'GroceryBrand.cs', 'GroceryPhone.cs', 'FoodPhone.cs', 'Phone.cs', 'PhoneData.cs', 'BaseService.cs', 'RentalBase.cs', 'GameData.cs' | ForEach-Object { Join-Path $PSScriptRoot $_ }
$countryRules = Join-Path (Split-Path $PSScriptRoot -Parent) CountryAccess.tsv
$currencies = Join-Path (Split-Path $PSScriptRoot -Parent) Currencies.tsv
$sourceManifest = Join-Path $PSScriptRoot "LegacySourceFiles.txt"
Get-ChildItem $PSScriptRoot -File | Select-Object -ExpandProperty Name | Set-Content $sourceManifest -Encoding ascii
& $csc "/resource:$PSScriptRoot/../Countries.tsv,Countries.tsv" "/resource:$PSScriptRoot/../Regions.tsv,Regions.tsv" "/resource:$PSScriptRoot/GeofabrikMaps.tsv,GeofabrikMaps.tsv" "/resource:$PSScriptRoot/GeofabrikAreas.json.gz,GeofabrikAreas.json.gz" "/resource:$PSScriptRoot/../junction-course.osm,junction-course.osm" "/resource:$PSScriptRoot/../Audio.dat,Audio.dat" "/resource:$PSScriptRoot/../Espeak.zip,Espeak.zip" "/resource:$sourceManifest,LegacySourceFiles.txt" "/resource:$PSScriptRoot/../RadioStations.tsv,RadioStations.tsv" "/resource:$PSScriptRoot/ChangeLog.txt,ChangeLog.txt" "/resource:$PSScriptRoot/CitizenshipQuestions.tsv,CitizenshipQuestions.tsv" "/resource:$PSScriptRoot/TaxiDescriptions.tsv,TaxiDescriptions.tsv" "/resource:$currencies,Currencies.tsv" "/resource:$PSScriptRoot/GroceryBrands.tsv,GroceryBrands.tsv" "/resource:$PSScriptRoot/../FuelPrices.tsv,FuelPrices.tsv" "/resource:$PSScriptRoot/../Economy.tsv,Economy.tsv" /reference:System.Numerics.dll "/resource:$countryRules,CountryAccess.tsv" /nologo /target:winexe /platform:x64 /optimize+ "/out:$destination" /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /reference:System.Windows.Forms.dll /reference:Accessibility.dll "/reference:$speech" $source
if ($LASTEXITCODE -ne 0) { throw "Compiler exited with code $LASTEXITCODE." }








