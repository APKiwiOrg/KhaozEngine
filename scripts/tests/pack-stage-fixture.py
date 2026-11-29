"""Create a synthetic four-RID stage for the distribution pack script fixtures."""

from pathlib import Path
import shutil
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[2]
NATIVE_SCRIPTS = ROOT / "native/scripts"
sys.path.insert(0, str(NATIVE_SCRIPTS))
from native_stage import abi_version, write_inventory
from test_native_pack import fixture


def copy_validation(repo):
    scripts = repo / "native/scripts"
    scripts.mkdir(parents=True)
    for name in (
        "check-native-abi.py", "check-stage.py", "compile_commands.py",
        "native_binary_identity.py", "native_isa.py", "native_source.py", "native_stage.py",
    ):
        shutil.copy2(NATIVE_SCRIPTS / name, scripts)
    header = repo / "native/include/khaoz/khaoz_core.h"
    header.parent.mkdir(parents=True)
    shutil.copy2(ROOT / "native/include/khaoz/khaoz_core.h", header)
    shutil.copy2(ROOT / "native/areas.txt", repo / "native/areas.txt")
    resolver = ROOT / "scripts/resolve-native-stage.py"
    if resolver.exists():
        shutil.copy2(resolver, repo / "scripts")


def write_stage(repo, stage, fault=""):
    def revision(value):
        return subprocess.check_output(["git", "-C", str(repo), "rev-parse", value], text=True).strip()

    source = {"commit": revision("HEAD"), "tree": revision("HEAD^{tree}"), "native_inputs": revision("HEAD:native")}
    entries = fixture(stage)
    domains = subprocess.check_output(
        [sys.executable, "-B", str(ROOT / "native/scripts/check-native-abi.py"), "--root", str(repo), "--list-domains"],
        text=True,
    ).strip()
    for entry in entries.values():
        entry.update(source=source.copy(), abi=abi_version(repo / "native"), domains=domains.split(";") if domains else [])
    rid = "linux-arm64"
    if fault == "missing-rid":
        del entries[rid]
        for kind in ("lib", "symbols"):
            shutil.rmtree(stage / kind / rid)
    elif fault == "wrong-digest":
        entries[rid]["library"]["sha256"] = "0" * 64
    elif fault == "wrong-rid":
        entries[rid]["library"]["path"] = entries[rid]["library"]["path"].replace(rid, "linux-x64")
    elif fault == "stale-inputs":
        for entry in entries.values():
            entry["source"]["native_inputs"] = "0" * 40
    write_inventory(stage, entries)


if __name__ == "__main__":
    command, repo, *args = sys.argv[1:]
    if command == "copy":
        copy_validation(Path(repo))
    else:
        stage, *fault = args
        write_stage(Path(repo), Path(stage), *fault)
