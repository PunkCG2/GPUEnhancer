# Speed of every speed-relevant option, on the current build, for the presets.
# Usage: python spikes/presets/bench.py <gpuenh.exe> <out folder> [--seconds 20] [--only <case substring>] [--clips a,b]
# Writes results.csv (one row per clip and case) to the out folder, appending; rerun skips rows already there.
import argparse
import csv
import os
import re
import subprocess
import sys
import time

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
MEDIA = os.path.join(ROOT, "tests", "media")

# name -> (path, note). The 1080p clip is made from asco.mp4 by make_1080p().
CLIPS = {
    "360p": (os.path.join(MEDIA, "asco.mp4"), "640x360 landscape"),
    "576x1024": (os.path.join(MEDIA, "asign.mp4"), "portrait"),
    "720x1280": (os.path.join(MEDIA, "ivaaaaaa.mp4"), "portrait, repeats 2 of 7 frames"),
    "1080p": (None, "asco.mp4 scaled to 1920x1080"),
    "2560x1072": (os.path.join(MEDIA, "Fortnite.mp4"), "5 s only"),
}

VIDEO_CASES = [
    ("vsr 2x q4", ["--scale", "2"]),
    ("vsr 2x q1", ["--scale", "2", "--quality", "1"]),
    ("vsr 1x", ["--scale", "1"]),
    ("vsr 1.5x", ["--scale", "1.5"]),
    ("vsr 3x", ["--scale", "3"]),
    ("vsr 4x", ["--scale", "4"]),
    ("fps60 only", ["--no-upscale", "--fps", "60"]),
    ("fps120 only", ["--no-upscale", "--fps", "120"]),
    ("vsr 2x fps60", ["--scale", "2", "--fps", "60"]),
    ("vsr 2x fps60 upscale-first", ["--scale", "2", "--fps", "60", "--order", "upscale-first"]),
    ("vsr 2x fps120", ["--scale", "2", "--fps", "120"]),
    ("vsr 4x fps60", ["--scale", "4", "--fps", "60"]),
    ("hdr only", ["--scale", "1", "--hdr"]),
    ("vsr 2x hdr", ["--scale", "2", "--hdr"]),
    ("vsr 2x fps60 hdr", ["--scale", "2", "--fps", "60", "--hdr"]),
    ("vsr 2x av1", ["--scale", "2", "--codec", "av1"]),
    ("vsr 2x h264", ["--scale", "2", "--codec", "h264"]),
    ("mixed 2x", ["--scale", "2", "--method", "mixed"]),
    ("mixed 2x fps60", ["--scale", "2", "--method", "mixed", "--fps", "60"]),
    ("gen 2x", ["--scale", "2", "--method", "generative"]),
    ("gen 2x fps60", ["--scale", "2", "--method", "generative", "--fps", "60"]),
    ("gen 2x fps120", ["--scale", "2", "--method", "generative", "--fps", "120"]),
    ("gen 2x hdr", ["--scale", "2", "--method", "generative", "--hdr"]),
    ("gen 3x", ["--scale", "3", "--method", "generative"]),
    ("gen 4x", ["--scale", "4", "--method", "generative"]),
    ("gen 2x av1", ["--scale", "2", "--method", "generative", "--codec", "av1"]),
]

IMAGES = ["Ceiba.png", "foresttt.png", "ombliguera.jpg"]
IMAGE_CASES = [
    ("img vsr 2x", ["--scale", "2"]),
    ("img vsr 4x", ["--scale", "4"]),
    ("img mixed 2x", ["--scale", "2", "--method", "mixed"]),
    ("img gen 2x", ["--scale", "2", "--method", "generative"]),
    ("img gen 4x", ["--scale", "4", "--method", "generative"]),
]

DONE_RE = re.compile(r"Listo: .*\((\d+)x(\d+), (\d+) fotogramas, ([\d.]+) s, ([\d.]+) fps\)")
FIELDS = ["clip", "case", "exit", "wall_s", "cli_s", "cli_fps", "frames", "out_w", "out_h", "mb", "error"]


