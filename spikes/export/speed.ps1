# Speed and file size of the export choices, through the console.
# Usage: pwsh -File speed.ps1 <rtxenh.exe> <video> <work folder> [seconds]
param([string]$Exe, [string]$Video, [string]$Work, [int]$Seconds = 20)
New-Item -ItemType Directory -Force -Path $Work | Out-Null
$out = Join-Path $Work 'speed_out.mp4'
$cases = @(
    @{ Name = 'VSR 2x  hevc q80';  Args = @('--scale', '2', '--codec', 'hevc') },
    @{ Name = 'VSR 2x  h264 q80';  Args = @('--scale', '2', '--codec', 'h264') },
    @{ Name = 'VSR 2x  av1  q80';  Args = @('--scale', '2', '--codec', 'av1') },
    @{ Name = 'VSR 2x  hevc q10';  Args = @('--scale', '2', '--codec', 'hevc', '--encode-quality', '10') },
    @{ Name = 'VSR 2x  hevc q100'; Args = @('--scale', '2', '--codec', 'hevc', '--encode-quality', '100') },
    @{ Name = 'VSR 2x  av1  q100'; Args = @('--scale', '2', '--codec', 'av1', '--encode-quality', '100') },
    @{ Name = 'VSR 2x  hevc aac128'; Args = @('--scale', '2', '--codec', 'hevc', '--audio', 'aac', '--audio-bitrate', '128') },
    @{ Name = 'Gen 2x  hevc q80';  Args = @('--scale', '2', '--codec', 'hevc', '--method', 'generative') },
    @{ Name = 'Gen 2x  av1  q80';  Args = @('--scale', '2', '--codec', 'av1', '--method', 'generative') }
)
foreach ($case in $cases) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $text = & $Exe video $Video -o $out --overwrite --duration $Seconds @($case.Args) 2>&1 | Out-String
    $sw.Stop()
    $fps = if ($text -match '([\d.,]+) fps') { $matches[1] } else { '?' }
    $mb = if (Test-Path -LiteralPath $out) { [math]::Round((Get-Item -LiteralPath $out).Length / 1MB, 2) } else { -1 }
    "{0,-22} {1,7} fps  {2,6:0.0} s  {3,7:0.00} MB  exit {4}" -f $case.Name, $fps, $sw.Elapsed.TotalSeconds, $mb, $LASTEXITCODE
}
Remove-Item -LiteralPath $out -Force -ErrorAction SilentlyContinue
