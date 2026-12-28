#!/usr/bin/env python3
"""Fails when a test that can skip on the hosted Vulkan legs has no row in scripts/vulkan-suite-roster.json."""
import json
import re
import subprocess
import sys
from collections import defaultdict
from pathlib import Path

ROSTER = "scripts/vulkan-suite-roster.json"
SOLUTION = "KhaozEngine.slnx"
# These run on the legs. Any other attribute can skip there, a new one included.
RUNS = {"Fact", "Theory", "GpuFact", "GpuTheory", "CrossBackendGoldenFact",
        "TemporalProductionGateGpuTheory", "UploadBlocksTheory", "VulkanAuditFixtureFact", "WorldMapGpuFact"}
# The legs' test filters leave these out.
NOT_SELECTED = {("Category", "Diagnostic"), ("Category", "LiveSocket"), ("NativeRendererGpu", "Required"),
                ("VulkanFixture", "Required")}

# Any other data attribute can skip its own row.
DATA = {"InlineData", "MemberData", "ClassData", "JournalTestData", "TemporalHistoryModeData", "TilePlaneData", "TileRenderTestData"}

PROJECT = re.compile(r'<Project Path="(?:[^"]*/)?([^"/]+)/[^"/]+\.csproj"')
# A file without any of these has only tests that run.
NAMES = re.compile(r"\b(\w*(?:Fact|Theory|Data))(?:Attribute)?\b|\b(Trait)\b|\b(Skip)\s*=")
OPAQUE = re.compile(r"""//[^\n]*|/\*.*?\*/|^[ \t]*\#[^\n]*|\$*"{3,}.*?"{3,}|(?:\$@|@\$|@)"(?:[^"]|"")*"|\$?"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])+'""",
                    re.DOTALL | re.MULTILINE)
MODIFIERS = r"\s*(?:(?:public|internal|private|protected|static|sealed|abstract|partial|unsafe|file|readonly|ref|new)\s+)*"
TYPE = re.compile(MODIFIERS + r"(?:class|struct|interface|record(?:\s+(?:class|struct))?)\s+(\w+)\s*(?:<([^<>]*)>)?")
NAMESPACE = re.compile(r"\s*namespace\s+([\w.]+)")
METHOD = re.compile(r"(\w+)\s*(?:<[^<>()]*>)?\s*\(")
ATTRIBUTE = re.compile(r"\s*(?:\w+\s*:(?!:)\s*)?(?:\w+\s*(?:\.|::)\s*)*(\w+)\s*(?:<[^()]*>)?\s*(\()?")
TRAIT = re.compile(r'\s*"(\w+)"\s*,\s*"(\w+)"\s*')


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


def hide(match):
    """Comments leave nothing, strings leave their quotes. The length stays, so a position fits the source as well."""
    text = match.group()
    if text[0] in "/#" or text.lstrip()[0] == "#":
        return re.sub(r"[^\n]", " ", text)
    return '"' + "_" * (len(text) - 2) + '"'


def closing(code, start):
    """The position after the bracket that closes the one at start."""
    depth = 0
    for match in re.compile(r"[(\[{}\])]").finditer(code, start):
        depth += 1 if match.group() in "([{" else -1
        if depth == 0:
            return match.end()
    return len(code)


def split(code, start, end):
    """The spans between the commas of one list."""
    first, position = start, start
    while position < end:
        if code[position] in "([{":
            position = closing(code, position)
        elif code[position] == ",":
            yield first, position
            position = first = position + 1
        else:
            position += 1
    if code[first:end].strip():
        yield first, end


def attributes(code, start, end):
    """The attributes of one [...] as (name, spans of the arguments)."""
    for first, last in split(code, start + 1, end - 1):
        match = ATTRIBUTE.match(code, first, last)
        if match:
            spans = list(split(code, match.end(), closing(code, match.end() - 1) - 1)) if match.group(2) else []
            yield match.group(1).removesuffix("Attribute"), spans


