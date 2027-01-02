"""Resolve committed native provenance, export sources and verify pack inputs."""

import hashlib
import os
from pathlib import Path
import stat
import subprocess
import tarfile
import tempfile

NATIVE = Path(__file__).resolve().parents[1]
GROUND_CORPUS_SETS = "KhaozEngine.Movement.Tests/GroundCorpus/Sets"
MAP_FOLDER_FORMAT = "docs/design/MAP-FOLDER-FORMAT.md"
# What native tests read beside their own sources. A document among these also stands in the full row of ci-scope.txt.
TEST_INPUTS = (GROUND_CORPUS_SETS, MAP_FOLDER_FORMAT)
BUILD_OUTPUTS = ("/native/out/", "__pycache__/")


def git_command(native):
    root = native.parent.resolve()
    return ["git", "--no-optional-locks", "-c", f"safe.directory={root}", "-C", str(root)]


def source_identity(native=NATIVE):
    git = git_command(native)
    commit = subprocess.check_output([*git, "rev-parse", "HEAD"], text=True).strip()
    tree, inputs = subprocess.check_output(
        [*git, "rev-parse", f"{commit}^{{tree}}", f"{commit}:native"], text=True).splitlines()
    return {"commit": commit, "tree": tree, "native_inputs": inputs}


def committed_files(native, commit):
    entries = subprocess.check_output([*git_command(native), "ls-tree", "-rz", commit, "--", "native"])
    files = {}
    for entry in entries.split(b"\0"):
        if not entry:
            continue
        metadata, path = entry.split(b"\t", 1)
        mode, kind, digest = metadata.decode("ascii").split()
        if kind != "blob" or mode not in {"100644", "100755"}:
            raise ValueError(f"Unsupported native source entry: {os.fsdecode(path)}")
        files[os.fsdecode(path)] = digest
    if not files:
        raise ValueError("The committed native source tree is empty")
    return files


def git_blob(path, length):
    digest = hashlib.sha1(usedforsecurity=False) if length == 40 else hashlib.sha256()
    with path.open("rb") as stream:
        digest.update(f"blob {os.fstat(stream.fileno()).st_size}\0".encode("ascii"))
        for block in iter(lambda: stream.read(65536), b""):
            digest.update(block)
    return digest.hexdigest()


def verify_contents(root, tracked):
    for name, expected in tracked.items():
        path = root / name
        if (not path.is_file() or path.resolve() != root / name
                or not stat.S_ISREG(path.lstat().st_mode) or git_blob(path, len(expected)) != expected):
            raise ValueError(f"Native inputs must match the committed tree: {name}")


def pack_source_identity(native=NATIVE, *, verify=verify_contents):
    source = source_identity(native)
    git = git_command(native)
    tracked = committed_files(native, source["commit"])
    project_directories = {name.rsplit("/", 1)[0] for name in tracked if name.endswith(".csproj")}
    managed_outputs = tuple(os.fsencode(f"{directory}/{folder}/")
                            for directory in sorted(project_directories) for folder in ("bin", "obj"))
    untracked = subprocess.check_output(
        [*git, "ls-files", "--others", "-z", *(f"--exclude={path}" for path in BUILD_OUTPUTS), "--", "native"])
    staged = subprocess.check_output(
        [*git, "diff", "--cached", "--name-only", "-z", source["commit"], "--", "native"])
    changes = [path for path in untracked.split(b"\0") if path and not path.startswith(managed_outputs)]
    changes.extend(path for path in staged.split(b"\0") if path)
    if changes:
        paths = os.fsdecode(b"\n".join(changes))
        raise ValueError(f"Native inputs must match the committed tree:\n{paths}")
    verify(native.parent.resolve(), tracked)
    if source_identity(native) != source:
        raise ValueError("Native pack provenance changed while checking the working tree")
    return source


def export_snapshot(native, commit, destination):
    destination.mkdir()
    git = git_command(native)
    paths = ["native", *(path for path in TEST_INPUTS
                         if subprocess.check_output([*git, "ls-tree", commit, "--", path]))]
    with tempfile.TemporaryFile() as archive:
        subprocess.run([*git, "archive", "--format=tar", commit, *paths], stdout=archive, check=True)
        archive.seek(0)
        with tarfile.open(fileobj=archive) as snapshot:
            for member in snapshot:
                if not (member.isreg() or member.isdir()):
                    raise ValueError(f"Unsupported archive entry: {member.name}")
                snapshot.extract(member, destination, filter="data")
    return destination / "native"
