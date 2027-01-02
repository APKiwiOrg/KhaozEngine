#!/usr/bin/env python3
"""Which runs may read, write and maintain the native object caches."""

import json
import os
from pathlib import Path
import re
import runpy
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

SCRIPTS = Path(__file__).resolve().parents[1]
ROOT = SCRIPTS.parent
sys.path[:0] = [str(SCRIPTS), str(Path(__file__).resolve().parent)]
import native_object_policy as policy
from packed_gpu_gate_workflows import Document, STATUS, status_checked

ScopedRun = runpy.run_path(str(Path(__file__).with_name("ci-product-build.test.py")))["ScopedRun"]
PRODUCT = Document("product-ci.yml", (ROOT / ".github/workflows/product-ci.yml").read_text(encoding="utf-8")).read()
JOBS = PRODUCT["jobs"]
BUILDS = tuple(f"native-build-{rid}" for rid in policy.COMPARED_RIDS)
COMPARES = tuple(f"native-object-bytes-{rid}" for rid in policy.STORED_RIDS)
MAC_COMPARE = f"native-object-bytes-{policy.MAC_RID}"
LIBRARY_ROSTER = {"test-secrets", "scope", *BUILDS, "native-worlddata", "native-pack", "native-smoke", "native-smoke-unsupported",
                  *COMPARES, MAC_COMPARE, "ci-passed"}
EVENTS = ("pull_request", "merge_group", "push", "schedule", "workflow_dispatch")


def step(job, key, value):
    found = [item for item in JOBS[job]["steps"] if value in str(item.get(key, ""))]
    assert len(found) == 1, (job, key, value, len(found))
    return found[0]


def dispatched(library, **values):
    """A run with the Scope outputs of a dispatch, which routes no pull request lane."""
    scope = {"full": "true", "reuse": "false", "group-reuse": "false", "native": "true", "candidate": "true",
             "build": "true", "water": "true", "physics": "true", "segments": "[]", "test-parts": "[1,2,3]",
             "ready-build": "true",
             "pr-tooling-suites": "[]"}
    return ScopedRun({"github.event_name": "workflow_dispatch", "inputs.native-library": library,
                      "needs.scope.result": "success", "github.ref": "refs/heads/main",
                      **{f"needs.scope.outputs.{name}": value for name, value in scope.items()}, **values})


def steps_that_run(job, run):
    return [item for item in JOBS[job]["steps"] if run.holds(run.condition(item.get("if", True)))]


