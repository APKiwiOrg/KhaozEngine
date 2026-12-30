"""Read GitHub Actions evidence by immutable run, job and archive identities."""

from dataclasses import dataclass
from pathlib import Path
import re
import runpy

from packed_gpu_assets import require

RESOLVER = runpy.run_path(str(Path(__file__).with_name("resolve-native-stage.py")))
REPO = RESOLVER["REPO"]


def workflow(route):
    name = "product-ci" if route == "product" else "cross-platform-gpu"
    return f".github/workflows/{name}.yml"


def api(endpoint):
    return RESOLVER["github_object"](f"actions/{endpoint}")


def pages(endpoint, key):
    result, total = [], 0
    for page in range(1, 101):
        data = api(f"{endpoint}/{key}?per_page=100&page={page}")
        result.extend(data[key])
        total = max(total, data["total_count"])
        if len(result) == total:
            require(len({row["id"] for row in result}) == total, "INCOMPLETE_INVENTORY")
            return result
        require(len(data[key]) == 100, "INCOMPLETE_INVENTORY")
    raise ValueError("INCOMPLETE_INVENTORY")


@dataclass
class Run:
    info: dict
    jobs: list
    artifacts: list

    @classmethod
    def fetch(cls, number, source, branch):
        endpoint = f"runs/{number}"
        info = api(endpoint)
        require(info["id"] == number, "RUN_ID")
        if info["head_sha"] != source["commit"] or info["head_branch"] != branch:
            return cls(info, [], [])
        return cls(info, pages(endpoint, "jobs"), pages(endpoint, "artifacts"))

    def evidence(self, row, source, branch):
        run = self.info
        require(run["head_sha"] == source["commit"], "WRONG_TREE")
        require(run["head_branch"] == branch, "WRONG_BRANCH")
        require(run["path"] == workflow(row.route) and run["repository"]["full_name"] == REPO
                and run["event"] == "workflow_dispatch", "WRONG_WORKFLOW")
        require(not any("Diagnose:" in job["name"] and job["conclusion"] != "skipped"
                        for job in self.jobs), "DIAGNOSTIC")
        matches = [job for job in self.jobs if job["name"] == row.job]
        require(len(matches) == 1, "MISSING_JOB" if not matches else "AMBIGUOUS_JOB")
        job, = matches
        require(job["conclusion"] != "cancelled" and run["conclusion"] != "cancelled", "CANCELLED")
        require(job["status"] == "completed" and job["conclusion"] == "success", "JOB_NOT_SUCCESSFUL")
        require(run["status"] == "completed" and run["conclusion"] == "success", "RUN_NOT_SUCCESSFUL")
        require(job["run_id"] == run["id"] and job["head_sha"] == run["head_sha"]
                and 1 <= job["run_attempt"] <= run["run_attempt"], "JOB_IDENTITY")
        require(job["runner_group_name"] == "GitHub Actions" and len(job["labels"]) == 1
                and (not row.runner or job["labels"] == [row.runner]), "RUNNER")
        for step in row.steps:
            outcomes = [item["conclusion"] for item in job["steps"]
                        if item["name"] == step and item["status"] == "completed"]
            require(outcomes == ["success"], "MISSING_STEP", step=step)
        artifacts = {}
        for name in row.artifacts:
            # A failed-jobs rerun can leave an older archive with the same name.
            found = [item for item in self.artifacts if item["name"] == name
                     and job["started_at"] <= item["created_at"] <= job["completed_at"]]
            require(len(found) == 1, f"ARTIFACT_IDENTITY {name}")
            item, = found
            origin = item["workflow_run"]
            require(not item["expired"] and all(origin[key] == run[key] for key in ("id", "head_sha", "head_branch")),
                    f"ARTIFACT_ORIGIN {name}")
            require(type(item["id"]) is int and item["id"] > 0
                    and re.fullmatch(r"sha256:[a-f0-9]{64}", item["digest"] or ""), "ARTIFACT_DIGEST")
            artifacts[name] = {"id": item["id"], "sha256": item["digest"][7:]}
        return dict(run=run["id"], attempt=job["run_attempt"], job=job["id"], runner=job["labels"][0],
                    artifacts=artifacts)


class Archives:
    def __init__(self, directory, rows, evidence):
        self.directory = directory
        self.items = {(row.route, name): record for row in rows
                      for name, record in evidence[row.key]["artifacts"].items()}
        self.cache = {}

    def get(self, route, name):
        item = self.items[route, name]
        identity = item["id"]
        if identity not in self.cache:
            destination = self.directory / str(identity)
            RESOLVER["download_verified"]((identity, item["sha256"]), destination)
            self.cache[identity] = destination
        return self.cache[identity]
