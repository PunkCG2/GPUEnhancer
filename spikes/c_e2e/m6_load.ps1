# M6: GPU and process load during a long 1080p -> 4K quality 4 run (1500 frames, input looped 5x).
# Samples nvidia-smi every 500 ms until the process exits (hard timeout 300 s, then kill the process we started).
$ErrorActionPreference = 'Stop'
$exe = 'E:\IA\RTX_Enhancer\spikes\c_e2e\bin\c_e2e.exe'
$out = 'E:\IA\RTX_Enhancer\spikes\out\c_e2e'
$log = Join-Path $out 'm6_load.log'
$errLog = Join-Path $out 'm6_load.err.log'
$p = Start-Process -FilePath $exe -ArgumentList @('run', 'in_1920x1080.h264', 'h264', '1920', '1080', '3840', '2160', '4', '-', '5', '10') `
    -WorkingDirectory $out -RedirectStandardOutput $log -RedirectStandardError $errLog -NoNewWindow -PassThru
$t0 = Get-Date
$samples = New-Object System.Collections.Generic.List[string]
while (-not $p.HasExited -and ((Get-Date) - $t0).TotalSeconds -lt 300) {
    $line = (& nvidia-smi --query-gpu=utilization.gpu,utilization.encoder,utilization.decoder,memory.used --format=csv,noheader,nounits 2>$null)
    if ($line) { $samples.Add(($line | Select-Object -First 1).Trim()) }
    Start-Sleep -Milliseconds 500
}
if (-not $p.HasExited) { $p.Kill(); Write-Output 'TIMEOUT: killed c_e2e process we started' }
$p.WaitForExit(10000) | Out-Null
Write-Output ("exit_code=" + $p.ExitCode)
Write-Output ("samples=" + $samples.Count)
$g = @(); $e = @(); $d = @(); $m = @()
foreach ($s in $samples) {
    $f = $s -split ',\s*'
    if ($f.Count -eq 4) { $g += [double]$f[0]; $e += [double]$f[1]; $d += [double]$f[2]; $m += [double]$f[3] }
}
function Stat($arr) { if ($arr.Count -eq 0) { return 'n/a' }; $a = $arr | Measure-Object -Average -Maximum; return ('avg={0:N1} max={1:N1}' -f $a.Average, $a.Maximum) }
Write-Output ("nvidia-smi gpu_util_pct  " + (Stat $g))
Write-Output ("nvidia-smi encoder_util_pct " + (Stat $e))
Write-Output ("nvidia-smi decoder_util_pct " + (Stat $d))
Write-Output ("nvidia-smi mem_used_MiB " + (Stat $m))
Get-Content $log | Where-Object { $_ -match '^(RESULT|CPU)' } | ForEach-Object { Write-Output $_ }
