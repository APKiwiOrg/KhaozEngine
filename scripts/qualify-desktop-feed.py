#!/usr/bin/env python3
"""Produce the private four-RID desktop package feed from a pinned Product CI attempt."""

import argparse
from functools import partial
import hashlib
import json
import os
from pathlib import Path
import re
import runpy
import shutil
import subprocess
import sys
import tempfile
from xml.etree import ElementTree as ET
from zipfile import BadZipFile, ZipFile

from qualification_product_run import FeedRefusal, authenticate_upload, pinned_jobs

ROOT = Path(__file__).resolve().parents[1]
NATIVE = ROOT / "native"
RESOLVER = runpy.run_path(str(ROOT / "scripts/resolve-native-stage.py"))
PACKAGE = runpy.run_path(str(NATIVE / "scripts/check-native-package.py"))
MERGE = runpy.run_path(str(NATIVE / "scripts/check-stage.py"))["merge"]
from native_source import git_command, source_identity
from native_stage import LIBRARIES, StageRefusal, domain_set, read_inventory, sha256, validate

NATIVE_ID = "KhaozEngine.Native"
PHYSICS_IDS = {"KhaozEngine.Physics", "KhaozEngine.Physics.Jolt"}
GPU_ADAPTERS = {"KhaozEngine.Gpu.Metal", "KhaozEngine.Gpu.Vulkan"}
HOSTED_PACKAGES = {NATIVE_ID, *PHYSICS_IDS}
DESKTOP_PACKAGES = {
    *HOSTED_PACKAGES, *GPU_ADAPTERS,
    "KhaozEngine.Collision",
    "KhaozEngine.Diagnostics",
    "KhaozEngine.Gpu",
    "KhaozEngine.Gpu.D3D11",
    "KhaozEngine.Imaging",
    "KhaozEngine.Platform",
    "KhaozEngine.Primitives",
    "KhaozEngine.Render2D",
    "KhaozEngine.Render3D",
    "KhaozEngine.Windowing",
}


def package_name(id, version):
    return f"{id}.{version}.nupkg"


def resolve_inputs(args, source, domains, version, work):
    run = {"databaseId": args.run, "headSha": source["commit"], "headBranch": args.branch,
           "event": "workflow_dispatch"}
    jobs, repo_id = pinned_jobs(RESOLVER, run, args.attempt)
    producer = {"branch": args.branch}
    inventory, origin = RESOLVER["immutable_stage_inputs"](
        run, work, source["native_inputs"], provenance=producer, pinned_jobs=jobs,
        authenticate_upload=partial(authenticate_upload, RESOLVER, run, repo_id))
    if origin != source:
        raise FeedRefusal("STALE_TREE", expected=source, actual=origin)
    producer["rid_artifacts"] = {rid: producer["rid_artifacts"][f"khaoz-native-stage-{rid}"] for rid in LIBRARIES}
    stage = work / "stage"
    MERGE(work / "parts", stage, domains, source)
    actual = validate(stage, domains, set(LIBRARIES), source, require_current_commit=True)
    if actual != inventory:
        raise FeedRefusal("INVENTORY_MISMATCH", package_artifact=producer["package_archive"]["id"],
                          expected=sorted(inventory), actual=sorted(actual),
                          mismatched=sorted(rid for rid in actual.keys() & inventory.keys()
                                            if actual[rid] != inventory[rid]))

    downloaded = work / "package"
    hosted_feed = downloaded / "feed"
    check_paths(downloaded, {"feed", "inventory.json", "receipt.json"})
    official = {id: hosted_feed / package_name(id, version) for id in sorted(HOSTED_PACKAGES)}
    allowed_symbols = {f"{id}.{version}.snupkg" for id in PHYSICS_IDS}
    check_paths(hosted_feed, {path.name for path in official.values()}, allowed_symbols)
    PACKAGE["verify_receipt"](official[NATIVE_ID], downloaded / "receipt.json", source)
    PACKAGE["check"](official[NATIVE_ID], stage, version, exact=True, report=False)
    for path in official.values():
        package_identity(path, source, version)
    return stage, official, producer


