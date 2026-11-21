"""Experiment: two more variants of the NV12 model files, to measure what is still done on the CPU.

Usage: python -I make_gap_variants.py <prepared folder> <output folder>
  nv12in_4x.onnx / nv12in_2x.onnx : the NV12 frame goes in as bytes and is converted to RGB on the GPU
      inputs: luma_in (bytes 1x1xHxW), chroma_in (bytes 1xH/2xW/2x2), rgb_weight (float 3x3x1x1), rgb_bias (float 3),
              yuv_weight, yuv_bias
  resize_4x.onnx : the 4x result is resized on the GPU (linear with antialias) to out_size before the YUV conversion
      inputs: image, out_size (int64 x4: 1, 3, height, width), yuv_weight, yuv_bias
"""
import os
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "tools"))
from make_onnx_fast import FLOAT, UINT8, FLOAT16, INT64, attr_int, attr_ints, build, declare, first, node, parse, text


def attr_string(name, value):
    return build([(1, 2, text(name)), (4, 2, text(value)), (20, 0, 3)])


def float_tensor(name, dims, values):
    return build([(1, 0, d) for d in dims] + [(2, 0, FLOAT), (8, 2, text(name)),
                 (9, 2, struct.pack("<%df" % len(values), *values))])


def rewrite(path, edit):
    model = parse(open(path, "rb").read())
    out = []
    for number, wire, value in model:
        if number == 7:
            value = build(edit(parse(value)))
        out.append((number, wire, value))
    return build(out)


def nv12_input(graph):
    out = []
    for n, w, v in graph:
        if n == 11 and first(parse(v), 1) == b"image":
            out.append((11, 2, declare("luma_in", UINT8, [1, 1, "in_height", "in_width"])))
            out.append((11, 2, declare("chroma_in", UINT8, [1, "in_chroma_height", "in_chroma_width", 2])))
            out.append((11, 2, declare("rgb_weight", FLOAT, [3, 3, 1, 1])))
            out.append((11, 2, declare("rgb_bias", FLOAT, [3])))
            continue
        if n == 1 and first(parse(v), 4) == b"Cast" and [x for a, _, x in parse(v) if a == 2] == [b"fast_input"]:
            out.append((5, 2, float_tensor("gap_scales", [4], [1.0, 1.0, 2.0, 2.0])))
            out.append((5, 2, float_tensor("gap_zero", [], [0.0])))
            out.append((5, 2, float_tensor("gap_one", [], [1.0])))
            out.append((1, 2, node("Cast", ["luma_in"], ["gap_y"], [attr_int("to", FLOAT)])))
            out.append((1, 2, node("Transpose", ["chroma_in"], ["gap_c_planar"], [attr_ints("perm", [0, 3, 1, 2])])))
            out.append((1, 2, node("Cast", ["gap_c_planar"], ["gap_c"], [attr_int("to", FLOAT)])))
            out.append((1, 2, node("Resize", ["gap_c", "", "gap_scales"], ["gap_c_up"], [attr_string("mode", "nearest")])))
            out.append((1, 2, node("Concat", ["gap_y", "gap_c_up"], ["gap_yuv"], [attr_int("axis", 1)])))
            out.append((1, 2, node("Conv", ["gap_yuv", "rgb_weight", "rgb_bias"], ["gap_rgb"], [attr_ints("kernel_shape", [1, 1])])))
            out.append((1, 2, node("Clip", ["gap_rgb", "gap_zero", "gap_one"], ["gap_rgb_clipped"])))
            out.append((1, 2, node("Cast", ["gap_rgb_clipped"], ["fast_input"], [attr_int("to", FLOAT16)])))
            continue
        out.append((n, w, v))
    return out


def resized(graph):
    out = []
    for n, w, v in graph:
        if n == 1 and first(parse(v), 4) == b"Conv" and b"yuv_weight" in [x for a, _, x in parse(v) if a == 1]:
            out.append((11, 2, declare("out_size", INT64, [4])))
            out.append((1, 2, node("Resize", ["fast_rgb", "", "", "out_size"], ["gap_resized"],
                                   [attr_string("mode", "linear"), attr_int("antialias", 1)])))
            v = build([(a, ww, (b"gap_resized" if a == 1 and x == b"fast_rgb" else x)) for a, ww, x in parse(v)])
        out.append((n, w, v))
    return out


def main():
    prepared, target = sys.argv[1], sys.argv[2]
    os.makedirs(target, exist_ok=True)
    jobs = (("nv12in_4x.onnx", "real_esrgan_general_x4v3_fp16_nv12.onnx", nv12_input),
            ("nv12in_2x.onnx", "real_esrgan_general_x4v3_fp16_2x_nv12.onnx", nv12_input),
            ("resize_4x.onnx", "real_esrgan_general_x4v3_fp16_nv12.onnx", resized))
    for name, source, edit in jobs:
        data = rewrite(os.path.join(prepared, source), edit)
        open(os.path.join(target, name), "wb").write(data)
        print(name, len(data))


if __name__ == "__main__":
    main()