class ReuseTests(unittest.TestCase):
    ROWS = ("native-build-linux-x64", "native-build-linux-arm64", "native-worlddata")
    WINDOWS = ("native-build-win-x64", "native-worlddata")
    SYSTEMS = {"linux-x64": "Linux", "linux-arm64": "Linux", "osx-arm64": "macOS", "win-x64": "Windows"}

    def test_only_a_platform_that_scope_allows_restores_and_nothing_else_writes(self):
        for job in (*self.ROWS, "native-build-win-x64"):
            restore, tools = step(job, "id", "objects"), step(job, "id", "windows-tools")
            self.assertEqual([True, True], [restore["continue-on-error"], tools["continue-on-error"]])
            self.assertLess(JOBS[job]["steps"].index(tools), JOBS[job]["steps"].index(restore))
            for rid, system in self.SYSTEMS.items():
                for allowed in ([], ["linux-x64"], list(policy.STORED_RIDS)):
                    for digest in ("", "a" * 64) if rid == "win-x64" else ("",):
                        with self.subTest(job=job, rid=rid, allowed=allowed, digest=digest):
                            run = ScopedRun({"matrix.rid": rid, "runner.os": system, "steps.windows-tools.outputs.digest": digest,
                                             "needs.scope.outputs.reuse-objects": json.dumps(allowed)})
                            self.assertEqual(rid in allowed and (rid != "win-x64" or bool(digest)), run.holds(run.condition(restore["if"])))
                            self.assertEqual(rid in allowed and rid == "win-x64", run.holds(run.condition(tools["if"])))

    def test_a_windows_build_reuses_what_was_restored_and_only_a_library_run_fills(self):
        tools = {"steps.tools.outputs.cmake": "cmake.exe", "steps.tools.outputs.ccache": "ccache.exe", "runner.os": "Windows"}
        for job, mode in zip(self.WINDOWS, ("shipping", "worlddata")):
            build = step(job, "id", "windows-build")
            upload, = (item for item in JOBS[job]["steps"] if item.get("with", {}).get("name") in (
                "native-objects-build-${{ matrix.rid }}", "native-objects-worlddata-${{ matrix.rid }}"))
            self.assertGreater(JOBS[job]["steps"].index(upload), JOBS[job]["steps"].index(build))
            for library, match, filled, objects in ((True, None, "true", "fill"), (True, None, "false", "fill"),
                                                    (False, "native-objects-v2-1", None, "reuse"), (False, None, None, "")):
                with self.subTest(job=job, library=library, match=match, filled=filled):
                    run = ScopedRun({**tools, "inputs.native-library": library, "steps.objects.outputs.cache-matched-key": match,
                                     "steps.windows-build.outputs.filled": filled})
                    self.assertEqual((mode, objects, "ccache.exe"), (build["with"]["mode"], run.text(build["with"]["objects"]),
                                                                     run.text(build["with"]["ccache"])))
                    self.assertEqual(filled == "true", run.holds(run.condition(upload["if"])))
            asked = step(job, "id", "windows-tools")
            self.assertEqual((build["uses"], "tools", "cmake.exe", "ccache.exe"), (
                asked["uses"], asked["with"]["mode"], *(ScopedRun(tools).text(asked["with"][name]) for name in ("cmake", "ccache"))))
        action = Document("action.yml", (ROOT / ".github/actions/native-windows-test/action.yml").read_text(encoding="utf-8")).read()
        last = action["runs"]["steps"][-1]
        given = ScopedRun({"inputs.mode": "worlddata", "inputs.objects": "fill", "inputs.ccache": "ccache.exe",
                           f"steps.{last['id']}.outputs.digest": "d", f"steps.{last['id']}.outputs.filled": "true"})
        self.assertEqual(("worlddata", "fill", "ccache.exe"), tuple(given.text(last["env"][name]) for name in ("MODE", "OBJECTS", "CCACHE_EXE")))
        self.assertEqual(("d", "true"), tuple(given.text(action["outputs"][name]["value"]) for name in ("digest", "filled")))
        self.assertEqual('scripts/native-windows-ci.ps1 -Mode $env:MODE -Objects "$env:OBJECTS"', last["run"])

    def test_every_linux_build_runs_the_same_compiler_command_and_only_a_restore_reuses(self):
        # GitHub calls a restore that found nothing or broke a success too. Only one that worked names a key.
        for job in self.ROWS:
            build = step(job, "run", "khaoz-native-manylinux bash")
            for library, outcome, match, mode, options in (
                (True, "skipped", None, "fill", ["--objects", "/objects", "--ccache", "/tools/ccache", "--compile-all"]),
                (False, "success", "native-objects-v2-1", "reuse", ["--objects", "/objects", "--ccache", "/tools/ccache"]),
                (False, "success", None, "compile", ["--objects", "/objects", "--ccache", "/tools/ccache", "--compile-all"]),
                (False, "failure", None, "compile", ["--objects", "/objects", "--ccache", "/tools/ccache", "--compile-all"]),
                (False, "skipped", None, "compile", ["--objects", "/objects", "--ccache", "/tools/ccache", "--compile-all"]),
            ):
                with self.subTest(job=job, library=library, outcome=outcome, match=match):
                    run = ScopedRun({"inputs.native-library": library, "steps.objects.outcome": outcome,
                                     "steps.objects.outputs.cache-matched-key": match})
                    self.assertEqual(mode, run.text(build["env"]["OBJECTS"]))
                    self.assertEqual(options, object_options(build["run"], mode))

    def test_a_restore_that_broke_leaves_nothing_for_the_build(self):
        sanitizer = Document("native-sanitizer-cache.yml", (ROOT / ".github/workflows/native-sanitizer-cache.yml").read_text(
            encoding="utf-8")).read()["jobs"]["objects"]["steps"]
        gpu = Document("cross-platform-gpu.yml", (ROOT / ".github/workflows/cross-platform-gpu.yml").read_text(encoding="utf-8")).read()
        suite, = (job["steps"] for job in gpu["jobs"].values()
                  if any(item.get("id") == "nuget-cache" for item in job.get("steps", [])))
        rows = [(JOBS[job]["steps"], "Linux", "objects", "khaoz-native-manylinux bash", "native/out/native-objects")
                for job in self.ROWS]
        rows += [(JOBS["native-sanitized"]["steps"], "Linux", "objects", "khaoz-native-sanitizer bash", "temp/native-objects"),
                 (sanitizer, "Linux", "objects", "khaoz-native-sanitizer bash", "temp/native-objects"),
                 (suite, "Windows", "nuget-cache", "rm -rf ~/.nuget/packages", "home/.nuget/packages")]
        for steps, system, name, command, place in rows:
            for match in (None, "a-key-1"):
                with self.subTest(place=place, match=match), tempfile.TemporaryDirectory() as folder:
                    root = Path(folder)
                    half = root / place / "half"
                    half.mkdir(parents=True)
                    docker = root / "docker"
                    docker.write_text("#!/bin/sh\ncat > /dev/null\n")
                    docker.chmod(0o755)
                    use, = (item for item in steps if command in item.get("run", ""))
                    run = ScopedRun({f"steps.{name}.outputs.cache-matched-key": match, "runner.os": system})
                    if run.holds(run.condition(use.get("if", True))):
                        script = use["run"].partition(" <<'OFFLINE'")[0]
                        subprocess.run(["bash", "-e", "-c", script], check=True, cwd=root, stdin=subprocess.DEVNULL, env={
                            "PATH": f"{root}{os.pathsep}{os.environ['PATH']}", "HOME": str(root / "home"),
                            "RUNNER_TEMP": str(root / "temp"), "BUILD_TOOLS": "/tools",
                            **{key: run.text(use["env"][key]) for key in ("OBJECTS", "RESTORED") if key in use.get("env", {})}})
                    self.assertEqual(match is not None, half.exists())

    def test_mac_builds_only_reuse_objects_from_a_confirmed_intact_restore(self):
        build = step("native-build-osx-arm64", "name", "Build and test macOS")
        job = JOBS["native-build-osx-arm64"]
        for event, repository, expected in (("pull_request", "own/engine", True), ("pull_request", "fork/engine", False),
                                            ("merge_group", None, True), ("workflow_dispatch", None, False)):
            with self.subTest(event=event, repository=repository):
                run = ScopedRun({"github.event_name": event, "github.repository": "own/engine",
                                 "github.event.pull_request.head.repo.full_name": repository})
                seed = run.text(job["env"]["MAC_SEED"])
                options = object_options(build["run"], "", mac_seed=seed)
                self.assertEqual(expected, seed == "true")
                if expected:
                    self.assertEqual("mac-native-objects", Path(options[1]).name)
                    self.assertEqual(["--ccache", "/tools/ccache", "--compile-all"], options[2:])
                else:
                    self.assertEqual([], options)

        identify = step("native-build-osx-arm64", "id", "mac-toolchain")
        for seed, verdict, library, permitted in ((True, True, False, True), (True, False, False, False),
                                                   (False, True, False, False), (True, True, True, False)):
            with self.subTest(seed=seed, verdict=verdict, library=library):
                run = ScopedRun({"env.MAC_SEED": str(seed).lower(), "needs.scope.outputs.mac-reuse": str(verdict).lower(),
                                 "inputs.native-library": library, "runner.os": "macOS"})
                self.assertEqual(permitted, run.holds(run.condition(identify["if"])))

        key = "native-objects-v1-build-osx-arm64-toolchain-1"
        for outcome, match, valid, expected in (("success", key, True, True), ("success", key, False, False),
                                                 ("success", "", True, False), ("failure", key, True, False)):
            with self.subTest(outcome=outcome, match=match, valid=valid):
                run = ScopedRun({"steps.mac-restore.outcome": outcome, "steps.mac-restore.outputs.cache-matched-key": match})
                setting = run.text(build["env"]["MAC_RESTORED"])
                options = object_options(build["run"], "", mac_seed="true", restored=setting, intact=valid)
                self.assertEqual(not expected, "--compile-all" in options)

    def test_mac_build_donates_only_when_it_fills_new_cache_entries(self):
        job = "native-build-osx-arm64"
        trim = step(job, "id", "mac-seed")
        upload, = (action for action in JOBS[job]["steps"]
                   if action.get("with", {}).get("name") == "native-objects-build-osx-arm64")
        for misses in (0, 1):
            with self.subTest(misses=misses), tempfile.TemporaryDirectory() as directory:
                root = Path(directory).resolve()
                checkout = root / "checkout"
                checkout.mkdir()
                scripts = checkout / "native/scripts"
                scripts.parent.mkdir()
                scripts.symlink_to(ROOT / "native/scripts", target_is_directory=True)
                receipt = checkout / "qualified-build.json"
                receipt.write_text(json.dumps({"cache_misses": misses}))
                cache = checkout / "native/out/mac-native-objects"
                used, old = (cache / "a/b" / (letter * 38) for letter in ("c", "d"))
                used.parent.mkdir(parents=True)
                for file in (used, old):
                    file.write_text("cached")
                marker = root / "mac-build-start"
                marker.touch()
                os.utime(marker, (2, 2))
                os.utime(old, (2, 2))
                output, summary = (root / name for name in ("output", "summary"))
                output.touch()
                subprocess.run(["bash", "-eo", "pipefail", "-c", trim["run"]], check=True, cwd=checkout,
                               env={**os.environ, "BUILD_DIR": ".", "RUNNER_TEMP": directory,
                                    "GITHUB_OUTPUT": str(output), "GITHUB_STEP_SUMMARY": str(summary)})
                values = dict(line.split("=", 1) for line in output.read_text().splitlines())
                run = ScopedRun({"steps.mac-seed.outputs.started": values.get("started")})
                self.assertEqual(bool(misses), run.holds(run.condition(upload["if"])))
                self.assertEqual(not misses, old.exists())
                self.assertTrue(used.exists())

    def test_product_ci_saves_no_objects(self):
        saves = [(name, item["with"]["key"]) for name, job in JOBS.items() for item in job.get("steps", [])
                 if "actions/cache" in item.get("uses", "") and "cache/restore" not in item["uses"]
                 and ("native-objects" in item["with"]["key"] or "native-objects" in item["with"]["path"])]
        self.assertEqual([], saves)

    def test_every_platform_but_windows_keeps_a_copy_of_its_build_tools(self):
        for rid, system in self.SYSTEMS.items():
            for job, kinds in ((f"native-build-{rid}", {"restore", "save"}), ("native-worlddata", {"restore"})):
                with self.subTest(job=job, rid=rid):
                    run = dispatched(False, **{"github.event_name": "push", "matrix.rid": rid, "runner.os": system})
                    used = {item["uses"].partition("@")[0].rpartition("/")[2] for item in steps_that_run(job, run)
                            if "actions/cache/" in item.get("uses", "") and "build-tool-archives" in item["with"]["path"]}
                    self.assertEqual(kinds if system != "Windows" else set(), used)

    def test_maintenance_trims_the_downloads_under_the_names_that_main_saves(self):
        gpu = Document("cross-platform-gpu.yml", (ROOT / ".github/workflows/cross-platform-gpu.yml").read_text(encoding="utf-8")).read()
        nuget, = (item for job in gpu["jobs"].values() for item in job.get("steps", []) if item.get("id") == "nuget-cache")
        # Main saves the copy. One that started from the copy before it would hold every package that was ever needed.
        for ref, earlier in (("refs/heads/main", ""), ("refs/pull/7/merge", policy.NUGET_CACHE_PREFIX)):
            run = ScopedRun({"github.ref": ref, "runner.os": "Windows"})
            self.assertEqual(earlier, run.text(nuget["with"]["restore-keys"]))
        names = [nuget["with"]["key"].replace("${{ runner.os }}", "Windows")]
        names += [step(f"native-build-{rid}", "id", "build-tool-archives")["with"]["key"].replace("${{ matrix.rid }}", rid)
                  for rid in policy.LANDING_RIDS]
        self.assertEqual(policy.DOWNLOAD_CACHE_PREFIXES, tuple(name.partition("${{")[0] for name in names))

    def test_the_save_and_the_restores_of_a_store_agree_on_all_that_github_compares(self):
        action = Document("action.yml", (ROOT / ".github/actions/native-object-store/action.yml").read_text(encoding="utf-8")).read()
        save, = (item["with"] for item in action["runs"]["steps"] if "cache/save" in item.get("uses", ""))
        self.assertEqual("${{ inputs.key }}", save["key"])
        for job in (*self.ROWS, "native-build-win-x64", "native-object-bytes-win-x64"):
            restore = step(job, "id", "objects")["with"]
            for rid in policy.STORED_RIDS if job != "native-object-bytes-win-x64" else ["win-x64"]:
                windows = rid == "win-x64"
                run = ScopedRun({"matrix.rid": rid, "needs.scope.outputs.objects-hash": "a" * 64, "github.run_id": "42",
                                 "steps.windows-tools.outputs.digest": "b" * 64 if windows else None,
                                 "steps.fills.outputs.tools": "b" * 64})
                digest = ("b" if windows else "a") * 64
                self.assertEqual(policy.store_key(rid, digest, 42), run.text(restore["key"]))
                self.assertEqual(policy.store_key(rid, digest, ""), run.text(restore["restore-keys"]))
            # The version of a copy is made of the path as it is written and, on Windows, of this switch.
            self.assertEqual((save["path"], True), (restore["path"], restore["enableCrossOsArchive"]))
            self.assertIs(True, save["enableCrossOsArchive"])
            self.assertFalse(save["path"].startswith(("/", "~", "$")))
            if job == "native-object-bytes-win-x64":
                continue
            upload, = (item["with"] for item in JOBS[job]["steps"] if "actions/upload-artifact@" in item.get("uses", "")
                       and item["with"].get("name", "").startswith("native-objects-")
                       and item["with"]["name"].endswith("${{ matrix.rid }}"))
            self.assertEqual(save["path"], upload["path"])