def check_paths(folder, required, optional=()):
    if not folder.is_dir():
        raise FeedRefusal("MISSING_ASSETS", folder=folder.name, missing=sorted(required))
    actual = {path.name for path in folder.iterdir()}
    extra, missing = sorted(actual - required - set(optional)), sorted(required - actual)
    if extra or missing:
        raise FeedRefusal("EXTRA_ASSETS" if extra else "MISSING_ASSETS",
                          folder=folder.name, extra=extra, missing=missing)


def package_identity(path, source, version):
    with ZipFile(path) as archive:
        names = PACKAGE["package_entries"](archive)
        spec = PACKAGE["package_metadata"](archive, names)
        if spec is None:
            raise FeedRefusal("PACKAGE_IDENTITY", archive=path.name, expected_version=version)
        id, declared = spec.findtext("{*}id"), spec.findtext("{*}version")
        repository = spec.find("{*}repository")
        commit = None if repository is None else repository.get("commit")
        if (not re.fullmatch(r"KhaozEngine\.[A-Za-z0-9_.-]+", id or "") or declared != version
                or path.name != package_name(id, version) or f"{id}.nuspec" not in names):
            raise FeedRefusal("PACKAGE_IDENTITY", archive=path.name, id=id, version=declared,
                              expected_version=version)
        if commit != source["commit"]:
            raise FeedRefusal("STALE_TREE", archive=path.name, expected=source["commit"], actual=commit)
        if id in DESKTOP_PACKAGES:
            assembly = f"lib/net10.0/{id}.dll"
            if assembly not in names or archive.getinfo(assembly).file_size == 0:
                raise FeedRefusal("MISSING_ASSETS", id=id, version=version, archive=path.name, missing=[assembly])
        dependencies = [(dep.attrib["id"], dep.attrib["version"]) for dep in spec.findall(".//{*}dependency")]
        if id in GPU_ADAPTERS:
            extra = sorted(name for name in names if name.startswith("runtimes/")
                           or name.rsplit("/", 1)[-1].casefold() == "khaozengine.native.dll")
            if extra:
                raise FeedRefusal("EXTRA_ASSETS", archive=path.name, extra=extra)
            pins = [pin for name, pin in dependencies if name.casefold() == NATIVE_ID.casefold()]
            if not pins or set(pins) != {f"[{version}]"}:
                raise FeedRefusal("DEPENDENCY", id=id, dependency=NATIVE_ID, expected=f"[{version}]", actual=pins)
        return id, dependencies


def check_closure(feed, source, version):
    packages, symbols = {}, set()
    for path in sorted(feed.iterdir()):
        if path.is_symlink() or not path.is_file() or path.suffix not in {".nupkg", ".snupkg"}:
            raise FeedRefusal("EXTRA_ASSETS", folder=feed.name, extra=[path.name])
        if path.suffix == ".snupkg":
            symbols.add(path.with_suffix(".nupkg").name)
            continue
        id, dependencies = package_identity(path, source, version)
        key = id.casefold()
        if key in packages:
            raise FeedRefusal("SAME_VERSION_SUBSTITUTION", id=id, version=version,
                              archives=[packages[key][0].name, path.name],
                              sha256=[sha256(packages[key][0]), sha256(path)])
        packages[key] = (path, id, dependencies)
    present = {id for _, id, _ in packages.values()}
    if missing := sorted(DESKTOP_PACKAGES - present):
        raise FeedRefusal("MISSING_ASSETS", version=version, missing=missing)
    if extra := sorted(symbols - {data[0].name for data in packages.values()}):
        raise FeedRefusal("EXTRA_ASSETS", folder=feed.name, extra=[name.replace(".nupkg", ".snupkg") for name in extra])
    for _, id, dependencies in packages.values():
        for dependency, pin in dependencies:
            key = dependency.casefold()
            if key.startswith("khaozengine.") and (key not in packages or pin not in {version, f"[{version}]"}):
                raise FeedRefusal("DEPENDENCY", id=id, dependency=dependency, expected=version, actual=pin,
                                  available=key in packages)
    return {id: path for path, id, _ in packages.values()}


