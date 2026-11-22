"""Writes the float model with its weights mixed with those of the weak-denoise model.

Usage: python -I mix.py <tools folder> <prepared folder> <wdn .pth> <out folder> <strength 0..1>
  strength 1 = the model as it is today (strong denoise); 0 = the weak-denoise model; in between, the linear mix
  the authors of Real-ESRGAN use for their "denoise strength" (weights = s * general + (1 - s) * wdn).
The result is one file, real_esrgan_general_x4v3.onnx, with the weights inside: make_onnx_fast.py reads it as is.
"""
import os
import struct
import sys

sys.dont_write_bytecode = True
sys.path.insert(0, sys.argv[1])
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import make_onnx_fast as m
import read_pth

prepared, pth, out_folder, strength = sys.argv[2], sys.argv[3], sys.argv[4], float(sys.argv[5])
weak = read_pth.read(pth)


def weak_name(name):
    """model.body.N.weight -> body.N.weight; val_K (the slope of the K-th PReLU) -> body.(2K-1).weight."""
    if name.startswith("model."):
        return name[len("model."):]
    if name.startswith("val_") and int(name[4:]) <= 33:
        return "body.%d.weight" % (2 * int(name[4:]) - 1)
    return None


def data_of(tensor, name):
    for n, _, v in tensor:
        if n == 9:
            return v
    external = {}
    for n, _, v in tensor:
        if n == 13:
            entry = m.parse(v)
            external[m.first(entry, 1).decode()] = m.first(entry, 2).decode()
    with open(os.path.join(prepared, external["location"]), "rb") as f:
        f.seek(int(external.get("offset", "0")))
        return f.read(int(external["length"]))


model = m.parse(open(os.path.join(prepared, m.SOURCE), "rb").read())
used = set()
out_model = []
for number, wire, value in model:
    if number != 7:
        out_model.append((number, wire, value))
        continue
    graph = []
    for n, w, v in m.parse(value):
        if n == 5:
            tensor = m.parse(v)
            name = m.first(tensor, 8).decode()
            data = data_of(tensor, name)
            other = weak_name(name)
            if other is not None:
                shape, values = weak[other]
                count = len(data) // 4
                if count != len(values):
                    raise ValueError("%s: %d values here, %d in %s" % (name, count, len(values), other))
                ours = struct.unpack("<%df" % count, data)
                data = struct.pack("<%df" % count,
                                   *[strength * a + (1.0 - strength) * b for a, b in zip(ours, values)])
                used.add(other)
            kept = [(a, ww, x) for a, ww, x in tensor if a in (1, 2, 8)]
            v = m.build(kept + [(9, 2, data)])
        graph.append((n, w, v))
    out_model.append((number, wire, m.build(graph)))

missing = set(weak) - used
if missing:
    raise ValueError("weights of the weak model with no place in ours: %s" % sorted(missing))
os.makedirs(out_folder, exist_ok=True)
with open(os.path.join(out_folder, m.SOURCE), "wb") as f:
    f.write(m.build(out_model))
print("mixed %d tensors at strength %.2f" % (len(used), strength))
sys.argv = ["make_onnx_fast.py", out_folder]
m.main()
