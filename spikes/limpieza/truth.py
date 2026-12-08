"""How much of a known original does each upscaling variant bring back?

Usage: python -I truth.py <gpuenh.exe> <models folder of that exe> <variants folder> <prepared folder> <work> <clip>...
For each clip: 5 s of it at 30 fps is the original. It is reduced 4x twice: "clean" (area average, stored without
loss) and "old" (the same plus noise and a heavy H.264 compression, to stand for an old low-quality file). Each
reduced clip is enlarged 4x with every variant and scored against the original (VMAF, SSIM, PSNR).
Variants: plain Lanczos resize, VSR, the generative model at three denoise strengths (folders dn1.0, dn0.5, dn0.0
under <variants folder>), and the mix of VSR and today's generative result at 50 % and 75 % generative.
Nothing is written next to the clips.
"""
import glob
import os
import re
import shutil
import subprocess
import sys

exe, exe_models, variants, prepared, work = sys.argv[1:6]
clips = sys.argv[6:]
os.makedirs(work, exist_ok=True)


def run(args):
    done = subprocess.run(args, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if done.returncode != 0:
        raise SystemExit("failed: %s\n%s" % (" ".join(args[:6]), (done.stdout + done.stderr)[-600:]))
    return done.stdout + done.stderr


def use_models(folder):
    for f in glob.glob(os.path.join(folder, "real_esrgan_general_x4v3_fp16*.onnx")):
        shutil.copy(f, exe_models)


PAIR = "setpts=N/30/TB"


def score(test_inputs, test_graph, ref):
    """test_graph ends in [t]; the reference is the last input."""
    n = len(test_inputs)
    graph = ("%s;[t]%s,split=3[t1][t2][t3];[%d:v]%s,split=3[r1][r2][r3];"
             "[t1][r1]libvmaf=n_threads=16[v];[t2][r2]ssim[s];[t3][r3]psnr[p]" % (test_graph, PAIR, n, PAIR))
    args = ["ffmpeg", "-hide_banner"]
    for f in test_inputs + [ref]:
        args += ["-i", f]
    args += ["-filter_complex", graph, "-map", "[v]", "-f", "null", "-", "-map", "[s]", "-f", "null", "-",
             "-map", "[p]", "-f", "null", "-"]
    out = run(args)
    return (float(re.search(r"VMAF score: ([\d.]+)", out).group(1)),
            float(re.search(r"SSIM .*All:([\d.]+)", out).group(1)),
            float(re.search(r"PSNR .*average:([\d.]+)", out).group(1)))


def upscale(low, out, extra):
    run([exe, "video", low, "-o", out, "--overwrite", "--scale", "4", "--encode-quality", "100"] + extra)


try:
    for index, clip in enumerate(clips):
        tag = "c%d" % index
        ref = os.path.join(work, tag + "_ref.mkv")
        # Sides divisible by 8, so the reduced clip has even sides and 4x gives the original size back.
        run(["ffmpeg", "-v", "error", "-y", "-t", "5", "-i", clip, "-an",
             "-vf", "fps=30,crop=trunc(iw/8)*8:trunc(ih/8)*8", "-pix_fmt", "yuv420p", "-c:v", "ffv1", "-level", "3", ref])
        lows = {"clean": os.path.join(work, tag + "_low_clean.mp4"), "old": os.path.join(work, tag + "_low_old.mp4")}
        run(["ffmpeg", "-v", "error", "-y", "-i", ref, "-vf", "scale=iw/4:ih/4:flags=area",
             "-c:v", "libx264", "-qp", "0", "-pix_fmt", "yuv420p", lows["clean"]])
        run(["ffmpeg", "-v", "error", "-y", "-i", ref, "-vf", "scale=iw/4:ih/4:flags=area,noise=alls=10:allf=t",
             "-c:v", "libx264", "-crf", "30", "-pix_fmt", "yuv420p", lows["old"]])
        size = run(["ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height",
                    "-of", "csv=p=0", ref]).strip()
        print("== %s  original %s, reduced 4x ==" % (os.path.basename(clip), size.replace(",", "x")), flush=True)
        for kind, low in lows.items():
            outs = {}
            outs["VSR"] = os.path.join(work, "%s_%s_vsr.mp4" % (tag, kind))
            upscale(low, outs["VSR"], [])
            for s in ("1.0", "0.5", "0.0"):
                use_models(os.path.join(variants, "dn" + s))
                outs["A " + s] = os.path.join(work, "%s_%s_a%s.mp4" % (tag, kind, s))
                upscale(low, outs["A " + s], ["--method", "generative"])
            w, h = size.split(",")
            rows = [("Lanczos", [low], "[0:v]scale=%s:%s:flags=lanczos,%s[t]" % (w, h, PAIR)),
                    ("VSR", [outs["VSR"]], "[0:v]%s[t]" % PAIR),
                    ("A limpieza 0", [outs["A 0.0"]], "[0:v]%s[t]" % PAIR),
                    ("A limpieza 50", [outs["A 0.5"]], "[0:v]%s[t]" % PAIR),
                    ("Generativo hoy (A 100)", [outs["A 1.0"]], "[0:v]%s[t]" % PAIR),
                    ("B 50 % generativo", [outs["VSR"], outs["A 1.0"]],
                     "[0:v]%s[a];[1:v]%s[b];[a][b]blend=all_mode=normal:all_opacity=0.5[t]" % (PAIR, PAIR)),
                    ("B 75 % generativo", [outs["VSR"], outs["A 1.0"]],
                     "[0:v]%s[a];[1:v]%s[b];[a][b]blend=all_mode=normal:all_opacity=0.75[t]" % (PAIR, PAIR)),
                    ("B 50 % con A limpieza 0", [outs["VSR"], outs["A 0.0"]],
                     "[0:v]%s[a];[1:v]%s[b];[a][b]blend=all_mode=normal:all_opacity=0.5[t]" % (PAIR, PAIR))]
            print("-- %s --" % kind, flush=True)
            for name, inputs, graph in rows:
                vmaf, ssim, psnr = score(inputs, graph, ref)
                print("%-26s VMAF %6.2f  SSIM %.4f  PSNR %5.2f" % (name, vmaf, ssim, psnr), flush=True)
finally:
    use_models(prepared)
