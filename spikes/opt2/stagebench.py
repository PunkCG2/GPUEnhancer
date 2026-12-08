"""Per-stage timing of the video pipeline (needs the temporarily instrumented build). Reads tests/media only."""
import os, re, subprocess, sys, threading, time

ROOT = r"E:\IA\GPU_Enhancer"
EXE = ROOT + r"\src\GpuEnhancer.Cli\bin\Release\net10.0\win-x64\gpuenh.exe"
MEDIA = ROOT + r"\tests\media"
OUT = ROOT + r"\spikes\out\stage"
os.makedirs(OUT, exist_ok=True)

CASES = [
    ("vsr2x", ["--scale", "2", "--quality", "4"]),
    ("vsr4x", ["--scale", "4", "--quality", "4"]),
    ("fps60", ["--no-upscale", "--fps", "60"]),
    ("fps120", ["--no-upscale", "--fps", "120"]),
    ("vsr2x_fps60", ["--scale", "2", "--quality", "4", "--fps", "60"]),
    ("vsr2x_fps120", ["--scale", "2", "--quality", "4", "--fps", "120"]),
    ("gen2x", ["--scale", "2", "--method", "generative"]),
    ("gen4x", ["--scale", "4", "--method", "generative"]),
    ("gen2x_fps60", ["--scale", "2", "--method", "generative", "--fps", "60"]),
]
VIDEOS = [("ivaaaaaa.mp4", ["--start", "0", "--duration", "10"]), ("Fortnite.mp4", [])]
only = sys.argv[1:] or None
queue = os.environ.get("GPUENH_QUEUE", "")


def sample(stop, acc):
    p = subprocess.Popen(["nvidia-smi", "--query-gpu=utilization.gpu,utilization.encoder,utilization.decoder",
                          "--format=csv,noheader,nounits", "-lms", "250"], stdout=subprocess.PIPE, text=True)
    while not stop.is_set():
        line = p.stdout.readline()
        if not line:
            break
        try:
            acc.append([int(x) for x in line.split(",")])
        except ValueError:
            pass
    p.kill()


for video, seg in VIDEOS:
    for tag, args in CASES:
        if only and tag not in only:
            continue
        out = os.path.join(OUT, f"{video[:6]}_{tag}.mp4")
        env = dict(os.environ, GPUENH_TIMING="1")
        acc, stop = [], threading.Event()
        t = threading.Thread(target=sample, args=(stop, acc), daemon=True)
        t.start()
        start = time.perf_counter()
        p = subprocess.run([EXE, "video", os.path.join(MEDIA, video), "-o", out, "--overwrite"] + args + seg,
                           capture_output=True, text=True, encoding="utf-8", errors="replace", env=env)
        wall = time.perf_counter() - start
        stop.set()
        timing = [l for l in (p.stdout + p.stderr).splitlines() if l.startswith("TIMING")]
        if p.returncode != 0 or not timing:
            print(f"{video[:8]} {tag}: exit {p.returncode} {(p.stdout + p.stderr).strip().splitlines()[-1][:120]}")
            continue
        # Skip the first samples (start-up) when averaging utilisation.
        use = acc[3:] if len(acc) > 6 else acc
        gpu = sum(a[0] for a in use) / max(1, len(use))
        enc = sum(a[1] for a in use) / max(1, len(use))
        m = dict(re.findall(r"(\w+)=(\d+)", timing[0]))
        total, frames = int(m["total"]), int(m["frames"])
        cpu = int(m["own"]) + int(m["decoder"]) + int(m["encoder"])
        print(f"{video[:8]} {tag:13} q={queue or 4} wall {wall:5.1f}s pipeline {total:6d}ms frames {frames:4d} = {frames * 1000 / total:6.1f} fps | "
              f"main: waitIn {int(m['waitIn']):5d} upscale {int(m['upscale']):6d} interp {int(m['interp']):6d} waitOut {int(m['waitOut']):5d} pool {int(m['pool']):5d} copy {int(m['copy']):4d} | "
              f"reader read {int(m['read']):6d} add {int(m['add']):6d} | writer write {int(m['write']):6d} wait {int(m['wait']):6d} | "
              f"cpu own {int(m['own']):6d} dec {int(m['decoder']):5d} enc {int(m['encoder']):5d} = {cpu / total:4.1f} cores | gpu {gpu:3.0f}% enc {enc:3.0f}%", flush=True)
