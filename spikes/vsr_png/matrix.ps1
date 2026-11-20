param([int]$MaxCombos = 0)
# Runs vsr_spike.exe over input x factor x quality. Appends one row per combination to out\vsr_matrix.csv.
# A FAIL is a data point: the script never stops on a failing combination.
$out = "$PSScriptRoot\..\out"; New-Item -ItemType Directory -Force $out | Out-Null
$csv = "$out\vsr_matrix.csv"
if (-not (Test-Path $csv)) { "inW,inH,outW,outH,quality,result,ms_per_frame" | Set-Content -Encoding utf8 $csv }
$exe = "$PSScriptRoot\bin\vsr_spike.exe"

$inputs  = @(@(1280,720), @(1920,1080), @(3840,2160))
$factors = @(1, 1.5, 2, 3, 4)
$qualities = @(1, 2, 3, 4)

$combos = 0
foreach ($in in $inputs) {
    $inW = $in[0]; $inH = $in[1]
    $rgba = "$out\vsr_in_${inW}x${inH}.rgba"
    ffmpeg -y -v error -f lavfi -i "testsrc2=size=${inW}x${inH}" -frames:v 1 -f rawvideo -pix_fmt rgba $rgba
    if ($LASTEXITCODE -ne 0) { Write-Host "FAIL ffmpeg could not generate ${inW}x${inH} input"; continue }

    foreach ($f in $factors) {
        $outW = [int][math]::Round($inW * $f)
        $outH = [int][math]::Round($inH * $f)
        foreach ($q in $qualities) {
            if ($MaxCombos -gt 0 -and $combos -ge $MaxCombos) { exit 0 }
            $combos++
            $outFile = "$out\vsr_matrix_tmp.rgba"
            $lines = & $exe $rgba $inW $inH $outW $outH $q $outFile 2>&1 | ForEach-Object { "$_" }
            $okLine = $lines | Where-Object { $_ -match '^OK ms_per_frame=' } | Select-Object -Last 1
            $failLine = $lines | Where-Object { $_ -match '^FAIL ' } | Select-Object -Last 1
            if ($okLine -and $LASTEXITCODE -eq 0) {
                $ms = ($okLine -replace '^OK ms_per_frame=', '')
                $result = 'OK'
            } else {
                $ms = ''
                $result = if ($failLine) { $failLine -replace '^FAIL ', '' } else { "exit=$LASTEXITCODE no FAIL line" }
                $result = $result -replace ',', ';'
            }
            "$inW,$inH,$outW,$outH,$q,$result,$ms" | Add-Content -Encoding utf8 $csv
            Write-Host "$inW x $inH -> $outW x $outH q=$q : $result $ms"
        }
    }
}
Remove-Item -ErrorAction SilentlyContinue "$out\vsr_matrix_tmp.rgba"
