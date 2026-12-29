$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/DotNet.ps1"
Push-Location $PSScriptRoot
try {
    & $sdk publish AudioDrive.csproj -c Release -r win-x64 --self-contained true -o ../../dist/publish
    if ($LASTEXITCODE) { throw 'Portable build failed.' }
} finally {
    Pop-Location
}
