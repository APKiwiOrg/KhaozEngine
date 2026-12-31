#!/usr/bin/env python3
"""Fails when a test that can skip on the hosted Vulkan legs has no row in scripts/vulkan-suite-roster.json."""
import json
import re
import sys
from collections import defaultdict
from pathlib import Path

from csharp_test_source import CONDITIONAL, declarations, mask, tracked
from vulkan_suite_attribution import compiler_skip_approvals, skip_approvals

ROSTER = "scripts/vulkan-suite-roster.json"
DRIVER = "scripts/windows-vulkan-leg-driver.json"
SOLUTION = "KhaozEngine.slnx"
# These run on the legs. Any other attribute can skip there, a new one included.
RUNS = {"Fact", "Theory", "GpuFact", "GpuTheory", "CrossBackendGoldenFact", "LinkFact", "LinkTheory",
        "TemporalProductionGateGpuTheory", "VulkanAuditFixtureFact", "WorldMapGpuFact"}
# The legs' test filters leave these out.
NOT_SELECTED = {("Category", "Diagnostic"), ("Category", "LiveSocket"), ("NativeRendererGpu", "Required"),
                ("VulkanFixture", "Required")}

# Any other data attribute can skip its own row.
DATA = {"InlineData", "MemberData", "ClassData", "JournalTestData", "TemporalHistoryModeData", "TilePlaneData", "TileRenderTestData"}
# These skip under one provider or one compiler, for the reason their constant Reason holds.
# Any other attribute needs a row without a condition.
PROVIDER_SKIPS = {"UploadBlocksData": "control"}
COMPILER_SKIPS = {"LavapipeEntryRuleData"}

PROJECT = re.compile(r'<Project Path="(?:[^"]*/)?([^"/]+)/[^"/]+\.csproj"')
# A file without any of these has only tests that run.
NAMES = re.compile(r"\b(\w*(?:Fact|Theory|Data))(?:Attribute)?\b|\b(Trait)\b|\b(Skip)\b(?!\s*\()")
# The check finds test attributes by their names, so a name that hides one is refused.
BASE = re.compile(r"(Fact|Theory|Data)Attribute\b")
ALIAS = re.compile(r"\busing\s+\w+\s*=[\w.:\s]*" + BASE.pattern + r"\s*;")
DERIVED = re.compile(r"\bclass\s+(\w+?)(?:Attribute)?\b[^{};]*?:[\w.:\s]*?" + BASE.pattern)
REASON = re.compile(r'\bconst\s+string\s+Reason\s*=\s*((?:"(?:\\.|[^"\\\n])*"[\s+]*)+);')
TRAIT = re.compile(r'\s*"(\w+)"\s*,\s*"(\w+)"\s*')


def shown(value):
    """An argument as xUnit prints it in the name of a case."""
    value = value.strip()
    return value.rsplit(".", 1)[-1] if re.fullmatch(r"[A-Za-z_][\w.]*", value) else value


def tests(path, text):
    """The types and tests of one file as (its name, its traits, the names in it that can skip)."""
    code = mask(text)
    for entry in declarations(code, lambda name: name.endswith(("Fact", "Theory"))):
        kind, name, attached, parameters, position = entry.kind, entry.name, entry.attributes, entry.parameters, entry.position
        # A trait behind another branch of the preprocessor may not reach the build that runs on the legs.
        traits = {pair.groups() for attribute, spans in attached if attribute == "Trait" and spans
                  if not CONDITIONAL.search(text, spans[0][0], position)
                  if (pair := TRAIT.fullmatch(text, spans[0][0], spans[-1][1]))}
        if kind == "type":
            yield name, traits, None
            continue
        method = name if kind == "test" else f"{path}: {name}"
        skips = any(re.match(r"\s*Skip\s*=", code[first:last]) for _, spans in attached for first, last in spans)
        facts = [attribute for attribute, _ in attached if attribute.endswith(("Fact", "Theory"))]
        names = [(method, fact) for fact in facts if fact not in RUNS or skips][:1]
        for attribute, spans in attached:
            if attribute.endswith("Data") and attribute not in DATA:
                values = ", ".join(f"{parameter}: {shown(text[first:last])}" for parameter, (first, last) in zip(parameters, spans))
                names.append((f"{method}({values})", attribute))
        yield method, traits, names


