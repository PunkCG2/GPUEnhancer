param([int]$Count = 5)
$out = [IO.Path]::GetFullPath("$PSScriptRoot\..\out")
New-Item -ItemType Directory -Force $out | Out-Null
$exe = "$PSScriptRoot\bin\fruc_spike.exe"
$csv = "$out\fruc_sizes.csv"
"W,H,result,ms_per_frame,frames_repeated" | Set-Content $csv

$allSizes = @(
  @(1280, 720), @(1920, 1080), @(2560, 1440), @(3840, 2160), @(7680, 4320)
)
$sizes = $allSizes[0..([Math]::Min($Count, $allSizes.Count) - 1)]

foreach ($s in $sizes) {
  $W = $s[0]; $H = $s[1]
  $n = $W * $H * 4
  $ab = "$out\fruc_sz_${W}x${H}_ab.raw"
  $a  = "$out\fruc_sz_${W}x${H}_a.raw"
  $b  = "$out\fruc_sz_${W}x${H}_b.raw"
  $mid = "$out\fruc_sz_${W}x${H}_mid.raw"

  ffmpeg -y -v error -f lavfi -i "mandelbrot=size=1920x1080:rate=30:start_scale=0.5,trim=start_frame=120,setpts=PTS-STARTPTS,scale=${W}:${H}:flags=lanczos" -frames:v 2 -f rawvideo -pix_fmt rgba $ab
  if ($LASTEXITCODE -ne 0) { Add-Content $csv "$W,$H,FAIL ffmpeg input generation,"; continue }

  $fs = [IO.File]::OpenRead($ab)
  $buf = New-Object byte[] $n
  $null = $fs.Read($buf, 0, $n); [IO.File]::WriteAllBytes($a, $buf)
  $null = $fs.Read($buf, 0, $n); [IO.File]::WriteAllBytes($b, $buf)
  $fs.Close()
  Remove-Item $ab

  $lines = & $exe $a $b $W $H $mid 3 2>&1
  $okLine = $lines | Where-Object { $_ -like 'OK ms_per_frame=*' } | Select-Object -First 1
  if ($LASTEXITCODE -eq 0 -and $okLine) {
    $ms = ($okLine -replace 'OK ms_per_frame=', '')
    $rep = @($lines | Where-Object { $_ -like "*frame_repeat=1*" }).Count; Add-Content $csv "$W,$H,OK,$ms,$rep"
  } else {
    $failLine = $lines | Where-Object { $_ -like 'FAIL*' } | Select-Object -First 1
    if (-not $failLine) { $failLine = "FAIL exit=$LASTEXITCODE" }
    $msg = ($failLine -replace '^FAIL\s*', '') -replace ',', ';'
    Add-Content $csv "$W,$H,FAIL $msg,"
  }
  Remove-Item $a, $b, $mid -ErrorAction SilentlyContinue
}
Get-Content $csv
