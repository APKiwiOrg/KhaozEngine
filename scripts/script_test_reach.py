"""Select tooling fixtures through repository references and directory scans."""

import ast
from dataclasses import dataclass, field
from fnmatch import fnmatchcase
import os
from pathlib import PurePosixPath
import posixpath
import re
import subprocess


MANIFEST = "scripts/tests/tooling-tests.txt"
RUNNER_INPUTS = {MANIFEST, "scripts/run-script-tests.py", "scripts/script_test_reach.py"}
TOOLING = ("scripts/", "native/scripts/", ".github/", ".githooks/", "build/")
PROSE = {"README.md", "CHANGELOG.md", "SECURITY.md", "NOTICE.md"}
IMPORT_ROOTS = ("scripts", "scripts/tests", "native/scripts", "")
PATH_WORD = re.compile(r"[\w.+@/-]+")
SHELL_ROOT = re.compile(r"\$(?:\{[A-Za-z_]\w*\}|[A-Za-z_]\w*)/")
QUOTED_PATH = re.compile(r"""['"]([\w.+@/-]+(?: [\w.+@/-]+)+\.[\w+-]+)['"]""")
DIRECTORY_SCAN = re.compile(r"""['"]([\w./-]+)['"]\s*\)?\s*\.(?:glob|rglob|iterdir)\(""")
WALK = re.compile(r"""\bos\.walk\([^\n'"]*['"]([\w./-]+)['"]|\bfind[ \t]+['"]?([\w./-]+)""")
COMMENT = re.compile(r"^[ \t]*#.*$|<!--[\s\S]*?-->", re.MULTILINE)
LITERAL_IMPORT = re.compile(r"""\bimport_module\(\s*['"]([\w.-]+)['"]""")
PATH_MATCHERS = {".github/ci-scope.txt", ".gitignore", ".gitattributes", ".filesize-baseline",
                 ".testhealth-baseline", MANIFEST}

# These scans use variables or Git pathspecs instead of naming the searched directory at the call.
SCANS = {
    "scripts/tests/dump-uploads.test.py": ("scripts/**", "native/scripts/**", ".github/actions/**"),
    "scripts/tests/workflow-permissions.test.py": (".github/workflows/**",),
    "scripts/tests/vulkan-hardware.test.py": (".github/workflows/**",),
    "scripts/tests/packed-gpu-gate-roster.test.py": ("*Test*.cs", "scripts/*-suite-roster.json"),
    "scripts/tests/ci-product-build.test.py": ("*.cs",),
    "scripts/tests/vulkan-suite-evidence.test.py": ("KhaozEngine.Render.Tests/**",),
    "scripts/outside-solution-projects.py": ("*.csproj",),
    "scripts/run-packed-gpu-cell.py": ("native/gpu-smoke/**",),
    "scripts/packed_gpu_showcase_build.py": ("scripts/packed-showcase/**", "KhaozEngine.Showcase/assets/**"),
    "scripts/tests/native_gate_fixture.py": ("scripts/native_gate/**",),
    "scripts/tests/run-script-tests.test.py": ("scripts/tests/*.test.*",),
}


def git(root, *args):
    result = subprocess.run(["git", *args], cwd=root, capture_output=True)
    if result.returncode:
        raise ValueError(os.fsdecode(result.stderr).strip() or f"git {args[0]} failed")
    return result.stdout


def git_paths(root, *args):
    return {os.fsdecode(name) for name in git(root, *args).split(b"\0") if name}


def changes(root, base):
    commit = git(root, "rev-parse", "--verify", "--end-of-options", base + "^{commit}").strip().decode("ascii")
    fork = git(root, "merge-base", commit, "HEAD").strip().decode("ascii")
    diff = ("diff", "--name-only", "--no-renames", "-z")
    untracked = git_paths(root, "ls-files", "--others", "--exclude-standard", "-z")
    changed = (git_paths(root, *diff, fork, "HEAD", "--") | git_paths(root, *diff, "--cached", "HEAD", "--")
               | git_paths(root, *diff, "--") | untracked)
    return changed


def locations(path, parent):
    folders = (parent, *IMPORT_ROOTS)
    if path.startswith(("./", "../")):
        folders = (parent, "")
    return {posixpath.normpath(posixpath.join(folder, path)) for folder in folders}


