$ErrorActionPreference = 'Continue'
$out = [IO.Path]::GetFullPath("$PSScriptRoot\..\out")
New-Item -ItemType Directory -Force $out | Out-Null
$exe = "$PSScriptRoot\bin\fruc_spike.exe"
if (-not (Test-Path $exe)) { Write-Output "FAIL missing $exe"; exit 1 }

$W = 1920; $H = 1080
$n = $W * $H * 4
$ab = "$out\fruc_ab.raw"
$a  = "$out\fruc_a.raw"
$b  = "$out\fruc_b.raw"
$mid = "$out\fruc_mid.raw"

# Two consecutive frames of a moving test pattern, raw RGBA.
ffmpeg -y -v error -f lavfi -i "mandelbrot=size=1920x1080:rate=30:start_scale=0.5,trim=start_frame=120,setpts=PTS-STARTPTS,scale=${W}:${H}:flags=lanczos" -frames:v 2 -f rawvideo -pix_fmt rgba $ab
if ($LASTEXITCODE -ne 0) { Write-Output "FAIL ffmpeg could not generate input frames"; exit 1 }

# Split the 2-frame file into A and B.
$fs = [IO.File]::OpenRead($ab)
$buf = New-Object byte[] $n
$null = $fs.Read($buf, 0, $n); [IO.File]::WriteAllBytes($a, $buf)
$null = $fs.Read($buf, 0, $n); [IO.File]::WriteAllBytes($b, $buf)
$fs.Close()

& $exe $a $b $W $H $mid 5
if ($LASTEXITCODE -ne 0) { Write-Output "FAIL fruc_spike.exe exit code $LASTEXITCODE"; exit 1 }

ffmpeg -y -v error -f rawvideo -pix_fmt rgba -s "${W}x${H}" -i $a "$out\fruc_a.png"
ffmpeg -y -v error -f rawvideo -pix_fmt rgba -s "${W}x${H}" -i $mid "$out\fruc_mid.png"
ffmpeg -y -v error -f rawvideo -pix_fmt rgba -s "${W}x${H}" -i $b "$out\fruc_b.png"
Write-Output "PNG written: $out\fruc_a.png, $out\fruc_mid.png, $out\fruc_b.png"
