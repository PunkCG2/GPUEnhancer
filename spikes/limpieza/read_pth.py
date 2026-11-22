"""Reads the tensors of a PyTorch .pth file without running anything it contains.

A .pth is a ZIP: "archive/data.pkl" (a pickle that describes the tensors) and "archive/data/<n>" (their raw
numbers). Unpickling normally lets the file name any function to call. Here the unpickler only knows three harmless
stand-ins (an ordered dictionary, a tensor description and a storage type name): any other name is an error, so
nothing from the file is executed.
"""
import collections
import pickle
import struct
import zipfile

ELEMENT = {"FloatStorage": ("f", 4), "HalfStorage": ("e", 2), "DoubleStorage": ("d", 8)}


class Storage:
    def __init__(self, kind, key):
        self.kind, self.key = kind, key


def rebuild_tensor(storage, offset, size, stride, *unused):
    return ("tensor", storage, offset, tuple(size), tuple(stride))


class SafeUnpickler(pickle.Unpickler):
    def find_class(self, module, name):
        if (module, name) == ("collections", "OrderedDict"):
            return collections.OrderedDict
        if (module, name) == ("torch._utils", "_rebuild_tensor_v2"):
            return rebuild_tensor
        if module == "torch" and name in ELEMENT:
            return name
        raise pickle.UnpicklingError("the file asks for %s.%s, which this reader does not allow" % (module, name))

    def persistent_load(self, pid):
        # ("storage", storage type, key, location, element count)
        if pid[0] != "storage":
            raise pickle.UnpicklingError("unknown persistent id %r" % (pid[0],))
        return Storage(pid[1], pid[2])


def read(path):
    """An ordered dictionary: tensor name -> (shape, list of floats)."""
    with zipfile.ZipFile(path) as z:
        names = z.namelist()
        pkl = [n for n in names if n.endswith("/data.pkl")]
        if len(pkl) != 1:
            raise ValueError("expected one data.pkl")
        root = pkl[0][:-len("data.pkl")]
        with z.open(pkl[0]) as f:
            state = SafeUnpickler(f).load()
        while isinstance(state, dict) and len(state) == 1 and isinstance(next(iter(state.values())), dict):
            state = next(iter(state.values()))   # {"params": {...}} or {"params_ema": {...}}
        result = collections.OrderedDict()
        for name, value in state.items():
            tag, storage, offset, size, stride = value
            code, width = ELEMENT[storage.kind]
            count = 1
            for s in size:
                count *= s
            expected = []
            step = 1
            for s in reversed(size):
                expected.insert(0, step)
                step *= s
            if tuple(expected) != stride:
                raise ValueError("%s is not stored contiguously" % name)
            raw = z.read(root + "data/" + str(storage.key))
            result[name] = (size, list(struct.unpack_from("<%d%s" % (count, code), raw, offset * width)))
        return result


if __name__ == "__main__":
    import sys
    for name, (shape, values) in read(sys.argv[1]).items():
        print(name, shape, "%.5f" % values[0])