def object_options(script, mode, *, mac_seed="false", restored="false", intact=True):
    """Run the option lines of a build script and return what it passes to the builder."""
    start = script.index("objects=(")
    end = script.index("\n", script.index('"${objects[@]}"', start))
    with tempfile.TemporaryDirectory() as directory:
        checkout = Path(directory) / "checkout"
        checkout.mkdir()
        builder = Path(directory) / "builder"
        builder.write_text('#!/bin/sh\nfor argument; do printf "%s\\n" "$argument"; done\n')
        builder.chmod(0o755)
        checker = ROOT / "native/scripts/native_object_cache.py"
        if restored == "true":
            cache = checkout / "native/out/mac-native-objects"
            cached = cache / ("a/b/" + "c" * 38)
            cached.parent.mkdir(parents=True)
            cached.write_bytes(b"compiled")
            digest = subprocess.check_output([sys.executable, "-B", "-c",
                                              "import sys; from native_object_cache import mac_cache_digest; "
                                              "from pathlib import Path; print(mac_cache_digest(Path(sys.argv[1])))",
                                              str(cache.resolve())], cwd=checker.parent, text=True).strip()
            (cache / "cache.sha256").write_text(digest)
            if not intact:
                cached.write_bytes(b"damaged")
        env = {**os.environ, "OBJECTS": mode, "CCACHE_EXE": "/tools/ccache", "BUILD_PYTHON": str(builder),
               "RID": "linux-x64", "PRESET": "linux-x64", "build": "/b", "DOMAINS": "core", "CMAKE_EXE": "cmake",
               "BUILD_DIR": "/b", "NINJA_EXE": "ninja", "RUNNER_TEMP": directory if mac_seed == "true" else "/runner",
               "MAC_SEED": mac_seed, "MAC_RESTORED": restored,
               "CACHE_CHECK": str(checker), "PYTHON": sys.executable}
        command = ('python3() { if [[ "$2" == native/scripts/native_object_cache.py ]]; then\n'
                   '  "$PYTHON" -B "$CACHE_CHECK" "$3"\nelse\n  "$BUILD_PYTHON" "$@"\nfi; }\n' + script[start:end])
        passed = subprocess.check_output(["bash", "-euo", "pipefail", "-c", command], env=env, cwd=checkout,
                                         text=True).splitlines()
    first = next((index for index, argument in enumerate(passed) if argument == "--objects"), len(passed))
    return passed[first:]