def skipping(sources, projects):
    """The names that need an approval, as (project, name of the method or of one case, method, attribute)."""
    found, traits = [], defaultdict(set)
    for path, text in sources:
        folder, project = path.split("/")[0], next((name for name in path.split("/")[:-1] if name.endswith(".Tests")), None)
        if BASE.search(text):
            code = mask(text)
            for match in [*ALIAS.finditer(code), *(each for each in DERIVED.finditer(code) if not each.group(1).endswith(each.group(2)))]:
                yield project or folder, f"{path}: {' '.join(text[match.start():match.end()].split())}", None, None
        if project not in projects or {name for names in NAMES.findall(text) for name in names if name} <= RUNS | DATA:
            continue
        try:
            for name, own, names in tests(path, text):
                if names is None:
                    traits[project, name] |= own
                else:
                    found += [(project, each, name, attribute, own) for each, attribute in names]
        except ValueError as error:
            yield project, f"{path}: {error}", None, None
    for project, name, method, attribute, own in found:
        if not (own | traits[project, method.rsplit(".", 1)[0]]) & NOT_SELECTED:
            yield project, name, method, attribute


def approvals(rows, compiler, sources):
    """What the receipt accepts for a skip by one attribute, as a lookup that gives (assembly, method) pairs, or cases for a compiler."""
    assemblies = {row["assembly"] for row in rows}
    pinned = [{"assembly": name, "device": {"Adapter": f"llvmpipe ({compiler}, 256 bits)"}} for name in assemblies]
    conditional = {attribute: skip_approvals(rows, {provider}) for attribute, provider in PROVIDER_SKIPS.items()}
    conditional |= {attribute: compiler_skip_approvals(rows, pinned) for attribute in COMPILER_SKIPS}
    reasons = {attribute: {"".join(re.findall(r'"([^"]*)"', found.group(1))) for text in sources.values()
                           if f"class {attribute}Attribute" in text for found in REASON.finditer(text)} for attribute in conditional}
    accepted = {attribute: {(assembly, name) for assembly, name, reason in approved if reason in reasons[attribute]}
                for attribute, approved in conditional.items()}
    always = {(assembly, name) for assembly, name, _ in skip_approvals(rows, {None})}
    return lambda attribute: accepted.get(attribute, always)


def check(roster, solution, compiler, sources):
    """The legs run the test projects of the solution. Returns how many skips are approved and the ones that are not."""
    sources = dict(sources)
    accepted = approvals(roster["skips"], compiler, sources)
    approved, missing = 0, []
    for project, name, method, attribute in skipping(sources.items(), set(PROJECT.findall(solution))):
        if attribute and (project, name if attribute in COMPILER_SKIPS else method) in accepted(attribute):
            approved += 1
        else:
            missing.append((project, name, attribute))
    return approved, sorted(missing, key=str)


def main(argv):
    root = Path(argv[0] if argv else Path(__file__).resolve().parents[1])
    files = dict(tracked(root, ROSTER, SOLUTION, DRIVER))
    compiler = json.loads(files[DRIVER])["compiler"]
    approved, missing = check(json.loads(files[ROSTER]), files[SOLUTION], compiler, tracked(root, "*.cs"))
    for project, name, attribute in missing:
        problem = f"[{attribute}] has no matching row in {ROSTER}" if attribute else "hides tests from this check"
        print(f"check-vulkan-skips: {project}: {name} {problem}", file=sys.stderr)
    print(f"approved: {approved}, missing: {len(missing)}")
    return 1 if missing or not approved else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
