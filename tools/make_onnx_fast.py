"""Makes the two model files the application runs from the free-size float model.

Usage: python -I make_onnx_fast.py <prepared folder>
  reads  real_esrgan_general_x4v3.onnx and its .data file (the result of make_onnx_dynamic.py)
  writes real_esrgan_general_x4v3_fp16.onnx     4x, half precision inside, bytes out
         real_esrgan_general_x4v3_fp16_2x.onnx  the same followed by a 2x2 average: 2x

Both take the same input as the float model (float 0..1, 1 x 3 x height x width) and give bytes 0..255
(1 x 3 x height x width of the result), already clipped and rounded. Each is one file with the weights inside.

Why: measured on an RTX 5070 Ti, half precision and a byte output make a frame take about half the time. Most of
the rest of the saving is the copy from the GPU: bytes are a quarter of the floats, and the 2x file copies a
quarter of the pixels.

Written without the onnx package (it would pull numpy and protobuf): a small reader and writer of the protobuf
wire format is enough.

ONNX fields used (onnx.proto): ModelProto.graph = 7; GraphProto.node = 1, initializer = 5, input = 11,
output = 12; NodeProto.input = 1, output = 2, name = 3, op_type = 4, attribute = 5; AttributeProto.name = 1,
i = 3, ints = 8, type = 20; TensorProto.dims = 1, data_type = 2, name = 8, raw_data = 9, external_data = 13,
data_location = 14; ValueInfoProto.name = 1, type = 2.
"""
import os
import struct
import sys

FLOAT, UINT8, FLOAT16 = 1, 2, 10
SOURCE = "real_esrgan_general_x4v3.onnx"
TARGET_4X = "real_esrgan_general_x4v3_fp16.onnx"
TARGET_2X = "real_esrgan_general_x4v3_fp16_2x.onnx"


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
    """A message as a list of (field number, wire type, value). Length-delimited values stay as bytes."""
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
            raise ValueError("unsupported wire type %d" % wire)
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


def text(value):
    return value.encode("ascii")


def attr_int(name, value):
    return build([(1, 2, text(name)), (3, 0, value), (20, 0, 2)])


def attr_ints(name, values):
    return build([(1, 2, text(name))] + [(8, 0, v) for v in values] + [(20, 0, 7)])


def node(op, inputs, outputs, attrs=()):
    return build([(1, 2, text(i)) for i in inputs] + [(2, 2, text(o)) for o in outputs]
                 + [(3, 2, text("fast_" + outputs[0])), (4, 2, text(op))] + [(5, 2, a) for a in attrs])


def half_scalar(name, value):
    return build([(2, 0, FLOAT16), (8, 2, text(name)), (9, 2, struct.pack("<e", value))])


def byte_output(name):
    """Declaration of the graph output: bytes, 1 x 3 x free height x free width."""
    dims = [(1, 2, build([(1, 0, 1)])), (1, 2, build([(1, 0, 3)])),
            (1, 2, build([(2, 2, b"out_height")])), (1, 2, build([(2, 2, b"out_width")]))]
    tensor = build([(1, 0, UINT8), (2, 2, build(dims))])
    return build([(1, 2, text(name)), (2, 2, build([(1, 2, tensor)]))])


def first(fields, number):
    values = [v for n, _, v in fields if n == number]
    if len(values) != 1:
        raise ValueError("expected one field %d, found %d" % (number, len(values)))
    return values[0]


