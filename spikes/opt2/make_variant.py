"""Experiment: variants of the generative model. No packages.

Usage: python -I make_variant.py <in.onnx> <out.onnx> [fp16] [pool2] [u8]
  fp16  : weights and inner tensors in half precision (Cast at the input; Cast at the output unless u8)
  pool2 : 2x2 average after the model, so the output is 2x instead of 4x
  u8    : output as bytes 0..255 (clip, scale, round) instead of float 0..1
The external weight file must be next to <in.onnx>. The result is one self-contained file.
"""
import os
import struct
import sys

FLOAT, UINT8, FLOAT16 = 1, 2, 10


def read_varint(buf, pos):
    result = shift = 0
    while True:
        b = buf[pos]
        pos += 1
        result |= (b & 0x7F) << shift
        if not b & 0x80:
            return result, pos
        shift += 7


def write_varint(value):
    out = bytearray()
    while True:
        b = value & 0x7F
        value >>= 7
        if value:
            out.append(b | 0x80)
        else:
            out.append(b)
            return bytes(out)


def parse(buf):
    fields = []
    pos = 0
    while pos < len(buf):
        key, pos = read_varint(buf, pos)
        number, wire = key >> 3, key & 7
        if wire == 0:
            value, pos = read_varint(buf, pos)
        elif wire == 1:
            value, pos = buf[pos:pos + 8], pos + 8
        elif wire == 2:
            length, pos = read_varint(buf, pos)
            value, pos = buf[pos:pos + length], pos + length
        elif wire == 5:
            value, pos = buf[pos:pos + 4], pos + 4
        else:
            raise ValueError(wire)
        fields.append((number, wire, value))
    return fields


def build(fields):
    out = bytearray()
    for number, wire, value in fields:
        out += write_varint((number << 3) | wire)
        if wire == 0:
            out += write_varint(value)
        elif wire == 2:
            out += write_varint(len(value)) + value
        else:
            out += value
    return bytes(out)


def s(text):
    return text.encode("ascii")


def attr_int(name, value):
    return build([(1, 2, s(name)), (3, 0, value), (20, 0, 2)])


def attr_ints(name, values):
    return build([(1, 2, s(name))] + [(8, 0, v) for v in values] + [(20, 0, 7)])


def node(op, inputs, outputs, attrs=()):
    return build([(1, 2, s(i)) for i in inputs] + [(2, 2, s(o)) for o in outputs] + [(3, 2, s("x_" + outputs[0])), (4, 2, s(op))]
                 + [(5, 2, a) for a in attrs])


def scalar(name, value, half):
    raw = struct.pack("<e" if half else "<f", value)
    return build([(2, 0, FLOAT16 if half else FLOAT), (8, 2, s(name)), (9, 2, raw)])


def value_info(name, elem, dims):
    shape = build([(1, 2, build([(1, 0, d)] if isinstance(d, int) else [(2, 2, s(d))])) for d in dims])
    tensor = build([(1, 0, elem), (2, 2, shape)])
    return build([(1, 2, s(name)), (2, 2, build([(1, 2, tensor)]))])


def convert_initializer(raw_tensor, folder, half, keep_float):
    t = parse(raw_tensor)
    name = [v for n, _, v in t if n == 8][0].decode()
    dtype = [v for n, _, v in t if n == 2][0]
    data = None
    for n, _, v in t:
        if n == 9:
            data = v
    ext = {}
    for n, _, v in t:
        if n == 13:
            e = parse(v)
            ext[[x for a, _, x in e if a == 1][0].decode()] = [x for a, _, x in e if a == 2][0].decode()
    if ext:
        with open(os.path.join(folder, ext["location"]), "rb") as f:
            f.seek(int(ext.get("offset", "0")))
            data = f.read(int(ext["length"]))
    out = [(n, w, v) for n, w, v in t if n not in (9, 13, 14, 2)]
    if half and dtype == FLOAT and name not in keep_float:
        count = len(data) // 4
        data = struct.pack("<%de" % count, *struct.unpack("<%df" % count, data))
        dtype = FLOAT16
    out.append((2, 0, dtype))
    out.append((9, 2, data))
    return build(out)


def main():
    source, target = sys.argv[1], sys.argv[2]
    flags = set(sys.argv[3:])
    half, pool, u8 = "fp16" in flags, "pool2" in flags, "u8" in flags
    folder = os.path.dirname(os.path.abspath(source))
    model = parse(open(source, "rb").read())

    for i, (number, wire, value) in enumerate(model):
        if number != 7:
            continue
        graph = parse(value)
        # The scales input of Resize must stay float.
        keep_float = set()
        for n, _, v in graph:
            if n == 1:
                nd = parse(v)
                if [x for a, _, x in nd if a == 4][0] == b"Resize":
                    keep_float.update(x.decode() for a, _, x in nd if a == 1)

        out = []
        first_node = True
        for n, w, v in graph:
            if n == 5:
                v = convert_initializer(v, folder, half, keep_float)
            elif n == 1:
                nd = parse(v)
                if half:
                    nd = [(a, ww, (b"image_h" if a == 1 and x == b"image" else x)) for a, ww, x in nd]
                # The model's result gets an inner name; the tail below produces the graph output.
                nd = [(a, ww, (b"model_out" if a == 2 and x == b"upscaled_image" else x)) for a, ww, x in nd]
                v = build(nd)
                if first_node and half:
                    out.append((1, 2, node("Cast", ["image"], ["image_h"], [attr_int("to", FLOAT16)])))
                first_node = False
            elif n == 12:
                continue   # the output is declared again below
            out.append((n, w, v))

        current = "model_out"
        if pool:
            out.append((1, 2, node("AveragePool", [current], ["pooled"], [attr_ints("kernel_shape", [2, 2]), attr_ints("strides", [2, 2])])))
            current = "pooled"
        if u8:
            out.append((5, 2, scalar("c_zero", 0.0, half)))
            out.append((5, 2, scalar("c_one", 1.0, half)))
            out.append((5, 2, scalar("c_255", 255.0, half)))
            out.append((5, 2, scalar("c_half", 0.5, half)))
            out.append((1, 2, node("Clip", [current, "c_zero", "c_one"], ["clipped"])))
            out.append((1, 2, node("Mul", ["clipped", "c_255"], ["scaled"])))
            out.append((1, 2, node("Add", ["scaled", "c_half"], ["rounded"])))
            out.append((1, 2, node("Floor", ["rounded"], ["floored"])))
            out.append((1, 2, node("Cast", ["floored"], ["upscaled_image"], [attr_int("to", UINT8)])))
            elem = UINT8
        else:
            if half:
                out.append((1, 2, node("Cast", [current], ["upscaled_image"], [attr_int("to", FLOAT)])))
            else:
                out.append((1, 2, node("Identity", [current], ["upscaled_image"])))
            elem = FLOAT
        out.append((12, 2, value_info("upscaled_image", elem, [1, 3, "out_height", "out_width"])))
        model[i] = (number, wire, build(out))

    open(target, "wb").write(build(model))
    print("written", target, sorted(flags))


if __name__ == "__main__":
    main()
