$d = $PSScriptRoot
$in = 'E:\IA\GPU_Enhancer\tests\media\ivaaaaaa.mp4'
function T([string]$name, [string[]]$a) { $sw = [Diagnostics.Stopwatch]::StartNew(); & ffmpeg -v error -y @a; "{0,-46} {1,5:0} ms" -f $name, $sw.Elapsed.TotalMilliseconds }
T 'original half (scale to 1080x1920, h264_nvenc)' @('-ss', '1', '-t', '2.7', '-i', $in, '-map', '0:v:0', '-an', '-vf', 'scale=1080:1920:flags=lanczos', '-c:v', 'h264_nvenc', '-preset', 'p5', '-pix_fmt', 'yuv420p', "$d\o.mp4")
T 'processed half stand-in (same, hevc_nvenc)' @('-ss', '1', '-t', '2.7', '-i', $in, '-map', '0:v:0', '-an', '-vf', 'scale=1080:1920', '-c:v', 'hevc_nvenc', '-preset', 'p5', "$d\p.mp4")
T 'side by side (hstack, h264_nvenc 2160x1920)' @('-i', "$d\o.mp4", '-i', "$d\p.mp4", '-filter_complex', '[0:v][1:v]hstack=inputs=2[v]', '-map', '[v]', '-an', '-c:v', 'h264_nvenc', '-preset', 'p5', '-rc', 'vbr', '-cq', '18', '-b:v', '0', '-pix_fmt', 'yuv420p', "$d\s.mp4")
T 'side by side, preset p1' @('-i', "$d\o.mp4", '-i', "$d\p.mp4", '-filter_complex', '[0:v][1:v]hstack=inputs=2[v]', '-map', '[v]', '-an', '-c:v', 'h264_nvenc', '-preset', 'p1', '-rc', 'vbr', '-cq', '18', '-b:v', '0', '-pix_fmt', 'yuv420p', "$d\s.mp4")
T 'ffmpeg start alone (-version)' @('-version')
Remove-Item "$d\o.mp4", "$d\p.mp4", "$d\s.mp4" -Force
