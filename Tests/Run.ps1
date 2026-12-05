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
