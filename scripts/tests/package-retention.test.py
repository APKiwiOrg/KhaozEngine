#!/usr/bin/env python3
"""Exercise package retention against a fixed version history."""

import json
import runpy
import unittest
from datetime import datetime, timezone
from unittest import mock
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[1] / "package-retention.py"
retention = runpy.run_path(str(SCRIPT))
prunable_package_names = retention["prunable_package_names"]
catalog_package_names = retention["catalog_package_names"]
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
    def test_only_private_packages_linked_to_the_engine_repository_are_in_scope(self):
        packages = [
            {"name": "Engine", "visibility": "private", "repository": {"full_name": "APKiwiOrg/KhaozEngine"}},
            {"name": "Public", "visibility": "public", "repository": {"full_name": "APKiwiOrg/KhaozEngine"}},
            {"name": "Elsewhere", "visibility": "private", "repository": {"full_name": "APKiwiOrg/Other"}},
            {"name": "Unlinked", "visibility": "private", "repository": None},
        ]
        self.assertEqual(prunable_package_names(packages), ["Engine"])

    def test_package_names_come_from_catalog_rows_outside_comments(self):
        catalog = "\n".join([
            "| Package | What it gives you |",
            "| [KhaozEngine.Gpu](../KhaozEngine.Gpu/README.md) | GPU |",
            "<!--",
            "| [KhaozEngine.Retired](../KhaozEngine.Retired/README.md) | gone |",
            "-->",
            "See [KhaozEngine.Ecs](../KhaozEngine.Ecs/README.md) for entities.",
            "| [KhaozEngine.Audio](../KhaozEngine.Audio/README.md) | Audio |",
        ])
        self.assertEqual(catalog_package_names(catalog), ["KhaozEngine.Audio", "KhaozEngine.Gpu"])

    def test_recent_versions_are_kept_beyond_the_count_including_the_cutoff(self):
        self.assertEqual(select_deletable_ids(VERSIONS, NOW, 1, 14), [20, 15, 12, 10])

    def test_newest_versions_are_kept_beyond_the_age_window(self):
        self.assertEqual(select_deletable_ids(VERSIONS, NOW, 5, 14), [12, 10])


class FakeResponse:
    def __init__(self, status, payload=None):
        self.status = status
        self.headers = {}
        self.body = json.dumps(payload).encode() if payload is not None else b""

    def read(self):
        return self.body

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        return False


class ScriptedConnection:
    def __init__(self, steps):
        self.steps = list(steps)
        self.response = None

    def request(self, method, path, headers=None):
        expected_method, expected_path, outcome = self.steps.pop(0)
        if (method, path) != (expected_method, expected_path):
            raise AssertionError(f"unexpected {method} {path}")
        if isinstance(outcome, Exception):
            raise outcome
        self.response = outcome

    def getresponse(self):
        return self.response

    def close(self):
        pass


BUDGET = FakeResponse(200, {"resources": {"core": {"remaining": 900, "reset": 0}}})
VERSION_PATH = "/orgs/APKiwiOrg/packages/nuget/Engine/versions/7"


def scripted_api(steps):
    api = retention["GitHub"]("token")
    api.connection = ScriptedConnection(steps)
    return api


# Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2043
class DeleteConfirmationTests(unittest.TestCase):
    def setUp(self):
        sleep = mock.patch("time.sleep")
        sleep.start()
        self.addCleanup(sleep.stop)

    def test_a_delete_whose_reply_was_lost_is_retried_and_its_404_counts_as_deleted(self):
        lost_replies = {"dropped connection": ConnectionResetError(), "server error": FakeResponse(502)}
        for label, lost_reply in lost_replies.items():
            with self.subTest(label):
                api = scripted_api([
                    ("GET", "/rate_limit", BUDGET),
                    ("DELETE", VERSION_PATH, lost_reply),
                    ("GET", "/rate_limit", BUDGET),
                    ("DELETE", VERSION_PATH, FakeResponse(404)),
                ])
                data, _ = api.request("DELETE", VERSION_PATH)
                self.assertIsNone(data)

    def test_a_404_after_a_dropped_budget_check_is_a_failure(self):
        api = scripted_api([
            ("GET", "/rate_limit", ConnectionResetError()),
            ("GET", "/rate_limit", BUDGET),
            ("DELETE", VERSION_PATH, FakeResponse(404)),
        ])
        with self.assertRaises(retention["ApiError"]) as raised:
            api.request("DELETE", VERSION_PATH)
        self.assertEqual(raised.exception.status, 404)


if __name__ == "__main__":
    unittest.main()
