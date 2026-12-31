"""Find test fixtures in the build that produced a verified native stage."""

from pathlib import Path
import runpy

RESOLVER = runpy.run_path(str(Path(__file__).with_name("resolve-native-stage.py")))


def origin(receipt, stage, rid):
    entry = RESOLVER["read_inventory"](stage)[rid]
    if entry["library"]["sha256"] != receipt["sha256"]:
        raise ValueError("the stage of this job differs from its receipt")
    built = entry.get("taken_over") or receipt["producer"]
    return built["run"], built["attempt"]


def build_uploads(run, attempt, rid):
    info = RESOLVER["github_object"](f"actions/runs/{run}/attempts/{attempt}")
    if info.get("path") != f".github/workflows/{RESOLVER['WORKFLOW']}" or not RESOLVER["same_repository"](info):
        raise ValueError(f"run {run} is no Product CI run of this repository")
    jobs = RESOLVER["jobs_in_attempt"](run, attempt, info["head_sha"])
    job = RESOLVER["producer"](filter(RESOLVER["successful_job"], jobs), f"Build: native-{rid}")
    rows = RESOLVER["rows_for_job"](job)
    return job, rows


def fetch_upload(job, rows, name, destination, files):
    artifact = RESOLVER["logged_upload"](job, rows, name)
    RESOLVER["download_verified"](artifact, destination)
    members = list(destination.iterdir())
    if {path.name for path in members} != files or not all(path.is_file() for path in members):
        raise ValueError(f"artifact {artifact[0]} does not contain the expected files: {', '.join(sorted(files))}")
    return artifact
