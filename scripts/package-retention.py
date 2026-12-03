#!/usr/bin/env python3
"""Prune old KhaozEngine NuGet package versions."""

import argparse
import json
import os
import re
import sys
import time
from dataclasses import dataclass
from datetime import datetime, timedelta, timezone
from http.client import HTTPException, HTTPSConnection
from pathlib import Path
from urllib.parse import quote, urlsplit

API_HOST = "api.github.com"
ORG = "APKiwiOrg"
REPOSITORY = f"{ORG}/KhaozEngine"
PACKAGES = f"/orgs/{ORG}/packages"
CATALOG = Path(__file__).resolve().parents[1] / "docs" / "PACKAGES.md"
CATALOG_ROW = re.compile(r"^\| \[(KhaozEngine\.[A-Za-z0-9.]+)\]\(\.\./")
CORE_RESERVE = 200
SERVER_ERRORS = (500, 502, 503, 504)
BATCH_SIZE = 25
RUN_SECONDS = 330 * 60


def created_at(version):
    return datetime.fromisoformat(version["created_at"].replace("Z", "+00:00"))


def newest_versions(versions):
    return sorted(versions, key=lambda row: (created_at(row), row["id"]), reverse=True)


def select_deletable_ids(versions, now, keep_count, keep_days):
    cutoff = now - timedelta(days=keep_days)
    return [version["id"] for version in newest_versions(versions)[keep_count:]
            if created_at(version) < cutoff]


class ApiError(RuntimeError):
    def __init__(self, method, path, response, body):
        super().__init__(f"{method} {path} returned HTTP {response.status}")
        self.status = response.status
        self.headers = response.headers
        self.secondary_limit = b"secondary rate limit" in body.lower()

    def retry_delay(self, retries):
        if self.status not in (403, 429):
            return None
        delay = int(self.headers.get("Retry-After", "0"))
        if self.headers.get("X-RateLimit-Remaining") == "0":
            reset = int(self.headers["X-RateLimit-Reset"])
            return max(delay, reset - time.time() + 2, 1)
        if delay or self.secondary_limit or self.status == 429:
            return max(delay, 60 * 2**retries)
        return None


class StopRun(Exception):
    def __init__(self, message, rate_limited=False):
        super().__init__(message)
        self.rate_limited = rate_limited


