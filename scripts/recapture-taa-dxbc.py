#!/usr/bin/env python3
"""Recapture bundled temporal DXBC from the Windows FXC validation step.

Dispatch cross-platform-gpu.yml with legs=direct3d11-native and dumpDxbc=true.
DumpVisibilityDisassembly fails on purpose after printing the complete capture.
Check out the capture commit, run this script with its run id to preview changes,
inspect the listings, then pass --write. The historical GLSL fixtures are immutable.

--log FILE previews a saved log for offline parser checks.
"""

import argparse
import gzip
import hashlib
import json
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
FIXTURES = ROOT / "KhaozEngine.Render.Tests" / "Fixtures" / "taa-visibility-dxbc-active"
LEG = "direct3d11-native"

KEY = r"([\w.-]+)\|([\w-]+)\|(vertex|fragment)"
DIGEST = r"([0-9a-f]{64})"
FLAGS = r"([0-9a-f]{8})"
SOURCE = re.compile(rf"TAAHLSL\|{KEY}\|(\w+)\|(\w+)\|{FLAGS}\|{DIGEST}")
LISTING = re.compile(rf"TAADXBC\|{KEY}\|(\d+)\|(.*)")
END = re.compile(rf"TAADXBCEND\|{KEY}\|(\d+)\|{DIGEST}")
MARKER = re.compile(r"(?:^|\s)(TAAHLSL|TAADXBC|TAADXBCEND)\|")
STAGES = {"vertex": ("vs_5_0", "vertexMain"), "fragment": ("ps_5_0", "fragmentMain")}
OPTIMIZED_FLAGS = "00008000"
MANIFEST = FIXTURES / "capture.json"


def gh(*args):
    result = subprocess.run(["gh", *args], cwd=ROOT, capture_output=True, text=True, encoding="utf-8")
    if result.returncode != 0:
        sys.exit(f"gh {' '.join(args)} failed with exit {result.returncode}:\n{result.stderr}")
    return result.stdout


def download(run_id):
    run = json.loads(gh("run", "view", run_id, "--json", "headSha,jobs,workflowName"))
    if run["workflowName"] != "cross-platform-gpu":
        sys.exit(f"run {run_id} is not a cross-platform-gpu run")
    head = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    if run["headSha"] != head:
        sys.exit(f"run {run_id} captured {run['headSha']}, but this checkout is {head}")
    legs = [job for job in run["jobs"] if LEG in job["name"] and job["status"] == "completed"
            and job["conclusion"] == "failure"]
    if len(legs) != 1:
        sys.exit(f"run {run_id} must have one failed {LEG} capture job")
    return gh("run", "view", run_id, "--log", "--job", str(legs[0]["databaseId"]))


def roster():
    rows = [tuple(row.split()) for row in (FIXTURES / "roster.txt").read_text(encoding="utf-8").splitlines()]
    if not rows or len(set(rows)) != len(rows):
        sys.exit("the active DXBC roster is empty or has duplicate keys")
    return {(program, variant, stage) for program, variant in rows for stage in STAGES}


def add_unique(records, key, value):
    if key in records:
        sys.exit(f"duplicate capture record for {key}")
    records[key] = value


def require_keys(name, records, expected):
    missing = sorted(expected - records.keys())
    extra = sorted(records.keys() - expected)
    if missing or extra:
        sys.exit(f"{name} roster mismatch. Missing {missing}. Unexpected {extra}.")