def member_digests(path):
    with ZipFile(path) as archive:
        return {name: entry_digest(archive, name) for name in PACKAGE["package_entries"](archive)}


def entry_digest(archive, name):
    with archive.open(name) as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def compare_package(id, official, repack, version):
    hosted_sha, repack_sha = sha256(official), sha256(repack)
    comparison = "identical-archive"
    if hosted_sha != repack_sha:
        hosted, local = member_digests(official), member_digests(repack)
        missing, extra = sorted(hosted.keys() - local.keys()), sorted(local.keys() - hosted.keys())
        changed = sorted(name for name in hosted.keys() & local.keys() if hosted[name] != local[name])
        if missing or extra or changed:
            raise FeedRefusal("SAME_VERSION_SUBSTITUTION", id=id, version=version, changed=changed,
                              missing=missing, extra=extra, product_ci_sha256=hosted_sha, repack_sha256=repack_sha)
        comparison = "identical-content"
    return {"product_ci_sha256": hosted_sha, "repack_sha256": repack_sha, "comparison": comparison}


def pack_snapshot(work, source, stage, branch):
    checkout, repack = work / "checkout", work / "repack"
    git = git_command(NATIVE)
    subprocess.run([*git, "clone", "--quiet", "--shared", "--no-checkout", str(ROOT), str(checkout)], check=True)
    git = git_command(checkout / "native")
    subprocess.run([*git, "remote", "set-url", "origin", f"https://github.com/{RESOLVER['REPO']}"], check=True)
    subprocess.run([*git, "-c", "core.hooksPath=/dev/null", "-c", "core.autocrlf=false", "checkout", "--quiet",
                    "-B", branch, source["commit"]], check=True)
    if source_identity(checkout / "native") != source:
        raise FeedRefusal("STALE_TREE", checkout=str(checkout), expected=source)
    env = dict(os.environ, KHAOZ_NATIVE_STAGE=str(stage), KHAOZENGINE_FEED=str(repack))
    subprocess.run(["sh", "scripts/pack-local-feed.sh"], cwd=checkout, env=env, stdout=sys.stderr, check=True)
    return repack


def assemble(directory, official, packages, stage, source, producer, domains, version, comparisons):
    inventory = directory / "inventory.json"
    shutil.copyfile(stage / inventory.name, inventory)
    rows = []
    for id, path in sorted(packages.items()):
        hosted = id == NATIVE_ID
        source_path = official[NATIVE_ID] if hosted else path
        package = directory / source_path.name
        shutil.copyfile(source_path, package)
        rows.append({
            "id": id, "version": version, "archive": package.name, "sha256": sha256(package),
            "origin": "product-ci" if hosted else "cumulative-pack", "run": producer["run"],
            "attempt": producer["attempt"], "artifact_ids": [producer["package_archive"]["id"]] if hosted else [],
        })
    manifest = {
        "schema": 2, "source": source, "producer": producer, "version": version, "domains": domains,
        "abi": read_inventory(stage)["osx-arm64"]["abi"], "inventory_sha256": sha256(inventory),
        "packages": rows, "package_comparisons": comparisons,
    }
    (directory / "manifest.json").write_text(json.dumps(manifest, indent=2, sort_keys=True) + "\n", encoding="utf-8")
    for path in directory.iterdir():
        path.chmod(0o444)
    directory.chmod(0o555)


def inside_directory(path, directory):
    return path.is_relative_to(directory) or (
        directory.is_dir()
        and any(ancestor.is_dir() and ancestor.samefile(directory) for ancestor in (path, *path.parents)))


