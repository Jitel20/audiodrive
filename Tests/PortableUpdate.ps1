# Run from a source checkout after packaging. Only the temporary probe is restarted.
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    $ErrorActionPreference='Stop'
    $testPath=Join-Path $pwd ('.test-output/update test '+[Guid]::NewGuid().ToString('N').Substring(0,8))
    $stage=Join-Path $testPath '.updates/123456abcdef'
    $payload=Join-Path $stage 'payload'
    New-Item -ItemType Directory -Path $payload -Force | Out-Null
    Copy-Item -LiteralPath dist/AudioDrive/Support -Destination $payload -Recurse
    Copy-Item -LiteralPath dist/AudioDrive/README.txt -Destination $payload
    Copy-Item -LiteralPath dist/AudioDrive/AudioDrive.exe -Destination (Join-Path $stage 'Updater.exe')
    Set-Content -LiteralPath (Join-Path $testPath 'Drivers.sqlite') -Value 'saved'
    Set-Content -LiteralPath (Join-Path $testPath 'AudioDrive.exe') -Value 'old'
    Set-Content -LiteralPath (Join-Path $testPath 'README.txt') -Value 'old'
    $source=Join-Path $testPath 'probe.cs'
    Set-Content -LiteralPath $source -Encoding ascii -Value 'using System; using System.IO; class Probe { public static void Main() { File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"result.txt"), Environment.CurrentDirectory); } }'
    & "$env:SystemRoot/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /target:winexe "/out:$payload/AudioDrive.exe" $source
    if($LASTEXITCODE){throw 'probe compilation failed'}
    $worker=Start-Process -FilePath "$stage/Updater.exe" -WorkingDirectory $stage -ArgumentList ('--apply-update 2147483647 "'+$testPath+'"') -WindowStyle Hidden -PassThru
    if(!$worker.WaitForExit(16000)){$worker.Kill();throw "timeout $testPath"}
    for($n=0;$n -lt 60 -and !(Test-Path "$testPath/result.txt");$n++){Start-Sleep -Milliseconds 100}
    if((Get-Content -LiteralPath "$testPath/result.txt" -Raw) -ne $testPath -or (Get-Content "$testPath/Drivers.sqlite") -ne 'saved' -or !(Test-Path "$stage/installed") -or !(Test-Path "$stage/backup/AudioDrive.exe")){throw 'worker check failed'}
    "PASS portable updater, staged restart, spaces in paths, backup, working directory, saved data (exit $($worker.ExitCode))"
} finally { Pop-Location }
