"""Check that the start of a session names a lock that a stopped maintenance run left behind, and no fresh one."""

from datetime import datetime
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest

SCRIPT = Path(__file__).resolve().parents[1] / "session-context.sh"


class SessionContext(unittest.TestCase):
    def test_only_an_old_maintenance_lock_is_named(self):
        with tempfile.TemporaryDirectory() as folder:
            subprocess.run(["git", "init", "-q", "."], cwd=folder, check=True)
            lock = Path(folder, ".git/objects/maintenance.lock")

            def said():
                output = subprocess.run(["bash", SCRIPT], cwd=folder, check=True, capture_output=True, text=True).stdout
                return json.loads(output)["hookSpecificOutput"]["additionalContext"]

            self.assertNotIn("GIT HAS NOT TIDIED UP", said())
            lock.touch()
            self.assertNotIn("GIT HAS NOT TIDIED UP", said(), "a fresh lock can still have its owner")
            old = datetime(2020, 2, 3, 12).timestamp()
            os.utime(lock, (old, old))
            context = said()
            self.assertRegex(context, r"GIT HAS NOT TIDIED UP since 2020-02-03.*maintenance\.lock")
            self.assertIn("git worktrees:", context, "the warning stands beside the usual context")


if __name__ == "__main__":
    unittest.main()
