"""Contracts for the ordered physics recipe's cross-RID gate."""

import base64
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


SCRIPT = Path(__file__).with_name("check-physics-traces.py")
RIDS = ("linux-arm64", "linux-x64", "osx-arm64", "win-x64")


class PhysicsTraceHashesTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.directory = Path(scratch.name)
        self.receipt = b"restore=32\n" + b"".join(
            f"{tick} {'ab' * 32}\n".encode("ascii") for tick in range(1, 97)
        )
        for rid in RIDS:
            self.write(rid, self.receipt)

    def write(self, rid, receipt):
        (self.directory / f"{rid}.hashes").write_bytes(receipt)

    def compare(self):
        return subprocess.run(
            [sys.executable, "-B", SCRIPT, "compare", self.directory],
            capture_output=True, text=True, check=False,
        )

    def test_matching_receipts_pass_after_extracting_the_ordered_trace(self):
        trace = self.directory / "trace.json"
        digest = base64.b64encode(bytes.fromhex("ab" * 32)).decode("ascii")
        trace.write_text(json.dumps({
            "RestoredTick": 32,
            "Ticks": [{"Tick": tick, "Hash": digest} for tick in range(1, 97)],
        }), encoding="utf-8")
        result = subprocess.run(
            [sys.executable, "-B", SCRIPT, "write", trace, self.directory / "osx-arm64.hashes"],
            capture_output=True, text=True, check=False,
        )
        self.assertEqual(result.returncode, 0, result.stderr)
        result = self.compare()
        self.assertEqual(result.returncode, 0, result.stderr)

    def test_mismatched_hashes_fail(self):
        self.write("win-x64", self.receipt.replace(b"32 ab", b"32 cb", 1))
        self.assertEqual(self.compare().returncode, 1)

    def test_identical_receipts_without_a_restore_marker_fail(self):
        for rid in RIDS:
            self.write(rid, self.receipt.split(b"\n", 1)[1])
        self.assertEqual(self.compare().returncode, 1)

    def test_missing_rid_fails(self):
        (self.directory / "linux-arm64.hashes").unlink()
        self.assertEqual(self.compare().returncode, 1)


if __name__ == "__main__":
    unittest.main()
