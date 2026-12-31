"""Bind a desktop qualification to one successful Product CI attempt."""

from pathlib import Path
import runpy

PLANNER = runpy.run_path(str(Path(__file__).with_name("ci-product-build.py")))


class FeedRefusal(ValueError):
    def __init__(self, reason, **identifiers):
        super().__init__(str(identifiers))
        self.reason = f"KHAOZ_FEED_{reason}"
        self.identifiers = identifiers


def pinned_jobs(resolver, run, attempt):
    run_id = run["databaseId"]
    path = f"actions/runs/{run_id}"
    metadata = resolver["github_object"](path)
    if metadata.get("id") != run_id:
        raise FeedRefusal("MIXED_RUN", expected_run=run_id, actual_run=metadata.get("id"))
    latest = metadata.get("run_attempt")
    if type(latest) is not int or latest < attempt:
        raise FeedRefusal("WRONG_ATTEMPT", run=run_id, expected_attempt=attempt, actual_attempt=latest)
    selected = resolver["github_object"](f"{path}/attempts/{attempt}")
    if selected.get("run_attempt") != attempt:
        raise FeedRefusal("WRONG_ATTEMPT", run=run_id, expected_attempt=attempt,
                          actual_attempt=selected.get("run_attempt"))
    if selected.get("id") != run_id:
        raise FeedRefusal("MIXED_RUN", expected_run=run_id, actual_run=selected.get("id"))
    if selected.get("head_branch") != run["headBranch"]:
        raise FeedRefusal("WRONG_BRANCH", run=run_id, expected_branch=run["headBranch"],
                          actual_branch=selected.get("head_branch"))
    if selected.get("head_sha") != run["headSha"]:
        raise FeedRefusal("STALE_TREE", run=run_id, expected=run["headSha"], actual=selected.get("head_sha"))
    if not resolver["matches_run"](selected, run):
        raise FeedRefusal("PRODUCT_RUN", run=run_id, attempt=attempt, branch=run["headBranch"],
                          status=selected.get("status"), conclusion=selected.get("conclusion"))

    jobs = resolver["jobs_in_attempt"](run_id, attempt, run["headSha"])
    successful = [job for job in jobs if resolver["successful_job"](job)]
    names = {job["name"] for job in successful}
    build_jobs = set(resolver["RID_ARTIFACTS"])
    required = {"Scope", "Linux x64 product", "Test: tooling", "Linux x64 water", "Linux ARM64 water",
                "Test: native-lint", "Test: native-sanitized-linux-x64", "CI passed", "Build: GPU test output",
                "Build: product test output", *(f"Test: product ({part})" for part in PLANNER["full_test_parts"]()),
                "Build: Windows product test output",
                *(f"Test: product Windows ({part})" for part in PLANNER["full_windows_test_parts"]()),
                *(f"Test: native-tidy ({part})" for part in (1, 2, 3)),
                "Test: native-gpu-linux-x64", "Test: native-gpu-sanitized-linux-x64", "Test: native-gpu-osx-arm64",
                *(f"Test: native-gpu-faults-linux-x64 ({part})" for part in (1, 2, 3)),
                "Test: native-smoke-unsupported",
                *(f"Test: native-managed-{rid}" for rid in resolver["LIBRARIES"]),
                *resolver["WORLD_DATA_JOBS"],
                *(f"Test: native-smoke-{rid}" for rid in resolver["LIBRARIES"])}
    if missing := sorted(build_jobs - names):
        raise FeedRefusal("PARTIAL_STAGE", run=run_id, attempt=attempt, missing=missing)
    if missing := sorted((required | {resolver["PACKAGE_JOB"]}) - names):
        raise FeedRefusal("PRODUCT_RUN", run=run_id, attempt=attempt, missing=missing)
    return successful, selected["repository"]["id"]


def authenticate_upload(resolver, run, repository_id, job, name, upload):
    artifact_id, digest = upload
    metadata = resolver["github_object"](f"actions/artifacts/{artifact_id}")
    origin = metadata.get("workflow_run") or {}
    if origin.get("id") != run["databaseId"]:
        raise FeedRefusal("MIXED_RUN", artifact=artifact_id, job=job["id"], expected_run=run["databaseId"],
                          actual_run=origin.get("id"))
    if origin.get("head_branch") != run["headBranch"]:
        raise FeedRefusal("WRONG_BRANCH", artifact=artifact_id, job=job["id"], expected_branch=run["headBranch"],
                          actual_branch=origin.get("head_branch"))
    if origin.get("head_sha") != run["headSha"]:
        raise FeedRefusal("STALE_TREE", artifact=artifact_id, job=job["id"], expected=run["headSha"],
                          actual=origin.get("head_sha"))
    expected = {"id": artifact_id, "name": name, "digest": f"sha256:{digest}", "expired": False}
    if (any(metadata.get(key) != value for key, value in expected.items())
            or any(origin.get(key) != repository_id for key in ("head_repository_id", "repository_id"))):
        raise FeedRefusal("ARTIFACT_IDENTITY", artifact=artifact_id, job=job["id"], name=name,
                          expected=expected, actual={key: metadata.get(key) for key in expected})