def parse(log, expected):
    sources, listings, ends = {}, {}, {}
    for raw in log.split("\n"):
        marker = MARKER.search(raw)
        if not marker:
            continue
        record = raw[marker.start(1):].rstrip()
        if source := SOURCE.fullmatch(record):
            key = source.group(1, 2, 3)
            profile, entry, flags, digest = source.group(4, 5, 6, 7)
            if (profile, entry) != STAGES[key[2]] or flags != OPTIMIZED_FLAGS:
                sys.exit(f"unexpected FXC input for {key}: {profile} {entry} {flags}")
            add_unique(sources, key, digest)
        elif line := LISTING.fullmatch(record):
            key = line.group(1, 2, 3)
            add_unique(listings.setdefault(key, {}), int(line[4]), line[5])
        elif end := END.fullmatch(record):
            add_unique(ends, end.group(1, 2, 3), (int(end[4]), end[5]))
        else:
            sys.exit(f"malformed {marker[1]} record")

    fragments = {key for key in expected if key[2] == "fragment"}
    require_keys("HLSL input", sources, expected)
    require_keys("DXBC listing", listings, fragments)
    require_keys("DXBC end", ends, fragments)
    blocks = {}
    for key, lines in listings.items():
        count, digest = ends[key]
        if len(lines) != count or sorted(lines) != list(range(count)):
            sys.exit(f"incomplete listing for {key}: expected {count} consecutive lines")
        text = "\n".join(lines[n] for n in range(count))
        if hashlib.sha256(text.encode("utf-8")).hexdigest() != digest:
            sys.exit(f"DXBC listing digest differs for {key}")
        if STAGES[key[2]][0] not in lines.values():
            sys.exit(f"DXBC listing profile differs for {key}")
        blocks[key] = (text, sources[key])
    return blocks


def compare(blocks):
    changed = []
    for (program, variant, stage), (text, digest) in sorted(blocks.items()):
        stem = f"{program}.{variant if variant != '-' else 'default'}.{stage}"
        listing, pin = FIXTURES / (stem + ".dxbc.gz"), FIXTURES / (stem + ".hlsl.sha256")
        reasons = []
        if not listing.exists():
            reasons.append("new fixture")
        elif gzip.decompress(listing.read_bytes()).decode("utf-8") != text:
            reasons.append("listing differs")
        if not pin.exists() or pin.read_text(encoding="utf-8").strip() != digest:
            reasons.append("HLSL hash differs")
        if reasons:
            changed.append((listing, pin, text, digest, reasons))
    return changed


def capture_manifest(blocks):
    rows = {}
    for (program, variant, stage), (text, source_hash) in sorted(blocks.items()):
        stem = f"{program}.{variant if variant != '-' else 'default'}.{stage}"
        profile, entry = STAGES[stage]
        rows[stem] = dict(profile=profile, entry=entry, flags=OPTIMIZED_FLAGS,
                          hlslSha256=source_hash, listingSha256=hashlib.sha256(text.encode("utf-8")).hexdigest(),
                          lines=text.count("\n") + 1)
    return json.dumps(rows, indent=2) + "\n"


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("run_id", help="the cross-platform-gpu run that dumped the listings")
    parser.add_argument("--write", action="store_true", help="rewrite the fixtures that differ")
    parser.add_argument("--log", type=Path, help="preview a saved job log instead of downloading")
    args = parser.parse_args()
    if args.write and args.log:
        parser.error("--write needs a hosted run so its capture commit can be verified")

    log = args.log.read_text(encoding="utf-8") if args.log else download(args.run_id)
    blocks = parse(log, roster())
    changed = compare(blocks)
    for listing, pin, text, digest, reasons in changed:
        print(f"{'writing' if args.write else 'would change'} {listing.name}: {', '.join(reasons)}")
        if args.write:
            with listing.open("wb") as output, gzip.GzipFile(
                filename="", mode="wb", compresslevel=9, fileobj=output, mtime=0
            ) as compressed:
                compressed.write(text.encode("utf-8"))
            pin.write_text(digest + "\n", encoding="utf-8", newline="\n")
    manifest = capture_manifest(blocks)
    if not MANIFEST.exists() or MANIFEST.read_text(encoding="utf-8") != manifest:
        print(f"{'writing' if args.write else 'would change'} {MANIFEST.name}")
        if args.write:
            MANIFEST.write_text(manifest, encoding="utf-8", newline="\n")
    print(f"{len(blocks)} listings verified, {len(blocks) - len(changed)} unchanged, "
          f"{len(changed)} {'written' if args.write else 'would change'}")


if __name__ == "__main__":
    main()
