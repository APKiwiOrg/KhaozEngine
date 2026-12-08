"""Verify or restore the files selected from pinned native dependency archives."""

import argparse
import hashlib
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile
from pathlib import Path, PurePosixPath


ROOT = Path(__file__).resolve().parents[1] / "third_party"
JOLT_PATCHES = ("patches/jolt-rebase", "patches/jolt-solver-trace")
SHA256 = r"[a-f0-9]{64}"
NAME = r"[a-z0-9][a-z0-9_-]*"
PIN = re.compile(
    rf"\| ({NAME}) \| [^|]+ \| (https://[^ |]+) "
    r"\| ([\w./-]+) \| ([a-f0-9]{40}) \| [^|]+ \| [^|]+ \|"
)
GITHUB_REPOSITORY = re.compile(r"https://github\.com/([\w.-]+/[\w.-]+)")
CORE_MATH_REPOSITORY = "https://gitlab.inria.fr/core-math/core-math"


def read_pins():
    pins = {}
    readme = ROOT / "README.md"
    for line in readme.read_text(encoding="utf-8").splitlines():
        if not line.startswith("| ") or line.startswith(("| Component |", "| --- ")):
            continue
        match = PIN.fullmatch(line)
        if not match:
            raise ValueError(f"invalid pin row: {line}")
        name, repo, ref, commit = match.groups()
        if name in pins:
            raise ValueError(f"duplicate pin: {name}")
        if github := GITHUB_REPOSITORY.fullmatch(repo):
            pins[name] = f"https://codeload.github.com/{github[1]}/tar.gz/{ref}"
        elif name == "core-math" and repo == CORE_MATH_REPOSITORY and ref == commit:
            pins[name] = ("https://gitlab.inria.fr/api/v4/projects/core-math%2Fcore-math/repository/"
                          f"archive.tar.gz?sha={commit}")
        else:
            raise ValueError(f"unsupported vendor archive source or reference: {line}")
    if not pins:
        raise ValueError("no dependency pins")
    return pins


def inventory():
    if ROOT.is_symlink() or not ROOT.is_dir():
        raise ValueError("vendored root must be a directory")
    files = set()
    for path in ROOT.rglob("*"):
        relative = path.relative_to(ROOT).as_posix()
        if path.is_symlink() or not (path.is_file() or path.is_dir()):
            raise ValueError(f"non-regular vendored path: {relative}")
        if path.is_file():
            files.add(relative)
    return files


def read_manifest(name):
    path = ROOT / name / "files.sha256"
    lines = path.read_text(encoding="ascii").splitlines()
    archive = re.fullmatch(rf"# Archive SHA-256 ({SHA256})", lines[0]) if lines else None
    if not archive or len(lines) < 2:
        raise ValueError(f"missing archive hash or file inventory: {path}")
    files = {}
    for line in lines[1:]:
        match = re.fullmatch(rf"({SHA256})  ({name}/[^\\\\]+)", line)
        if not match:
            raise ValueError(f"invalid file hash row: {path}: {line}")
        digest, relative = match.groups()
        if (relative in files or relative == f"{name}/files.sha256"
                or any(part in {"", ".", ".."} for part in relative.split("/"))):
            raise ValueError(f"invalid or duplicate vendored path: {relative}")
        files[relative] = digest
    return archive[1], files


def verify_file(path, expected):
    with path.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != expected:
            raise ValueError(f"SHA-256 mismatch: {path}")


def read_patch_hashes(name, upstream):
    hashes = {}
    for line in (ROOT / f"{name}.files.sha256").read_text(encoding="ascii").splitlines():
        match = re.fullmatch(rf"({SHA256})  (jolt/[^\\]+)", line)
        if not match or match[2] not in upstream or match[2] in hashes:
            raise ValueError(f"invalid {name} hash row: {line}")
        hashes[match[2]] = match[1]
    patch_paths = re.findall(r"^\+\+\+ b/(.+)$", (ROOT / f"{name}.patch").read_text(encoding="utf-8"), re.MULTILINE)
    if not hashes or sorted(patch_paths) != sorted(hashes):
        raise ValueError(f"{name} paths differ from its post-patch inventory")
    return hashes


