"""A job that calls a workflow of this repository grants every permission the called jobs request.

GitHub refuses the whole run otherwise, also when the calling job would be skipped, and only when it is dispatched.
"""

from pathlib import Path
import unittest

from packed_gpu_gate_workflows import Document

WORKFLOWS = Path(__file__).resolve().parents[2] / ".github/workflows"
LEVELS = {"none": 0, "read": 1, "write": 2}
LOCAL = "./.github/workflows/"


def excess(requested, granted):
    """The scopes a called job asks for beyond its caller. A caller without any setting has the default of the repository."""
    if requested is None or granted is None:
        return []
    return [f"{scope}: {level}" for scope, level in requested.items()
            if LEVELS[level] > LEVELS[granted.get(scope, "none")]]


def refused_calls(workflows, name, granted=None, called=False):
    """Every call below a workflow that asks for more than its caller has."""
    workflow = workflows[name]
    inherited = workflow.get("permissions", granted)
    for job, body in workflow["jobs"].items():
        own = body.get("permissions", inherited)
        if called:
            yield from (f"{name}/{job} requests {scope}" for scope in excess(own, granted))
        target = body.get("uses", "")
        if target.startswith(LOCAL):
            yield from (f"{name}/{job} -> {refusal}" for refusal in
                        refused_calls(workflows, target.removeprefix(LOCAL), own, called=True))


class WorkflowPermissionTests(unittest.TestCase):
    def test_artifacts_and_caches_use_paths_without_parent_segments(self):
        actions = WORKFLOWS.parent / "actions"
        paths = [path for folder in (WORKFLOWS, actions) for path in folder.rglob("*.y*ml")]
        uploads_and_caches = {"actions/upload-artifact", "actions/cache", "actions/cache/restore", "actions/cache/save"}
        checked = {action: set() for action in uploads_and_caches}
        for path in paths:
            document = Document(path.name, path.read_text(encoding="utf-8")).read()
            jobs = [*document.get("jobs", {}).values(), document.get("runs", {})]
            for job in jobs:
                for step in job.get("steps", []):
                    action = step.get("uses", "").split("@", 1)[0]
                    if action in checked:
                        for pattern in step["with"]["path"].splitlines():
                            checked[action].add(path)
                            with self.subTest(workflow=path.name, action=action, pattern=pattern):
                                self.assertNotIn("..", pattern.strip().lstrip("!").replace("\\", "/").split("/"))
        for action in uploads_and_caches - {"actions/cache"}:
            self.assertTrue(checked[action], action)

    def test_no_call_asks_for_more_than_its_caller_grants(self):
        workflows = {path.name: Document(path.name, path.read_text(encoding="utf-8")).read()
                     for path in WORKFLOWS.glob("*.yml")}
        calls = [job for workflow in workflows.values() for job in workflow["jobs"].values()
                 if job.get("uses", "").startswith(LOCAL)]

        self.assertTrue(calls)
        self.assertEqual([], sorted({refusal for name in workflows for refusal in refused_calls(workflows, name)}))

    def test_a_request_beyond_the_caller_is_found_through_every_level(self):
        read = {"contents": "read"}
        workflows = {
            "top.yml": {"permissions": read, "jobs": {"a": {"uses": f"{LOCAL}middle.yml"},
                                                      "b": {"uses": f"{LOCAL}middle.yml", "permissions": {**read, "actions": "read"}}}},
            "middle.yml": {"jobs": {"c": {"uses": f"{LOCAL}leaf.yml"}}},
            "leaf.yml": {"permissions": read, "jobs": {"d": {"permissions": {**read, "actions": "read"}}, "e": {}}},
        }

        self.assertEqual(["top.yml/a -> middle.yml/c -> leaf.yml/d requests actions: read"],
                         list(refused_calls(workflows, "top.yml")))


if __name__ == "__main__":
    unittest.main()
