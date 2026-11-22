# Measures what each -cq gives with h264_nvenc, hevc_nvenc and av1_nvenc, to build the 10..100 quality table.
# Usage: python -I quality_table.py <work folder> <clip> [<clip> ...]
# For each clip: a lossless reference of the first 5 s, then one encode per codec and -cq, scored against the
# reference with VMAF and SSIM. Results go to <work folder>\quality.csv. Nothing is written next to the clips.
import csv
import os
import re
import subprocess
import sys

SECONDS = "5"
SWEEP = {
    "h264_nvenc": range(10, 47, 2),
    "hevc_nvenc": range(10, 47, 2),
    "av1_nvenc": range(10, 61, 2),
}
ENCODE = ["-preset", "p5", "-rc", "vbr", "-b:v", "0", "-pix_fmt", "nv12"]


def run(args):
    return subprocess.run(args, capture_output=True, text=True, encoding="utf-8", errors="replace")


def reference(clip, path):
    # Even size, constant 30 fps, 4:2:0: what the pipeline hands to the encoder.
    done = run(["ffmpeg", "-v", "error", "-y", "-t", SECONDS, "-i", clip, "-an",
                "-vf", "fps=30,crop=trunc(iw/2)*2:trunc(ih/2)*2", "-pix_fmt", "yuv420p",
                "-c:v", "ffv1", "-level", "3", path])
    if done.returncode != 0:
        raise SystemExit("reference failed: " + done.stderr)


def score(reference_path, encoded_path):
    # Frames are paired by their number: paired by time stamp, MKV against MP4 came out one frame apart and every
    # score was capped (SSIM 0.97 where 0.997 is the truth).
    graph = ("[0:v]setpts=N/30/TB,split=2[a][b];[1:v]setpts=N/30/TB,split=2[c][d];"
             "[a][c]libvmaf=n_threads=16[v];[b][d]ssim[s]")
    done = run(["ffmpeg", "-hide_banner", "-i", encoded_path, "-i", reference_path, "-filter_complex", graph,
                "-map", "[v]", "-f", "null", "-", "-map", "[s]", "-f", "null", "-"])
    vmaf = re.search(r"VMAF score: ([\d.]+)", done.stderr)
    ssim = re.search(r"SSIM .*All:([\d.]+)", done.stderr)
    if not vmaf or not ssim:
        raise SystemExit("score failed: " + done.stderr[-800:])
    return float(vmaf.group(1)), float(ssim.group(1))


def main():
    work = sys.argv[1]
    clips = sys.argv[2:]
    os.makedirs(work, exist_ok=True)
    rows = []
    for index, clip in enumerate(clips):
        ref = os.path.join(work, "ref%d.mkv" % index)
        reference(clip, ref)
        for codec, values in SWEEP.items():
            for cq in values:
                out = os.path.join(work, "enc.mp4")
                done = run(["ffmpeg", "-v", "error", "-y", "-i", ref, "-c:v", codec] + ENCODE
                           + ["-cq", str(cq), out])
                if done.returncode != 0:
                    print("clip %d %s cq %d: encode failed: %s" % (index, codec, cq, done.stderr.strip()[-200:]))
                    continue
                vmaf, ssim = score(ref, out)
                size = os.path.getsize(out)
                rows.append((index, codec, cq, vmaf, ssim, size))
                print("clip %d %-10s cq %2d  vmaf %6.2f  ssim %.4f  %8d bytes" % (index, codec, cq, vmaf, ssim, size),
                      flush=True)
        os.remove(ref)
    with open(os.path.join(work, "quality.csv"), "w", newline="") as f:
        writer = csv.writer(f)
        writer.writerow(["clip", "codec", "cq", "vmaf", "ssim", "bytes"])
        writer.writerows(rows)


main()
