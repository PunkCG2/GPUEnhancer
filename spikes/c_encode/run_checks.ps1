# run_checks.ps1 - decode/PSNR (Q3, Q4), ffprobe (Q6), mux (Q7) for the enc_spike outputs.
# Writes results to stdout as Q lines. Numbers use invariant culture (dot decimal).
$ErrorActionPreference = "Continue"
$inv = [Globalization.CultureInfo]::InvariantCulture
$o = "E:\IA\RTX_Enhancer\spikes\out\c_encode"
Set-Location $o
$ff = "ffmpeg"
$W = 1920; $H = 1080
$nv12Frame = $W * $H * 3 / 2
$rgbaFrame = $W * $H * 4

function Psnr([string]$test, [string]$ref, [string]$fmt) {
    $out = & $ff -nostdin -hide_banner -s "${W}x${H}" -pix_fmt $fmt -f rawvideo -i $test -s "${W}x${H}" -pix_fmt $fmt -f rawvideo -i $ref -lavfi "[0:v][1:v]psnr" -f null - 2>&1 | Out-String
    $m = [regex]::Match($out, "average:(\S+)")
    if ($m.Success) { return $m.Groups[1].Value } else { return "PARSE_FAIL: " + ($out.Substring([Math]::Max(0, $out.Length - 400))) }
}

function FrameCount([string]$file, [double]$frameBytes) {
    return [int]((Get-Item $file).Length / $frameBytes)
}

# ---- Q3: NV12 correctness (HEVC and H.264) -------------------------------------------------
foreach ($pair in @(@("q2_hevc_nv12_1080.h265", "HEVC"), @("q2_h264_nv12_1080.h264", "H264"))) {
    $src = $pair[0]; $name = $pair[1]
    $dec = "dec_" + $name + "_nv12.raw"
    & $ff -nostdin -y -hide_banner -loglevel error -i $src -f rawvideo -pix_fmt nv12 $dec
    $frames = FrameCount $dec $nv12Frame
    $p = Psnr $dec "src_1080.nv12" "nv12"
    Write-Output ("Q3 " + $name + " NV12 decoded_frames=" + $frames + " (source 120) PSNR_avg_dB=" + $p + " (decoder: ffmpeg, pix_fmt nv12 raw, reference src_1080.nv12)")
    # Also check the stream with ffprobe frame count
    $cnt = & ffprobe -v error -count_packets -select_streams v:0 -show_entries stream=nb_read_packets -of csv=p=0 $src 2>&1
    Write-Output ("Q3 " + $name + " ffprobe_packets=" + ($cnt -join ""))
}

# ---- Q4: RGBA input colour matrix -------------------------------------------------------
# truth = src_1080_rgba.raw (RGBA straight from mandelbrot). Decode NVENC output to RGBA using
# candidate matrix/range, compare PSNR. Highest PSNR marks the matrix NVENC used.
$q4 = @(
    @("q4_hevc_abgr_rt_1080.h265", "VUI none (NVENC default)"),
    @("q4_hevc_abgr_vui709_1080.h265", "VUI BT709 set"),
    @("q4_hevc_abgr_vui601_1080.h265", "VUI BT601 set")
)
foreach ($s in $q4) {
    foreach ($m in @("bt601", "bt709")) {
        foreach ($rg in @("tv", "pc")) {
            $dec = "dec_q4_" + $m + "_" + $rg + ".rgba"
            & $ff -nostdin -y -hide_banner -loglevel error -i $s[0] -vf ("scale=in_color_matrix=" + $m + ":in_range=" + $rg + ",format=rgba") -f rawvideo -pix_fmt rgba $dec
            $frames = FrameCount $dec $rgbaFrame
            $p = Psnr $dec "src_1080_rgba.raw" "rgba"
            Write-Output ("Q4 " + $s[1] + " decode_as=" + $m + " in_range=" + $rg + " frames=" + $frames + " PSNR_RGB_avg_dB=" + $p)
        }
    }
}

