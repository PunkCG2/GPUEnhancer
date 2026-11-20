$out = "$PSScriptRoot\..\out"; New-Item -ItemType Directory -Force $out | Out-Null
ffmpeg -y -v error -f lavfi -i testsrc2=size=1280x720 -frames:v 1 "$out\vsr_in.png"
if ($LASTEXITCODE -ne 0) { Write-Host "FAIL ffmpeg could not generate input PNG"; exit 1 }
ffmpeg -y -v error -i "$out\vsr_in.png" -f rawvideo -pix_fmt rgba "$out\vsr_in.rgba"
if ($LASTEXITCODE -ne 0) { Write-Host "FAIL ffmpeg could not convert input to RGBA"; exit 1 }
& "$PSScriptRoot\bin\vsr_spike.exe" "$out\vsr_in.rgba" 1280 720 2560 1440 4 "$out\vsr_out.rgba"
if ($LASTEXITCODE -ne 0) { exit 1 }
ffmpeg -y -v error -f rawvideo -pix_fmt rgba -s 2560x1440 -i "$out\vsr_out.rgba" "$out\vsr_out.png"
if ($LASTEXITCODE -ne 0) { Write-Host "FAIL ffmpeg could not write output PNG"; exit 1 }
