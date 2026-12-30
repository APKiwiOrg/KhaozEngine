"""The managed names from each list that feeds a receipt or test selection."""

import json
import re
import runpy
from dataclasses import dataclass
from pathlib import PurePosixPath

from csharp_test_source import closing, mask, split

REQUIRED = "native/scripts/check-required-tests.py"
RUNNER = "native/scripts/run-managed-tests.py"
TILES = "native/tests/fixtures/tiles/inventory.json"
ORACLE = "KhaozEngine.WorldData.Tests/Tiles/TileOracleGeneration.cs"
METAL = "scripts/metal-suite-roster.json"
VULKAN = "scripts/vulkan-suite-roster.json"
MOLTENVK = "scripts/native-gate-moltenvk.json"
DATA_FILES = (TILES, ORACLE, METAL, VULKAN, MOLTENVK)
WORLD_DATA = "KhaozEngine.Tests.WorldData."
WORLD_PROJECT = "KhaozEngine.WorldData.Tests"
RENDER_PROJECT = "KhaozEngine.Render.Tests"
# The GPU jobs run every other suite from the render tests.
GPU_SUITES = dict.fromkeys(("managed-gpu", "managed-gpu-wait"), "KhaozEngine.Gpu.Vulkan.Tests")

SCRIPT = "scripts/check-required-test-names.py"
MODULES = ("scripts/csharp_test_source.py", "scripts/managed_test_index.py", "scripts/native_test_skips.py",
           "scripts/required_test_lists.py")

NATIVE_IMPORTS = (REQUIRED, RUNNER, *(f"native/scripts/{name}.py" for name in (
    "native_gpu_fault_parts", "native_source", "native_stage", "native_binary_identity", "native_build_recipe",
    "native_isa", "native_notices", "compile_commands", "native_sub_builds", "native_separate_tests",
)))


def test_folder(path):
    return any(folder.endswith("Tests") or folder.startswith("KhaozEngine.TestSupport") or folder == "test-shared"
               for folder in path.split("/")[:-1])


def input_path(path):
    return ((test_folder(path) and path.endswith((".cs", ".csproj")))
            or path in (SCRIPT, *MODULES, *DATA_FILES, *NATIVE_IMPORTS))


@dataclass(frozen=True)
class Entry:
    where: str
    name: str
    project: str | None = None
    mode: str = "result"


def required_entries(root, files):
    native = runpy.run_path(str(root / REQUIRED))
    tiles = json.loads(files[TILES], object_pairs_hook=native["distinct_keys"])
    projects = suite_projects(runpy.run_path(str(root / RUNNER)))
    for suite, cases in native["REQUIRED"].items():
        if suite not in native["CTEST_SUITES"]:
            for case in sorted(cases, key=str):
                yield Entry(f"{REQUIRED} [{suite}]", case, projects.get(suite, RENDER_PROJECT))
    fault_parts = "native/scripts/native_gpu_fault_parts.py"
    for part, methods in native["FAULT_PARTS"].items():
        for method in methods:
            yield Entry(f"{fault_parts} [{part}]", method, RENDER_PROJECT, "method")
    yield Entry(f"{REQUIRED} [TILE_FQN]", native["TILE_FQN"], WORLD_PROJECT)
    companions = native["TILE_COMPANIONS"]["managed"]
    generated = oracle_companions(files[ORACLE])
    for where, names in (
        (f"{REQUIRED} [TILE_COMPANIONS.managed]", companions),
        (f"{TILES} [companions.managed]", tiles["companions"]["managed"]),
        (f"{TILES} [pending witnesses]", native["tile_witness_companions"](tiles)),
        (f"{ORACLE} [companions.managed]", generated),
    ):
        for role, name in names.items():
            yield Entry(f"{where}.{role}", WORLD_DATA + name, WORLD_PROJECT)

    for path, reader in ((METAL, metal_entries), (VULKAN, vulkan_entries), (MOLTENVK, moltenvk_entries)):
        yield from reader(path, json.loads(files[path], object_pairs_hook=native["distinct_keys"]))