class LibraryRunTests(unittest.TestCase):
    def test_it_runs_its_roster_and_ci_passed_excuses_exactly_the_rest(self):
        run = dispatched(True)
        outcomes = run.with_results(JOBS, {})
        self.assertEqual(LIBRARY_ROSTER, {name for name, result in outcomes.items() if result == "success"})
        finish = step("ci-passed", "uses", "/ci-finish@")["with"]
        listing = step("ci-passed", "id", "library-skips")
        self.assertTrue(run.holds(run.condition(listing["if"])))
        env = {"NEEDS": json.dumps({name: {} for name in JOBS["ci-passed"]["needs"]}),
               "REQUIRED": run.text(listing["env"]["REQUIRED"])}
        with tempfile.TemporaryDirectory() as directory:
            written = Path(directory) / "output"
            subprocess.run(["bash", "-eo", "pipefail", "-c", listing["run"]], check=True,
                           env={**os.environ, **env, "GITHUB_OUTPUT": str(written)})
            run.values["steps.library-skips.outputs.jobs"] = written.read_text().strip().partition("=")[2]
        self.assertEqual(set(JOBS) - LIBRARY_ROSTER, set(run.value(finish["allow-skipped"]).split()))
        # A full pass would mark the tree as tested, and this run tests only the library.
        self.assertEqual("false", run.value(finish["full"]))

    def test_every_other_run_skips_the_byte_check_and_ci_passed_allows_it(self):
        finish = step("ci-passed", "uses", "/ci-finish@")["with"]
        routes = runpy.run_path(str(SCRIPTS / "ci_product_pr_routes.py"))
        for event in EVENTS:
            for pr_full in ("true", "false"):
                run = dispatched(False, **{
                    "github.event_name": event, "needs.scope.outputs.pr-full": pr_full,
                    "needs.scope.outputs.pr-full-skips": json.dumps(routes["full_non_test_skips"](event)),
                    **{f"needs.{name}.result": "success" for name in BUILDS},
                    "needs.native-worlddata.result": "success"})
                for name in (*COMPARES, MAC_COMPARE):
                    with self.subTest(event=event, pr_full=pr_full, job=name):
                        self.assertFalse(run.runs(JOBS[name]))
                        excused = json.loads(run.value(finish["allow-skipped-always"]) or "[]")
                        if run.value(finish["full"]) != "true":
                            excused += run.value(finish["allow-skipped"]).split()
                        self.assertIn(name, excused)

    def test_only_the_automatic_carry_dispatch_skips_the_mac_comparison(self):
        for carry in ("true", "false"):
            with self.subTest(carry=carry):
                run = dispatched(True, **{"needs.scope.outputs.carry-native": carry,
                                          "needs.native-build-osx-arm64.result": "success"})
                self.assertEqual(carry == "false", run.runs(JOBS[MAC_COMPARE]))
                required = run.text(step("ci-passed", "id", "library-skips")["env"]["REQUIRED"]).split()
                self.assertEqual(carry == "false", MAC_COMPARE in required)
        lookup = step("scope", "id", "takeover")
        for actor, wanted in (("github-actions[bot]", True), ("maintainer", False)):
            run = ScopedRun({"inputs.native-library": True, "inputs.carry-native": True,
                             "github.ref": "refs/heads/main", "github.actor": actor, "steps.plan.outputs.native": "true"})
            self.assertEqual(wanted, run.holds(run.condition(lookup["if"])))

    def test_the_package_smoke_of_a_library_run_takes_no_scarce_machine(self):
        for library, expected in ((True, set(policy.LINUX_RIDS)), (False, set(policy.COMPARED_RIDS))):
            run = dispatched(library)
            rows = run.value(JOBS["native-smoke"]["strategy"]["matrix"])["include"]
            self.assertEqual(expected, {row["rid"] for row in rows})
            if library:
                self.assertTrue(all(row["runner"].startswith("ubuntu") for row in rows))

    def test_the_step_that_marks_a_good_comparison_runs_for_equal_bytes_beside_reused_objects_only(self):
        for job, rid in zip(COMPARES, policy.LINUX_RIDS):
            self.assertEqual(f"{policy.COMPARE_JOB}{rid}", JOBS[job]["name"])
            mark = step(job, "name", policy.EQUAL_STEP)
            for status, reused, good in (("equal", "7", True), ("equal", "0", False), ("no-partner", "0", False),
                                         ("different", "7", False), ("unreadable", "7", False)):
                run = ScopedRun({"steps.compare.outputs.status": status, "steps.compare.outputs.reused": reused})
                self.assertEqual(good, run.holds(run.condition(mark["if"])), (status, reused))

    def test_the_windows_check_reads_both_jobs_and_writes_the_finding_that_maintenance_looks_for(self):
        job = JOBS["native-object-bytes-win-x64"]
        self.assertEqual(f"{policy.COMPARE_JOB}win-x64", job["name"])
        fetched = {item["with"].get("name") or item["with"]["artifact-ids"]: (item["with"]["path"], item.get("if"))
                   for item in job["steps"] if "download-artifact@" in item.get("uses", "")}
        kept = {item["with"]["name"].replace("${{ matrix.rid }}", "win-x64"): item["with"]["path"].splitlines()
                for name in ReuseTests.WINDOWS for item in JOBS[name]["steps"] if "upload-artifact@" in item.get("uses", "")}
        self.assertLessEqual({*policy.store_artifacts("win-x64")}, kept.keys())
        temp, filled = "${{ runner.temp }}", "steps.fills.outputs.tools"
        for store, results in zip(policy.STORE_JOBS, ("native-results-win-x64", "native-worlddata-results-win-x64")):
            self.assertEqual((f"{temp}/fills/{store}", None), fetched.pop(results))
            self.assertIn(f"${{{{ env.BUILD_DIR }}}}/{policy.FILL_RECORD}", kept[results])
            self.assertEqual((f"{temp}/fresh/{store}", filled), fetched.pop(f"${{{{ steps.fills.outputs.{store} }}}}"))
        self.assertEqual({}, fetched)
        fills, restore, check = (step("native-object-bytes-win-x64", "id", name) for name in ("fills", "objects", "compare"))
        self.assertEqual((filled, True, True), (restore["if"], restore["continue-on-error"], fills.get("continue-on-error")))
        self.assertEqual("${{ steps.objects.outputs.cache-matched-key }}", check["env"]["RESTORED"])
        for store in policy.STORE_JOBS:
            self.assertEqual(f"${{{{ steps.fills.outputs.{store} }}}}", check["env"][store.upper()])
        finding = f"{policy.FINDING}-win-x64"
        upload, = (item for item in job["steps"] if item.get("with", {}).get("name") == finding)
        self.assertTrue(status_checked(ScopedRun({}).condition(upload["if"])))
        with tempfile.TemporaryDirectory() as folder:
            python = Path(folder) / "python3"
            python.write_text('#!/bin/sh\nprintf "%s\\n" "$@"\n')
            python.chmod(0o755)
            output = Path(folder) / "output"
            subprocess.run(["bash", "-e", "-c", check["run"]], check=True, env={
                "PATH": f"{folder}{os.pathsep}{os.environ['PATH']}", "RUNNER_TEMP": "/temp", "GITHUB_OUTPUT": str(output),
                "RESTORED": "", "CCACHE_EXE": "/tools/ccache", "BUILD": "11", "WORLDDATA": ""})
            self.assertEqual(["-B", "scripts/native-object-cache.py", "compare-windows", "--fills", "/temp/fills", "--objects",
                              "/temp/fresh", "--artifacts", "11", "", "--stored", restore["with"]["path"], "--restored", "",
                              "--ccache", "/tools/ccache", "--finding", f"/temp/finding/{finding}.json"], output.read_text().splitlines())
        mark = step("native-object-bytes-win-x64", "name", policy.EQUAL_STEP)
        for status in ("equal", "no-partner", "different", "unreadable"):
            run = ScopedRun({"steps.compare.outputs.status": status})
            self.assertEqual(status == "equal", run.holds(run.condition(mark["if"])))

    def test_it_waits_its_turn_on_its_own_ref_and_never_cancels_a_running_one(self):
        def group(library, run_id, ref):
            values = ScopedRun({"inputs.native-library": library, "github.event_name": "workflow_dispatch",
                                "github.ref": ref, "github.run_id": run_id, "github.run_attempt": 1})
            self.assertFalse(values.value(PRODUCT["concurrency"]["cancel-in-progress"]))
            return values.text(PRODUCT["concurrency"]["group"])

        main = group(True, "1", "refs/heads/main")
        self.assertEqual(main, group(True, "2", "refs/heads/main"))
        # A library run of a branch must not take the place of the one waiting for main.
        self.assertNotEqual(main, group(True, "3", "refs/heads/feature/x"))
        self.assertNotEqual(main, group(False, "1", "refs/heads/main"))

    def test_no_job_of_product_ci_asks_for_more_than_read(self):
        asked = {value for body in (PRODUCT, *JOBS.values()) for value in body.get("permissions", {}).values()}
        self.assertEqual({"read"}, asked)


