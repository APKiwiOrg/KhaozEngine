#!/usr/bin/env python3
"""Exercise package retention against a fixed version history."""

import json
import runpy
import unittest
from datetime import datetime, timezone
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[1] / "package-retention.py"
retention = runpy.run_path(str(SCRIPT))
linked_package_names = retention["linked_package_names"]
select_deletable_ids = retention["select_deletable_ids"]

VERSIONS = json.loads("""
[
    {"id": 10, "name": "9.0.0", "created_at": "2025-04-01T00:00:00Z"},
    {"id": 25, "name": "2.0.0", "created_at": "2025-05-01T12:00:00Z"},
    {"id": 50, "name": "1.0.0", "created_at": "2025-05-14T00:00:00Z"},
    {"id": 12, "name": "3.0.0", "created_at": "2025-04-04T00:00:00Z"},
    {"id": 20, "name": "19.0.0", "created_at": "2025-05-01T11:59:59Z"},
    {"id": 40, "name": "11.0.0", "created_at": "2025-05-08T00:00:00Z"},
    {"id": 15, "name": "4.0.0", "created_at": "2025-04-25T00:00:00Z"}
]
""")
NOW = datetime(2025, 5, 15, 12, tzinfo=timezone.utc)


class RetentionTests(unittest.TestCase):
    def test_only_packages_linked_to_the_engine_repository_are_in_scope(self):
        packages = [
            {"name": "Engine", "repository": {"full_name": "APKiwiOrg/KhaozEngine"}},
            {"name": "Elsewhere", "repository": {"full_name": "APKiwiOrg/Other"}},
            {"name": "Unlinked", "repository": None},
        ]
        self.assertEqual(linked_package_names(packages), ["Engine"])

    def test_recent_versions_are_kept_beyond_the_count_including_the_cutoff(self):
        self.assertEqual(select_deletable_ids(VERSIONS, NOW, 1, 14), [20, 15, 12, 10])

    def test_newest_versions_are_kept_beyond_the_age_window(self):
        self.assertEqual(select_deletable_ids(VERSIONS, NOW, 5, 14), [12, 10])


if __name__ == "__main__":
    unittest.main()
