import importlib.util
import json
from pathlib import Path
import subprocess
import unittest
from unittest.mock import patch


spec = importlib.util.spec_from_file_location("collector", Path(__file__).with_name("collect-ci.py"))
if spec.origin and Path(spec.origin).is_file():
    collector = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(collector)
else:
    collector = None

HEAD = "1" * 40
RUN = {"id": 12, "head_sha": HEAD, "run_attempt": 1}

PACKAGES = """
[
  {"rid": "linux-x64", "source": "1111111111111111111111111111111111111111"},
  {"rid": "linux-arm64", "source": "1111111111111111111111111111111111111111"},
  {"rid": "osx-arm64", "source": "1111111111111111111111111111111111111111"},
  {"rid": "win-x64", "source": "1111111111111111111111111111111111111111"}
]
"""

TIMELINE = """
[
  {"id": 1, "spike": true,  "pool": "macos", "created": 0, "start": 0, "end": 45},
  {"id": 2, "spike": true,  "pool": "macos", "created": 0, "start": 20, "end": 50},
  {"id": 3, "spike": true,  "pool": "linux", "created": 0, "start": 0, "end": 130},
  {"id": 4, "spike": false, "pool": "linux", "created": 0, "start": 5, "end": 70},
  {"id": 5, "spike": false, "pool": "macos", "created": 10, "start": 60, "end": 110}
]
"""


class CollectorTests(unittest.TestCase):
    def test_collector_rejects_foreign_head_or_missing_rid(self):
        self.assertIsNotNone(collector, "Evidence collection has not been implemented")
        packages = json.loads(PACKAGES)
        self.assertEqual(collector.packaged_sources(RUN, HEAD, packages), tuple(row["rid"] for row in packages))

        for reason in ("foreign_head", "missing_rid"):
            with self.subTest(reason=reason):
                invalid = json.loads(PACKAGES)
                if reason == "foreign_head":
                    invalid[0]["source"] = "2" * 40
                else:
                    invalid.pop()
                with self.assertRaises(collector.EvidenceError) as refusal:
                    collector.packaged_sources(RUN, HEAD, invalid)
                self.assertEqual(refusal.exception.reason, reason)

    def test_within_run_attribution_includes_shared_runner_contention(self):
        self.assertIsNotNone(collector, "Within-run attribution has not been implemented")
        result = collector.within_run_attribution(json.loads(TIMELINE))
        self.assertEqual(result["raw_wall_seconds"], 130)
        self.assertEqual(result["direct_extension_seconds"], 25)
        self.assertEqual(result["terminal_queue_overlap_seconds"], 40)
        self.assertEqual(result["s0_terminal_queue_estimate_seconds"], 65)


    def test_early_spike_contention_cannot_be_hidden_by_an_early_baseline_start(self):
        result = collector.within_run_attribution([
            {"id": 1, "spike": True, "pool": "linux", "created": 0, "start": 0, "end": 360},
            {"id": 2, "spike": False, "pool": "linux", "created": 0, "start": 360, "end": 420},
            {"id": 3, "spike": False, "pool": "macos", "created": 420, "start": 420, "end": 520},
            {"id": 4, "spike": False, "pool": "windows", "created": 0, "start": 0, "end": 40},
        ])
        self.assertGreaterEqual(result["attributed_upper_bound_seconds"], 360)
        self.assertEqual(result["s0_terminal_queue_estimate_seconds"], 0)

    def test_api_read_retries_server_errors_but_not_client_errors(self):
        server_error = subprocess.CompletedProcess([], 1, b"", b"gh: Server Error (HTTP 502)\n")
        missing = subprocess.CompletedProcess([], 1, b"", b"gh: Not Found (HTTP 404)\n")
        listing = subprocess.CompletedProcess([], 0, b'{"total_count": 8}', b"")
        with patch.object(collector.time, "sleep"):
            with patch.object(collector.subprocess, "run", side_effect=[server_error, listing]):
                self.assertEqual(json.loads(collector.gh("repos/o/r/actions/runs/1/jobs")), {"total_count": 8})
            with patch.object(collector.subprocess, "run", side_effect=[missing, listing]):
                with self.assertRaises(subprocess.CalledProcessError):
                    collector.gh("repos/o/r/actions/runs/1/jobs")
            with patch.object(collector.subprocess, "run", side_effect=[server_error] * 4 + [listing]):
                with self.assertRaises(subprocess.CalledProcessError):
                    collector.gh("repos/o/r/actions/runs/1/jobs")


if __name__ == "__main__":
    unittest.main()
