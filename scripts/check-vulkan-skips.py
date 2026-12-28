#!/usr/bin/env python3
"""Fails when a test that can skip on the hosted Vulkan legs has no row in scripts/vulkan-suite-roster.json."""
import json
import re
import subprocess
import sys
from collections import Counter, defaultdict
from pathlib import Path

ROSTER = "scripts/vulkan-suite-roster.json"
SOLUTION = "KhaozEngine.slnx"
# These run on the legs. Any other attribute can skip there, a new one included.
RUNS = {"Fact", "Theory", "GpuFact", "GpuTheory", "CrossBackendGoldenFact",
        "TemporalProductionGateGpuTheory", "UploadBlocksTheory", "VulkanAuditFixtureFact", "WorldMapGpuFact"}
# The legs' test filters leave these out.
NOT_SELECTED = {("Category", "Diagnostic"), ("Category", "LiveSocket"), ("NativeRendererGpu", "Required"),
                ("VulkanFixture", "Required")}

PROJECT = re.compile(r'<Project Path="(?:[^"]*/)?([^"/]+)/[^"/]+\.csproj"')
ATTRIBUTE = re.compile(r"[\[,]\s*(\w*(?:Fact|Theory))\b(\([^)]*)?")
TRAIT = re.compile(r'\bTrait\(\s*"(\w+)"\s*,\s*"(\w+)"')
NAMESPACE = re.compile(r"\s*namespace\s+([\w.]+)")
ENDED = re.compile(r"\]\s*(?://.*)?$")
CLASS = re.compile(r"(?:\[.*\]\s*)?(?:(?:public|internal|private|protected|static|sealed|abstract|partial|unsafe|file)\s+)*class\s+(\w+)")
METHOD = re.compile(r"(?:\[.*\]\s*)?public\s+(?:[\w<>\[\],.?()]+\s+)+?(\w+)\s*(?:<\w+>)?\(")


def tracked(root, *paths):
    """The staged text of files. Git's own store answers in a second where opening each file can take minutes."""
    git = ["git", "-C", str(root)]
    listed = subprocess.check_output([*git, "ls-files", "-s", "-z", "--", *paths], text=True).split("\0")
    blobs = [(entry.split("\t", 1)[1], entry.split()[1]) for entry in listed if entry]
    data = subprocess.run([*git, "cat-file", "--batch"], input="".join(f"{blob}\n" for _, blob in blobs).encode(),
                          stdout=subprocess.PIPE, check=True).stdout
    offset = 0
    for path, _ in blobs:
        start = data.index(b"\n", offset) + 1
        size = int(data[offset:start].split()[2])
        offset = start + size + 1
        yield path, data[start:start + size].decode("utf-8-sig", errors="replace")


def tests(sources):
    """Every test method as (project, full name, attribute, its arguments, its traits), class traits included."""
    found, class_traits = [], defaultdict(set)
    for path, text in sources:
        project = next((folder for folder in path.split("/")[:-1] if folder.endswith(".Tests")), None)
        if project is None:
            continue
        namespace, classes, attributes, traits, unfinished = "", [], [], set(), False
        for line in text.splitlines():
            code = line.lstrip()
            if not code or code.startswith(("//", "#")):
                continue
            if match := NAMESPACE.match(line):
                namespace = match.group(1)
                continue
            in_attribute = unfinished or code[0] == "["
            if in_attribute:
                attributes += ATTRIBUTE.findall(code)
                traits |= set(TRAIT.findall(code))
            indent = len(line) - len(code)
            if match := CLASS.match(code):
                classes = [entry for entry in classes if entry[0] < indent] + [(indent, match.group(1))]
                class_traits[project, f"{namespace}.{'+'.join(name for _, name in classes)}"] |= traits
                unfinished = False
            elif attributes and (match := METHOD.match(code)):
                owner = f"{namespace}.{'+'.join(name for level, name in classes if level < indent)}"
                found.append((project, owner, match.group(1), attributes[0], traits))
                unfinished = False
            elif in_attribute:
                unfinished = not ENDED.search(code)
                continue
            elif attributes and attributes[0][0] not in RUNS:
                # No row can match this name, so a method the reader cannot read fails the check.
                found.append((project, path, code, attributes[0], traits))
            attributes, traits = [], set()
    for project, owner, method, (attribute, arguments), traits in found:
        yield project, f"{owner}.{method}", attribute, arguments, traits | class_traits[project, owner]


def check(roster, solution, sources):
    """The legs run the test projects of the solution. Returns how many tests are in order and the ones without a row."""
    projects = set(PROJECT.findall(solution))
    rows = {(row["assembly"], name.split("(", 1)[0]) for row in roster["skips"]
            for name in row.get("methods", []) + row.get("cases", [])}
    counts, missing = Counter(), []
    for project, name, attribute, arguments, traits in tests(sources):
        if project not in projects:
            continue
        if traits & NOT_SELECTED or (attribute in RUNS and "Skip" not in arguments):
            counts["runs or is not selected"] += 1
        elif (project, name) in rows:
            counts["approved"] += 1
        else:
            missing.append((project, name, attribute))
    return counts, sorted(missing)


def main(argv):
    root = Path(argv[0] if argv else Path(__file__).resolve().parents[1])
    files = dict(tracked(root, ROSTER, SOLUTION))
    counts, missing = check(json.loads(files[ROSTER]), files[SOLUTION], tracked(root, "*.cs"))
    for project, name, attribute in missing:
        print(f"check-vulkan-skips: {project}: {name} [{attribute}] has no row with its skip reason in {ROSTER}",
              file=sys.stderr)
    print(", ".join(f"{key}: {count}" for key, count in sorted(counts.items())) + f", missing: {len(missing)}")
    return 1 if missing or not counts["approved"] else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
