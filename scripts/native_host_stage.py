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
from native_stage import (LIBRARIES, abi_version, domain_set, library_path, read_inventory,
                          require_fresh_objects, sha256, validate)


class HostStageRefusal(Exception):
    def __init__(self, code, detail):
        super().__init__(detail)
        self.code = code


def host_rid():
    system = {"Darwin": "osx", "Linux": "linux", "Windows": "win"}.get(platform.system())
    machine = platform.machine().lower()
    arch = {"aarch64": "arm64", "arm64": "arm64", "amd64": "x64", "x86_64": "x64"}.get(machine)
    return f"{system or platform.system()}-{arch or machine}"


def shipping_library(stage, rid, domains, source, native, *, same_run=False, allow_reused_objects=False):
    stage = stage.resolve(strict=True)
    rids = set(read_inventory(stage))
    expected = {rid} if same_run or rids != set(LIBRARIES) else set(LIBRARIES)
    entries = validate(stage, domains, expected, source, require_current_commit=same_run, native=native)
    if not allow_reused_objects:
        require_fresh_objects({rid: entries[rid]})
    return (stage / library_path(rid)).parent


def local_library(stage, rid, source, domains, native=NATIVE):
    receipt = json.loads((stage / "physics-build.json").read_text(encoding="utf-8"))
    library = stage / library_path(rid)
    if (receipt["source"]["native_inputs"] != source["native_inputs"] or receipt["rid"] != rid
            or receipt["domains"] != domains or receipt["abi"] != abi_version(native)
            or library.is_symlink() or receipt["build_library_sha256"] != sha256(library)):
        raise ValueError(f"Local host stage at {stage} does not match its qualified build receipt")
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
        raise HostStageRefusal(24, f"local native build needs {', '.join(missing)}")


def host_build_command(rid, recipe, native, work, build, domains, archive_cache):
    target = recipe["shipping"][rid]
    preset = target["preset"]
    script = native / "scripts/build-qualified.py"
    builder = str(script)
    domain_list = ";".join(domains)
    # A tested checkout can predate the option, and then builds its test programs too.
    library_only = "--library-only" in script.read_text(encoding="utf-8")
    command = [sys.executable, "-B", builder, rid, preset, str(build), f"--domains={domain_list}",
               *(["--library-only"] if library_only else [])]
    if archive_cache is None:
        require_tools(rid)
        return command

    from native_build_tools import install

    tools = install(recipe, rid, work / "tools", archive_cache=archive_cache)
    cmake, ninja = str(tools["cmake"]), str(tools["ninja"])
    if os.name == "nt":
        setup = NATIVE.parent / "scripts/build-native-host-windows.ps1"
        return ["pwsh", "-NoProfile", "-File", str(setup),
                sys.executable, builder, rid, preset, str(build), domain_list, cmake, ninja,
                str(archive_cache), target["msvc_component"], target["msvc_arch"],
                target["msvc_toolset"], "library" if library_only else "all"]
    return [*command, "--cmake", cmake, "--ninja", ninja, "--archive-cache", str(archive_cache)]


def build_local_library(destination, rid, source, domains, *, native=NATIVE, archive_cache=None):
    domain_argument = "--domains=" + ";".join(domains)
    destination.parent.mkdir(parents=True, exist_ok=True)
    try:
        with tempfile.TemporaryDirectory(prefix=".build-", dir=destination.parent) as directory:
            work = Path(directory)
            build = work / "build"
            recipe = read_recipe(native)
            preset = recipe["shipping"][rid]["preset"]
            configure = json.loads((native / "CMakePresets.json").read_text(encoding="utf-8"))["configurePresets"]
            if not any(entry["name"] == preset and not entry.get("hidden", False) for entry in configure):
                raise ValueError(f"No configure preset {preset} for {rid}")
            command = host_build_command(rid, recipe, native, work, build, domains, archive_cache)
            subprocess.run(command, stdout=sys.stderr, check=True)
            receipt = json.loads((build / "qualified-build.json").read_text(encoding="utf-8"))
            if receipt["source"] != source:
                raise ValueError("Native inputs changed during host build qualification")
            stage = work / "stage"
            library = stage / library_path(rid)
            library.parent.mkdir(parents=True)
            shutil.copyfile(build / LIBRARIES[rid], library)
            subprocess.run([sys.executable, "-B", str(NATIVE / "scripts/check-native-abi.py"),
                            "--root", str(native.parent), "--binary", rid, str(library), domain_argument],
                           stdout=sys.stderr, check=True)
            receipt["abi"] = abi_version(native)
            (stage / "physics-build.json").write_text(json.dumps(receipt) + "\n", encoding="utf-8")
            local_library(stage, rid, source, domains, native)
            try:
                stage.rename(destination)
            except OSError:
                if not destination.is_dir():
                    raise
            return local_library(destination, rid, source, domains, native)
    except (OSError, ValueError, KeyError, TypeError, subprocess.CalledProcessError) as error:
        raise HostStageRefusal(25, f"local native build refused: {error}") from error


