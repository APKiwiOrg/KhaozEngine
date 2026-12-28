"""Create a synthetic four-RID stage for the distribution pack script fixtures."""

from pathlib import Path
import shutil
import sys

ROOT = Path(__file__).resolve().parents[2]
NATIVE_SCRIPTS = ROOT / "native/scripts"
sys.path.insert(0, str(NATIVE_SCRIPTS))
from native_notices import NOTICE_FILE, render_notices
from native_stage import write_inventory
from test_native_pack import fixture, shipping_domains


def copy_validation(repo):
    scripts = repo / "native/scripts"
    scripts.mkdir(parents=True)
    for name in (
        "check-native-abi.py", "check-stage.py", "compile_commands.py",
        "native_archive.py", "native_build_recipe.py", "native_binary_identity.py", "native_isa.py", "native_notices.py",
        "native_source.py", "native_stage.py", "native_sub_builds.py",
    ):
        shutil.copy2(NATIVE_SCRIPTS / name, scripts)
    header = repo / "native/include/khaoz/khaoz_core.h"
    header.parent.mkdir(parents=True)
    shutil.copy2(ROOT / "native/include/khaoz/khaoz_core.h", header)
    shutil.copy2(ROOT / "native/areas.txt", repo / "native/areas.txt")
    shutil.copytree(ROOT / "native/notices", repo / "native/notices")
    recipe = repo / "native/ci/build-recipe.json"
    recipe.parent.mkdir(exist_ok=True)
    shutil.copy2(ROOT / "native/ci/build-recipe.json", recipe)
    resolver = ROOT / "scripts/resolve-native-stage.py"
    if resolver.exists():
        shutil.copy2(resolver, repo / "scripts")
        shutil.copy2(ROOT / "scripts/github_checkout_log.py", repo / "scripts")
        shutil.copy2(ROOT / "scripts/gpu_suite_stage.py", repo / "scripts")


def write_stage(repo, stage, fault=""):
    domains = shipping_domains(repo)
    entries = fixture(stage, repo, domains=domains)
    if "physics" in domains:
        for entry in entries.values():
            entry["notice_inputs"].append("third_party/jolt/Jolt/Jolt.h")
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
    (stage / NOTICE_FILE).write_bytes(render_notices(repo / "native", domains, entries))


if __name__ == "__main__":
    command, repo, *args = sys.argv[1:]
    if command == "copy":
        copy_validation(Path(repo))
    else:
        stage, *fault = args
        write_stage(Path(repo), Path(stage), *fault)
