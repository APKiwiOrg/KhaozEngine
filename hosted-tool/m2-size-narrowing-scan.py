#!/usr/bin/env python3
"""Find 32-bit or narrower variables initialised from an uncast .size(), which MSVC reports as C4267 even for constants."""
import re
import subprocess
import sys
from pathlib import Path

NARROW = r"(?:std::)?(?:u?int(?:8|16|32)_t|int|unsigned|unsigned int|short|uint)"
DECLARED = re.compile(rf"\b{NARROW}\s+(?:const\s+)?[A-Za-z_]\w*\s*(?:=|\{{)[^;]*?\.size\(\)")
ASSIGNED_FIELD = re.compile(r"\.\w+\s*=\s*[\w:.\[\]()]*\.size\(\)\s*[,}]")

def main():
    repo, base = Path(sys.argv[1]), sys.argv[2]
    files = subprocess.run(["git", "-C", str(repo), "diff", "--name-only", f"{base}..HEAD", "--", "*.cpp", "*.hpp", "*.h"],
                           capture_output=True, text=True, check=True).stdout.split()
    hits = 0
    for rel in files:
        path = repo / rel
        if not path.exists():
            continue
        for number, line in enumerate(path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
            code = line.split("//", 1)[0]
            if "static_cast" in code:
                continue
            if DECLARED.search(code) or ASSIGNED_FIELD.search(code):
                print(f"{rel}:{number}: {code.strip()}")
                hits += 1
    print(f"{len(files)} files, {hits} uncast size initialisations to review (C4267 on MSVC)")
    return 1 if hits else 0

if __name__ == "__main__":
    sys.exit(main())
