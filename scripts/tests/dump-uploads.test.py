"""No archive of a workflow takes a process dump. Archives are public, and a dump holds memory and environment."""

from fnmatch import fnmatchcase
from pathlib import Path
import re
import unittest

from packed_gpu_gate_workflows import Document

ROOT = Path(__file__).resolve().parents[2]
TEMP = "<temp>"
RESULTS = "TestResults"
DUMPS = ("host.exe_7_20260101.dmp", "core", "core.11.77.!opt!dotnet")
VALUE = r"""(?:"[^"]*"|'[^']*'|[^\s,"']+)"""
RESULTS_FOLDER = re.compile(rf"--results-directory[ =]({VALUE})")
PAGE_HEAP_FOLDERS = re.compile(rf"windows-page-heap\.ps1[\s\S]*?-Dumps\s+({VALUE}(?:,\s*{VALUE})*)")
TEST_PLATFORM_DUMP = re.compile(r"--blame-(?:crash|hang)\b(?!-dump-type none)")
# The folder of these cannot be read from a workflow, so a file that uses one is listed with the reason why it may.
ELSEWHERE = re.compile(r"--blame-(?:crash|hang)\b|DbgEnableMiniDump|LocalDumps|core_pattern|MiniDumpWriteDump|"
                       r"\b(?:procdump|createdump|gcore|dotnet-g?c?dump)\b")
KNOWN = {
    "scripts/windows-page-heap.ps1": "writes to the folder in -Dumps, which this test reads",
    "scripts/run-vulkan-headless-qualification.sh": "writes to the results folder, only with VULKAN_SUITE_DIAGNOSTIC",
    "scripts/vulkan_crash_stack.py": "writes to a scratch folder that it deletes",
}


def plain(path):
    """One spelling for each folder that a workflow can name in several ways."""
    path = path.strip().strip("\"'").replace("\\", "/")
    path = re.sub(r"\$\{\{ *runner\.temp *\}\}|\$env:RUNNER_TEMP|\$\{?RUNNER_TEMP\}?", TEMP, path)
    return re.sub(r"^\./|(?:\$\{\{ *github\.workspace *\}\}|\$env:GITHUB_WORKSPACE|\$\{?GITHUB_WORKSPACE\}?)/", "", path).rstrip("/")


def takes(pattern, file):
    """Whether an upload path takes the file, by its own name or with one of its folders."""
    glob = "".join({"**/": "(?:[^/]+/)*", "**": ".*", "*": "[^/]*", "?": "[^/]"}.get(part, re.escape(part))
                   for part in re.split(r"(\*\*/|\*\*|\*|\?)", pattern))
    parts = file.split("/")
    return any(re.fullmatch(glob, "/".join(parts[:end])) for end in range(1, len(parts) + 1))


def dump_folders(env, run):
    """The folders in which the dumps of one step land."""
    if TEST_PLATFORM_DUMP.search(run):
        yield from RESULTS_FOLDER.findall(run) or [RESULTS]
    for folders in PAGE_HEAP_FOLDERS.findall(run):
        yield from re.findall(VALUE, folders)
    if env.get("VULKAN_SUITE_DIAGNOSTIC"):
        yield RESULTS
    if env.get("KE_POOL_WATCH_DUMP"):
        yield env["KE_POOL_WATCH_DIR"]


def jobs(workflow):
    return workflow.get("jobs") or {"action": workflow.get("runs", {})}


