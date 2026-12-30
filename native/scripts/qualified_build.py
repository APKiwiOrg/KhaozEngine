"""Verify that staging receives the library and database from the qualified build."""

import argparse
import json
from pathlib import Path
import shutil
import subprocess

from native_build_recipe import needs_pinned_llvm, read_recipe, worldmath_llvm_identity
from native_source import source_identity
from native_stage import LIBRARIES, domain_set, object_reuse_count, sha256
from ninja_qualification import COMPILE_EVIDENCE


def verify_build(build, rid, domains, source):
    receipt = json.loads((build / "qualified-build.json").read_text(encoding="utf-8"))
    if receipt["rid"] != rid or receipt["domains"] != domains or receipt["source"] != source:
        raise ValueError("Qualified build identity does not match the requested stage")
    object_reuse_count(rid, receipt)
    if (sha256(build / COMPILE_EVIDENCE) != receipt["compile_database_sha256"]
            or sha256(build / LIBRARIES[rid]) != receipt["build_library_sha256"]):
        raise ValueError("Qualified compile database or library changed after the build")
    if needs_pinned_llvm(rid, domains):
        target = read_recipe(build / "source/native")["shipping"][rid]
        if receipt.get("worldmath_llvm") != worldmath_llvm_identity(rid, domains, target):
            raise ValueError("Qualified Windows build lacks the recipe's LLVM provenance")
    if rid == "win-x64" and "render" in domains:
        checked = receipt.get("pose_object")
        if not checked or sha256(build / checked["path"]) != checked["sha256"]:
            raise ValueError("Qualified Windows render build lacks the checked pose object")
    return receipt


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("build", type=Path)
    parser.add_argument("rid", choices=LIBRARIES)
    parser.add_argument("destination", type=Path)
    parser.add_argument("--domains", default="")
    args = parser.parse_args()
    try:
        receipt = verify_build(args.build, args.rid, domain_set(args.domains), source_identity())
        shutil.copyfile(args.build / LIBRARIES[args.rid], args.destination)
        if sha256(args.destination) != receipt["build_library_sha256"]:
            raise ValueError("The copied library does not match the qualified build")
    except (OSError, ValueError, TypeError, KeyError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"Native stage refused: {error}\n")


if __name__ == "__main__":
    main()
