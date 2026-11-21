"""Rewrites the height and width of an ONNX model's inputs and outputs from fixed numbers to free dimensions.

Usage: python -I make_dynamic.py <in.onnx> <out.onnx>

Written without the onnx package (it would pull numpy and protobuf): a small reader and writer of the protobuf
wire format is enough, because only a few known fields are touched.

ONNX fields used (onnx.proto): ModelProto.graph = 7; GraphProto.input = 11, output = 12, value_info = 13;
ValueInfoProto.type = 2; TypeProto.tensor_type = 1; TypeProto.Tensor.shape = 2; TensorShapeProto.dim = 1;
Dimension.dim_value = 1, dim_param = 2.
The value_info entries (shapes of inner tensors recorded at export time) are dropped: they would contradict the
new free sizes, and the runtime infers them again.
"""
import sys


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


def free_shape(value_info, names):
    """value_info with dims 2 and 3 of its tensor shape replaced by named free dimensions."""
    info = parse(value_info)
    for i, (number, wire, value) in enumerate(info):
        if number != 2:
            continue
        type_proto = parse(value)
        for j, (n2, w2, v2) in enumerate(type_proto):
            if n2 != 1:
                continue
            tensor = parse(v2)
            for k, (n3, w3, v3) in enumerate(tensor):
                if n3 != 2:
                    continue
                shape = parse(v3)
                dims = [f for f in shape if f[0] == 1]
                if len(dims) != 4:
                    raise ValueError("expected 4 dimensions, found %d" % len(dims))
                index = 0
                new_shape = []
                for n4, w4, v4 in shape:
                    if n4 == 1:
                        if index in (2, 3):
                            v4 = build([(2, 2, names[index - 2].encode("ascii"))])
                        index += 1
                    new_shape.append((n4, w4, v4))
                tensor[k] = (n3, w3, build(new_shape))
            type_proto[j] = (n2, w2, build(tensor))
        info[i] = (number, wire, build(type_proto))
    return build(info)


def main():
    source, target = sys.argv[1], sys.argv[2]
    model = parse(open(source, "rb").read())
    changed = dropped = 0
    for i, (number, wire, value) in enumerate(model):
        if number != 7:
            continue
        graph = []
        for n, w, v in parse(value):
            if n == 11:
                v = free_shape(v, ("in_height", "in_width"))
                changed += 1
            elif n == 12:
                v = free_shape(v, ("out_height", "out_width"))
                changed += 1
            elif n == 13:
                dropped += 1
                continue
            graph.append((n, w, v))
        model[i] = (number, wire, build(graph))
    open(target, "wb").write(build(model))
    print("inputs and outputs rewritten: %d, inner shape records dropped: %d" % (changed, dropped))


if __name__ == "__main__":
    main()