class TakeOverTests(unittest.TestCase):
    def row(self, job, rid, taken):
        run = dispatched(True, **{"matrix.rid": rid, "matrix.takeover": True if taken else None,
                                  "needs.scope.outputs.native-domains": "platform;physics;worlddata"})
        run.values.update({"env.DOMAINS": "platform;physics;worlddata", "runner.os": "Linux" if taken else
                           ReuseTests.SYSTEMS[rid]})
        return steps_that_run(job, run)

    def test_a_taken_over_build_only_downloads_verifies_and_uploads_the_stage(self):
        for rid in policy.TAKEOVER_RIDS:
            with self.subTest(rid):
                ran = self.row(f"native-build-{rid}", rid, True)
                shown = [(item.get("uses", "").split("@")[0], item.get("with", {}).get("name", "")) for item in ran]
                self.assertEqual([("actions/checkout", ""),
                                  ("actions/download-artifact", "native-takeover-stage-${{ matrix.rid }}"), ("", ""),
                                  ("actions/upload-artifact", "khaoz-native-stage-${{ matrix.rid }}")], shown)
                self.assertIn("verify-takeover", ran[2]["run"])

    def test_the_recipe_moves_only_a_taken_over_platform_to_linux(self):
        recipe = step("scope", "id", "native-recipe")
        for taken in ([], ["osx-arm64"]):
            with self.subTest(taken=taken), tempfile.TemporaryDirectory() as directory:
                output = Path(directory) / "output"
                env = {key: "" for key in recipe["env"]} | {"TAKEN_OVER": json.dumps(taken) if taken else ""}
                subprocess.run(["bash", "-eo", "pipefail", "-c", recipe["run"]], cwd=ROOT, check=True,
                               env={**os.environ, **env, "GITHUB_OUTPUT": str(output), "PYTHONDONTWRITEBYTECODE": "1"})
                values = dict(line.split("=", 1) for line in output.read_text().splitlines())
                for rid in (policy.MAC_RID, policy.WINDOWS_RID):
                    row, = json.loads(values[f"{rid}-matrix"])["include"]
                    self.assertEqual(rid in taken, row.get("takeover", False))
                    self.assertEqual(rid in taken, row["runner"].startswith("ubuntu"))
                physics = json.loads(values["physics-matrix"])["include"]
                self.assertEqual(set(policy.STORED_RIDS), {row["rid"] for row in physics})
                self.assertFalse([row for row in physics if "takeover" in row])


class ResolverContractTests(unittest.TestCase):
    def test_no_upload_that_the_resolver_reads_past_carries_a_name(self):
        # The resolver pairs logged upload groups with upload steps by their default names.
        for job in ("scope", "native-pack", *BUILDS):
            named = [item["name"] for item in JOBS[job]["steps"] if "actions/upload-artifact@" in item.get("uses", "")
                     and not item.get("name", "Keep test results: ").startswith("Keep test results: ")]
            self.assertEqual([], named, job)


class CacheTestToolTests(unittest.TestCase):
    def test_lint_hands_the_recipe_ccache_to_the_cache_tests_and_says_it_runs_in_ci(self):
        action = Document("action.yml", (ROOT / ".github/actions/native-sanitizer-image/action.yml").read_text(
            encoding="utf-8")).read()
        self.assertEqual("${{ steps.tools.outputs.ccache }}", action["outputs"]["ccache"]["value"])
        check = step("native-lint", "name", "Check native sources offline")
        run = ScopedRun({"steps.image.outputs.ccache": "/tools/ccache"})
        self.assertEqual("/tools/ccache", run.text(check["env"]["KHAOZ_NATIVE_TEST_CCACHE"]))
        forwarded = set(re.findall(r"(?<=-e )\w+", check["run"]))
        self.assertLessEqual({"KHAOZ_NATIVE_TEST_CCACHE", "GITHUB_ACTIONS"}, forwarded)

    def test_only_a_daily_main_run_that_did_not_pass_purges_sanitizer_objects(self):
        path = ROOT / ".github/workflows/native-sanitizer-cache.yml"
        workflow = Document(path.name, path.read_text(encoding="utf-8")).read()
        self.assertEqual(policy.SANITIZER_CACHE_PREFIX, workflow["env"]["KEY"])
        restore = step("native-sanitized", "name", "Restore sanitizer objects")
        self.assertEqual(policy.SANITIZER_CACHE_PREFIX, restore["with"]["restore-keys"])
        purge, = [item for item in workflow["jobs"]["objects"]["steps"] if "DELETE" in item.get("run", "")]
        for event, ref, status, expected in (
            ("schedule", "main", "failure", True),
            ("schedule", "main", "success", False),
            ("schedule", "main", "cancelled", True),
            ("workflow_dispatch", "main", "failure", False),
            ("push", "main", "failure", False),
            ("schedule", "other", "failure", False),
        ):
            with self.subTest(event=event, ref=ref, status=status):
                run = ScopedRun({"github.event_name": event, "github.ref": f"refs/heads/{ref}", "job.status": status})
                condition = run.condition(purge["if"])
                with patch.dict(STATUS, failure=status == "failure", cancelled=status == "cancelled"):
                    allowed = run.holds(condition) and (status_checked(condition) or status == "success")
                self.assertEqual(expected, allowed)