def declarations(text):
    """Each type and each test of a file as (kind, full name, its attributes, its parameters)."""
    code = OPAQUE.sub(hide, text)
    namespace, scopes, pending, start, position = "", [], [], 0, 0
    find = re.compile(r"[{};\[]").search
    while match := find(code, position):
        position, token, header = match.end(), match.group(), code[start:match.start()]
        if token == "[":
            end = closing(code, match.start())
            if not header.strip():
                pending += attributes(code, match.start(), end)
                start = end
            position = end
            continue
        name = None
        if token == "}":
            if scopes:
                scopes.pop()
        elif declared := NAMESPACE.match(header):
            namespace = declared.group(1)
        elif declared := TYPE.match(header):
            name = declared.group(1) + (f"`{declared.group(2).count(',') + 1}" if declared.group(2) else "")
            yield "type", f"{namespace}.{'+'.join([*filter(None, scopes), name])}", pending, ()
        elif any(attribute.endswith(("Fact", "Theory")) for attribute, _ in pending):
            owner, declared = f"{namespace}.{'+'.join(filter(None, scopes))}", METHOD.search(header)
            if declared:
                opening = start + declared.end() - 1
                parameters = [re.findall(r"\w+", code[first:last].split("=")[0])[-1]
                              for first, last in split(code, opening + 1, closing(code, opening) - 1)]
                yield "test", f"{owner}.{declared.group(1)}", pending, parameters
            else:
                yield "unread", " ".join(header.split()), pending, ()
        if token == "{":
            scopes.append(name)
        pending, start = [], position


def shown(value):
    """An argument as xUnit prints it in the name of a case."""
    value = value.strip()
    return value.rsplit(".", 1)[-1] if re.fullmatch(r"[A-Za-z_][\w.]*", value) else value


def skipping(sources, projects):
    """The names that need an approval, as (project, name of the method or of one case, method, attribute)."""
    found, traits = [], defaultdict(set)
    for path, text in sources:
        project = next((folder for folder in path.split("/")[:-1] if folder.endswith(".Tests")), None)
        if project not in projects or {name for names in NAMES.findall(text) for name in names if name} <= RUNS | DATA:
            continue
        for kind, name, attached, parameters in declarations(text):
            own = {pair.groups() for attribute, spans in attached if attribute == "Trait" and spans
                   if (pair := TRAIT.fullmatch(text, spans[0][0], spans[-1][1]))}
            if kind == "type":
                traits[project, name] |= own
                continue
            fact = next(attribute for attribute, _ in attached if attribute.endswith(("Fact", "Theory")))
            method = name if kind == "test" else f"{path}: {name}"
            skips = any(re.match(r"\s*Skip\s*=", text[first:last]) for _, spans in attached for first, last in spans)
            names = [(method, fact)] if fact not in RUNS or skips else []
            for attribute, spans in attached:
                if attribute.endswith("Data") and attribute not in DATA:
                    values = ", ".join(f"{parameter}: {shown(text[first:last])}" for parameter, (first, last) in zip(parameters, spans))
                    names.append((f"{method}({values})", attribute))
            found += [(project, each, method, attribute, own) for each, attribute in names]
    for project, name, method, attribute, own in found:
        if not (own | traits[project, method.rsplit(".", 1)[0]]) & NOT_SELECTED:
            yield project, name, method, attribute


def check(roster, solution, sources):
    """The legs run the test projects of the solution. Returns how many skips are approved and the ones that are not."""
    methods = {(row["assembly"], name) for row in roster["skips"] for name in row.get("methods", [])}
    cases = {(row["assembly"], name) for row in roster["skips"] for name in row.get("cases", [])}
    approved, missing = 0, []
    for project, name, method, attribute in skipping(sources, set(PROJECT.findall(solution))):
        if (project, method) in methods or (name != method and (project, name) in cases):
            approved += 1
        else:
            missing.append((project, name, attribute))
    return approved, sorted(missing)


def main(argv):
    root = Path(argv[0] if argv else Path(__file__).resolve().parents[1])
    files = dict(tracked(root, ROSTER, SOLUTION))
    approved, missing = check(json.loads(files[ROSTER]), files[SOLUTION], tracked(root, "*.cs"))
    for project, name, attribute in missing:
        print(f"check-vulkan-skips: {project}: {name} [{attribute}] has no row with its skip reason in {ROSTER}",
              file=sys.stderr)
    print(f"approved: {approved}, missing: {len(missing)}")
    return 1 if missing or not approved else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
