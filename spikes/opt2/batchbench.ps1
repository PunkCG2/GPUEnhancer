# Real batches through the application (--selftest), with wall time and peak memory of the app and its ffmpeg children.
# Usage: pwsh -File batchbench.ps1 <label> <app exe>
# Copies of the test pictures go to spikes\out\batchset (outside git); nothing is written to tests\media.
param([string]$Label = 'now', [string]$Exe)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$media = Join-Path $root 'tests\media'
$set = Join-Path $root 'spikes\out\batchset'
$out = Join-Path $root 'spikes\out\batchout'

function New-Set([string]$name, [string[]]$sources, [int]$copies) {
    $dir = Join-Path $set $name
    if (-not (Test-Path -LiteralPath $dir)) {
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        foreach ($i in 1..$copies) {
            foreach ($s in $sources) {
                $f = Get-Item -LiteralPath (Join-Path $media $s)
                Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $dir ("{0}_{1:D3}{2}" -f $f.BaseName.Substring(0, [Math]::Min(8, $f.BaseName.Length)), $i, $f.Extension))
            }
        }
    }
    $dir
}
$mixed = New-Set 'mixed36' @('Ceiba.png', 'ChatGPT Image 30 oct 2025, 07_43_03.png', 'WhatsApp Image 2026-04-13 at 20.33.09.jpeg', 'foresttt.png', 'nik.png', 'ombliguera.jpg') 6
$small = New-Set 'small120' @('nik.png', 'ombliguera.jpg') 60
$large = New-Set 'large12' @('ChatGPT Image 30 oct 2025, 07_43_03.png') 12

function Run([string]$name, [string]$folder, [string[]]$options) {
    if (Test-Path -LiteralPath $out) {
        if (-not $out.EndsWith('\spikes\out\batchout')) { throw 'ruta inesperada' }
        Remove-Item -LiteralPath $out -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path $out | Out-Null
    $psi = [Diagnostics.ProcessStartInfo]::new($Exe)
    foreach ($a in @('--selftest', '--out', $out, $folder) + $options) { $psi.ArgumentList.Add($a) }
    $psi.UseShellExecute = $false; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = [Diagnostics.Process]::Start($psi)
    $stdout = $p.StandardOutput.ReadToEndAsync(); $stderr = $p.StandardError.ReadToEndAsync()
    $peak = 0; $peakProcs = 0
    while (-not $p.WaitForExit(150)) {
        $procs = @(Get-Process RtxEnhancer, ffmpeg, ffprobe -ErrorAction SilentlyContinue)
        $ws = ($procs | Measure-Object WorkingSet64 -Sum).Sum
        if ($ws -gt $peak) { $peak = $ws }
        if ($procs.Count -gt $peakProcs) { $peakProcs = $procs.Count }
    }
    $wall = $sw.Elapsed.TotalSeconds
    $files = @(Get-ChildItem -LiteralPath $out -Recurse -File).Count
    $last = ($stdout.Result -split "`n" | Where-Object { $_ -match 'Lote terminado' } | Select-Object -Last 1)
    "{0,-5} {1,-22} wall {2,6:0.00} s  files {3,3}  peak memory {4,5:0} MB  peak processes {5,2}  exit {6}  {7}" -f $Label, $name, $wall, $files, ($peak / 1MB), $peakProcs, $p.ExitCode, "$last".Trim()
}

Run 'one small VSR 2x' (Join-Path $small (Get-ChildItem $small | Select-Object -First 1).Name) @('--scale', '2')
Run 'mixed36 VSR 2x' $mixed @('--scale', '2')
Run 'mixed36 generative 2x' $mixed @('--scale', '2', '--method', 'generative')
Run 'small120 VSR 2x' $small @('--scale', '2')
Run 'large12 VSR 4x' $large @('--scale', '4')
Run 'large12 generative 4x' $large @('--scale', '4', '--method', 'generative')
