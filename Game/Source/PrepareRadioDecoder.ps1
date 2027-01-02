param([string]$Archive)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$destination=Join-Path $root 'RadioDecoder'
# Upstream removes old autobuilds. Use the same decoder from the pinned
# AudioDrive release, or accept the original FFmpeg build as a local archive.
$originalHash='3FB0F39D042AA5AD724EC7B32286DC25154C1B7843FA973CC46458648CDC022F'
$releaseHash='EC05E83CD26A98164366196E40B34383157DE557430C3A7E7C05D20F59797594'
$temporary=$null
try {
    if(-not $Archive) {
        $temporary=[IO.Path]::GetTempFileName()
        $Archive=$temporary
        Invoke-WebRequest 'https://github.com/Jitel20/audiodrive/releases/download/v0.7.5/AudioDrive-Windows-x64.zip' -OutFile $Archive
    }
    $hash=(Get-FileHash -LiteralPath $Archive -Algorithm SHA256).Hash
    if($hash -eq $releaseHash) { $pattern='^AudioDrive/Support/' }
    elseif($hash -eq $originalHash) { $pattern='^[^/]+/bin/' }
    else { throw 'FFmpeg archive hash mismatch.' }
    $files=@('ffmpeg.exe','avcodec-62.dll','avdevice-62.dll','avfilter-11.dll','avformat-62.dll','avutil-60.dll','swresample-6.dll','swscale-9.dll')
    New-Item -ItemType Directory -Force $destination | Out-Null
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip=[IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Archive).Path)
    try {
        $entries=@($zip.Entries | Where-Object { $_.FullName -match $pattern -and $_.Name -in $files })
        if($entries.Count -ne $files.Count -or (Compare-Object $files $entries.Name)) { throw 'Missing or duplicate FFmpeg components.' }
        if($hash -eq $originalHash) { $entries+=@($zip.Entries | Where-Object { $_.FullName -match '/LICENSE\.txt$' }) }
        foreach($entry in $entries) {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,(Join-Path $destination $entry.Name),$true)
        }
    } finally { $zip.Dispose() }
} finally {
    if($temporary) { Remove-Item -LiteralPath $temporary -Force -ErrorAction SilentlyContinue }
}
