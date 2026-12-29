$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
. "$root/Game/Source/DotNet.ps1"
Push-Location $root
try {
    & $sdk build Tests/AudioDrive.Tests.csproj -c Release
    if ($LASTEXITCODE) { throw 'Test build failed.' }
    $testRoot = Join-Path $root ('.test-output/ad-' + [Guid]::NewGuid().ToString('N').Substring(0,10))
    New-Item -ItemType Directory -Path $testRoot | Out-Null
    Copy-Item "$PSScriptRoot/bin/Release/net11.0-windows/win-x64/*" $testRoot -Recurse
    Set-Location -LiteralPath $testRoot
    & $sdk ./AudioDrive.Tests.dll "$root/Game/junction-course.osm"
    if ($LASTEXITCODE) { throw 'Smoke tests failed.' }
} finally {
    Pop-Location
}
