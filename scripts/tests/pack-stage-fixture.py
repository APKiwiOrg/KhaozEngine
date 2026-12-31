"""Create a synthetic four-RID stage for the distribution pack script fixtures."""

from functools import lru_cache
import json
from pathlib import Path
import shutil
import sys
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[2]
NATIVE_SCRIPTS = ROOT / "native/scripts"
sys.path.insert(0, str(NATIVE_SCRIPTS))
from native_notices import NOTICE_FILE, render_notices
from native_stage import LIBRARIES, read_inventory, sha256, write_inventory
from test_native_pack import fixture, shipping_domains as read_domains

CHECKOUT = "Run actions/checkout@" + "a" * 40
SETUP = "Run actions/setup-dotnet@" + "b" * 40
UPLOAD = "Run actions/upload-artifact@" + "c" * 40
CACHE = "Run actions/cache/restore@" + "d" * 40
# What the runner image of a native build job logs as its Git.
BUILD_GIT = {"osx-arm64": "/opt/homebrew/bin/git", "win-x64": r'"C:\Program Files\Git\bin\git.exe"'}


# The domains of a checkout come from a process of their own, and a test writes many stages of one checkout.
shipping_domains = lru_cache(read_domains)


def copy_validation(repo):
    scripts = repo / "native/scripts"
    scripts.mkdir(parents=True)
    for name in (
        "check-native-abi.py", "check-stage.py", "compile_commands.py",
        "native_archive.py", "native_build_recipe.py", "native_binary_identity.py", "native_isa.py", "native_notices.py",
        "native_source.py", "native_stage.py", "native_sub_builds.py",
    ):
        shutil.copy2(NATIVE_SCRIPTS / name, scripts)
    header = repo / "native/include/khaoz/khaoz_abi_version.h"
    header.parent.mkdir(parents=True)
    shutil.copy2(ROOT / "native/include/khaoz/khaoz_abi_version.h", header)
    shutil.copy2(ROOT / "native/areas.txt", repo / "native/areas.txt")
    shutil.copytree(ROOT / "native/notices", repo / "native/notices")
    recipe = repo / "native/ci/build-recipe.json"
    recipe.parent.mkdir(exist_ok=True)
    shutil.copy2(ROOT / "native/ci/build-recipe.json", recipe)
    resolver = ROOT / "scripts/resolve-native-stage.py"
    if resolver.exists():
        shutil.copy2(resolver, repo / "scripts")
        for name in ("github_checkout_log.py", "gpu_suite_stage.py", "gpu_test_library.py", "native_compile_inputs.py"):
            shutil.copy2(ROOT / "scripts" / name, repo / "scripts")


def write_stage(repo, stage, fault=""):
    domains = shipping_domains(repo)
    entries = fixture(stage, repo, domains=domains)
    if "physics" in domains:
        for entry in entries.values():
            entry["notice_inputs"].append("third_party/jolt/Jolt/Jolt.h")
    damage_stage(stage, entries, fault)
    (stage / NOTICE_FILE).write_bytes(render_notices(repo / "native", domains, entries))


def damage_stage(stage, entries, fault):
    rid = "linux-arm64"
    if fault == "missing-rid":
        del entries[rid]
        for kind in ("lib", "symbols"):
            shutil.rmtree(stage / kind / rid)
    elif fault == "wrong-digest":
        entries[rid]["library"]["sha256"] = "0" * 64
    elif fault == "wrong-rid":
        entries[rid]["library"]["path"] = entries[rid]["library"]["path"].replace(rid, "linux-x64")
    elif fault == "wrong-image":
        entries[rid]["toolchain"]["image"] = "quay.io/pypa/manylinux_2_28_aarch64@sha256:" + "0" * 64
    elif fault == "wrong-compiler":
        entries[rid]["toolchain"]["compiler_version"] = "99.2.1"
    elif fault == "wrong-cmake":
        entries["osx-arm64"]["toolchain"]["cmake_version"] = "4.3.0"
    elif fault == "wrong-ninja":
        entries["win-x64"]["toolchain"]["generator_version"] = "1.12.1"
    elif fault == "stale-inputs":
        for entry in entries.values():
            entry["source"]["native_inputs"] = "0" * 40
    write_inventory(stage, entries)


