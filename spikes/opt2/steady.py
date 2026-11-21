"""GPU use of the video pipeline in steady state: a long clip, samples from the start-up left out.
Usage: python -I steady.py <rtxenh.exe> <long clip>"""
import os, re, subprocess, sys, time

exe, clip = os.path.abspath(sys.argv[1]), os.path.abspath(sys.argv[2])
out = os.path.join(os.path.dirname(clip), "steady_out.mp4")
CASES = [
    ("VSR 2x", ["--scale", "2", "--quality", "4"], []),
    ("VSR 4x", ["--scale", "4", "--quality", "4"], ["--duration", "40"]),
    ("60 fps only", ["--no-upscale", "--fps", "60"], []),
    ("120 fps only", ["--no-upscale", "--fps", "120"], ["--duration", "60"]),
    ("VSR 2x + 60 fps", ["--scale", "2", "--quality", "4", "--fps", "60"], []),
    ("VSR 2x + 120 fps", ["--scale", "2", "--quality", "4", "--fps", "120"], ["--duration", "60"]),
    ("generative 2x", ["--scale", "2", "--method", "generative"], ["--duration", "20"]),
    ("generative 2x + 60 fps", ["--scale", "2", "--method", "generative", "--fps", "60"], ["--duration", "20"]),
]
for name, args, seg in CASES:
    sampler = subprocess.Popen(["nvidia-smi", "--query-gpu=utilization.gpu,utilization.encoder,utilization.decoder,power.draw",
                                "--format=csv,noheader,nounits", "-lms", "250"], stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True)
    start = time.perf_counter()
    p = subprocess.run([exe, "video", clip, "-o", out, "--overwrite"] + args + (["--start", "0"] + seg if seg else []),
                       capture_output=True, text=True, encoding="utf-8", errors="replace")
    wall = time.perf_counter() - start
    sampler.kill()
    lines = sampler.stdout.read().splitlines()
    rows = []
    for line in lines:
        try:
            rows.append([float(x) for x in line.split(",")])
        except ValueError:
            pass
    # 4 samples per second: drop the first 5 s (NGX start-up) and the last second.
    use = rows[20:-4] if len(rows) > 40 else rows
    mean = [sum(r[i] for r in use) / max(1, len(use)) for i in range(4)]
    text = (p.stdout + p.stderr)
    m = re.search(r"(\d+) fotogramas, ([\d.,]+) s, ([\d.,]+) fps", text)
    fps = m.group(3) if m else "?"
    print(f"{name:24} exit {p.returncode} wall {wall:6.1f} s  {fps:>6} fps | GPU {mean[0]:3.0f} %  encoder {mean[1]:3.0f} %  decoder {mean[2]:3.0f} %  power {mean[3]:4.0f} W  ({len(use)} samples)", flush=True)
if os.path.exists(out):
    os.remove(out)
