#!/usr/bin/env python3
"""What MSVC refuses in native tests and clang does not say: a local that hides a name reached by a using directive
(C4459), a function's constant in a default initializer of its local struct (C2065), an uncast .size() (C4267) and a
conversion that loses bits (C4244, C4018). BASE is the head the wave stands on, so that only its own files count.
Usage: m2-msvc-tests-scan.py WORKTREE BUILD_DIR BASE. Clang runs once per test file, its syntax pass only."""
import json, re, shlex, subprocess, sys, tempfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

repo, build, base = Path(sys.argv[1]).resolve(), Path(sys.argv[2]), sys.argv[3]
tests = repo / "native/tests"
DIRECTIVE = re.compile(r"^\s*using namespace (khaoz::[\w:]+);", re.M)
CONVERSIONS = ["-Wshorten-64-to-32", "-Wimplicit-int-conversion", "-Wimplicit-float-conversion", "-Wsign-compare"]
changed = {repo / name for name in subprocess.run(
    ["git", "-C", str(repo), "diff", "--name-only", "--diff-filter=AM", base, "--", "native/tests/*.cpp", "native/tests/*.hpp", "native/src/*.cpp", "native/src/*.hpp"],
    capture_output=True, text=True, check=True).stdout.split()}


def command(entry):
    args, out, skip = entry.get("arguments") or shlex.split(entry["command"]), [], False
    for a in args:
        if skip:
            skip = False
        elif a == "-o":
            skip = True
        elif a != "-c" and a != entry["file"]:
            out.append(a)
    return out


def hidden(entry, folder):
    """Clang looks for a hidden name only in the namespace right around the function. So the unnamed namespace and the
    doctest suites become the namespace of each using directive in turn, and a dummy one for the file's own names."""
    path = Path(entry["file"])
    text = path.read_text(encoding="utf-8")
    found, failed = set(), []
    for number, space in enumerate(["khaoz_scan_only", *dict.fromkeys(DIRECTIVE.findall(text))]):
        changed_text = re.sub(r"^(?:namespace|TEST_SUITE\(.*\)) \{", f"namespace {space} {{", text, flags=re.M)
        if number == 0:
            changed_text = re.sub(r"^(?=namespace khaoz_scan_only \{)", "namespace khaoz_scan_only {} using namespace khaoz_scan_only; ", changed_text, count=1, flags=re.M)
        wrapped = folder / f"{number}-{path.name}"
        wrapped.write_text(changed_text, encoding="utf-8")
        run = subprocess.run(command(entry) + ["-iquote", str(path.parent), "-fsyntax-only", "-Wno-error", "-Wshadow", *CONVERSIONS, str(wrapped)],
                             cwd=entry["directory"], capture_output=True, text=True)
        found |= {f"{path.relative_to(repo)}:{m[1]}: {m[2]}" for m in re.finditer(
            re.escape(str(wrapped)) + r":(\d+):\d+: warning: (.*\[-W(?:shadow|shorten|implicit|sign)[\w-]*\])", run.stderr)}
        if run.returncode:
            failed.append(f"{space}: {re.findall(r'error: .*', run.stderr)[:2]}")
    return path, failed, sorted(found)


def product(entry):
    """A product source as it is, for lossy conversions only. The namespaces there are plain, so the other scan sees its shadows."""
    path = Path(entry["file"])
    run = subprocess.run(command(entry) + ["-fsyntax-only", "-Wno-error", *CONVERSIONS, str(path)],
                         cwd=entry["directory"], capture_output=True, text=True)
    found = {f"{Path(m[1]).relative_to(repo)}:{m[2]}: {m[3]}" for m in re.finditer(
        r"^(/[^:]+):(\d+):\d+: warning: (.*\[-W(?:shorten|implicit|sign)[\w-]*\])", run.stderr, re.M) if Path(m[1]) in changed}
    return path, [f"exit {run.returncode}"] if run.returncode else [], sorted(found)


def local_constants(path):
    lines, found = path.read_text(encoding="utf-8").splitlines(), []
    for i, line in enumerate(lines):
        opened = re.match(r"^(\s{4,})struct \w+ \{", line)
        if not opened:
            continue
        depth = len(opened[1])
        names = set()
        for before in reversed(lines[:i]):
            if before.strip() and len(before) - len(before.lstrip()) < depth:
                break
            names |= set(re.findall(r"^\s*(?:static )?(?:constexpr|const) [\w:<>, ]+? (\w+)\s*[={]", before))
        for j in range(i + 1, len(lines)):
            if lines[j].startswith(opened[1] + "}"):
                break
            code, before = lines[j].split("//")[0], None
            while code != before:
                before, code = code, re.sub(r"<[^<>]*>", "", code)
            for name in names:
                if re.search(rf"(?<![\w.]){name}\b", code):
                    found.append(f"{path.relative_to(repo)}:{j + 1}: a local struct reads the function's constant '{name}'")
    return found


entries = {e["file"]: e for e in json.loads((build / "compile_commands.json").read_text())
           if Path(e["file"]) in changed}
hits, broken = [], []
with tempfile.TemporaryDirectory() as folder, ThreadPoolExecutor(3) as pool:
    results = list(pool.map(lambda e: hidden(e, Path(folder)) if Path(e["file"]).parent == tests else product(e), entries.values()))
for path, failed, found in results:
    hits += found
    broken += [f"{path.relative_to(repo)}: not compiled in {line}" for line in failed]
for path in sorted(p for p in changed if p.is_relative_to(tests)):
    hits += local_constants(path)
print("\n".join(hits))
if "-v" in sys.argv:
    print("\n".join(broken))
missing = [p for p in changed if p.suffix == ".cpp" and str(p) not in entries]
print(f"{len(results)} sources, {len(hits)} hits, "
      f"{len(broken)} not compiled, {len(missing)} not in this build")
size = subprocess.run([sys.executable, "-I", str(Path(__file__).with_name("m2-size-narrowing-scan.py")), str(repo), base]).returncode
sys.exit(1 if hits or size else 0)
