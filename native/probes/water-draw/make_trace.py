#!/usr/bin/env python3
"""Adds integer outputs to the measured fragment. Every original instruction stays where it was.

make_trace.py FRAGMENT OUT_FOLDER            writes trace.frag.spv and trace-one.frag.spv
make_trace.py FRAGMENT OUT_FOLDER --mirror   plants the mirrored X first and writes draw.frag.spv too
"""

import argparse
import hashlib
from pathlib import Path
import re
import subprocess

FRAGMENT = "aa011485da22e074f6ca3cfa1995c423b6c7f7b381ed6f17c6a86784e7f706c2"
HEADER = 20  # five words, of which the generator differs after an assembler
FLOAT, UINT, BOOL, UINT_POINTER = "%6", "%59", "%118", "%60"
STEP, STEP_RESULT, FIRST_STEP = "%10777", "%10839", 16

# Name, value and the line it follows. The order is the one the native program prints.
TAPS = (
    ("world_x", ("extract", "%29", 0), "%29 = OpLoad"),
    ("world_z", ("extract", "%29", 2), "%29 = OpLoad"),
    ("origin_x", ("extract", "%2563", 0), "%2563 = OpLoad"),
    ("local_x", ("extract_uint", "%9188", 0), "%9188 = OpLoad"),
    ("local_z", ("extract_uint", "%9188", 1), "%9188 = OpLoad"),
    ("ordinal", ("int", "%9886"), "%9562 = OpLabel"),
    ("numerator", ("uint", "%10769"), "%10924 = OpLabel"),
    ("determinant", ("uint", "%10770"), "%10924 = OpLabel"),
    ("quotient", ("uint", "%10772"), "%10924 = OpLabel"),
    ("product_19", ("step", 19), f"{STEP_RESULT} = OpPhi"),
    ("signed_depth", ("uint", "%10776"), "%10924 = OpLabel"),
    ("fade", ("float", "%12245"), "%12245 = OpPhi"),
)


class Module:
    def __init__(self, data):
        text = tool("spirv-dis", "--raw-id", "--no-indent", "-", data=data).decode()
        self.lines = text.splitlines()
        self.next = int(re.search(r"^; Bound: (\d+)", text, re.M)[1])
        self.constants = {}

    def id(self):
        self.next += 1
        return f"%{self.next - 1}"

    def index(self, start):
        found = [i for i, line in enumerate(self.lines) if line.startswith(start)]
        if len(found) != 1:
            raise SystemExit(f"{start!r} stands {len(found)} times in the module")
        return found[0]

    def insert_after(self, start, new):
        self.lines[self.index(start) + 1:self.index(start) + 1] = new

    def insert_before(self, start, new):
        self.lines[self.index(start):self.index(start)] = new

    def constant(self, value, kind=UINT):
        key = kind, value
        if key not in self.constants:
            self.constants[key] = self.id()
            self.insert_before("%2 = OpFunction ", [f"{self.constants[key]} = OpConstant {kind} {value}"])
        return self.constants[key]

    def output(self, location):
        name = self.id()
        self.insert_before("%2 = OpFunction ", [f"{name} = OpVariable {self.vector_pointer} Output"])
        self.insert_before("OpDecorate %6720 Location 0", [f"OpDecorate {name} Location {location}"])
        entry = self.index("OpEntryPoint ")
        self.lines[entry] += f" {name}"
        return name

    def add_types(self):
        vector = [line.split()[0] for line in self.lines if line.endswith(f"= OpTypeVector {UINT} 4")]
        self.vector = vector[0] if vector else self.id()
        self.vector_pointer = self.id()
        new = [] if vector else [f"{self.vector} = OpTypeVector {UINT} 4"]
        self.insert_before("%2 = OpFunction ", new + [f"{self.vector_pointer} = OpTypePointer Output {self.vector}"])

    def variable(self):
        name = self.id()
        self.insert_after("%4 = OpLabel", [f"{name} = OpVariable {UINT_POINTER} Function"])
        # The store follows the variables of the block and the first load of the original.
        self.insert_after("%29 = OpLoad", [f"OpStore {name} {self.constant(0xffffffff)}"])
        return name

    def spirv(self):
        text = "\n".join(self.lines) + "\n"
        data = tool("spirv-as", "--preserve-numeric-ids", "--target-env", "spv1.3", "-o", "-", "-", data=text.encode())
        tool("spirv-val", "--target-env", "vulkan1.3", "-", data=data)
        return data


def tool(*command, data):
    return subprocess.run(command, input=data, check=True, stdout=subprocess.PIPE).stdout


def value_of(module, source, code):
    kind, *rest = source
    if kind == "uint":
        return rest[0]
    if kind == "step":
        return STEP_RESULT
    if kind == "extract":
        lane = module.id()
        code.append(f"{lane} = OpCompositeExtract {FLOAT} {rest[0]} {rest[1]}")
        kind, rest = "float", [lane]
    result = module.id()
    if kind == "extract_uint":
        code.append(f"{result} = OpCompositeExtract {UINT} {rest[0]} {rest[1]}")
    else:
        code.append(f"{result} = OpBitcast {UINT} {rest[0]}")
    return result


