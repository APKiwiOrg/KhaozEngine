"""GitHub as a job sees it that fetches test fixtures from the build of its native stage."""

import hashlib
import io
import json
from unittest.mock import patch
from zipfile import ZipFile

UPLOAD = "Run actions/upload-artifact@" + "c" * 40
DIGEST = "d" * 64


class FixtureUploadHost:
    def __init__(self, root, resolver, rid):
        self.root, self.resolver, self.rid, self.answers = root, resolver, rid, {}
        self.library, self.receipt = root / "stage/lib" / rid, root / "receipt.json"

    def stage(self, run, taken_over=None, receipt=DIGEST):
        """A stage that the run uploaded, with the receipt that the consuming job holds about it."""
        entry = {"library": {"sha256": DIGEST}, **({"taken_over": taken_over} if taken_over else {})}
        self.library.mkdir(parents=True, exist_ok=True)
        (self.root / "stage/inventory.json").write_text(json.dumps({self.rid: entry}))
        self.receipt.write_text(json.dumps({"sha256": receipt, "producer": {"run": run, "attempt": 1}}))

    def publish(self, run, name, files, *, repository=9, path=".github/workflows/product-ci.yml", conclusion="success"):
        archive = io.BytesIO()
        with ZipFile(archive, "w") as stream:
            for file in sorted(files):
                stream.writestr(file, f"{file} of {run}")
        job, artifact = run + 100, run + 200
        head = f"{run:040x}"
        self.answers |= {
            f"actions/runs/{run}/attempts/1": {"path": path, "head_sha": head, "head_repository": {"id": repository},
                                               "repository": {"id": 9, "full_name": self.resolver["REPO"]}},
            f"actions/runs/{run}/attempts/1/jobs?per_page=100": {"total_count": 1, "jobs": [
                {"id": job, "name": f"Build: native-{self.rid}", "run_id": run, "run_attempt": 1, "head_sha": head, "status": "completed",
                 "conclusion": conclusion, "steps": [{"number": 1, "name": UPLOAD, "status": "completed", "conclusion": "success"}]}]},
            f"actions/jobs/{job}/logs": "".join(f"2026-01-01T00:00:00Z {row}\n" for row in (
                f"##[group]{UPLOAD}", f"  name: {name}", "##[endgroup]",
                f"SHA256 digest of uploaded artifact is {hashlib.sha256(archive.getvalue()).hexdigest()}",
                f"Artifact {name} has been successfully uploaded! Final size is 9 bytes. Artifact ID is {artifact}")),
            f"actions/artifacts/{artifact}/zip": archive.getvalue(),
        }
        return f"actions/artifacts/{artifact}/zip"

    def answer(self, path, *_, destination=None):
        value = self.answers[path]
        if isinstance(value, Exception):
            raise value
        if destination is None:
            return value if isinstance(value, str) else json.dumps(value)
        destination.write(value)

    def online(self):
        return patch.dict(self.resolver["github_object"].__globals__, github_api=self.answer)
