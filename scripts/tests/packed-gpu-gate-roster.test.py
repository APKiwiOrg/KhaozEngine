"""Each required Gate 3 row names a job, steps, archives and runner that its own route really has."""

from collections import defaultdict
import json
from pathlib import Path
import re
import runpy
import subprocess
import sys
import tempfile
import unittest

SCRIPTS = Path(__file__).resolve().parents[1]
ROOT = SCRIPTS.parent
sys.path[:0] = [str(SCRIPTS), str(ROOT / "native/scripts")]
from packed_gpu_gate_host import workflow
from packed_gpu_gate_routes import HEADLESS, MINIMUM, PACKED, SHARDS, STOCK_METAL, WSI, required_rows
from packed_gpu_gate_workflows import EXECUTE, Dispatch, Document, Unreadable

WORKFLOWS = {path.name: path.read_text() for path in (ROOT / ".github/workflows").glob("*.yml")}
# The dispatch inputs documented for a Gate 3 set.
INPUTS = {
    "product": {},
    "all": dict(legs="all", renderer="both", vulkanImplementation="both", metalImplementation="both"),
    STOCK_METAL: dict(legs=STOCK_METAL),
    **{route: dict(legs=route, productCiRunId="1") for route in HEADLESS},
    MINIMUM: dict(legs=MINIMUM),
    WSI: dict(legs=WSI),
    PACKED: dict(legs=PACKED, productCiRunId="1", productCiAttempt="1"),
}
# Outputs that decide which jobs run. The two literal ones come from a remote action and a hosted build.
PLANNED = {
    "product-ci.yml/scope/scope": dict(full="true", segments="[]", reason="Full run: workflow_dispatch"),
    "desktop-packed-qualification.yml/desktop-feed/feed": {"manifest-sha256": "0" * 64},
    "product-ci.yml/scope/plan": EXECUTE,
    "product-ci.yml/scope/native-recipe": EXECUTE,
    "cross-platform-gpu.yml/legs/pick": EXECUTE,
    "vulkan-headless-qualification.yml/scope/pick": EXECUTE,
    "desktop-packed-qualification.yml/desktop-feed/windows": EXECUTE,
}
# Required items that wait for a result of their own run, with the exact condition each may have.
OPEN = {
    ("all/vulkan-stage", "archive", "vulkan-suite-native-linux-x64"):
        "needs.legs.outputs.vulkan_candidate == 'true' && steps.stage.outputs.available == 'true'",
}
SHARD = re.compile(r" / (rest|projects-\d+|render-\d+)$")
HOSTED = {"macos-15", "macos-26", "ubuntu-24.04", "ubuntu-24.04-arm", "ubuntu-26.04", "ubuntu-26.04-arm",
          "windows-2025", "windows-latest"}


def jobs(route, workflows=WORKFLOWS, root=ROOT):
    return Dispatch(workflows, root, PLANNED).jobs(Path(workflow(route)).name, INPUTS[route])


def mismatches(workflows=WORKFLOWS, root=ROOT):
    """What the collector would refuse in a green run of each route."""
    rows = required_rows()
    routes = {route: jobs(route, workflows, root) for route in {row.route for row in rows}}
    found = {(route, "diagnosis", job.name) for route in routes for job in routes[route] if job.runner and "Diagnose:" in job.name}
    required = {(row.route, row.job) for row in rows}
    found |= {(route, "shard without a row", job.name) for route in routes for job in routes[route]
              if job.runner and SHARD.search(job.name) and (route, job.name) not in required}
    for row in rows:
        named = [job for job in routes[row.route] if job.name == row.job]
        if len(named) != 1 or not named[0].runner:
            found.add((row.key, "job", row.job))
            continue
        job, = named
        for kind, names, items in (("step", row.steps, job.steps), ("archive", row.artifacts, job.uploads)):
            for name in names:
                same = [item for item in items if item.name == name]
                if len(same) != 1 or same[0].runs is False:
                    found.add((row.key, kind, name))
                elif same[0].runs is None and same[0].condition != OPEN.get((row.key, kind, name)):
                    found.add((row.key, "open " + kind, name))
        found |= {(row.key, "shared archive", name) for name in row.artifacts
                  if sum(name in [upload.name for upload in other.uploads] for other in routes[row.route]) > 1}
        if row.runner and row.runner != job.runner:
            found.add((row.key, "runner", row.runner))
        if job.runner not in HOSTED:
            found.add((row.key, "unlisted runner", job.runner))
    return found