def imports(text):
    for name in LITERAL_IMPORT.findall(text):
        yield name.replace(".", "/")
    for node in ast.walk(ast.parse(text)):
        if isinstance(node, ast.Import):
            for alias in node.names:
                yield alias.name.replace(".", "/")
        if isinstance(node, ast.ImportFrom):
            module = (node.module or "").replace(".", "/")
            if node.level:
                prefix = "/".join([".."] * (node.level - 1)) or "."
                module = f"{prefix}/{module}".rstrip("/")
            if module:
                yield module
            for alias in node.names:
                yield posixpath.join(module, alias.name)


@dataclass
class References:
    files: set[str] = field(default_factory=set)
    mentions: set[str] = field(default_factory=set)
    scans: set[str] = field(default_factory=set)
    understood: bool = True


class Repository:
    def __init__(self, root, files):
        self.root = root
        self.files = files
        self.names = {posixpath.basename(path) for path in files}
        self.directories = {str(parent) for path in files for parent in PurePosixPath(path).parents}
        self.cache = {}

    def references(self, path):
        if path not in self.cache:
            self.cache[path] = self.read_references(path)
        return self.cache[path]

    def named_files(self, text, parent):
        paths = set(PATH_WORD.findall(SHELL_ROOT.sub("", text))) | set(QUOTED_PATH.findall(text))
        result = set()
        for word in paths:
            word = word.rstrip(".")
            if posixpath.basename(word) in self.names:
                result.update(locations(word, parent) & self.files)
        return result

    def read_references(self, path):
        refs = References(scans=set(SCANS.get(path, ())))
        file = self.root / path
        # These files are inputs where named, but their entries are prose or path matchers.
        if path in PATH_MATCHERS or not file.exists():
            return refs
        if not file.is_file() or not file.resolve().is_relative_to(self.root):
            refs.understood = False
            return refs
        if file.suffix not in {".py", ".sh", ".ps1", ".pl", ".yaml", ".yml", ".json", ".txt", ".xml",
                               ".csproj", ".slnx", ".props", ".targets", ".toml", ".cmake", ".config", ""}:
            return refs
        try:
            text = file.read_text(encoding="utf-8-sig")
            parent = posixpath.dirname(path)
            refs.mentions = self.named_files("\n".join(COMMENT.findall(text)), parent)
            body = COMMENT.sub("", text)
            refs.files = self.named_files(body, parent)
            folders = DIRECTORY_SCAN.findall(body) + [python or shell for python, shell in WALK.findall(body)]
            for folder in folders:
                refs.scans.update(f"{name}/**" for name in locations(folder, parent) & self.directories if name != ".")
            if path.endswith(".py"):
                for module in imports(text):
                    for name in locations(module, parent):
                        refs.files.update({name + ".py", name + "/__init__.py"} & self.files)
        except (OSError, UnicodeError, SyntaxError):
            refs.understood = False
        return refs

    def reached(self, test, changed):
        visited = set()
        pending = [test]
        reached = set()
        understood = True
        while pending:
            path = pending.pop()
            if path in visited:
                continue
            visited.add(path)
            refs = self.references(path)
            understood &= refs.understood
            pending.extend(refs.files - visited)
            reached.update(refs.mentions & changed)
            reached.update(name for name in changed if any(fnmatchcase(name, pattern) for pattern in refs.scans))
        return reached | (visited & changed), understood


def known_prose(path):
    return not path.startswith(TOOLING) and (path in PROSE or (path.startswith("docs/") and path.endswith(".md")))


def select(root, tests, base):
    changed = changes(root, base)
    if not changed:
        return set()
    if shared := changed & RUNNER_INPUTS:
        print("Running all script tests for runner changes: " + ", ".join(sorted(shared)), flush=True)
        return set(tests)
    files = git_paths(root, "ls-files", "--cached", "-z") | changed
    repository = Repository(root, files)
    selected, covered = set(), set()
    for test in tests:
        reached, understood = repository.reached(test, changed)
        if not understood:
            print(f"Running all script tests because references from {test} could not be read.", flush=True)
            return set(tests)
        if reached:
            selected.add(test)
            covered.update(reached)
    unknown = sorted(name for name in changed - covered if not known_prose(name))
    if unknown:
        print("Running all script tests for unclassified changes: " + ", ".join(unknown), flush=True)
        return set(tests)
    return selected
