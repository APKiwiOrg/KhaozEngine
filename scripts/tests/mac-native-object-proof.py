"""Exercise the hosted Mac build and its cache on a disposable exported checkout."""

import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
from types import SimpleNamespace
from unittest.mock import patch

from native_object_fixture import GH, SCRIPTS
from native_macos_toolchain import MacToolchain
from native_object_cache import QualifiedObjectCache, mac_cache_files

ROOT = SCRIPTS.parent


def receipt(build):
    return json.loads((build / "qualified-build.json").read_text())


def keep_evidence(build, folder):
    folder.mkdir(parents=True)
    shutil.copy2(build / "qualified-build.json", folder)
    subprocess.run([sys.executable, "-B", "native/scripts/list-shipping-objects.py", build,
                    folder / "shipping-objects.txt"], check=True)


def prove_includes(build, cache, ninja):
    source = build / "source/native"
    checkpoint = source / "src/physics/checkpoint"
    database = json.loads((build / "qualified-compile-commands.json").read_text())
    entry, = (entry for entry in database if Path(entry["file"]).name == "trace_retained.cpp")
    product = (Path(entry["directory"]) / entry["output"]).resolve()
    target = product.relative_to(build)

    def compile_target():
        product.unlink(missing_ok=True)
        return subprocess.run([ninja, "-C", build, target], env=cache.environment, text=True,
                              stdout=subprocess.PIPE, stderr=subprocess.STDOUT)

    for path, include, diagnostic in ((checkpoint / "trace_retained.cpp", "#include <charconv>\n", "to_chars"),
                                       (checkpoint / "trace_fields.hpp", '#include "checkpoint_archive.hpp"\n',
                                        "CheckpointWriter")):
        original = path.read_text()
        assert original.count(include) == 1, (path, include)
        try:
            path.write_text(original.replace(include, ""))
            fault = compile_target()
            assert fault.returncode and "error:" in fault.stdout and diagnostic in fault.stdout, fault.stdout
            print(f"Removing {include.strip()} from {path.name} failed {target.name} as expected.", flush=True)
        finally:
            path.write_text(original)
        control = compile_target()
        assert control.returncode == 0, control.stdout
        print(f"Restoring {path.name} compiled {target.name} again.", flush=True)


def prove_comparison(temp, stage, cold, warm):
    bin_dir = temp / "bin"
    bin_dir.mkdir()
    fake_gh = bin_dir / "gh"
    fake_gh.write_text(GH.format(python=sys.executable))
    fake_gh.chmod(0o755)
    compare = runpy.run_path(str(SCRIPTS / "native-object-cache.py"))["compare"]
    run = {"databaseId": int(os.environ["GITHUB_RUN_ID"]), "event": "merge_group", "headSha": warm["source"]["commit"]}
    producer = {"run": run["databaseId"], "attempt": int(os.environ["GITHUB_RUN_ATTEMPT"])}
    record = {"producer": producer, "producer_source": warm["source"],
              "reused_objects": warm["reused_objects"]}
    partner = temp / "warm/stage"
    manifest = partner.parent / "results/shipping-objects.txt"
    original = manifest.read_bytes()
    rows = original.splitlines(keepends=True)
    index = next(index for index, row in enumerate(rows) if row.rstrip().endswith(b".o"))
    path = rows[index].rstrip().split(b"  ", 1)[1].decode()
    rows[index] = (b"1" if rows[index].startswith(b"0") else b"0") + rows[index][1:]
    state = compare.__globals__
    args = SimpleNamespace(rid="osx-arm64", stage=stage, results=cold, finding=temp / "finding.json")
    with patch.dict(os.environ, PATH=f"{bin_dir}{os.pathsep}{os.environ['PATH']}", FIXTURE_HOST=str(temp)), \
            patch.dict(state["RESOLVER"], successful_runs=lambda: [run]), \
            patch.dict(state, landing_heads=lambda: {run["headSha"]}, rerun_runs=lambda *_: (),
                       library_of=lambda *_: (partner, record), mac_upload=lambda *_: None):
        for status, code in (("equal", 0), ("different", 1), ("equal", 0)):
            manifest.write_bytes(b"".join(rows) if code else original)
            result = compare(args)
            finding = json.loads(args.finding.read_text())
            assert (result, finding["status"], finding["differences"]) == (
                code, status, [f"objects/osx-arm64/{path}"] if code else []), finding
            print(f"Object comparison: {status}, exit {code}.", flush=True)


def main():
    build = Path(os.environ["BUILD_DIR"]).resolve()
    runner_temp = Path(os.environ["RUNNER_TEMP"]).resolve()
    objects = runner_temp / "native-objects"
    cmake, ninja, ccache = (Path(os.environ[name]) for name in ("CMAKE_EXE", "NINJA_EXE", "CCACHE_EXE"))
    with TemporaryDirectory(dir=runner_temp) as temporary:
        temp = Path(temporary)
        cold = temp / "cold-results"
        keep_evidence(build, cold)
        assert receipt(build)["reused_objects"] == 0
        entries = mac_cache_files(objects)
        assert entries, "The cold build left no entries in the pinned ccache layout"
        print(f"Mac object cache has {len(entries):,} entries and {sum(path.stat().st_size for path in entries):,} bytes.",
              flush=True)
        backup = build.with_name(f"{build.name}.cold")
        assert not backup.exists(), backup
        build.rename(backup)
        try:
            subprocess.run([sys.executable, "-B", "native/scripts/build-qualified.py", os.environ["RID"],
                            os.environ["PRESET"], build, "--domains", os.environ["DOMAINS"], "--cmake", cmake,
                            "--ninja", ninja, "--ccache", ccache, "--objects", objects], check=True, cwd=ROOT)
            warm = receipt(build)
            assert warm["reused_objects"] > 0, "The second build did not reuse any Mac objects"
            keep_evidence(build, temp / "warm/results")
            cache = QualifiedObjectCache(build, build / "source/native", "osx-arm64", objects,
                                         ccache=ccache, compile_all=False, mac_toolchain=MacToolchain(require_sdk=True))
            prove_includes(build, cache, ninja)
            prove_comparison(temp, runner_temp / "native-stage", cold, warm)
        finally:
            if build.exists():
                shutil.rmtree(build)
            backup.rename(build)


if __name__ == "__main__":
    main()
