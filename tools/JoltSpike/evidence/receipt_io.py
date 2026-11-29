"""Write and check artifact identities shared by the spike workflow and collector."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
from zipfile import ZipFile


NATIVE_FILES = {
    "linux-x64": "libkhaoz_native.so",
    "linux-arm64": "libkhaoz_native.so",
    "osx-arm64": "libkhaoz_native.dylib",
    "win-x64": "khaoz_native.dll",
}
FIXTURES = {
    "physics": "tools/JoltSpike/Cost/Fixtures/physics-ticks.json",
    "cloth": "tools/JoltSpike/Cost/Fixtures/wearer-32.json",
    "trace": "tools/JoltSpike/Trace/Fixtures/ordered-world.bin",
}


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def file_sha(path):
    with Path(path).open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def git(*args):
    return subprocess.check_output(["git", *args]).decode().strip()


def source_digest(head):
    return sha256(subprocess.check_output(["git", "ls-tree", "-rz", head]))


def package_hashes(package):
    with ZipFile(package) as archive:
        expected = {rid: f"runtimes/{rid}/native/{name}" for rid, name in NATIVE_FILES.items()}
        assets = [name for name in archive.namelist() if name.startswith(("runtimes/", "lib/"))]
        if len(assets) != len(expected) or set(assets) != set(expected.values()):
            raise ValueError("The package must contain exactly the four native runtime assets")
        return {rid: sha256(archive.read(name)) for rid, name in expected.items()}


def verified_package(feed, head):
    feed = Path(feed)
    if (feed / "head.txt").read_text().strip() != head:
        raise ValueError("The feed was built at a different source")
    digest, name = (feed / "package.sha256").read_text().split()
    package = feed / name
    if Path(name).name != name or file_sha(package) != digest:
        raise ValueError("The package bytes differ from the feed receipt")
    return package, digest, package_hashes(package)


def verify_dispatch(head):
    inputs = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_bytes())["inputs"]
    workload = inputs["cost_workload"]
    rid = inputs["cost_host"]
    variant = inputs["cost_determinism"]
    samples = inputs["cost_samples"]
    if (os.environ["GITHUB_EVENT_NAME"] != "workflow_dispatch"
            or os.environ["RUNNER_ENVIRONMENT"] != "github-hosted"
            or head != inputs["cost_ref"]
            or head != os.environ["GITHUB_SHA"] or not samples.isascii() or not samples.isdecimal()
            or str(int(samples)) != samples or not 1 <= int(samples) <= 600
            or file_sha(FIXTURES[workload]) != inputs["cost_fixture_sha256"]):
        raise ValueError("The source, sample count or recipe differs from the approved dispatch")
    if workload == "trace":
        if rid != "all" or variant != "on" or samples != "3":
            raise ValueError("Trace repeat requires all RIDs, determinism on and three trials per worker mode")
    elif rid not in ("linux-x64", "osx-arm64") or variant not in ("on", "off"):
        raise ValueError("Cost requires an approved matching host and determinism variant")
    elif workload == "cloth" and (variant != "on" or int(samples) < 3):
        raise ValueError("Cloth cost requires determinism on and at least three frames")
    return inputs


def stamp(args, head):
    if subprocess.run(["git", "diff", "--quiet", "HEAD", "--"], check=False).returncode != 0:
        raise ValueError("The evidence checkout has tracked changes")
    files = dict(item.split("=", 1) for item in args.file)
    record = {
        "source": head,
        "event_sha": os.environ["GITHUB_SHA"],
        "input_sha256": source_digest(head),
        "kind": args.kind,
        "rid": args.rid,
        "configuration": "Release",
        "run": int(os.environ["GITHUB_RUN_ID"]),
        "attempt": int(os.environ["GITHUB_RUN_ATTEMPT"]),
        "job": os.environ["GITHUB_JOB"],
        "runner": os.environ["RUNNER_NAME"],
        "arch": os.environ["RUNNER_ARCH"],
        "image": os.environ["ImageOS"],
        "image_version": os.environ["ImageVersion"],
        "files": {key: file_sha(path) for key, path in files.items()},
    }
    if args.feed:
        _, record["package_sha256"], natives = verified_package(args.feed, head)
        record["package_native_sha256"] = natives
        if args.rid and "native" in record["files"] and record["files"]["native"] != natives[args.rid]:
            raise ValueError("The runtime asset does not match the verified package")
    if os.environ["GITHUB_EVENT_NAME"] == "workflow_dispatch":
        record["approval"] = verify_dispatch(head)
    path = Path(args.output)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(record, indent=2) + "\n", encoding="utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("admit")
    package = commands.add_parser("verify-feed")
    package.add_argument("feed")
    manifest = commands.add_parser("stamp")
    manifest.add_argument("kind")
    manifest.add_argument("output")
    manifest.add_argument("--rid", choices=NATIVE_FILES)
    manifest.add_argument("--file", action="append", default=[], metavar="KEY=PATH")
    manifest.add_argument("--feed")
    args = parser.parse_args()
    try:
        head = git("rev-parse", "HEAD")
        if head != os.environ["SPIKE_HEAD"]:
            raise ValueError("The checkout differs from the workflow source")
        if args.command == "admit":
            verify_dispatch(head)
        elif args.command == "verify-feed":
            verified_package(args.feed, head)
        else:
            stamp(args, head)
    except (KeyError, OSError, ValueError) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