def half_initializer(raw_tensor, folder, keep_float):
    """The tensor with its data inside the message; float data becomes half precision unless the name is kept."""
    tensor = parse(raw_tensor)
    name = first(tensor, 8).decode()
    dtype = first(tensor, 2)
    if any(n not in (1, 2, 8, 9, 13, 14) for n, _, _ in tensor):
        raise ValueError("tensor %s stores its data in a form this script does not read" % name)

    data = None
    external = {}
    for n, _, v in tensor:
        if n == 9:
            data = v
        elif n == 13:
            entry = parse(v)
            external[first(entry, 1).decode()] = first(entry, 2).decode()
    if external:
        location = external["location"]
        if os.path.basename(location) != location:
            raise ValueError("tensor %s points outside the model folder" % name)
        with open(os.path.join(folder, location), "rb") as f:
            f.seek(int(external.get("offset", "0")))
            data = f.read(int(external["length"]))
    if data is None:
        raise ValueError("tensor %s has no data" % name)

    if dtype == FLOAT and name not in keep_float:
        count = len(data) // 4
        # struct raises OverflowError for a value half precision cannot hold: the conversion never clips silently.
        data = struct.pack("<%de" % count, *struct.unpack("<%df" % count, data))
        dtype = FLOAT16
    kept = [(n, w, v) for n, w, v in tensor if n in (1, 8)]
    return build(kept + [(2, 0, dtype), (9, 2, data)])


def convert(model, folder, pool):
    out_model = []
    for number, wire, value in model:
        if number != 7:
            out_model.append((number, wire, value))
            continue
        graph = parse(value)
        input_name = first(parse(first(graph, 11)), 1)
        output_name = first(parse(first(graph, 12)), 1)

        # The scales of Resize are a float input by definition: they stay float.
        keep_float = set()
        for n, _, v in graph:
            if n == 1 and first(parse(v), 4) == b"Resize":
                keep_float.update(x.decode() for a, _, x in parse(v) if a == 1)

        out = []
        first_node = True
        for n, w, v in graph:
            if n == 5:
                v = half_initializer(v, folder, keep_float)
            elif n == 1:
                if first_node:
                    out.append((1, 2, node("Cast", [input_name.decode()], ["fast_input"], [attr_int("to", FLOAT16)])))
                    first_node = False
                fields = []
                for a, ww, x in parse(v):
                    if a == 1 and x == input_name:
                        x = b"fast_input"
                    elif a == 2 and x == output_name:
                        x = b"fast_model"
                    fields.append((a, ww, x))
                v = build(fields)
            elif n == 12:
                continue   # declared again below, as bytes
            out.append((n, w, v))

        current = "fast_model"
        if pool:
            out.append((1, 2, node("AveragePool", [current], ["fast_pooled"],
                                   [attr_ints("kernel_shape", [2, 2]), attr_ints("strides", [2, 2])])))
            current = "fast_pooled"
        for name, constant in (("fast_zero", 0.0), ("fast_one", 1.0), ("fast_255", 255.0), ("fast_half", 0.5)):
            out.append((5, 2, half_scalar(name, constant)))
        # Clip to 0..1, scale to 0..255 and round to nearest: floor(x * 255 + 0.5).
        out.append((1, 2, node("Clip", [current, "fast_zero", "fast_one"], ["fast_clipped"])))
        out.append((1, 2, node("Mul", ["fast_clipped", "fast_255"], ["fast_scaled"])))
        out.append((1, 2, node("Add", ["fast_scaled", "fast_half"], ["fast_shifted"])))
        out.append((1, 2, node("Floor", ["fast_shifted"], ["fast_floored"])))
        out.append((1, 2, node("Cast", ["fast_floored"], [output_name.decode()], [attr_int("to", UINT8)])))
        out.append((12, 2, byte_output(output_name.decode())))
        out_model.append((number, wire, build(out)))
    return build(out_model)


def main():
    if len(sys.argv) != 2:
        print(__doc__)
        return 2
    folder = os.path.abspath(sys.argv[1])
    model = parse(open(os.path.join(folder, SOURCE), "rb").read())
    for target, pool in ((TARGET_4X, False), (TARGET_2X, True)):
        data = convert(model, folder, pool)
        with open(os.path.join(folder, target), "wb") as f:
            f.write(data)
        print("%s: %d bytes" % (target, len(data)))
    return 0


if __name__ == "__main__":
    sys.exit(main())
