param([string]$InputFolder, [string]$OutputFile)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
if(!$InputFolder){$InputFolder=Join-Path $root 'Audio'}
if(!$OutputFile){$OutputFile=Join-Path $root 'Audio.dat'}
$ffmpeg=Join-Path $root 'RadioDecoder/ffmpeg.exe'
$work=Join-Path ([IO.Path]::GetTempPath()) ('AudioDrive-pack-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
try {
    $groups=@{1=[IO.MemoryStream]::new();2=[IO.MemoryStream]::new()}
    $entries=[Collections.Generic.List[object]]::new()
    foreach($file in Get-ChildItem $InputFolder -Filter '*.wav' | Sort-Object Name){
        $reader=[IO.BinaryReader]::new([IO.File]::OpenRead($file.FullName))
        try {
            if($reader.ReadUInt32() -ne 0x46464952){throw "Invalid WAV $file"}
            $reader.ReadUInt32()|Out-Null
            if($reader.ReadUInt32() -ne 0x45564157){throw "Invalid WAV $file"}
            $channels=0;$pcm=$null
            while($reader.BaseStream.Position+8 -le $reader.BaseStream.Length){
                $kind=$reader.ReadUInt32(); $length=$reader.ReadUInt32(); $end=$reader.BaseStream.Position+$length
                if($kind -eq 0x20746d66){
                    $encoding=$reader.ReadUInt16(); $channels=[int]$reader.ReadUInt16(); $rate=$reader.ReadUInt32()
                    $reader.ReadUInt32()|Out-Null; $reader.ReadUInt16()|Out-Null; $bits=$reader.ReadUInt16()
                    if($encoding -ne 1 -or $channels -notin 1,2 -or $rate -ne 22050 -or $bits -ne 16){throw "Unsupported WAV $file"}
                } elseif($kind -eq 0x61746164){$pcm=$reader.ReadBytes([int]$length)}
                $reader.BaseStream.Position=$end+($length%2)
            }
            if(!$pcm -or !$channels){throw "Missing PCM $file"}
            $stream=$groups[$channels]
            $pad=[byte[]]::new(2205*$channels*2)
            $stream.Write($pad,0,$pad.Length)
            $entries.Add([pscustomobject]@{Name=$file.BaseName;Channels=$channels;Offset=[int]$stream.Position;Length=$pcm.Length})
            $stream.Write($pcm,0,$pcm.Length)
            $stream.Write($pad,0,$pad.Length)
        } finally {$reader.Dispose()}
    }
    if($entries.Count -eq 0){throw 'No audio sources found.'}
    $payload=[IO.MemoryStream]::new();$writer=[IO.BinaryWriter]::new($payload)
    $writer.Write([int]0x31444141);$writer.Write([int]$entries.Count)
    foreach($entry in $entries){$writer.Write([string]$entry.Name);$writer.Write([int]$entry.Channels);$writer.Write([int]$entry.Offset);$writer.Write([int]$entry.Length)}
    foreach($group in 1,2){
        $raw=Join-Path $work "$group.raw";$ogg=Join-Path $work "$group.ogg"
        [IO.File]::WriteAllBytes($raw,$groups[$group].ToArray());$groups[$group].Dispose()
        & $ffmpeg -nostdin -v error -y -f s16le -ar 22050 -ac $group -i $raw -c:a libvorbis -q:a 5 $ogg
        if($LASTEXITCODE){throw 'Vorbis encoding failed.'}
        $bytes=[IO.File]::ReadAllBytes($ogg);$writer.Write([int]$bytes.Length);$writer.Write($bytes)
    }
    $writer.Flush();$plain=$payload.ToArray();$writer.Dispose()
    $sha=[Security.Cryptography.SHA512]::Create();$key=$sha.ComputeHash([Text.Encoding]::UTF8.GetBytes('AudioDrive/AudioArchive/2026/3a4d9a20ccf8bca6'));$sha.Dispose()
    $aes=[Security.Cryptography.Aes]::Create();$aes.Key=[byte[]]$key[0..31];$aes.GenerateIV()
    $encrypt=$aes.CreateEncryptor();$cipher=$encrypt.TransformFinalBlock($plain,0,$plain.Length);$encrypt.Dispose()
    $authenticated=[byte[]]($aes.IV+$cipher);$aes.Dispose()
    $hmac=[Security.Cryptography.HMACSHA256]::new([byte[]]$key[32..63]);$tag=$hmac.ComputeHash($authenticated);$hmac.Dispose()
    [IO.File]::WriteAllBytes([IO.Path]::GetFullPath($OutputFile),[byte[]]($authenticated+$tag))
    Write-Output "Packed $($entries.Count) clips: $((Get-Item $OutputFile).Length) bytes."
} finally {
    if((Resolve-Path -LiteralPath $work).Path.StartsWith([IO.Path]::GetTempPath(),[StringComparison]::OrdinalIgnoreCase)){Remove-Item -LiteralPath $work -Recurse -Force}
}
