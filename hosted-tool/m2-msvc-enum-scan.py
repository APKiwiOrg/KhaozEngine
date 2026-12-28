#!/usr/bin/env python3
"""Comparisons that MSVC reports as C4389 or C4018 because it makes the enums of the C headers signed, also inside the
templates of the standard library, where clang stays silent on its own.
Usage: m2-msvc-enum-scan.py WORKTREE BUILD_DIR BASE [--all]. BASE is the head the wave stands on."""
import json, re, shlex, subprocess, sys, tempfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

repo, build, base = Path(sys.argv[1]).resolve(), Path(sys.argv[2]), sys.argv[3]
changed = {repo / name for name in subprocess.run(
    ["git", "-C", str(repo), "diff", "--name-only", "--diff-filter=AM", base, "--", "native/*.cpp", "native/*.hpp"],
    capture_output=True, text=True, check=True).stdout.split()}
entries = [e for e in {e["file"]: e for e in json.loads((build / "compile_commands.json").read_text())}.values()
           if Path(e["file"]) in changed or ("--all" in sys.argv and "/native/src/render/" in e["file"])]


def scan(entry, overlay):
    args, out, skip = entry.get("arguments") or shlex.split(entry["command"]), [], False
    for a in args:
        if skip:
            skip = False
        elif a == "-o":
            skip = True
        elif a != "-c":
            out.append(a)
    out.insert(1, f"-I{overlay}")
    run = subprocess.run(out + ["-fsyntax-only", "-Wno-error", "-Wno-everything", "-Wsign-compare", "-Wsystem-headers",
                                "-fno-caret-diagnostics", "-ftemplate-backtrace-limit=0"],
                         cwd=entry["directory"], capture_output=True, text=True)
    found, waiting = set(), None
    for line in run.stderr.splitlines():
        m = re.match(r"(/[^:]+):(\d+):\d+: (warning|note|error): (.*)", line)
        if not m:
            continue
        own = Path(m[1]).is_relative_to(repo)
        if m[3] == "warning":
            waiting = m[4]
        if m[3] == "error":
            found.add(f"{Path(entry['file']).relative_to(repo)}: does not compile with signed enums: {m[4][:120]}")
        elif own and waiting and (m[3] == "warning" or "requested here" in m[4]):
            found.add(f"{Path(m[1]).relative_to(repo)}:{m[2]}: {waiting[:150]}")
            waiting = None
    return found


with tempfile.TemporaryDirectory() as folder, ThreadPoolExecutor(4) as pool:
    headers = Path(folder) / "khaoz"
    headers.mkdir()
    count = 0
    for header in sorted((repo / "native/include/khaoz").glob("*.h")):
        def signed(m):
            global count
            count += 1
            return f"{m[0]}\n    KHAOZ_FORCE_SIGNED_{count} = -1,"
        (headers / header.name).write_text(re.sub(r"^(?:typedef )?enum \w+ \{", signed, header.read_text(), flags=re.M))
    hits = sorted(set().union(*pool.map(lambda e: scan(e, folder), entries)))
print("\n".join(hits))
print(f"{len(entries)} sources, {len(hits)} hits")
sys.exit(1 if hits else 0)