def suite_projects(runner):
    """The test project whose results each suite is checked against."""
    return GPU_SUITES | {suite: PurePosixPath(project).stem for listed in (runner["REQUIRED_SUITES"], runner["WINDOWS_SUITES"])
                         for project, suite in listed.items()}


def oracle_companions(text):
    code = mask(text)
    found = list(re.finditer(r"\bcompanions\s*=\s*new\s*\{\s*managed\s*=\s*new\s*\{", code))
    if len(found) != 1:
        raise ValueError(f"{ORACLE}: expected one managed companion initializer")
    opening = found[0].end() - 1
    entries = {}
    for first, last in split(code, opening + 1, closing(code, opening) - 1):
        field = re.fullmatch(r'\s*(\w+)\s*=\s*"_*"\s*', code[first:last])
        if not field or field[1] in entries:
            raise ValueError(f"{ORACLE}: unreadable managed companion {text[first:last].strip()}")
        value = text[first + field.start():last].partition("=")[2].strip()
        entries[field[1]] = json.loads(value)
    if not entries:
        raise ValueError(f"{ORACLE}: managed companion initializer is empty")
    return entries


def pairs(path, roster, groups, fields, mode="method"):
    for field in fields:
        rows = roster[field]
        if field in groups:
            rows = [row for group in rows.values() for row in group]
        for project, name in rows:
            yield Entry(f"{path} [{field}]", name, project, mode)


def vulkan_entries(path, roster):
    yield from pairs(path, roster, ("required", "candidate_required"), (
        "required", "candidate_required", "windows_required", "positive"))
    for project, name in roster["stock_hosts"].items():
        yield Entry(f"{path} [stock_hosts]", name, project, "method")
    for row in roster["known_control_findings"]:
        yield Entry(f"{path} [known_control_findings]", row["method"], row["assembly"], "method")
    for rows in roster["required_theory_rows"].values():
        for row in rows:
            yield Entry(f"{path} [required_theory_rows]", row["method"], row["assembly"], "method")
            for suffix in row["suffixes"]:
                yield Entry(f"{path} [required_theory_rows]", row["method"] + suffix, row["assembly"])
    for row in roster["skips"]:
        for mode, names in (("method", row.get("methods", ())), ("result", row.get("cases", ()))):
            for name in names:
                yield Entry(f"{path} [skips]", name, row["assembly"], mode)


def metal_entries(path, roster):
    theories = roster["required_theory_rows"]
    groups = ("required", "control_required", "candidate_required")
    for entry in pairs(path, roster, groups, (*groups, "positive", "candidate_positive"), "result"):
        if entry.name in theories:
            yield Entry(entry.where, entry.name, entry.project, "method")
        else:
            yield entry
    for method, suffixes in theories.items():
        yield Entry(f"{path} [required_theory_rows]", method, mode="method")
        for suffix in suffixes:
            yield Entry(f"{path} [required_theory_rows]", method + suffix)
    for field in ("window_qualification", "window_capture"):
        for name in roster[field]:
            yield Entry(f"{path} [{field}]", name, mode="method")
    for field, mode in (("candidate_methods", "method"), ("candidate_prefixes", "fragment")):
        for name in roster[field]:
            yield Entry(f"{path} [{field}]", name, mode=mode)
    for field, mode in (("timestamp_cases", "method"), ("device_free_cases", "method"), ("control_only_cases", "selector")):
        for project, names in roster[field].items():
            for name in names:
                yield Entry(f"{path} [{field}]", name, project, mode)
    for field in ("known_control_failures", "sample_profile_cases"):
        for name, row in roster[field].items():
            yield Entry(f"{path} [{field}]", name, row["assembly"], "method")


def moltenvk_entries(path, groups):
    for group in groups:
        where = f"{path} [{group['suite']}]"
        for name in group.get("absent", ()):
            yield Entry(where, name, mode="method")
        for name in group.get("failures", {}):
            yield Entry(where, name)
