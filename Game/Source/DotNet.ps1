$sdk = Join-Path $env:LOCALAPPDATA 'AudioDriveDev/sdk11/dotnet.exe'
if (Test-Path -LiteralPath $sdk) {
    $env:DOTNET_ROOT = Split-Path $sdk
} else {
    $sdk = (Get-Command dotnet.exe -ErrorAction Stop).Source
}