def named_tests(node):
    if isinstance(node, dict):
        # The Metal roster also selects by prefixes, which name no single test.
        node = [item for key, value in node.items() if key != "candidate_prefixes" for item in (key, value)]
    if isinstance(node, str):
        return {node.split("(")[0]} if node.startswith("KhaozEngine.Tests.") else set()
    return set().union(*map(named_tests, node)) if isinstance(node, (list, set)) else set()


def undeclared(names):
    """The named tests whose class file no longer has a method of that name. A class or namespace stands for its tests."""
    listing = subprocess.check_output(["git", "grep", "-oE", "(class|namespace) [A-Za-z0-9_.]+", "--", "*Test*.cs"], cwd=ROOT, text=True)
    files = defaultdict(set)
    for file, declaration in (line.split(":") for line in listing.splitlines()):
        files[declaration.split()[1]].add(file)
    methods = {name: set().union(*(re.findall(r"\b(\w+)\(", (ROOT / file).read_text(encoding="utf-8-sig"))
                                   for file in files[name])) for name in {test.split(".")[-2] for test in names}}
    return sorted(test for test in names if test not in files
                  and test.split(".")[-1] not in files.keys() | methods[test.split(".")[-2]])


def edit(file, job, old, new):
    block = re.search(rf"^  {job}:\n(?:(?: {{3}}.*)?\n)*", WORKFLOWS[file], re.M)[0]
    assert WORKFLOWS[file].count(block) == block.count(old) == 1, (file, job, old)
    return {**WORKFLOWS, file: WORKFLOWS[file].replace(block, block.replace(old, new))}