# ---- Q6: VUI in the bitstream and frame rate -------------------------------------------
foreach ($f in @("q6_hevc_vui709.h265", "q6_h264_vui709.h264", "q4_hevc_abgr_vui601_1080.h265", "q4_hevc_abgr_vui709_1080.h265", "q2_hevc_nv12_1080.h265", "q6_hevc_fps60k.h265", "q6_hevc_fps120.h265", "q6_h264_fps60k.h264", "q6_h264_fps120.h264")) {
    $info = & ffprobe -v error -select_streams v:0 -show_entries "stream=codec_name,width,height,color_space,color_primaries,color_transfer,color_range,r_frame_rate,avg_frame_rate,time_base" -of default=nw=1 $f 2>&1 | Out-String
    Write-Output ("Q6 " + $f + " :: " + (($info -split "`r?`n" | Where-Object { $_ -ne "" }) -join "; "))
}

# ---- Q7: mux with audio ---------------------------------------------------------------------
function Probe([string]$file) {
    $v = & ffprobe -v error -select_streams v:0 -count_packets -show_entries "stream=nb_read_packets,r_frame_rate,duration" -of default=nw=1 $file 2>&1 | Out-String
    $a = & ffprobe -v error -select_streams a:0 -show_entries "stream=duration" -of default=nw=1 $file 2>&1 | Out-String
    $f = & ffprobe -v error -show_entries "format=duration" -of default=nw=1 $file 2>&1 | Out-String
    $pts = & ffprobe -v error -select_streams v:0 -show_entries packet=pts_time -of csv=p=0 $file 2>&1
    $list = @($pts | Where-Object { $_ -match "^[0-9.]+$" } | ForEach-Object { [double]$_ })
    $mono = $true
    for ($i = 1; $i -lt $list.Count; $i++) { if ($list[$i] -le $list[$i - 1]) { $mono = $false } }
    $first = ($list | Select-Object -First 3) -join ","
    $last = ($list | Select-Object -Last 3) -join ","
    Write-Output ("Q7 " + $file + " | video: " + (($v -split "`r?`n" | Where-Object { $_ -ne "" }) -join " ") + " | audio: " + (($a -split "`r?`n" | Where-Object { $_ -ne "" }) -join " ") + " | container: " + (($f -split "`r?`n" | Where-Object { $_ -ne "" }) -join " ") + " | video_packet_pts first=" + $first + " last=" + $last + " count=" + $list.Count + " monotonic=" + $mono)
}

& $ff -nostdin -y -hide_banner -loglevel error -f hevc -r 30 -i "q2_hevc_nv12_1080.h265" -i "E:\IA\RTX_Enhancer\spikes\out\c_encode\audio.m4a" -map 0:v -map 1:a -c copy -tag:v hvc1 -movflags +faststart "mux_file_30.mp4"
Probe "mux_file_30.mp4"

& cmd /c "type q2_hevc_nv12_1080.h265 | ffmpeg -nostdin -y -hide_banner -loglevel error -f hevc -r 30 -i - -i audio.m4a -map 0:v -map 1:a -c copy -tag:v hvc1 -movflags +faststart mux_pipe_30.mp4"
Probe "mux_pipe_30.mp4"

& $ff -nostdin -y -hide_banner -loglevel error -f hevc -r 60000/1001 -i "q2_hevc_nv12_1080.h265" -i "audio.m4a" -map 0:v -map 1:a -c copy -tag:v hvc1 -movflags +faststart "mux_file_5994.mp4"
Probe "mux_file_5994.mp4"

& cmd /c "type q2_hevc_nv12_1080.h265 | ffmpeg -nostdin -y -hide_banner -loglevel error -f hevc -r 60000/1001 -i - -i audio.m4a -map 0:v -map 1:a -c copy -tag:v hvc1 -movflags +faststart mux_pipe_5994.mp4"
Probe "mux_pipe_5994.mp4"
