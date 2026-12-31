"""No archive of a workflow takes a process dump. Archives are public, and a dump holds memory and environment."""

from fnmatch import fnmatchcase
from pathlib import Path
import posixpath
import re
import unittest

from packed_gpu_gate_workflows import Document

ROOT = Path(__file__).resolve().parents[2]
TEMP = "<temp>"
RESULTS = "TestResults"
DUMPS = ("host.exe_7_20260101.dmp", "core", "core.11.77.!opt!dotnet")
DUMP_NAME = re.compile(r"\.[mh]?dmp\b", re.IGNORECASE)
VALUE = r"""(?:"[^"]*"|'[^']*'|[^\s,"']+)"""
RESULTS_FOLDER = re.compile(rf"--results-directory[ =]({VALUE})")
PAGE_HEAP_FOLDERS = re.compile(rf"windows-page-heap\.ps1[\s\S]*?-Dumps\s+({VALUE}(?:,\s*{VALUE})*)")
DUMPS_OPTION = re.compile(rf"-Dumps\s+({VALUE}(?:,\s*{VALUE})*)")
LOCAL_ACTION = re.compile(r"\./(\.github/actions/[\w-]+)/?")
SCRIPT = re.compile(r"(?<![\w-])((?:native/)?scripts/[\w-]+\.(?:ps1|sh))\b")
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
    path = re.sub(r"\$\{\{ *github\.workspace *\}\}|\$env:GITHUB_WORKSPACE|\$\{?GITHUB_WORKSPACE\}?", ".", path)
    return posixpath.normpath(path)


def takes(pattern, file):
    """Whether an upload path takes the file, by its own name or with one of its folders. An expression can be any text."""
    pattern = "**" if pattern == "." else re.sub(r"\$\{\{.*?\}\}", "**", pattern)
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
    for script in SCRIPT.findall(run):
        if script in KNOWN or not (ROOT / script).is_file():
            continue
        if "windows-page-heap.ps1" in (text := (ROOT / script).read_text(encoding="utf-8")):
            for folders in DUMPS_OPTION.findall(text):
                yield from re.findall(VALUE, folders)
    if env.get("VULKAN_SUITE_DIAGNOSTIC"):
        yield RESULTS
    if env.get("KE_POOL_WATCH_DUMP"):
        yield env["KE_POOL_WATCH_DIR"]


def turns_dumps_on(workflow):
    """Whether a workflow asks for dumps in a way whose folder this test cannot read."""
    return bool(ELSEWHERE.search(TEST_PLATFORM_DUMP.sub("", str(workflow))))


def jobs(workflow):
    return workflow.get("jobs") or {"action": workflow.get("runs", {})}


def every_step(body):
    """The steps of a job, with those of the repository's own actions in place of the step that uses one."""
    for step in body.get("steps") or []:
        if local := LOCAL_ACTION.fullmatch(step.get("uses") or ""):
            yield from every_step(read(ROOT / local[1] / "action.yml")["runs"])
        else:
            yield step