class GitHub:
    def __init__(self, token):
        self.connection = HTTPSConnection(API_HOST, timeout=20)
        self.headers = {
            "Authorization": f"Bearer {token}",
            "Accept": "application/vnd.github+json",
            "X-GitHub-Api-Version": "2026-03-10",
            "User-Agent": "KhaozEngine-package-retention",
        }
        self.deadline = time.monotonic() + RUN_SECONDS
        self.batch_left = 0
        self.core_reset_at = 0
        self.next_delete_at = 0

    def send(self, method, path):
        if time.monotonic() >= self.deadline:
            raise StopRun("Script time budget reached")
        self.connection.request(method, path, headers=self.headers)
        with self.connection.getresponse() as response:
            body = response.read()
            expected_status = 204 if method == "DELETE" else 200
            if response.status != expected_status:
                raise ApiError(method, path, response, body)
            return (json.loads(body) if body else None), response.headers

    def wait_for_reset(self, delay):
        if time.monotonic() + delay + 20 >= self.deadline:
            raise StopRun("GitHub rate-limit reset is beyond the script time budget", rate_limited=True)
        print(f"Waiting {delay:.0f}s before the next GitHub request", flush=True)
        self.connection.close()
        time.sleep(delay)

    def check_budget(self):
        while self.batch_left == 0:
            limits, _ = self.send("GET", "/rate_limit")
            core = limits["resources"]["core"]
            remaining = core["remaining"]
            # GitHub's response headers take precedence over /rate_limit when they disagree.
            # https://docs.github.com/en/rest/using-the-rest-api/rate-limits-for-the-rest-api
            reset = self.core_reset_at
            self.core_reset_at = 0
            if remaining < CORE_RESERVE:
                reset = max(reset, core["reset"])
            if reset:
                self.wait_for_reset(max(1, reset - time.time() + 2))
            else:
                self.batch_left = min(BATCH_SIZE, remaining - CORE_RESERVE + 1)

    def can_retry(self, retries):
        return retries < 4 and time.monotonic() + 5 * 2**retries + 20 < self.deadline

    def pause_after_transient(self, retries):
        self.connection.close()
        self.batch_left = 0
        self.wait_for_reset(5 * 2**retries)

    def request(self, method, path):
        delete_in_doubt = False
        for retries in range(5):
            sending = False
            try:
                self.check_budget()
                if method == "DELETE":
                    # GitHub recommends a second between mutations to avoid secondary rate limits.
                    # https://docs.github.com/en/rest/using-the-rest-api/best-practices-for-using-the-rest-api
                    time.sleep(max(0, self.next_delete_at - time.monotonic()))
                    self.next_delete_at = time.monotonic() + 1
                self.batch_left -= 1
                sending = True
                data, headers = self.send(method, path)
            except (HTTPException, OSError):
                if not self.can_retry(retries):
                    raise
                delete_in_doubt = delete_in_doubt or (sending and method == "DELETE")
                self.pause_after_transient(retries)
            except ApiError as error:
                # A delete that reached GitHub before its reply was lost answers its retry with 404.
                if delete_in_doubt and error.status == 404:
                    return None, error.headers
                if error.status in SERVER_ERRORS:
                    if not self.can_retry(retries):
                        raise
                    delete_in_doubt = delete_in_doubt or method == "DELETE"
                    self.pause_after_transient(retries)
                    continue
                delay = error.retry_delay(retries)
                if delay is None:
                    raise
                if retries == 4:
                    raise StopRun("GitHub continued rate-limiting requests after retries", rate_limited=True) from error
                self.batch_left = 0
                self.wait_for_reset(delay)
            else:
                if int(headers.get("X-RateLimit-Remaining", CORE_RESERVE)) < CORE_RESERVE:
                    self.core_reset_at = int(headers["X-RateLimit-Reset"])
                    self.batch_left = 0
                return data, headers

    def pages(self, path):
        while path:
            items, headers = self.request("GET", path)
            if not isinstance(items, list):
                raise ValueError(f"Expected a list from GET {path}")
            yield from items
            next_link = re.search(r'<([^>]+)>;\s*rel="next"', headers.get("Link", ""))
            if not next_link:
                return
            next_url = urlsplit(next_link[1])
            if (next_url.scheme, next_url.netloc) != ("https", API_HOST):
                raise ValueError("GitHub returned a pagination link outside the API host")
            path = f"{next_url.path}?{next_url.query}"


@dataclass(frozen=True)
class Candidate:
    package: str
    version: str
    version_id: int
    created_at: datetime


@dataclass
class Summary:
    packages_scanned: int = 0
    kept: int = 0
    deletable: int = 0
    deleted: int = 0
    failures: int = 0
    rate_limit_stops: int = 0
    scan_complete: bool = False
    reason: str = "Completed"

    def write(self, mode):
        remaining = str(self.deletable - self.deleted)
        if not self.scan_complete:
            remaining = f"at least {remaining} (scan incomplete)"
        lines = [
            f"Mode: {mode}",
            f"Packages scanned: {self.packages_scanned}",
            f"Kept: {self.kept}",
            f"Deleted: {self.deleted}",
            f"Remaining deletable: {remaining}",
            f"Failures: {self.failures}",
            f"Rate-limit stops: {self.rate_limit_stops}",
            f"Result: {self.reason}",
        ]
        print("\n".join(lines), flush=True)
        if summary_path := os.environ.get("GITHUB_STEP_SUMMARY"):
            with Path(summary_path).open("a", encoding="utf-8") as summary:
                summary.write("## GitHub Packages retention\n\n")
                summary.writelines(f"- {line}\n" for line in lines)


def package_path(package):
    return f"{PACKAGES}/nuget/{quote(package, safe='')}"


def versions_path(package):
    return f"{package_path(package)}/versions"


def catalog_package_names(text):
    names = set()
    in_comment = False
    for line in text.splitlines():
        if "<!--" in line:
            in_comment = True
        if not in_comment and (row := CATALOG_ROW.match(line)):
            names.add(row[1])
        if "-->" in line:
            in_comment = False
    return sorted(names)


def prunable_package_names(packages):
    repository = REPOSITORY.casefold()
    return [row["name"] for row in packages
            if row.get("visibility") == "private"
            and ((row.get("repository") or {}).get("full_name") or "").casefold() == repository]