class MaintenanceWorkflowTests(unittest.TestCase):
    GH = """#!{python}
import json, os, sys
hosted = json.loads(open(os.environ["FIXTURE_HOST"]).read())
path = sys.argv[-1].removeprefix("repos/APKiwiOrg/KhaozEngine/")
print(json.dumps(hosted["runs"] if path.startswith("actions/workflows/product-ci.yml/runs?") else
                 dict(total_count=hosted["jobs"][path.split("/")[2]]) if "/jobs?" in path else
                 dict(artifacts=hosted["artifacts"].get(path.partition("name=")[2].partition("&")[0], []))))
"""
    LIBRARY = {"event": "workflow_dispatch", "head_branch": "main", "display_title": policy.RUN_TITLE, "status": "completed",
               "head_repository": {"full_name": "APKiwiOrg/KhaozEngine"}, "run_attempt": 1}
    OWN = {"head_branch": "main", "head_repository_id": 5, "repository_id": 5}

    def setUp(self):
        self.workflow = Document("native-library.yml", (ROOT / ".github/workflows/native-library.yml").read_text(
            encoding="utf-8")).read()
        self.job = self.workflow["jobs"]["maintain"]

    def holds(self, job, values):
        run = ScopedRun({"github.repository": "APKiwiOrg/KhaozEngine", **values})
        return run.holds(run.condition(self.workflow["jobs"][job]["if"]))

    def due(self, runs, marks):
        """The run and attempt that the job looks for itself, from what GitHub lists."""
        with tempfile.TemporaryDirectory() as folder:
            gh, host, output = (Path(folder) / name for name in ("gh", "host", "output"))
            gh.write_text(self.GH.format(python=sys.executable))
            gh.chmod(0o755)
            listed = [dict(self.LIBRARY, id=run, head_sha=f"{run:040}", updated_at=f"2026-12-30T0{run}:00:00Z", **changes)
                      for run, changes in runs]
            artifacts = {f"native-library-done-{name}": [{"workflow_run": origin}] for name, origin in marks.items()}
            host.write_text(json.dumps({"runs": {"workflow_runs": listed}, "artifacts": artifacts,
                                        "jobs": {run: changes.get("jobs", 1) for run, changes in runs}}))
            step, = [step for step in self.job["steps"] if step.get("id") == "due"]
            subprocess.run(["bash", "-c", step["run"]], check=True, capture_output=True, text=True, env={
                **os.environ, "PATH": f"{folder}{os.pathsep}{os.environ['PATH']}", "FIXTURE_HOST": str(host),
                "GITHUB_REPOSITORY": "APKiwiOrg/KhaozEngine", "GITHUB_OUTPUT": str(output)})
            found = dict(line.split("=", 1) for line in output.read_text().splitlines())
        if found["run"]:
            self.assertEqual((f"{int(found['run']):040}", f"2026-12-30T0{found['run']}:00:00Z"), (found["head"], found["ended"]))
        return f"{found['run']}-{found['attempt']}" if found["run"] else None

    def test_a_library_run_is_maintained_though_its_end_woke_nobody(self):
        run, own, replaced = {}, self.OWN, {"conclusion": "cancelled", "jobs": 0}
        for case, runs, marks, expected in (
            ("the first one ever", [(1, run), (2, run)], {}, "2-1"),
            ("the clean Mac run is due", [(1, run), (2, {"display_title": policy.CLEAN_TITLE})], {"1-1": own}, "2-1"),
            ("a finished one after the last mark", [(1, run), (2, run)], {"1-1": own}, "2-1"),
            ("two finished in the meantime", [(1, run), (2, run), (3, run)], {"1-1": own}, "2-1"),
            ("the newest one is done", [(1, run), (2, run)], {"2-1": own}, None),
            ("its rerun", [(2, {"run_attempt": 2})], {"2-1": own}, "2-2"),
            ("a newer one still runs", [(1, run), (2, {"status": "in_progress"})], {"1-1": own}, None),
            ("a waiting one was replaced meanwhile", [(1, run), (2, {"status": "in_progress"}), (3, replaced)], {"1-1": own}, None),
            ("many were, and one is marked", [(1, run), (2, run), *((n, replaced) for n in range(3, 14))], {"1-1": own, "3-1": own}, "2-1"),
            ("it was cancelled at work", [(1, run), (2, {**replaced, "jobs": 4})], {"1-1": own}, "2-1"),
            ("its rerun was cancelled as it waited", [(1, run), (2, {**replaced, "run_attempt": 2})], {"1-1": own}, "2-2"),
            ("no library run", [], {}, None),
            ("another dispatch", [(1, run), (2, {"display_title": "Product CI"})], {"1-1": own}, None),
            ("another branch", [(1, run), (2, {"head_branch": "feature/x"})], {"1-1": own}, None),
            ("a fork", [(1, run), (2, {"head_repository": {"full_name": "fork/KhaozEngine"}})], {"1-1": own}, None),
            ("a pull request", [(1, run), (2, {"event": "pull_request"})], {"1-1": own}, None),
            ("the mark of another branch", [(1, run), (2, run)], {"1-1": own, "2-1": {**own, "head_branch": "feature/x"}}, "2-1"),
            ("the mark of a fork", [(1, run), (2, run)], {"1-1": own, "2-1": {**own, "head_repository_id": 6}}, "2-1"),
        ):
            with self.subTest(case):
                changes = [(number, dict(change)) for number, change in runs]
                self.assertEqual(expected, self.due(changes, marks))
        self.assertEqual(policy.CLEAN_TITLE, ScopedRun({"inputs.native-library": True}).text(PRODUCT["run-name"]))
        self.assertEqual("", ScopedRun({}).text(PRODUCT["run-name"]))

    def test_every_run_that_saves_a_copy_wakes_maintenance_without_handing_it_data(self):
        workflows = [PRODUCT["name"], "Shader stage cache", "Native sanitizer cache"]
        self.assertEqual({"workflows": workflows, "types": ["completed"]}, self.workflow["on"]["workflow_run"])
        woken = ScopedRun({"github.event_name": "workflow_run"})
        outcomes = woken.with_results(self.workflow["jobs"], {})
        self.assertEqual({"dispatch": "skipped", "wait": "skipped", "maintain": "success"}, outcomes)
        # GitHub sets the kind of event, and it only says whether this job may write caches.
        read = re.findall(r"github\.event\.[\w.]+", json.dumps(self.job))
        self.assertEqual(["github.event.workflow_run.event"], read)
        checkout, = [step for step in self.job["steps"] if step.get("uses", "").startswith("actions/checkout@")]
        self.assertFalse({"ref", "repository"} & checkout["with"].keys())

    def test_maintenance_knows_where_github_refuses_to_save_a_copy(self):
        report, = [step for step in self.job["steps"] if step.get("id") == "report"]
        # https://docs.github.com/en/actions/reference/workflows-and-actions/dependency-caching#cache-access-for-low-trust-workflow-triggers
        for event, waker, writes in (
            ("push", None, "true"), ("schedule", None, "true"),
            ("workflow_run", "push", "true"), ("workflow_run", "schedule", "true"), ("workflow_run", "workflow_dispatch", "true"),
            ("workflow_run", "pull_request", "false"), ("workflow_run", "merge_group", "false"),
            ("workflow_run", "issue_comment", "false"),
        ):
            with self.subTest(event=event, waker=waker):
                run = ScopedRun({"github.event_name": event, "github.event.workflow_run.event": waker})
                self.assertEqual(writes, run.text(report["env"]["CACHE_WRITES"]))

    def wait_for(self, answers):
        """Run the wait on these answers of GitHub, one for each minute, and return how many it took and its summary."""
        wait, = self.workflow["jobs"]["wait"]["steps"]
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            (root / "answers").write_text("".join(f"{answer}\n" for answer in answers))
            (root / "summary").touch()
            # The last answer repeats. A call for any other run fails the test.
            (root / "gh").write_text('#!/bin/sh\n[ "$*" = "api repos/APKiwiOrg/KhaozEngine/actions/runs/77 --jq .status" ] || exit 9\n'
                                     'echo >> "$FIXTURE/calls"; n=$(wc -l < "$FIXTURE/calls")\n'
                                     'answer=$(sed -n "${n}p" "$FIXTURE/answers"); answer=${answer:-$(tail -1 "$FIXTURE/answers")}\n'
                                     '[ "$answer" = offline ] && exit 1; echo "$answer"\n')
            (root / "sleep").write_text("#!/bin/sh\n")
            for tool in ("gh", "sleep"):
                (root / tool).chmod(0o755)
            subprocess.run(["bash", "-e", "-c", wait["run"]], check=True, timeout=60, env={
                "PATH": f"{folder}{os.pathsep}{os.environ['PATH']}", "FIXTURE": folder, "GITHUB_REPOSITORY": "APKiwiOrg/KhaozEngine",
                "GITHUB_STEP_SUMMARY": str(root / "summary"),
                "RUN": ScopedRun({"needs.dispatch.outputs.run": "77"}).text(wait["env"]["RUN"])})
            return len((root / "calls").read_text().splitlines()), (root / "summary").read_text()

    def test_it_waits_for_the_library_run_it_started_and_never_fails(self):
        for case, answers, calls in (
            # A run that was replaced or cancelled is completed like one that ended by itself.
            ("it ends", ["queued", "in_progress", "completed"], 3),
            ("it was replaced before it began", ["pending", "completed"], 2),
            ("GitHub cannot be reached", ["queued", "offline", "offline", "completed"], 4),
        ):
            with self.subTest(case):
                self.assertEqual((calls, ""), self.wait_for(answers))
        calls, summary = self.wait_for(["in_progress"])
        self.assertLess(calls, self.workflow["jobs"]["wait"]["timeout-minutes"])
        self.assertIn("77", summary)

    def test_maintenance_follows_the_wait_however_it_ended(self):
        for event, started, results, outcomes in (
            ("push", "77", {}, {"dispatch": "success", "wait": "success", "maintain": "success"}),
            ("push", "77", {"wait": "failure"}, {"dispatch": "success", "maintain": "success"}),
            ("push", None, {"dispatch": "failure"}, {"wait": "skipped", "maintain": "success"}),
            ("schedule", "77", {}, {"dispatch": "success", "wait": "success", "maintain": "success"}),
            ("schedule", "", {}, {"dispatch": "success", "wait": "skipped", "maintain": "success"}),
        ):
            with self.subTest(event=event, started=started, results=results):
                run = ScopedRun({"github.event_name": event, "github.ref": "refs/heads/main", "needs.dispatch.outputs.run": started})
                self.assertEqual({**results, **outcomes}, run.with_results(self.workflow["jobs"], dict(results)))
        self.assertEqual({"actions": "read"}, self.workflow["jobs"]["wait"]["permissions"])
        self.assertFalse([step for step in self.workflow["jobs"]["wait"]["steps"] if "uses" in step])

    def test_the_dispatch_hands_on_the_number_of_the_run_it_started(self):
        dispatch = self.workflow["jobs"]["dispatch"]
        start, = [step for step in dispatch["steps"] if step.get("id") == "library"]
        with tempfile.TemporaryDirectory() as folder:
            gh, output = Path(folder) / "gh", Path(folder) / "output"
            # GitHub gives the number only to a caller that asks for it with a boolean.
            gh.write_text('#!/bin/sh\ncase "$*" in *"-F return_run_details=true --jq .workflow_run_id"*) echo 77;; esac\n')
            gh.chmod(0o755)
            subprocess.run(["bash", "-e", "-c", start["run"]], check=True, env={
                "PATH": f"{folder}{os.pathsep}{os.environ['PATH']}", "GITHUB_REPOSITORY": "APKiwiOrg/KhaozEngine",
                "GITHUB_OUTPUT": str(output), "CARRY_NATIVE": "true"})
            name, _, number = output.read_text().strip().partition("=")
        self.assertEqual("77", ScopedRun({f"steps.library.outputs.{name}": number}).text(dispatch["outputs"]["run"]))

    def test_the_stores_are_saved_one_after_the_other_and_each_is_trimmed_before_the_next(self):
        action = Document("action.yml", (ROOT / ".github/actions/native-object-store/action.yml").read_text(encoding="utf-8")).read()
        parts = action["runs"]["steps"]
        save, trim, empty = parts[2:]
        for job, part in zip(policy.STORE_JOBS, parts):
            wired = {name: f"${{{{ inputs.{source} }}}}" for name, source in (
                ("artifact-ids", job), ("run-id", "run-id"), ("github-token", "github-token"))}
            self.assertEqual({**wired, "path": save["with"]["path"]}, part["with"])
        self.assertIn("actions/cache/save@", save["uses"])
        self.assertEqual(('python3 -B scripts/native_cache_copies.py "$KEY"', "${{ inputs.key }}"), (trim["run"], trim["env"]["KEY"]))
        self.assertEqual((f"rm -rf {save['with']['path']}", "always()"), (empty["run"], empty["if"]))
        # A part that may fail quietly would let the next platform save beside two copies of this one.
        self.assertFalse([part for part in parts if "continue-on-error" in part or "if" in part and part is not empty])

        steps = self.job["steps"]
        report, mark = (index for index, step in enumerate(steps)
                        if step.get("id") == "report" or "actions/upload-artifact@" in step.get("uses", ""))
        stores = steps[report + 1:mark]
        self.assertEqual(list(policy.STORED_RIDS), [store["with"]["rid"] for store in stores])
        for store in [*stores, steps[mark]]:
            # Without a status function or continue-on-error a step only follows where all before it worked.
            self.assertFalse(status_checked(ScopedRun({}).condition(store["if"])))
            self.assertNotIn("continue-on-error", store)
        for store in stores:
            rid = store["with"]["rid"]
            self.assertEqual("./.github/actions/native-object-store", store["uses"])
            # A download without a number would fetch every artifact of the run.
            self.assertEqual(action["inputs"].keys(), store["with"].keys())
            for key in ("", policy.store_key(rid, "a" * 64, 900)):
                run = ScopedRun({"steps.due.outputs.run": "900", f"steps.report.outputs.{rid}": key,
                                 **{f"steps.report.outputs.{rid}-{job}": job for job in policy.STORE_JOBS}})
                self.assertEqual(bool(key), run.holds(run.condition(store["if"])))
                handed = [run.text(store["with"][name]) for name in ("key", *policy.STORE_JOBS, "run-id")]
                self.assertEqual([key, *policy.STORE_JOBS, "900"], handed)

    def test_a_report_that_failed_still_turns_the_job_red(self):
        report, last = next(step for step in self.job["steps"] if step.get("id") == "report"), self.job["steps"][-1]
        self.assertIs(True, report["continue-on-error"])
        for outcome in ("success", "failure"):
            run = ScopedRun({"steps.report.outcome": outcome})
            self.assertEqual(outcome == "failure", run.holds(run.condition(last["if"])))
        self.assertTrue(status_checked(run.condition(last["if"])))
        self.assertEqual("exit 1", last["run"])

    def test_maintenance_trims_without_a_library_run_but_only_a_due_run_uses_artifacts(self):
        steps = self.job["steps"]
        checkout, = [step for step in steps if "actions/checkout@" in step.get("uses", "")]
        download, = [step for step in steps if "actions/download-artifact@" in step.get("uses", "")]
        upload, = [step for step in steps if "actions/upload-artifact@" in step.get("uses", "")]
        report, = [step for step in steps if step.get("id") == "report"]
        for run, done, use_download, use_upload in (
            ("", "", False, False), ("900", "", True, False), ("900", "true", True, True),
        ):
            with self.subTest(run=run, done=done):
                values = ScopedRun({"steps.due.outputs.run": run, "steps.report.outputs.done": done})
                for step, expected in ((checkout, True), (report, True), (download, use_download), (upload, use_upload)):
                    self.assertEqual(expected, values.holds(values.condition(step.get("if", True))))
        mark = ScopedRun({"steps.due.outputs.run": "2", "steps.due.outputs.attempt": "1"}).text(upload["with"]["name"])
        self.assertIsNone(self.due([(2, {})], {mark.removeprefix("native-library-done-"): self.OWN}))

    def test_a_mac_archive_lost_on_its_way_to_the_cache_warns_and_joins_the_summary(self):
        toolchain, push = "a" * 64, {"github.event_name": "push"}
        key = policy.store_key(policy.MAC_RID, toolchain, 42)
        promoted = {**push, "steps.promote.outputs.toolchain": toolchain}
        trimmed = {"steps.mac-seed.outcome": "success", "steps.mac-seed.outputs.started": "1"}
        build, dispatch = JOBS["native-build-osx-arm64"], self.workflow["jobs"]["dispatch"]
        for case, job, setting, values, cached, warns in (
            ("the trim failed", build, "UPLOADED", {"steps.mac-seed.outcome": "failure"}, "", True),
            ("the upload failed", build, "UPLOADED", {**trimmed, "steps.mac-upload.outcome": "failure"}, "", True),
            ("uploaded", build, "UPLOADED", {**trimmed, "steps.mac-upload.outcome": "success"}, "", False),
            ("nothing new to upload", build, "UPLOADED", {"steps.mac-seed.outcome": "success"}, "", None),
            ("the promotion failed", dispatch, "TOOLCHAIN", push, "", True),
            ("the save failed", dispatch, "TOOLCHAIN", promoted, "", True),
            ("only a longer key was saved", dispatch, "TOOLCHAIN", promoted, f"{key}1", True),
            ("saved", dispatch, "TOOLCHAIN", promoted, key, False),
            ("no landing", dispatch, "TOOLCHAIN", {"github.event_name": "schedule"}, "", None),
        ):
            with self.subTest(case), tempfile.TemporaryDirectory() as folder:
                report, = [item for item in job["steps"] if setting in item.get("env", {})]
                run = ScopedRun(values)
                self.assertEqual(warns is not None, run.holds(run.condition(report["if"])))
                if warns is None:
                    continue
                gh, summary = (Path(folder) / name for name in ("gh", "summary"))
                gh.write_text('#!/bin/sh\n[ "$1 $2" = "cache list" ] && echo "$FIXTURE_CACHED"\n')
                gh.chmod(0o755)
                summary.touch()
                shown = subprocess.run(["bash", "-e", "-c", report["run"]], check=True, capture_output=True, text=True, env={
                    **os.environ, "PATH": f"{folder}{os.pathsep}{os.environ['PATH']}", "FIXTURE_CACHED": cached,
                    "GITHUB_REF": "refs/heads/main", "GITHUB_RUN_ID": "42", "GITHUB_STEP_SUMMARY": str(summary),
                    **{name: run.text(value) for name, value in report["env"].items()}}).stdout
                self.assertEqual(warns, "::warning::" in shown)
                if warns:
                    self.assertEqual(1, len(summary.read_text().splitlines()))

    def test_one_job_at_a_time_and_none_is_cancelled_while_it_works(self):
        for job in ("dispatch", "maintain"):
            with self.subTest(job):
                self.assertFalse(self.workflow["jobs"][job]["concurrency"]["cancel-in-progress"])
        groups = {self.workflow["jobs"][job]["concurrency"]["group"] for job in ("dispatch", "maintain")}
        self.assertEqual(2, len(groups))
        self.assertFalse([group for group in groups if "${{" in group])
        # GitHub drops the one that waits for a later one otherwise, and the later one may not be allowed to save.
        self.assertEqual("max", self.job["concurrency"]["queue"])

    def test_a_native_landing_dispatches_with_no_more_than_actions_write(self):
        triggers = self.workflow["on"]
        self.assertEqual(["main"], triggers["push"]["branches"])
        self.assertEqual(["native/**"], triggers["push"]["paths"])
        main = {"github.ref": "refs/heads/main"}
        self.assertTrue(self.holds("dispatch", {**main, "github.event_name": "push"}))
        self.assertEqual([{"cron": "10 18 * * *"}], triggers["schedule"])
        self.assertTrue(self.holds("dispatch", {**main, "github.event_name": "schedule"}))
        self.assertFalse(self.holds("maintain", {"github.event_name": "push", "github.ref": "refs/heads/feature/x"}))
        jobs = self.workflow["jobs"]
        self.assertEqual({"actions": "write", "contents": "read"}, jobs["dispatch"]["permissions"])
        self.assertEqual({"contents": "read", "actions": "write", "issues": "write"}, jobs["maintain"]["permissions"])
        job = jobs["dispatch"]
        save, = (step for step in job["steps"] if "actions/cache/save@" in step.get("uses", ""))
        restore = step("native-build-osx-arm64", "id", "mac-restore")["with"]
        saved = save["with"]
        self.assertEqual(saved["path"], restore["path"])
        self.assertEqual(saved["key"].replace("steps.promote.outputs.toolchain", "steps.mac-toolchain.outputs.digest"),
                         restore["key"])
        self.assertEqual(restore["key"].removesuffix("${{ github.run_id }}"), restore["restore-keys"])
        steps = job["steps"]
        trim, = (step for step in steps[steps.index(save):] if "native_cache_copies.py" in step.get("run", ""))
        self.assertEqual((saved["key"], save["if"], True), (trim["env"]["KEY"], trim["if"], trim["continue-on-error"]))
        for event in EVENTS:
            for ref in ("refs/heads/main", "refs/heads/feature/x"):
                with self.subTest(event=event, ref=ref):
                    run = ScopedRun({"github.event_name": event, "github.ref": ref, "steps.promote.outputs.toolchain": "a" * 64})
                    self.assertEqual(event == "push" and ref == "refs/heads/main",
                                     run.runs(job) and run.holds(run.condition(save["if"])))


if __name__ == "__main__":
    unittest.main()