def public_dumps(name, workflow):
    """Everything that can make a dump public, or that this test cannot judge, as text that names the job."""
    for job, body in jobs(workflow).items():
        steps = list(every_step(body))
        environments = [{**(workflow.get("env") or {}), **(body.get("env") or {}), **(step.get("env") or {})} for step in steps]
        folders = {plain(folder) for step, env in zip(steps, environments) for folder in dump_folders(env, step.get("run") or "")}
        files = [f"{folder}/{inner}{dump}" for folder in sorted(folders) for inner in ("", "attachment/") for dump in DUMPS]
        yield from (f"{name}: {job}: the dumps go to {folder}, which this test cannot read" for folder in sorted(folders) if "$" in folder)
        for step in steps:
            action = step.get("uses") or ""
            if not action.startswith("actions/upload-artifact@"):
                if re.search("upload|release", action):
                    yield f"{name}: {job}: this test cannot read what {action} makes public"
                continue
            paths = [plain(line) for line in str(step["with"]["path"]).splitlines() if line.strip()]
            for path in paths:
                last = path.rpartition("/")[2]
                named = DUMP_NAME.search(last) or last.strip("*") and any(fnmatchcase(dump, last) for dump in DUMPS)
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
        scripts = [path for folder in ("scripts", "native/scripts") for path in (ROOT / folder).rglob("*")
                   if path.suffix in {".py", ".sh", ".ps1"} and path.parent.name != "tests"]
        found = {str(path.relative_to(ROOT)) for path in scripts if ELSEWHERE.search(path.read_text(encoding="utf-8"))}
        found |= {str(path.relative_to(ROOT)) for path in (*WORKFLOWS, *ACTIONS) if turns_dumps_on(read(path))}
        self.assertEqual(set(KNOWN), found)

    def test_a_switch_counts_at_every_level_of_a_workflow(self):
        switch = {"env": {"DOTNET_DbgEnableMiniDump": "1"}}
        for workflow in (switch, {"jobs": {"job": switch}}, {"jobs": {"job": {"steps": [switch]}}}):
            with self.subTest(workflow=workflow):
                self.assertTrue(turns_dumps_on(workflow))
        self.assertFalse(turns_dumps_on({"env": {"DOTNET_NOLOGO": "1"}, "jobs": {"job": {"steps": [{"run": "dotnet test --blame-crash"}]}}}))

    def test_only_the_upload_action_that_this_test_reads_is_allowed(self):
        for action, refused in (("actions/upload-pages-artifact@0", True), ("actions/upload-artifact/merge@0", True),
                                ("someone/create-release@0", True), ("actions/checkout@0", False), ("actions/download-artifact@0", False)):
            with self.subTest(action=action):
                found = public_dumps("w.yml", {"jobs": {"job": {"steps": [{"uses": action, "with": {"path": "coverage"}}]}}})
                self.assertEqual(refused, bool(list(found)))

    def test_each_way_to_a_dump_is_refused_and_a_report_is_not(self):
        crash = {"run": "dotnet test --blame-crash --results-directory TestResults"}
        page_heap = {"run": 'scripts/windows-page-heap.ps1 -Report out/report `\n -Dumps "$env:RUNNER_TEMP/dumps", C:/more'}
        pool = {"KE_POOL_WATCH_DUMP": "1", "KE_POOL_WATCH_DIR": "${{ github.workspace }}/TestResults/pool"}
        for refused, path, step in (
                (True, "anywhere/**/*.dmp", {}), (True, "anywhere/core*", {}), (True, "core.*", {}),
                (True, "${{ runner.temp }}/native-dumps/khaoz_native_tests.exe.*.dmp", page_heap),
                (True, "out/khaoz_native_tests*.dmp", {}), (True, "TestResults/pool-watch-*.dmp", {}), (True, "*.mdmp", {}),
                (True, ".", crash), (True, "./", crash), (True, "${{ github.workspace }}", crash), (False, ".", {}),
                (True, "${{ env.X }}", crash), (True, "${{ matrix.x }}", crash), (True, "${{ steps.x.outputs.dir }}", crash),
                (True, "TestResults/${{ matrix.x }}", crash), (False, "TestResults/${{ matrix.x }}.trx", crash), (False, "${{ env.X }}", {}),
                (True, "coverage", {"run": "dotnet test --blame-crash --results-directory $OUT"}),
                (True, "TestResults", crash), (True, "TestResults/**", crash), (True, "./TestResults/*/", crash),
                (True, "TestResults/**/*.dmp", crash), (False, "TestResults/*.trx", crash), (False, "TestResults", {}),
                (True, "results", {"run": "dotnet test --blame-hang --results-directory results"}),
                (False, "TestResults", {"run": "dotnet test --blame --results-directory TestResults"}),
                (True, "${{ runner.temp }}/dumps", page_heap), (True, "${{ runner.temp }}", page_heap), (True, "C:/more/", page_heap),
                (False, "out/report", page_heap), (True, "TestResults/pool/", {"env": pool}),
                (False, "TestResults/pool/", {"env": {**pool, "KE_POOL_WATCH_DUMP": ""}}),
                (True, "TestResults", {"env": {"VULKAN_SUITE_DIAGNOSTIC": "page-heap"}}),
                (True, "${{ runner.temp }}/native-dumps", {"uses": "./.github/actions/native-windows-test"}),
                (False, "${{ runner.temp }}/native-stage", {"uses": "./.github/actions/native-windows-test"}),
                (False, "coverage", {}), (False, "score.trx", {})):
            with self.subTest(path=path, step=step):
                upload = {"uses": "actions/upload-artifact@0", "with": {"path": f"kept.txt\n{path}"}}
                self.assertEqual(refused, bool(list(public_dumps("w.yml", {"jobs": {"job": {"steps": [step, upload]}}}))))


if __name__ == "__main__":
    unittest.main()