def published_packages(api, names):
    for name in names:
        try:
            package, _ = api.request("GET", package_path(name))
        except ApiError as error:
            if error.status != 404:
                raise
            print(f"{name} not published", flush=True)
            continue
        yield package


def scan(api, args, stats):
    # GITHUB_TOKEN sees an empty org package list but can read each linked package by name.
    names = catalog_package_names(CATALOG.read_text(encoding="utf-8"))
    if not names:
        raise ValueError(f"{CATALOG.name} lists no packages")
    packages = prunable_package_names(published_packages(api, names))
    if not packages:
        raise ValueError(f"No private NuGet packages linked to {REPOSITORY} were visible to this token")
    missing = set(args.show_versions) - set(packages)
    if missing:
        raise ValueError(f"Requested sample packages were not found: {', '.join(sorted(missing))}")

    now = datetime.now(timezone.utc)
    candidates = []
    for package in sorted(packages):
        versions = list(api.pages(f"{versions_path(package)}?state=active&per_page=100"))
        by_id = {version["id"]: version for version in versions}
        if len(by_id) != len(versions):
            raise ValueError(f"GitHub returned duplicate versions during pagination for {package}")
        deletable = select_deletable_ids(versions, now, args.keep_count, args.keep_days)
        kept = len(versions) - len(deletable)
        stats.packages_scanned += 1
        stats.kept += kept
        stats.deletable += len(deletable)
        print(f"{package} kept={kept} deletable={len(deletable)}", flush=True)
        if package in args.show_versions:
            deletable_set = set(deletable)
            for version in newest_versions(versions):
                label = "DELETABLE" if version["id"] in deletable_set else "KEPT"
                print(f"{label} {package} {version['name']} {version['id']}")
        for version_id in deletable:
            version = by_id[version_id]
            candidates.append(Candidate(package, version["name"], version_id, created_at(version)))

    stats.scan_complete = True
    return candidates


def prune(api, candidates, stats, max_deletes):
    candidates.sort(key=lambda candidate: candidate.created_at, reverse=True)
    for candidate in candidates[:max_deletes]:
        label = f"{candidate.package} {candidate.version} {candidate.version_id}"
        try:
            api.request("DELETE", f"{versions_path(candidate.package)}/{candidate.version_id}")
        except (ApiError, HTTPException, OSError, KeyError, ValueError) as error:
            raise RuntimeError(f"Could not confirm deletion of {label}: {error}") from error
        stats.deleted += 1
        print(f"DELETED {label}", flush=True)
    if stats.deleted < len(candidates):
        stats.reason = "Deletion cap reached"


def nonnegative_int(value):
    number = int(value)
    if number < 0:
        raise argparse.ArgumentTypeError("expected a nonnegative integer")
    return number


def positive_int(value):
    number = int(value)
    if number < 1:
        raise argparse.ArgumentTypeError("expected a positive integer")
    return number


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--dry-run", action="store_true", help="report eligible versions (default)")
    mode.add_argument("--apply", action="store_true", help="delete eligible versions")
    parser.add_argument("--keep-count", type=positive_int, default=10)
    parser.add_argument("--keep-days", type=nonnegative_int, default=14)
    parser.add_argument("--max-deletes", type=nonnegative_int, default=4000)
    parser.add_argument("--show-versions", action="append", default=[], metavar="PACKAGE",
                        help="print the kept and deletable version IDs for a dry-run package")
    args = parser.parse_args()
    if args.apply and args.show_versions:
        parser.error("--show-versions requires dry-run mode")
    token = os.environ.get("GH_TOKEN") or os.environ.get("GITHUB_TOKEN")
    if not token:
        parser.error("set GH_TOKEN or GITHUB_TOKEN")

    api = GitHub(token)
    stats = Summary()
    try:
        candidates = scan(api, args, stats)
        if args.apply:
            prune(api, candidates, stats, args.max_deletes)
    except StopRun as stop:
        stats.rate_limit_stops = int(stop.rate_limited)
        stats.reason = str(stop)
    except (RuntimeError, HTTPException, OSError, KeyError, TypeError, ValueError, OverflowError) as error:
        print(f"Package retention failed: {error}", file=sys.stderr, flush=True)
        stats.failures += 1
        stats.reason = "Failed. See the run log."
    finally:
        api.connection.close()
        stats.write("Real run" if args.apply else "Dry run")
    return int(stats.failures > 0)


if __name__ == "__main__":
    raise SystemExit(main())
