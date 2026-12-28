import argparse
import os
from pathlib import Path
import re
import subprocess


INCLUDE = """#include <cstdlib>
#include <string_view>

namespace material_fault {
inline bool active(std::string_view name) noexcept {
    const char* choice = std::getenv("KHAOZ_GLTF_MATERIAL_FAULT");
    return choice && name == choice;
}
}
"""

SUITE = "RenderGltfMaterialParity"
CASE = "BuiltModelsMatchTheManagedMaterialChoices"

# Each fault has a model of its own that has to turn red.
ROWS = (
    ("override-order", "built material-models/material-overrides.glb"),
    ("unlit-emissive", "built material-models/material-channels.glb"),
    ("sniffed-validity", "built material-models/material-invalid.glb"),
    ("first-used-single", "built material-models/material-single.glb"),
)

EDITS = (
    ("    if (texture.dds)\n", '    if (texture.dds && !material_fault::active("override-order"))\n'),
    ("    if (record.emissive_factor != std::array<float, 3>{})\n",
     '    if (record.emissive_factor != std::array<float, 3>{} || material_fault::active("unlit-emissive"))\n'),
    ("    if (!image || !holds_image(document.images[image->get()].bytes()))\n",
     """    if (!image || (material_fault::active("sniffed-validity")
                       ? sniff_image(document.images[image->get()].bytes()) == image_kind::unreadable
                       : !holds_image(document.images[image->get()].bytes())))\n"""),
    ("    for (std::uint32_t index = 0; index < materials.size(); ++index) {\n",
     """    for (std::uint32_t index = 0; index < materials.size() && !material_fault::active("first-used-single");
         ++index) {\n"""),
)


def planted(text):
    for original, replacement in EDITS:
        if text.count(original) != 1:
            raise RuntimeError(f"expected one anchor {original!r}")
        text = text.replace(original, replacement, 1)
    return INCLUDE + text


def run(root, preset, program, check_only):
    source = root / "native/src/render/gltf/materials.cpp"
    original = source.read_bytes()
    variant = planted(original.decode())
    test = [str(program), "--no-colors", f"--test-suite={SUITE}", f"--test-case={CASE}"]
    try:
        source.write_text(variant)
        if check_only:
            for fault, _ in ROWS:
                assert variant.count(f'"{fault}"') == 1, fault
            print(f"{len(ROWS)} faults planted in a scratch copy.")
            return
        build = ["cmake", "--build", "--preset", preset, "--target", "khaoz_native_tests"]
        subprocess.run(build, cwd=root / "native", check=True)
        for fault, row in ROWS:
            result = subprocess.run(test, cwd=program.parent, env={**os.environ, "KHAOZ_GLTF_MATERIAL_FAULT": fault},
                                    text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
            print(result.stdout, end="", flush=True)
            if result.returncode != 1 or "ERROR:" not in result.stdout or row not in result.stdout:
                raise RuntimeError(f"{fault}: {row} did not turn red")
            print(f"RED {fault} {row}", flush=True)
    finally:
        source.write_bytes(original)

    subprocess.run(build, cwd=root / "native", check=True)
    result = subprocess.run(test, cwd=program.parent, check=True, text=True, stdout=subprocess.PIPE,
                            stderr=subprocess.STDOUT)
    print(result.stdout, end="", flush=True)
    if not re.search(r"test cases:\s+1\s+\|", result.stdout):
        raise RuntimeError("expected to run exactly one case after restoring the source")
    print("GREEN with the source restored", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("root", type=Path)
    parser.add_argument("--preset")
    parser.add_argument("--program", type=Path)
    parser.add_argument("--check-only", action="store_true")
    args = parser.parse_args()
    if not args.check_only and (args.preset is None or args.program is None):
        parser.error("--preset and --program are required outside a scratch trial")
    run(args.root.resolve(), args.preset, args.program, args.check_only)