def apply_patch(staging, name, reverse=False):
    options = ["--reverse"] if reverse else []
    subprocess.run(
        ["git", "-c", "core.autocrlf=false", "apply", "--unidiff-zero", *options, str(ROOT / f"{name}.patch")],
        cwd=staging, check=True,
    )


def verify_jolt_patches(upstream, patches, patched):
    with tempfile.TemporaryDirectory(prefix="khaoz-native-jolt-patches-") as scratch:
        staging = Path(scratch)
        for relative in patched:
            destination = staging / relative
            destination.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(ROOT / relative, destination)
        for name, hashes in reversed(patches):
            for relative, digest in hashes.items():
                verify_file(staging / relative, digest)
            apply_patch(staging, name, reverse=True)
        for relative in patched:
            verify_file(staging / relative, upstream[relative])


def refresh(name, url, archive_digest, files, patches):
    with tempfile.TemporaryDirectory(prefix=f"khaoz-native-{name}-") as scratch:
        staging = Path(scratch)
        archive_path = staging / "source.tar.gz"
        subprocess.run(
            ["curl", "--proto", "=https", "--proto-redir", "=https", "--fail", "--silent", "--show-error",
             "--location", url, "-o", archive_path],
            check=True,
        )
        verify_file(archive_path, archive_digest)
        with tarfile.open(archive_path, "r:gz") as archive:
            members = archive.getmembers()
            roots = {PurePosixPath(member.name).parts[0] for member in members}
            if len(roots) != 1:
                raise ValueError("expected one top-level directory in the archive")
            root, = roots
            for relative, digest in files.items():
                member = archive.getmember(f"{root}/{relative.split('/', 1)[1]}")
                if not member.isfile():
                    raise ValueError(f"non-regular archive member: {member.name}")
                destination = staging / relative
                destination.parent.mkdir(parents=True, exist_ok=True)
                with archive.extractfile(member) as source, destination.open("wb") as target:
                    shutil.copyfileobj(source, target)
                verify_file(destination, digest)
        for patch, post_patch in patches:
            apply_patch(staging, patch)
            for relative, digest in post_patch.items():
                verify_file(staging / relative, digest)
        for relative in files:
            installed = ROOT / relative
            installed.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(staging / relative, installed)
    print(f"Verified the {name} archive and refreshed its selected files.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    action = parser.add_mutually_exclusive_group(required=True)
    action.add_argument("--check", action="store_true")
    action.add_argument("component", nargs="?")
    args = parser.parse_args()

    try:
        actual = inventory()
        pins = read_pins()
        manifests = {f"{name}/files.sha256" for name in pins}
        actual_manifests = {relative for relative in actual if relative.count("/") == 1 and relative.endswith("/files.sha256")}
        if manifests != actual_manifests:
            raise ValueError(f"pin table and component manifests differ: {sorted(manifests ^ actual_manifests)}")
        hashes = {name: read_manifest(name) for name in pins}
        patches = [(name, read_patch_hashes(name, hashes["jolt"][1])) for name in JOLT_PATCHES] if "jolt" in hashes else []
        patched = {relative for _, listed in patches for relative in listed}
        if args.check:
            files = {path: digest for _, listed in hashes.values() for path, digest in listed.items()}
            expected = {"README.md"} | manifests | files.keys()
            expected.update(f"{name}{suffix}" for name, _ in patches for suffix in (".patch", ".files.sha256"))
            if actual != expected:
                raise ValueError(f"vendored file list differs: missing {sorted(expected - actual)}, "
                                 f"unlisted {sorted(actual - expected)}")
            for relative, digest in files.items():
                if relative not in patched:
                    verify_file(ROOT / relative, digest)
            if patched:
                verify_jolt_patches(hashes["jolt"][1], patches, patched)
            print("Verified the vendored native inventory and hashes.")
        else:
            name = args.component
            if name not in pins:
                raise ValueError(f"unknown component: {name}")
            refresh(name, pins[name], *hashes[name], patches if name == "jolt" else [])
    except (OSError, ValueError, KeyError, tarfile.TarError, subprocess.CalledProcessError) as error:
        print(f"refresh-third-party: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