def resolve_host(args, explicit, hosted_stage, stage_unavailable, github_unavailable, gpu_test=None):
    rid = args.rid or host_rid()
    if rid not in LIBRARIES:
        raise HostStageRefusal(23, f"unsupported host RID {rid}")
    native = args.checkout.resolve(strict=True) / "native" if args.checkout else NATIVE
    ci_build = args.allow_ci_build and os.environ.get("GITHUB_ACTIONS") == "true"
    if ci_build and rid != host_rid():
        raise ValueError(f"The CI host build needs RID {host_rid()}, not {rid}")
    if args.allow_local_build and native != NATIVE:
        raise ValueError("The local physics build requires the resolver's own checkout")
    allow_local = args.allow_local_build and os.environ.get("GITHUB_ACTIONS") != "true"
    preset = None
    if allow_local and args.allow_reused_objects:
        from native_incremental_stage import IncrementalStage, checked_source, development_preset

        preset = development_preset(native, rid, host_rid())
    source = checked_source(native) if preset else pack_source_identity(native)
    domains = domain_set(subprocess.check_output(
        [sys.executable, "-B", str(NATIVE / "scripts/check-native-abi.py"), "--root", str(native.parent),
         "--list-domains"], text=True,
    ).strip())
    if "physics" not in domains:
        raise ValueError("The native manifest does not provide the physics domain")
    if args.world_data and "worlddata" not in domains:
        raise ValueError("The native manifest does not provide the worlddata domain")
    if args.render and not {"gpu", "render"}.issubset(domains):
        raise ValueError("The native manifest does not provide the gpu and render domains")
    if args.same_run_stage:
        return shipping_library(args.same_run_stage, rid, domains, source, native, same_run=True,
                                allow_reused_objects=args.allow_reused_objects)
    if explicit:
        source = gpu_test.producer_source(source, native) if gpu_test else source
        return shipping_library(Path(explicit), rid, domains, source, native,
                                allow_reused_objects=args.allow_reused_objects)
    if gpu_test:
        return (gpu_test.find(domains, source, rid, native, args.gpu_test_qualification) / library_path(rid)).parent

    cache = Path(os.environ.get("XDG_CACHE_HOME") or Path.home() / ".cache").resolve() / "khaozengine"
    native_inputs = source["native_inputs"]
    part_cache = "test-native-stage-parts" if args.allow_reused_objects else "verified-native-stage-parts"
    part = cache / part_cache / native_inputs / rid
    if args.physics_qualification:
        try:
            stage = hosted_stage(part, domains, source, rid=rid, native=native,
                                 physics_qualification=args.physics_qualification,
                                 allow_reused_objects=args.allow_reused_objects)
        except stage_unavailable as error:
            raise HostStageRefusal(22, str(error)) from error
        return (stage / library_path(rid)).parent
    for stage in (part, cache / "native-stage" / native_inputs):
        if stage.exists() or stage.is_symlink():
            return shipping_library(stage, rid, domains, source, native,
                                    allow_reused_objects=args.allow_reused_objects)
    local_domains = {"physics"}
    suffix = rid
    if args.world_data:
        local_domains.add("worlddata")
        suffix += "-worlddata"
    if args.render:
        local_domains.update(("gpu", "render"))
        suffix += "-render"
    local_domains = sorted(local_domains)
    local = cache / "native-host" / native_inputs / suffix
    if (allow_local or ci_build) and local.exists():
        return local_library(local, rid, source, local_domains, native)
    incremental = IncrementalStage(local.parent, rid, source, domains, native, preset) if preset else None
    if incremental and incremental.path.exists():
        return incremental.read()
    if incremental and incremental.prefers_build():
        reason = "This worktree has native objects and its native tree differs from origin/main."
    else:
        try:
            stage = hosted_stage(part, domains, source, rid=rid, native=native,
                                 allow_reused_objects=args.allow_reused_objects)
        except (stage_unavailable, github_unavailable) as error:
            if not (ci_build or (allow_local and isinstance(error, stage_unavailable))):
                raise
            reason = str(error)
        else:
            return (stage / library_path(rid)).parent
    if incremental:
        print(f"native-stage: {reason} Building the {rid} host library with the native gate.", file=sys.stderr)
        require_tools(rid)
        return incremental.build()
    print(f"native-stage: {reason} Qualifying the {rid} host library.", file=sys.stderr)
    archives = cache / "native-build-tool-archives" if ci_build else None
    return build_local_library(local, rid, source, local_domains, native=native, archive_cache=archives)