def write_stage_set(repo, stage, faults):
    write_stage(repo, stage)
    for fault in faults:
        broken = stage.with_name(fault)
        shutil.copytree(stage, broken)
        entries = read_inventory(broken)
        damage_stage(broken, entries, fault)
        if fault == "missing-rid":
            domains = next(iter(entries.values()))["domains"]
            (broken / NOTICE_FILE).write_bytes(render_notices(repo / "native", domains, entries))


def publish_stage(host, run_id, stage, commit, *, checkout=None, event="push", branch="main"):
    def api(path):
        return host / path.replace("/", "_")

    host.mkdir(parents=True, exist_ok=True)
    identity = dict(id=run_id, head_sha=commit, head_branch=branch, event=event, path=".github/workflows/product-ci.yml",
                    status="completed", conclusion="success", run_attempt=1,
                    repository=dict(id=9, full_name="APKiwiOrg/KhaozEngine"), head_repository=dict(id=9))
    run = f"actions/runs/{run_id}"
    attempt = run + "/attempts/1"
    for endpoint in (run, attempt):
        api(endpoint).write_text(json.dumps(identity))

    inventory = read_inventory(stage)
    names = {"Package: native": ("khaoz-native-package", None),
             **{f"Build: native-{rid}": (f"khaoz-native-stage-{rid}", rid) for rid in LIBRARIES},
             **{f"Test: native-worlddata-{rid}": (None, rid) for rid in ("linux-x64", "linux-arm64", "win-x64")}}
    jobs = []
    for job_id, (job, (name, rid)) in enumerate(names.items(), start=100 + (42 - run_id) * 10):
        builds = job.startswith("Build: ")
        layout = (("Set up job", "Start fetching desktop test packages", CHECKOUT, "Restore recipe build tool archives", UPLOAD)
                  if builds else ("Set up job", CHECKOUT, SETUP, UPLOAD))
        steps = [dict(number=i, name=step, status="completed", conclusion="success") for i, step in enumerate(layout, start=1)]
        jobs.append(dict(id=job_id, name=job, run_id=run_id, run_attempt=1, head_sha=commit,
                         status="completed", conclusion="success", steps=steps))
        if name is None:
            continue
        artifact_id = job_id + 100
        archive = api(f"actions/artifacts/{artifact_id}/zip")
        with ZipFile(archive, "w") as zip_file:
            if rid is None:
                zip_file.write(stage / "inventory.json", "inventory.json")
            else:
                zip_file.writestr("inventory.json", json.dumps({rid: inventory[rid]}))
                for kind in ("lib", "symbols"):
                    for asset in sorted((stage / kind / rid).rglob("*")):
                        if asset.is_file():
                            zip_file.write(asset, asset.relative_to(stage))
        rows = [
            f"##[group]{CHECKOUT}", "Syncing repository: APKiwiOrg/KhaozEngine",
            f"[command]{BUILD_GIT.get(rid, '/usr/bin/git')} log -1 --format=%H", checkout or commit,
            f"##[group]{CACHE if builds else SETUP}",
            f"##[group]{UPLOAD}", f"  name: {name}", "##[endgroup]",
            f"SHA256 digest of uploaded artifact is {sha256(archive)}",
            f"Artifact {name} has been successfully uploaded! Final size is "
            f"{archive.stat().st_size} bytes. Artifact ID is {artifact_id}",
        ]
        api(f"actions/jobs/{job_id}/logs").write_text(
            "".join(f"2026-01-01T00:00:00Z {row}\n" for row in rows))
    api(attempt + "/jobs?per_page=100").write_text(json.dumps(dict(total_count=len(jobs), jobs=jobs)))
    return {job["name"]: job["id"] for job in jobs}


if __name__ == "__main__":
    command, path, *args = sys.argv[1:]
    if command == "copy":
        copy_validation(Path(path))
    elif command == "publish":
        run_id, stage, commit = args
        publish_stage(Path(path), int(run_id), Path(stage), commit)
    elif command == "stage-set":
        stage, *faults = args
        write_stage_set(Path(path), Path(stage), faults)
    else:
        stage, *fault = args
        write_stage(Path(path), Path(stage), *fault)
