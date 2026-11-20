$ErrorActionPreference = 'Continue'
$out = "$PSScriptRoot\..\out"; New-Item -ItemType Directory -Force $out | Out-Null
$out = (Resolve-Path $out).Path
$dll = "$PSScriptRoot\bin\Release\net10.0\ffpipe.dll"
$failed = $false

function Get-Probe([string]$file) {
    $v = ffprobe -v error -count_frames -select_streams v:0 -show_entries stream=codec_name,width,height,r_frame_rate,nb_read_frames -of json $file | ConvertFrom-Json
    $a = ffprobe -v error -select_streams a:0 -show_entries stream=codec_name -of json $file | ConvertFrom-Json
    $f = ffprobe -v error -show_entries format=duration -of json $file | ConvertFrom-Json
    [pscustomobject]@{
        Stream   = $v.streams[0]
        Audio    = @($a.streams)
        Duration = [double]$f.format.duration
    }
}

foreach ($s in '1920x1080', '3840x2160') {
    $in = "$out\pipe_in_$s.mp4"; $res = "$out\pipe_out_$s.mp4"
    ffmpeg -y -v error -f lavfi -i "testsrc2=size=${s}:rate=30" -f lavfi -i "sine=frequency=440" -t 10 -c:v hevc_nvenc -c:a aac $in
    if ($LASTEXITCODE -ne 0) { Write-Output "FAIL no se pudo generar la entrada $in"; exit 1 }

    dotnet $dll $in $res
    if ($LASTEXITCODE -ne 0) { exit 1 }

    $pi = Get-Probe $in
    $po = Get-Probe $res
    $diffs = @()
    if ($pi.Stream.nb_read_frames -ne $po.Stream.nb_read_frames) { $diffs += "frames $($pi.Stream.nb_read_frames) vs $($po.Stream.nb_read_frames)" }
    if ($pi.Stream.width -ne $po.Stream.width -or $pi.Stream.height -ne $po.Stream.height) { $diffs += "resolucion $($pi.Stream.width)x$($pi.Stream.height) vs $($po.Stream.width)x$($po.Stream.height)" }
    if ($pi.Stream.r_frame_rate -ne $po.Stream.r_frame_rate) { $diffs += "fps $($pi.Stream.r_frame_rate) vs $($po.Stream.r_frame_rate)" }
    if ([math]::Abs($pi.Duration - $po.Duration) -ge 0.05) { $diffs += "duracion $($pi.Duration) vs $($po.Duration)" }
    if ($pi.Audio.Count -lt 1 -or $po.Audio.Count -lt 1) { $diffs += "pista de audio ausente (entrada=$($pi.Audio.Count), salida=$($po.Audio.Count))" }
    elseif ($pi.Audio[0].codec_name -ne $po.Audio[0].codec_name) { $diffs += "codec audio $($pi.Audio[0].codec_name) vs $($po.Audio[0].codec_name)" }

    if ($diffs.Count -eq 0) {
        Write-Output "CHECK OK $s"
    } else {
        Write-Output ("CHECK FAIL $s " + ($diffs -join '; '))
        $failed = $true
    }
}

if ($failed) { exit 1 }
