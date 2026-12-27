"""Record the device of a Windows renderer part and refuse another library or driver than its setup staged."""

import hashlib
import json
from pathlib import Path
import sys

from gpu_suite_stage import host_library
from vulkan_suite_attribution import compiled_by

DEVICE = "KE_NATIVE_RENDERER_DEVICE "


def main(record_path, log, host):
    record = json.loads(record_path.read_text(encoding="utf-8-sig"))
    lines = log.read_text(encoding="utf-8", errors="replace").splitlines()
    record["devices"] = sorted({line.split(DEVICE, 1)[1].strip() for line in lines if DEVICE in line})
    record_path.write_text(json.dumps(record, indent=2) + "\n", encoding="utf-8")
    problems = []
    if hashlib.sha256(host_library(host, "win-x64").read_bytes()).hexdigest() != record["library"]:
        problems.append("NATIVE_DIGEST_MISMATCH")
    if not record["devices"] or not all(compiled_by(name, record["compiler"]) for name in record["devices"]):
        problems.append("DRIVER_MISMATCH")
    print(json.dumps(record))
    if problems:
        sys.exit(" ".join(problems))


if __name__ == "__main__":
    main(*map(Path, sys.argv[1:]))
