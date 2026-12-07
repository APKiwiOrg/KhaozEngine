"""Resolve a shipping RID part or a qualified local test library."""

import json
import os
from pathlib import Path
import platform
import shlex
import shutil
import subprocess
import sys
import tempfile

from native_binary_identity import check_binary_identity
from native_build_recipe import read_recipe
from native_source import NATIVE, pack_source_identity
from native_stage import LIBRARIES, abi_version, domain_set, library_path, read_inventory, sha256, validate


class HostStageRefusal(Exception):
    def __init__(self, code, detail):
        super().__init__(detail)
        self.code = code


def host_rid():
    system = {"Darwin": "osx", "Linux": "linux", "Windows": "win"}.get(platform.system())
    machine = platform.machine().lower()
    arch = {"aarch64": "arm64", "arm64": "arm64", "amd64": "x64", "x86_64": "x64"}.get(machine)
    return f"{system or platform.system()}-{arch or machine}"


def shipping_library(stage, rid, domains, source, native, *, same_run=False):
    stage = stage.resolve(strict=True)
    rids = set(read_inventory(stage))
    expected = {rid} if same_run or rids != set(LIBRARIES) else set(LIBRARIES)
    validate(stage, domains, expected, source, require_current_commit=same_run, native=native)
    return (stage / library_path(rid)).parent


def local_library(stage, rid, source, domains):
    receipt = json.loads((stage / "physics-build.json").read_text(encoding="utf-8"))
    library = stage / library_path(rid)
    if (receipt["source"]["native_inputs"] != source["native_inputs"] or receipt["rid"] != rid
            or receipt["domains"] != domains or receipt["abi"] != abi_version()
            or library.is_symlink() or receipt["build_library_sha256"] != sha256(library)):
        raise ValueError(f"Local physics stage at {stage} does not match its qualified build receipt")
    check_binary_identity(rid, library)
    return library.parent


def require_tools(rid):
    compiler = os.environ.get("CXX") or ("cl" if rid == "win-x64" else "c++")
    compiler_path = shutil.which(compiler)
    if compiler_path is None:
        command = shlex.split(compiler, posix=os.name != "nt")
        compiler_path = shutil.which(command[0]) if command else None
    missing = [tool for tool in ("cmake", "ninja") if not shutil.which(tool)]
    if compiler_path is None:
        missing.append(compiler)
    if missing:
        raise HostStageRefusal(24, f"local physics build needs {', '.join(missing)}")


def build_local_library(destination, rid, source, domains):
    require_tools(rid)
    domain_argument = "--domains=" + ";".join(domains)
    destination.parent.mkdir(parents=True, exist_ok=True)
    try:
        with tempfile.TemporaryDirectory(prefix=".build-", dir=destination.parent) as directory:
            work = Path(directory)
            build = work / "build"
            preset = read_recipe()["shipping"][rid]["preset"]
            configure = json.loads((NATIVE / "CMakePresets.json").read_text(encoding="utf-8"))["configurePresets"]
            if not any(entry["name"] == preset and not entry.get("hidden", False) for entry in configure):
                raise ValueError(f"No configure preset {preset} for {rid}")
            subprocess.run([sys.executable, "-B", str(NATIVE / "scripts/build-qualified.py"),
                            rid, preset, str(build), domain_argument], stdout=sys.stderr, check=True)
            receipt = json.loads((build / "qualified-build.json").read_text(encoding="utf-8"))
            if receipt["source"] != source:
                raise ValueError("Native inputs changed during host build qualification")
            stage = work / "stage"
            library = stage / library_path(rid)
            library.parent.mkdir(parents=True)
            shutil.copyfile(build / LIBRARIES[rid], library)
            subprocess.run([sys.executable, "-B", str(NATIVE / "scripts/check-native-abi.py"),
                            "--binary", rid, str(library), domain_argument], stdout=sys.stderr, check=True)
            receipt["abi"] = abi_version()
            (stage / "physics-build.json").write_text(json.dumps(receipt) + "\n", encoding="utf-8")
            local_library(stage, rid, source, domains)
            try:
                stage.rename(destination)
            except OSError:
                if not destination.is_dir():
                    raise
            return local_library(destination, rid, source, domains)
    except (OSError, ValueError, KeyError, TypeError, subprocess.CalledProcessError) as error:
        raise HostStageRefusal(25, f"local physics build refused: {error}") from error


def resolve_host(args, explicit, hosted_stage, stage_unavailable):
    rid = args.rid or host_rid()
    if rid not in LIBRARIES:
        raise HostStageRefusal(23, f"unsupported host RID {rid}")
    native = args.checkout.resolve(strict=True) / "native" if args.checkout else NATIVE
    if args.allow_local_build and native != NATIVE:
        raise ValueError("The local physics build requires the resolver's own checkout")
    source = pack_source_identity(native)
    domains = domain_set(subprocess.check_output(
        [sys.executable, "-B", str(NATIVE / "scripts/check-native-abi.py"), "--root", str(native.parent),
         "--list-domains"], text=True,
    ).strip())
    if "physics" not in domains:
        raise ValueError("The native manifest does not provide the physics domain")
    if args.world_data and "worlddata" not in domains:
        raise ValueError("The native manifest does not provide the worlddata domain")
    if args.same_run_stage:
        return shipping_library(args.same_run_stage, rid, domains, source, native, same_run=True)
    if explicit:
        return shipping_library(Path(explicit), rid, domains, source, native)

    cache = Path(os.environ.get("XDG_CACHE_HOME") or Path.home() / ".cache").resolve() / "khaozengine"
    native_inputs = source["native_inputs"]
    part = cache / "verified-native-stage-parts" / native_inputs / rid
    for stage in (part, cache / "native-stage" / native_inputs):
        if stage.exists() or stage.is_symlink():
            return shipping_library(stage, rid, domains, source, native)
    allow_local = args.allow_local_build and os.environ.get("GITHUB_ACTIONS") != "true"
    local_domains = ["physics", "worlddata"] if args.world_data else ["physics"]
    local = cache / "native-host" / native_inputs / rid
    if args.world_data:
        local = local.with_name(f"{rid}-worlddata")
    if allow_local and local.exists():
        return local_library(local, rid, source, local_domains)
    try:
        stage = hosted_stage(part, domains, source, rid=rid, native=native)
    except stage_unavailable as error:
        if not allow_local:
            raise
        print(f"native-stage: {error} Trying a local qualified build.", file=sys.stderr)
        return build_local_library(local, rid, source, local_domains)
    return (stage / library_path(rid)).parent