def public_dumps(name, workflow):
    """Every upload path that can take a dump, as text that names the job and the path."""
    for job, body in jobs(workflow).items():
        steps = body.get("steps") or []
        environments = [{**(workflow.get("env") or {}), **(body.get("env") or {}), **(step.get("env") or {})} for step in steps]
        folders = {plain(folder) for step, env in zip(steps, environments) for folder in dump_folders(env, step.get("run") or "")}
        files = [f"{folder}/{inner}{dump}" for folder in sorted(folders) for inner in ("", "attachment/") for dump in DUMPS]
        for step in steps:
            if not (step.get("uses") or "").startswith("actions/upload-artifact@"):
                continue
            paths = [plain(line) for line in str(step["with"]["path"]).splitlines() if line.strip()]
            for path in paths:
                last = path.rpartition("/")[2]
                named = last.strip("*") and any(fnmatchcase(dump, last) for dump in DUMPS)
                if named or any(takes(path, file) for file in files):
                    yield f"{name}: {job}: {path}"


def read(path):
    return Document(path.name, path.read_text(encoding="utf-8")).read()


WORKFLOWS = sorted((ROOT / ".github/workflows").glob("*.yml"))
ACTIONS = sorted((ROOT / ".github/actions").glob("*/action.yml"))


class DumpUploadTests(unittest.TestCase):
    def test_no_upload_path_can_take_a_dump(self):
        self.assertTrue(WORKFLOWS and ACTIONS)
        found = [text for path in (*WORKFLOWS, *ACTIONS)
                 for text in public_dumps(path.name if path in WORKFLOWS else path.parent.name, read(path))]
        self.assertEqual([], found)

    def test_every_file_that_turns_dumps_on_is_known(self):
        def text(path):
            return "\n".join(str(step) for body in jobs(read(path)).values() for step in body.get("steps") or [])

        scripts = [path for path in (ROOT / "scripts").rglob("*") if path.suffix in {".py", ".sh", ".ps1"} and path.parent.name != "tests"]
        found = {str(path.relative_to(ROOT)) for path in scripts if ELSEWHERE.search(path.read_text(encoding="utf-8"))}
        found |= {str(path.relative_to(ROOT)) for path in (*WORKFLOWS, *ACTIONS)
                  if ELSEWHERE.search(TEST_PLATFORM_DUMP.sub("", text(path)))}
        self.assertEqual(set(KNOWN), found)

    def test_each_way_to_a_dump_is_refused_and_a_report_is_not(self):
        crash = {"run": "dotnet test --blame-crash --results-directory TestResults"}
        page_heap = {"run": 'scripts/windows-page-heap.ps1 -Report out/report `\n -Dumps "$env:RUNNER_TEMP/dumps", C:/more'}
        pool = {"KE_POOL_WATCH_DUMP": "1", "KE_POOL_WATCH_DIR": "${{ github.workspace }}/TestResults/pool"}
        for refused, path, step in (
                (True, "anywhere/**/*.dmp", {}), (True, "anywhere/core*", {}), (True, "core.*", {}),
                (True, "TestResults", crash), (True, "TestResults/**", crash), (True, "./TestResults/*/", crash),
                (True, "TestResults/**/*.dmp", crash), (False, "TestResults/*.trx", crash), (False, "TestResults", {}),
                (True, "results", {"run": "dotnet test --blame-hang --results-directory results"}),
                (False, "TestResults", {"run": "dotnet test --blame --results-directory TestResults"}),
                (True, "${{ runner.temp }}/dumps", page_heap), (True, "${{ runner.temp }}", page_heap), (True, "C:/more/", page_heap),
                (False, "out/report", page_heap), (True, "TestResults/pool/", {"env": pool}),
                (False, "TestResults/pool/", {"env": {**pool, "KE_POOL_WATCH_DUMP": ""}}),
                (True, "TestResults", {"env": {"VULKAN_SUITE_DIAGNOSTIC": "page-heap"}}),
                (False, "coverage", {}), (False, "score.trx", {})):
            with self.subTest(path=path, step=step):
                upload = {"uses": "actions/upload-artifact@0", "with": {"path": f"kept.txt\n{path}"}}
                self.assertEqual(refused, bool(list(public_dumps("w.yml", {"jobs": {"job": {"steps": [step, upload]}}}))))


if __name__ == "__main__":
    unittest.main()
