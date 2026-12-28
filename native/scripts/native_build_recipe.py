#!/usr/bin/env python3
"""Read the shipping and verification toolchains used by Product CI."""

import argparse
import json
import re

from native_source import NATIVE

TOOLCHAIN_FIELDS = ("compiler_id", "compiler_version", "cmake_version", "generator", "generator_version", "image")


def read_recipe(native=NATIVE):
    return json.loads((native / "ci/build-recipe.json").read_text(encoding="utf-8"))


def toolchain_mismatch(expected, recorded):
    for field in TOOLCHAIN_FIELDS:
        rule = expected[field]
        value = recorded.get(field)
        if not isinstance(value, str):
            return field
        if isinstance(rule, dict):
            if not re.fullmatch(rule["pattern"], value):
                return field
        elif value != rule:
            return field
    return None


def needs_pinned_llvm(rid, domains):
    """Windows builds CORE-MATH with the recipe's clang-cl for worlddata and for render."""
    return rid == "win-x64" and not {"worlddata", "render"}.isdisjoint(domains)


def worldmath_llvm_identity(rid, domains, target):
    if not needs_pinned_llvm(rid, domains):
        return None
    specification = target["build_tools"]["clang-cl"]
    return {"version": specification["version"], "archive_sha256": specification["sha256"]}


def shipping_matrix(recipe):
    rows = []
    for rid, settings in recipe["shipping"].items():
        fields = {name: value for name, value in settings.items() if name not in {"toolchain", "build_tools"}}
        if rid.startswith("linux-"):
            fields["image"] = settings["toolchain"]["image"]
        rows.append({"rid": rid, **fields})
    return {"include": rows}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("section", choices=("shipping", "linux_verification"))
    args = parser.parse_args()
    recipe = read_recipe()
    result = shipping_matrix(recipe) if args.section == "shipping" else recipe[args.section]
    print(json.dumps(result, separators=(",", ":")))


if __name__ == "__main__":
    main()
