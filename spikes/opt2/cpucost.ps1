# CPU seconds used by a console job and its ffmpeg children (polled; a child's last reading is kept).
# Usage: pwsh -File cpucost.ps1 <gpuenh.exe> <video> <label> -- <job options...>
param([string]$Exe, [string]$Video, [string]$Label, [Parameter(ValueFromRemainingArguments)] [string[]]$Options)
$out = Join-Path (Split-Path $Video) 'cpucost_out.mp4'
$psi = [Diagnostics.ProcessStartInfo]::new($Exe)
foreach ($a in @('video', $Video, '-o', $out, '--overwrite') + $Options) { $psi.ArgumentList.Add($a) }
$psi.UseShellExecute = $false; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
$before = @(Get-Process ffmpeg -ErrorAction SilentlyContinue | ForEach-Object Id)
$sw = [Diagnostics.Stopwatch]::StartNew()
$p = [Diagnostics.Process]::Start($psi)
$o = $p.StandardOutput.ReadToEndAsync(); $e = $p.StandardError.ReadToEndAsync()
$cpu = @{}
while (-not $p.WaitForExit(100)) {
    foreach ($f in Get-Process ffmpeg -ErrorAction SilentlyContinue) {
        if ($before -notcontains $f.Id) { try { $cpu[$f.Id] = $f.TotalProcessorTime.TotalSeconds } catch {} }
    }
}
$wall = $sw.Elapsed.TotalSeconds
$own = $p.TotalProcessorTime.TotalSeconds
$children = ($cpu.Values | Measure-Object -Sum).Sum
$fps = if ($o.Result -match '([\d.,]+) fps') { $matches[1] } else { '?' }
"{0,-28} wall {1,5:0.0} s  {2,6} fps  CPU: app {3,5:0.0} s, ffmpeg {4,5:0.0} s, total {5,5:0.0} s = {6:0.0} cores" -f $Label, $wall, $fps, $own, $children, ($own + $children), (($own + $children) / $wall)
Remove-Item -LiteralPath $out -Force -ErrorAction SilentlyContinue