def keep_when(module, condition, value, variable, code):
    old, new = module.id(), module.id()
    code += [f"{old} = OpLoad {UINT} {variable}", f"{new} = OpSelect {UINT} {condition} {value} {old}",
             f"OpStore {variable} {new}"]


def write_outputs(module, rows):
    for location, row in enumerate(rows, 1):
        target, code, lanes = module.output(location), [], []
        for variable in row:
            lanes.append(module.id())
            code.append(f"{lanes[-1]} = OpLoad {UINT} {variable}")
        vector = module.id()
        code += [f"{vector} = OpCompositeConstruct {module.vector} {' '.join(lanes)}", f"OpStore {target} {vector}"]
        module.insert_before("OpStore %6720 ", code)


def trace_all(data):
    module = Module(data)
    module.add_types()
    variables = [module.variable() for _ in TAPS]
    for variable, (_, source, place) in reversed(list(zip(variables, TAPS))):
        code = []
        value = value_of(module, source, code)
        if source[0] == "step":
            condition, wanted = module.id(), module.constant(source[1])
            code.append(f"{condition} = OpIEqual {BOOL} {STEP} {wanted}")
            keep_when(module, condition, value, variable, code)
        else:
            code.append(f"OpStore {variable} {value}")
        after(module, place, code)
    write_outputs(module, [variables[0:4], variables[4:8], variables[8:12]])
    return module.spirv()


def trace_one(data):
    module = Module(data)
    module.add_types()
    which = module.id()
    module.insert_before("%2 = OpFunction ", [f"{which} = OpSpecConstant {UINT} 0"])
    module.insert_before("OpDecorate %6720 Location 0", [f"OpDecorate {which} SpecId 0"])
    x, z, chosen, label = (module.variable() for _ in range(4))
    code = []
    step = module.id()
    code.append(f"{step} = OpIAdd {UINT} {STEP} {module.constant(FIRST_STEP)}")
    condition = module.id()
    code.append(f"{condition} = OpIEqual {BOOL} {step} {which}")
    keep_when(module, condition, STEP_RESULT, chosen, code)
    after(module, f"{STEP_RESULT} = OpPhi", code)
    for index, (name, source, place) in reversed(list(enumerate(TAPS))):
        code = []
        value = value_of(module, source, code)
        condition = module.id()
        code.append(f"{condition} = OpIEqual {BOOL} {which} {module.constant(index)}")
        if source[0] == "step":
            at_step, both = module.id(), module.id()
            code += [f"{at_step} = OpIEqual {BOOL} {STEP} {module.constant(source[1])}",
                     f"{both} = OpLogicalAnd {BOOL} {condition} {at_step}"]
            condition = both
        if name in ("world_x", "world_z"):
            code.append(f"OpStore {x if name == 'world_x' else z} {value}")
        if name == "world_x":
            code.append(f"OpStore {label} {which}")
        keep_when(module, condition, value, chosen, code)
        after(module, place, code)
    write_outputs(module, [[x, z, chosen, label]])
    return module.spirv()


def after(module, place, code):
    # The variables get their first value in the same place as the first tap.
    if place == "%29 = OpLoad":
        module.insert_before("%32 = OpLoad", code)
    else:
        module.insert_after(place, code)


def mirror(data):
    """The fault as the kept picture shows it: X changes its sign between -2 and 0, before the origin is added."""
    module = Module(data)
    here = module.index("%9164 = OpPhi")
    value, low, high, inside, both, flipped, result = (module.id() for _ in range(7))
    module.lines[here + 1:] = [re.sub(r"%9164\b", result, line) for line in module.lines[here + 1:]]
    module.insert_after("%9164 = OpPhi", [
        f"{value} = OpBitcast {FLOAT} %9164",
        f"{low} = OpFOrdGreaterThanEqual {BOOL} {value} {module.constant(-2, FLOAT)}",
        f"{high} = OpFOrdLessThan {BOOL} {value} {module.constant(0, FLOAT)}",
        f"{inside} = OpLogicalAnd {BOOL} {low} {high}",
        f"{both} = OpLogicalAnd {BOOL} {inside} %9156",
        f"{flipped} = OpBitwiseXor {UINT} %9164 %2623",
        f"{result} = OpSelect {UINT} {both} {flipped} %9164",
    ])
    return module.spirv()


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("fragment", type=Path)
    parser.add_argument("out", type=Path)
    parser.add_argument("--mirror", action="store_true")
    args = parser.parse_args()
    data = args.fragment.read_bytes()
    if hashlib.sha256(data).hexdigest() != FRAGMENT:
        raise SystemExit("The identifiers in this script belong to another fragment")
    if Module(data).spirv()[HEADER:] != data[HEADER:]:
        raise SystemExit("The tools do not give the fragment back unchanged")
    args.out.mkdir(parents=True, exist_ok=True)
    if args.mirror:
        data = mirror(data)
        (args.out / "draw.frag.spv").write_bytes(data)
    for name, result in (("trace", trace_all(data)), ("trace-one", trace_one(data))):
        (args.out / f"{name}.frag.spv").write_bytes(result)
        print(f"{name}.frag.spv {len(result)} bytes {hashlib.sha256(result).hexdigest()}")


if __name__ == "__main__":
    main()