class RosterTests(unittest.TestCase):
    def test_every_row_matches_the_job_its_route_runs(self):
        self.assertEqual(set(), mismatches(), 'See "Gate 3 receipt" in docs/CROSS-PLATFORM.md.')

    def test_every_test_a_roster_names_is_declared(self):
        required = runpy.run_path(str(ROOT / "native/scripts/check-required-tests.py"))["REQUIRED"]
        rosters = {path.name: json.loads(path.read_text())
                   for path in (*SCRIPTS.glob("*-suite-roster.json"), SCRIPTS / "tests-without-a-run.json")}
        for name, roster in (rosters | {"check-required-tests.py": required}).items():
            with self.subTest(name):
                tests = named_tests(roster)
                self.assertTrue(tests)
                self.assertEqual([], undeclared(tests))

    def test_a_workflow_change_that_breaks_a_row_is_reported_for_that_row(self):
        product, headless, cell = "product-ci.yml", "vulkan-headless-qualification.yml", "gpu-packed-cell.yml"
        reference, unsupported = "Test: freeze the managed Vulkan reference", "Test: native-smoke-unsupported"
        receipt, linux = "Verify native package receipt", "Test: native-gpu-linux-x64"
        headless_jit = "Test: native package JIT on headless Linux SDK"
        mac, packet = "Test: native-managed-osx-arm64", "Test: managed native render packet on Metal"
        for label, change, expected in (
            ("reference job renamed", (headless, "reference", reference, "Test: bake the managed Vulkan reference"),
             {("vulkan-headless-linux-arm64/reference", "job", f"vulkan-headless-linux-arm64 / {reference}"),
              ("vulkan-headless-windows/reference", "job", f"vulkan-headless-windows / {reference}"),
              ("desktop-packed/reference", "job", f"desktop-packed / windows-goldens / {reference}")}),
            *(("managed native job excluded", (product, f"native-managed-{rid}",
               f"needs.native-build-{rid}.result == 'success'", f"needs.native-build-{rid}.result == 'skipped'"),
               {(f"product/managed/{rid}", "job", f"Test: native-managed-{rid}"),
                *([("product/metal", "job", mac)] if rid == "osx-arm64" else [])})
              for rid in ("linux-x64", "linux-arm64", "osx-arm64", "win-x64")),
            ("render packet left out of the joined Mac job",
             (product, "native-managed-osx-arm64", "needs.gpu-test-output.result == 'success' }}", "false }}"),
             {("product/metal", "step", packet), ("product/metal", "step", "Test: native Metal renderer programs")}),
            ("world data job excluded", (product, "native-worlddata", "needs.scope.outputs.native == 'true'", "false"),
             {(f"product/worlddata/{rid}", "job", f"Test: native-worlddata-{rid}")
              for rid in ("linux-x64", "linux-arm64", "win-x64")}),
            ("renderer fault part omitted",
             (product, "native-gpu-faults-linux-x64", "part: [1, 2, 3]", "part: [1, 2]"),
             {("product/vulkan-faults/3", "job", "Test: native-gpu-faults-linux-x64 (3)")}),
            ("unsupported job renamed", (product, "native-smoke-unsupported", unsupported, "Test: native-smoke-musl"),
             {("product/unsupported", "job", unsupported)}),
            ("unsupported job excluded", (product, "native-smoke-unsupported", "needs.scope.outputs.native == 'true'",
                                          "github.event_name == 'merge_group'"),
             {("product/unsupported", "job", unsupported)}),
            ("skipped job with a required job's name",
             (product, "native-smoke-unsupported", "  native-smoke-unsupported:\n",
              f"  unsupported-pr:\n    name: '{unsupported}'\n    if: github.event_name == 'pull_request'\n"
              "    runs-on: ubuntu-24.04\n    steps:\n      - run: make\n\n  native-smoke-unsupported:\n"),
             {("product/unsupported", "job", unsupported)}),
            ("two jobs with one name", (product, "native-managed-osx-arm64", mac + "${{ matrix.none }}", linux),
             {("product/managed/osx-arm64", "job", mac), ("product/metal", "job", mac),
              ("product/startup-refusals", "job", linux), ("product/vulkan", "job", linux)}),
            ("job removed from a called workflow",
             ("metal-packed-qualification.yml", "verdict", re.search(r"^  verdict:\n.*", WORKFLOWS[
                 "metal-packed-qualification.yml"], re.M | re.S)[0], ""),
             {("metal-packed-macos-15/verdict", "job", "metal-packed-macos-15 / CI passed")}),
            ("step renamed in one of the two jobs that have it",
             (product, "native-smoke-unsupported", receipt, "Verify the receipt"),
             {("product/unsupported", "step", receipt)}),
            ("step that no longer runs on Linux",
             (product, "native-smoke", "if: runner.os == 'Linux'", "if: runner.os == 'Windows'"),
             {(f"product/smoke/{rid}", "step", headless_jit) for rid in ("linux-x64", "linux-arm64")}),
            ("archive renamed", (product, "native-pack", "name: khaoz-native-package", "name: khaoz-native-packages"),
             {("product/package", "archive", "khaoz-native-package")}),
            ("archive uploaded by the window job instead",
             (cell, "packed", "if: inputs.window-profiles == ''\n        with:\n          name: desktop-publish-sizes-",
              "if: inputs.window-profiles != ''\n        with:\n          name: desktop-publish-sizes-"),
             {(f"desktop-packed/{rid}/{mode}", "archive", f"desktop-publish-sizes-{rid}")
              for rid in ("linux-x64", "linux-arm64", "osx-arm64", "win-x64") for mode in ("jit", "aot")}),
            ("runner changed", ("metal-packed-qualification.yml", "smoke", "runs-on: macos-15", "runs-on: macos-26"),
             {("metal-packed-macos-15/draw", "runner", "macos-15")}),
            ("archive that waits for an output no run gives",
             ("cross-platform-gpu.yml", "vulkan-stage",
              "available == 'true'\n        with:\n          name: vulkan-suite-native-linux-x64",
              "available == 'false'\n        with:\n          name: vulkan-suite-native-linux-x64"),
             {("all/vulkan-stage", "open archive", "vulkan-suite-native-linux-x64")}),
            ("archive uploaded by a second job",
             (product, "linux", "name: product-ci-linux-x64", "name: khaoz-native-package"),
             {("product/package", "shared archive", "khaoz-native-package")}),
            ("required job on a runner GitHub does not host",
             ("desktop-packed-qualification.yml", "desktop-sizes", "runs-on: ubuntu-26.04", "runs-on: self-hosted"),
             {("desktop-packed/sizes", "unlisted runner", "self-hosted")}),
            ("diagnostic job added", ("metal-packed-qualification.yml", "verdict", "  verdict:\n",
                                      "  heap:\n    name: 'Diagnose: heap'\n    runs-on: macos-15\n    steps:\n"
                                      "      - run: make\n\n  verdict:\n"),
             {("metal-packed-macos-15", "diagnosis", "metal-packed-macos-15 / Diagnose: heap")}),
        ):
            with self.subTest(label):
                self.assertEqual(expected, mismatches(edit(*change)))

    def test_a_matrix_script_that_plans_fewer_jobs_is_reported(self):
        window = "desktop-packed / gpu-packed-window (win-x64, windows-2025, win32-lavapipe win32-swiftshader)"
        for script, old, new, expected in (
            ("gpu-test-shards.py", 'for shard in shards(plan):', 'for shard in shards(plan)[:-1]:',
             {(f"all/{api}/{provider}/{shard}", "job", f"{leg} / {shard}") for api, provider, leg in (
                 ("vulkan", "control", "ubuntu-latest / vulkan-native-control"),
                 ("vulkan", "candidate", "ubuntu-latest / vulkan-native-candidate"),
                 ("metal", "control", "macos-26 / metal-native-control"),
                 ("metal", "candidate", "macos-26 / metal-native-candidate"))
              for shard in SHARDS["shards"](api + "-native")[-1:]}
             | {(f"all/windows-vulkan/candidate/{shard}", "job", f"windows-latest / vulkan-native / {shard}")
                for shard in SHARDS["shards"]("windows-vulkan-native")[-1:]}
             | {(f"{STOCK_METAL}/{shard}", "job", f"macos-26 / {STOCK_METAL} / {shard}")
                for shard in SHARDS["shards"](STOCK_METAL)[-1:]}),
            ("ci_product_pr_routes.py", "('win32-lavapipe', 'win32-swiftshader')", "('win32-lavapipe',)",
             {(f"desktop-packed/window/{profile}", "job", f"{window} / Test: win-x64 packed window profiles")
              for profile in ("win32-lavapipe", "win32-swiftshader")}),
        ):
            with self.subTest(script), tempfile.TemporaryDirectory() as scratch:
                checkout = Path(scratch)
                (checkout / "scripts").mkdir()
                for source in [*ROOT.iterdir(), *SCRIPTS.iterdir()]:
                    copy = checkout / source.relative_to(ROOT)
                    if source.name == script:
                        text = source.read_text()
                        self.assertEqual(1, text.count(old))
                        copy.write_text(text.replace(old, new))
                    elif source != SCRIPTS:
                        copy.symlink_to(source)
                self.assertEqual(expected, mismatches(root=checkout))