def produce(args):
    git = git_command(NATIVE)
    output = args.output.parent.resolve() / args.output.name
    common = Path(subprocess.check_output([*git, "rev-parse", "--path-format=absolute", "--git-common-dir"],
                                          text=True).strip())
    excluded_roots = (ROOT, ROOT / "local-feed", common.parent / "local-feed")
    if any(inside_directory(output, directory.resolve()) for directory in excluded_roots):
        raise FeedRefusal("PRIVATE_FEED", output=str(output))
    if os.path.lexists(output):
        raise FeedRefusal("OUTPUT_EXISTS", output=str(output))
    source = source_identity(NATIVE)
    if subprocess.check_output([*git, "status", "--porcelain=v1", "--untracked-files=all"], text=True):
        raise FeedRefusal("STALE_TREE", checkout=str(ROOT), expected=source, actual="dirty worktree")
    version = ET.parse(ROOT / "Directory.Build.props").findtext("./PropertyGroup/KhaozEngineVersion")
    domains = domain_set(subprocess.check_output(
        [sys.executable, "-B", str(NATIVE / "scripts/check-native-abi.py"), "--list-domains"], text=True).strip())
    output.parent.mkdir(parents=True, exist_ok=True)
    lock = output.with_name(f".{output.name}.qualification-lock")
    try:
        lock.mkdir(mode=0o700)
    except FileExistsError as error:
        raise FeedRefusal("OUTPUT_EXISTS", output=str(output)) from error
    try:
        with (tempfile.TemporaryDirectory(prefix=".qualification-", dir=output.parent) as temporary,
              tempfile.TemporaryDirectory(prefix=".qualification-feed-", dir=output.parent) as pending):
            work = Path(temporary)
            stage, official, producer = resolve_inputs(args, source, domains, version, work)
            packages = check_closure(pack_snapshot(work, source, stage, args.branch), source, version)
            comparisons = {id: compare_package(id, path, packages[id], version) for id, path in official.items()}
            staged_feed = Path(pending)
            assemble(staged_feed, official, packages, stage, source, producer, domains, version, comparisons)
            if os.path.lexists(output):
                raise FeedRefusal("OUTPUT_EXISTS", output=str(output))
            staged_feed.rename(output)
    finally:
        lock.rmdir()
    return output


def refusal_from_stage(error):
    reason = error.reason.removeprefix("KHAOZ_STAGE_")
    if reason in {"FILE_SET", "PART_SET"}:
        return "EXTRA_ASSETS" if error.identifiers["extra"] else "PARTIAL_STAGE"
    return {"RID_SET": "WRONG_RID", "LIBRARY_PATH": "WRONG_RID", "BINARY_IDENTITY": "WRONG_RID",
            "SOURCE": "STALE_TREE", "NATIVE_INPUTS": "STALE_TREE", "RUN_ID": "MIXED_RUN",
            "RUN_ATTEMPT": "WRONG_ATTEMPT", "HEAD_SHA": "STALE_TREE"}.get(reason, reason)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", type=int, required=True)
    parser.add_argument("--attempt", type=int, required=True)
    parser.add_argument("--branch", required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    if min(args.run, args.attempt) < 1 or not args.branch:
        parser.error("run and attempt must be positive and branch must be nonempty")
    context = {"run": args.run, "attempt": args.attempt, "branch": args.branch}
    try:
        print(produce(args))
        return 0
    except FeedRefusal as error:
        refusal = error
    except StageRefusal as error:
        refusal = FeedRefusal(refusal_from_stage(error), **error.identifiers)
    except PACKAGE["PackageRefusal"] as error:
        refusal = FeedRefusal(error.reason.removeprefix("KHAOZ_PACKAGE_"), **error.identifiers)
    except (OSError, ValueError, TypeError, AttributeError, KeyError, BadZipFile, ET.ParseError,
            subprocess.CalledProcessError, RESOLVER["GitHubTransientFailure"]) as error:
        refusal = FeedRefusal("INPUTS", detail=str(error))
    print(json.dumps({"reason": refusal.reason, "identifiers": {**context, **refusal.identifiers}},
                     sort_keys=True), file=sys.stderr)
    return 21


if __name__ == "__main__":
    sys.exit(main())
