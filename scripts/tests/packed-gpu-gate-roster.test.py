"""Each required Gate 3 row names a job, steps, archives and runner that its own route really has."""

from pathlib import Path
import re
import sys
import tempfile
import unittest

SCRIPTS = Path(__file__).resolve().parents[1]
ROOT = SCRIPTS.parent
sys.path.insert(0, str(SCRIPTS))
from packed_gpu_gate_host import workflow
from packed_gpu_gate_routes import HEADLESS, MINIMUM, PACKED, WSI, required_rows
from packed_gpu_gate_workflows import EXECUTE, Dispatch, Unreadable

WORKFLOWS = {path.name: path.read_text() for path in (ROOT / ".github/workflows").glob("*.yml")}
# The dispatch inputs documented for a Gate 3 set.
INPUTS = {
    "product": {},
    "all": dict(legs="all", vulkanImplementation="both", metalImplementation="both"),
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


def jobs(route, workflows=WORKFLOWS, root=ROOT):
    return Dispatch(workflows, root, PLANNED).jobs(Path(workflow(route)).name, INPUTS[route])


def mismatches(workflows=WORKFLOWS, root=ROOT):
    """What each row asks for that the jobs of its route do not have."""
    rows = required_rows()
    routes = {route: jobs(route, workflows, root) for route in {row.route for row in rows}}
    found = set()
    for row in rows:
        named = [job for job in routes[row.route] if job.name == row.job]
        if len(named) != 1:
            found.add((row.key, "job", row.job))
            continue
        job, = named
        found |= {(row.key, "step", name) for name in row.steps
                  if [step.runs is not False for step in job.steps if step.name == name] != [True]}
        found |= {(row.key, "archive", name) for name in row.artifacts if job.uploads.count(name) != 1}
        if row.runner and row.runner != job.runner:
            found.add((row.key, "runner", row.runner))
    return found


def edit(file, job, old, new):
    block = re.search(rf"^  {job}:\n(?:(?: {{3}}.*)?\n)*", WORKFLOWS[file], re.M)[0]
    assert WORKFLOWS[file].count(block) == block.count(old) == 1, (file, job, old)
    return {**WORKFLOWS, file: WORKFLOWS[file].replace(block, block.replace(old, new))}


class RosterTests(unittest.TestCase):
    def test_every_row_matches_the_job_its_route_runs(self):
        self.assertEqual(set(), mismatches())

    def test_a_workflow_change_that_breaks_a_row_is_reported_for_that_row(self):
        product, headless, cell = "product-ci.yml", "vulkan-headless-qualification.yml", "gpu-packed-cell.yml"
        reference, unsupported = "Test: freeze the managed Vulkan reference", "Test: native-smoke-unsupported"
        receipt, linux = "Verify native package receipt", "Test: native-gpu-linux-x64"
        headless_jit = "Test: native package JIT on headless Linux SDK"
        for label, change, expected in (
            ("reference job renamed", (headless, "reference", reference, "Test: bake the managed Vulkan reference"),
             {("vulkan-headless-linux-arm64/reference", "job", f"vulkan-headless-linux-arm64 / {reference}"),
              ("vulkan-headless-windows/reference", "job", f"vulkan-headless-windows / {reference}"),
              ("desktop-packed/reference", "job", f"desktop-packed / windows-goldens / {reference}")}),
            ("unsupported job renamed", (product, "native-smoke-unsupported", unsupported, "Test: native-smoke-musl"),
             {("product/unsupported", "job", unsupported)}),
            ("unsupported job excluded", (product, "native-smoke-unsupported", "needs.scope.outputs.native == 'true'",
                                          "github.event_name == 'merge_group'"),
             {("product/unsupported", "job", unsupported)}),
            ("two jobs with one name", (product, "native-gpu-osx-arm64", "Test: native-gpu-osx-arm64", linux),
             {("product/metal", "job", "Test: native-gpu-osx-arm64"), ("product/startup-refusals", "job", linux),
              ("product/vulkan", "job", linux), ("product/sanitized", "job", linux)}),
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
            ("runner changed", ("cross-platform-gpu.yml", "metal-window-fixture", "runs-on: macos-26", "runs-on: macos-15"),
             {("all/cocoa-fixture", "runner", "macos-26")}),
        ):
            with self.subTest(label):
                self.assertEqual(expected, mismatches(edit(*change)))

    def test_a_matrix_script_that_plans_fewer_jobs_is_reported(self):
        window = "desktop-packed / gpu-packed-window (win-x64, windows-2025, win32-lavapipe win32-swiftshader)"
        for script, old, new, expected in (
            ("gpu-test-shards.py", 'for shard in shards(leg["backend"]):', 'for shard in shards(leg["backend"])[:-1]:',
             {(f"all/{api}/{provider}/{shard}", "job", f"{leg} / {shard}") for api, provider, leg, shard in (
                 ("vulkan", "control", "ubuntu-latest / vulkan-native-control", "render-12"),
                 ("vulkan", "candidate", "ubuntu-latest / vulkan-native-candidate", "render-12"),
                 ("metal", "control", "macos-26 / metal-native-control", "render-2"),
                 ("metal", "candidate", "macos-26 / metal-native-candidate", "render-2"),
                 ("direct3d11", "control", "windows-latest / direct3d11-native", "render-4"))}
             | {("all/cocoa-fixture", "job", "Build: Metal window fixture")}),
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
    def test_a_construct_the_reader_does_not_know_is_refused_by_name(self):
        metal, probe = "metal-packed-qualification.yml", "vulkan-window-system-probe.yml"
        for route, change, construct in (
            (MINIMUM, (metal, "smoke", "timeout-minutes: 35", "container: ubuntu"), "container"),
            (MINIMUM, (metal, "smoke", "runs-on: macos-15", "runs-on: &runner macos-15"), "runs-on: &runner macos-15"),
            (MINIMUM, (metal, "smoke", "packed Metal on macOS 15", "packed Metal at ${{ github.sha }}"),
             "Test: packed Metal at ${{ github.sha }}"),
            (MINIMUM, (metal, "verdict", "if: always()", "if: always() && hashFiles('native') != ''"), "hashFiles"),
            (MINIMUM, (metal, "verdict", "if: always()", "if: github.ref == 'refs/heads/main'"),
             "github.ref == 'refs/heads/main'"),
            (WSI, (probe, "probe", "matrix:\n", "matrix:\n        exclude: []\n"), "exclude"),
            ("all", ("cross-platform-gpu.yml", "legs", "id: pick", "id: choose"), "steps.pick.outputs.physics-rids"),
        ):
            with self.subTest(construct), self.assertRaises(Unreadable) as refusal:
                jobs(route, edit(*change))
            self.assertEqual((change[0], construct), (refusal.exception.file, refusal.exception.construct))


if __name__ == "__main__":
    unittest.main()