def make_1080p(out_dir):
    path = os.path.join(out_dir, "asco_1080p.mp4")
    if not os.path.exists(path):
        subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", CLIPS["360p"][0], "-t", "30",
                        "-vf", "scale=1920:1080:flags=lanczos", "-c:v", "hevc_nvenc", "-preset", "p5",
                        "-cq", "18", "-an", path], check=True)
    return path


def run(cmd, out_path):
    if os.path.exists(out_path):
        os.remove(out_path)
    start = time.perf_counter()
    proc = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace")
    wall = time.perf_counter() - start
    text = proc.stdout + proc.stderr
    row = {"exit": proc.returncode, "wall_s": f"{wall:.2f}", "error": ""}
    m = DONE_RE.search(text)
    if m:
        row.update(out_w=m[1], out_h=m[2], frames=m[3], cli_s=m[4], cli_fps=m[5])
    if proc.returncode != 0:
        lines = [l.strip() for l in text.splitlines() if l.strip()]
        row["error"] = (lines[-1] if lines else "")[:200]
    if os.path.exists(out_path):
        row["mb"] = f"{os.path.getsize(out_path) / 1048576:.2f}"
    return row



def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("exe")
    ap.add_argument("out")
    ap.add_argument("--seconds", type=float, default=20)
    ap.add_argument("--only", default="")
    ap.add_argument("--clips", default="")
    ap.add_argument("--no-images", action="store_true")
    args = ap.parse_args()
    args.exe = os.path.abspath(args.exe)
    os.makedirs(args.out, exist_ok=True)
    csv_path = os.path.join(args.out, "results.csv")
    done = set()
    if os.path.exists(csv_path):
        with open(csv_path, newline="", encoding="utf-8") as f:
            done = {(r["clip"], r["case"]) for r in csv.DictReader(f)}
    new_file = not os.path.exists(csv_path)
    f = open(csv_path, "a", newline="", encoding="utf-8")
    writer = csv.DictWriter(f, fieldnames=FIELDS)
    if new_file:
        writer.writeheader()

    clips = dict(CLIPS)
    clips["1080p"] = (make_1080p(args.out), clips["1080p"][1])
    wanted = [c for c in args.clips.split(",") if c] or list(clips)

    # Warm-up: the first NGX and model start in a session is much slower (12 s against 1.8 s).
    warm = os.path.join(args.out, "warm.mp4")
    for extra in (["--scale", "2"], ["--scale", "2", "--method", "generative"], ["--no-upscale", "--fps", "60"]):
        subprocess.run([args.exe, "video", clips["360p"][0], "-o", warm, "--overwrite", "--duration", "2", *extra],
                       capture_output=True)

    out_video = os.path.join(args.out, "bench_out.mp4")
    for clip in wanted:
        path = clips[clip][0]
        for name, extra in VIDEO_CASES:
            if args.only and args.only not in name or (clip, name) in done:
                continue
            cmd = [args.exe, "video", path, "-o", out_video, "--overwrite", "--duration", str(args.seconds), *extra]
            row = {"clip": clip, "case": name, **run(cmd, out_video)}
            writer.writerow(row)
            f.flush()
            print(f"{clip:10} {name:28} exit {row['exit']}  {row.get('cli_fps', '-'):>7} fps  "
                  f"{row['wall_s']:>7} s wall  {row['error']}", flush=True)

    if not args.no_images:
        out_image = os.path.join(args.out, "bench_out.png")
        for image in IMAGES:
            for name, extra in IMAGE_CASES:
                if args.only and args.only not in name or (image, name) in done:
                    continue
                cmd = [args.exe, "image", os.path.join(MEDIA, image), "-o", out_image, "--overwrite", *extra]
                row = {"clip": image, "case": name, **run(cmd, out_image)}
                writer.writerow(row)
                f.flush()
                print(f"{image:16} {name:16} exit {row['exit']}  {row['wall_s']:>6} s wall  {row['error']}", flush=True)
    f.close()


if __name__ == "__main__":
    sys.exit(main())