class ReaderTests(unittest.TestCase):
    ENTRY = """\
on:
  workflow_dispatch:
env:
  MODE: fast
jobs:
  plan:
    runs-on: ubuntu-24.04
    steps:
      - run: make plan
  build:
    name: Build ${{ matrix.rid }}
    needs: plan
    if: github.event_name == 'workflow_dispatch'
    strategy:
      matrix:
        rid: [linux-x64]
    runs-on: ubuntu-24.04
    steps:
      - id: setup
        run: make setup
      - if: env.MODE == 'fast' && steps.setup.outcome == 'success'
        run: make build
  publish:
    uses: ./.github/workflows/called.yml
    with:
      full: true
"""
    CALLED = """\
on:
  workflow_call:
    inputs:
      full:
        type: boolean
        required: true
jobs:
  package:
    runs-on: ubuntu-24.04
    steps:
      - run: make package
"""

    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)

    def names(self, entry):
        dispatch = Dispatch({"entry.yml": entry, "called.yml": self.CALLED}, self.root, {})
        return [job.name for job in dispatch.jobs("entry.yml", {})]

    def test_reader_resolves_only_known_unique_block_anchors(self):
        steps = [{"run": "echo test"}]
        self.assertEqual(
            {"first": {"steps": steps}, "second": {"steps": steps}},
            Document("fixture.yml", "first:\n  steps: &shared\n    - run: echo test\nsecond:\n  steps: *shared\n").read())
        for text in ("first: *missing\n", "first: &shared\n  - one\nsecond: &shared\n  - two\n",
                     "first: &shared\n  key: value\nsecond:\n  <<: *shared\n",
                     "first: &shared\n  key: value\nsecond: {<<: *shared}\n"):
            with self.subTest(text=text), self.assertRaises(Unreadable):
                Document("fixture.yml", text).read()

    def test_a_construct_the_reader_does_not_know_is_refused_by_name(self):
        writer = 'echo MODE=slow >> "$GITHUB_ENV"'
        for file in ("scripts/mode.sh", ".github/actions/mode/action.yml"):
            (self.root / file).parent.mkdir(parents=True)
            (self.root / file).write_text(writer)
        (self.root / "scripts/print.sh").write_text("echo MODE=slow")
        self.assertEqual(["plan", "Build linux-x64", "publish / package"], self.names(self.ENTRY))
        literal = self.ENTRY.replace("Build ${{ matrix.rid }}", "Build linux-x64")
        self.assertEqual(["plan", "Build linux-x64", "publish / package"], self.names(literal))
        with self.assertRaises(Unreadable):
            self.names(literal.replace("rid: [linux-x64]", "rid: [linux-x64, linux-arm64]"))
        condition, setup, rid = "if: github.event_name == 'workflow_dispatch'", "run: make setup", "rid: [linux-x64]"
        for label, old, new, refused in (
            ("job key", condition, "container: ubuntu", ("entry.yml", "build", "container")),
            ("anchor", "needs: plan", "needs: &first plan", ("entry.yml", "line 12", "needs: &first plan")),
            ("name only the run knows", "Build ${{ matrix.rid }}", "Build ${{ matrix.rid }} ${{ github.sha }}",
             ("entry.yml", "build", "Build ${{ matrix.rid }} ${{ github.sha }}")),
            ("condition only the run knows", condition, "if: github.ref == 'main'",
             ("entry.yml", "build", "github.ref == 'main'")),
            ("function", condition, "if: hashFiles('native') != ''", ("entry.yml", "build", "hashFiles")),
            ("matrix exclusion", rid, rid + "\n        exclude: []", ("entry.yml", "build", "exclude")),
            ("missing step", "id: setup", "id: prepare", ("entry.yml", "build", "steps.setup.outcome")),
            ("env a step writes", setup, "run: " + writer, ("entry.yml", "build", "env.MODE")),
            ("env a script writes", setup, "run: sh scripts/mode.sh", ("entry.yml", "build", "env.MODE")),
            ("env a script writes from the workspace", setup, 'run: sh "$GITHUB_WORKSPACE/scripts/mode.sh"',
             ("entry.yml", "build", "env.MODE")),
            ("env a script prints", setup, 'run: sh scripts/print.sh >> "$GITHUB_ENV"', ("entry.yml", "build", "env.MODE")),
            ("env an action writes", setup, "uses: ./.github/actions/mode", ("entry.yml", "build", "env.MODE")),
            ("env outside a step", condition, "if: env.MODE == 'fast'", ("entry.yml", "build", "env.MODE")),
            ("number that is not a plain decimal", condition, "if: \"'1e1' == 10\"", ("entry.yml", "build", "1e1")),
            ("matrix key in another case", "Build ${{ matrix.rid }}", "Build ${{ matrix.RID }}",
             ("entry.yml", "build", "matrix.RID")),
            ("condition with a line break", condition, "if: |\n      ${{ false }}",
             ("entry.yml", "build", "${{ false }}\n")),
            ("text for a boolean input", "full: true", "full: 'true'", ("called.yml", "full", "true")),
            ("cycle of needs", "  plan:\n", "  plan:\n    needs: build\n", ("entry.yml", "plan", "a cycle of needs")),
        ):
            self.assertEqual(1, self.ENTRY.count(old))
            changed = self.ENTRY.replace(old, new)
            with self.subTest(label):
                with self.assertRaises(Unreadable) as refusal:
                    self.names(changed)
                error = refusal.exception
                self.assertEqual(refused, (error.file, error.where, error.construct))


if __name__ == "__main__":
    unittest.main()
