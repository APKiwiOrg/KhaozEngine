#!/usr/bin/env python3
"""Maintain main's object, shader and download caches, taking library findings as untrusted data."""

import argparse
from datetime import datetime
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile

from native_object_policy import (CACHE_JOBS, COMPARE_JOB, COMPARED_RIDS, DOWNLOAD_CACHE_PREFIXES, EQUAL_STEP, FINDING,
                                  KEPT_CACHE_ENTRIES, LIBRARY_RUNS, LINUX_RIDS, MAC_RID, SANITIZER_CACHE_PREFIX,
                                  SHADER_CACHE_PREFIXES, SWITCH_LABEL, cache_prefix, library_runs, names)

STATUSES = ("equal", "different", "no-partner", "unreadable")
SHA = re.compile(r"[0-9a-f]{40}")
MAIN_REF = "refs/heads/main"
CACHE_LIST = f"actions/caches?ref={MAIN_REF}&sort=created_at&direction=desc&per_page=100"


def gh(*args):
    return subprocess.run(["gh", *args], check=True, stdout=subprocess.PIPE, text=True).stdout


def repository():
    return os.environ["GITHUB_REPOSITORY"]


def api(path, *options):
    text = gh("api", *options, f"repos/{repository()}/{path}")
    return json.loads(text) if text.strip() else None


def run_url(run):
    return f"https://github.com/{repository()}/actions/runs/{run}"


def checked_finding(path, rid, head):
    if path.stat().st_size > 64 * 1024:
        raise ValueError(f"The {rid} finding is too large")
    record = json.loads(path.read_text(encoding="utf-8"))
    if set(record) != {"rid", "status", "commit", "differences", "partner"}:
        raise ValueError(f"The {rid} finding has unexpected fields")
    if record["rid"] != rid or record["commit"] != head or record["status"] not in STATUSES:
        raise ValueError(f"The {rid} finding does not describe the {rid} library of {head}")
    asset = (re.compile(rf"objects/{rid}/[A-Za-z0-9._+/-]+\.o") if rid == MAC_RID
             else re.compile(rf"(lib|symbols)/{rid}/[A-Za-z0-9._/-]+"))
    differences = record["differences"]
    if (not isinstance(differences, list) or len(differences) > 32 or bool(differences) != (record["status"] == "different")
            or not all(isinstance(name, str) and asset.fullmatch(name) and ".." not in name for name in differences)):
        raise ValueError(f"The {rid} finding does not list the files of {rid}")
    partner = record["partner"]
    if partner is not None or record["status"] in ("equal", "different"):
        if (set(partner or ()) != {"run", "attempt", "commit", "reused_objects"}
                or any(type(partner[key]) is not int or partner[key] < 0 for key in ("run", "attempt", "reused_objects"))
                or not SHA.fullmatch(str(partner["commit"]))):
            raise ValueError(f"The {rid} finding names no valid partner")
    return record


def read_findings(folder, head, problems):
    findings = {}
    for rid in COMPARED_RIDS:
        for path in folder.rglob(f"{FINDING}-{rid}.json"):
            try:
                findings[rid] = checked_finding(path, rid, head)
            except (OSError, ValueError, TypeError) as error:
                problems.append(str(error))
    return findings


def cached_entries():
    pages = api(CACHE_LIST, "--paginate", "--slurp")
    entries = [entry for page in pages for entry in page["actions_caches"]]
    ids = {entry["id"] for entry in entries}
    if ({page["total_count"] for page in pages} != {len(entries)} or len(ids) != len(entries)
            or any(type(identifier) is not int or identifier < 1 for identifier in ids)):
        return None
    return [entry for entry in entries if entry["ref"] == MAIN_REF]


def replaced_downloads(copies):
    """The copies of one kind that are older than a copy which a job has restored."""
    stored = {copy["id"]: datetime.fromisoformat(copy["created_at"]) for copy in copies}
    newest = {}
    for copy in copies:
        # GitHub gives a copy the same two times until a job restores it, and a version of its own for other paths.
        time, version = stored[copy["id"]], copy["version"]
        if datetime.fromisoformat(copy["last_accessed_at"]) > time:
            newest[version] = max(time, newest.get(version, time))
    return [copy["id"] for copy in copies if stored[copy["id"]] < newest.get(copy["version"], stored[copy["id"]])]


def cache_deletions(entries, differing, ended, problems):
    suffix = r"[0-9a-f]{64}-[0-9]+"
    families = {cache_prefix(job, rid): (suffix, rid) for job in CACHE_JOBS for rid in LINUX_RIDS}
    families[cache_prefix("build", MAC_RID)] = (suffix, MAC_RID)
    families.update(dict.fromkeys(SHADER_CACHE_PREFIXES, (suffix, None)))
    families[SANITIZER_CACHE_PREFIX] = (r"[0-9]+", None)
    families.update(dict.fromkeys(DOWNLOAD_CACHE_PREFIXES, (r"[0-9a-f]{64}", None)))
    deletes = []
    for prefix, (suffix, rid) in families.items():
        key = re.compile(re.escape(prefix) + suffix)
        try:
            found = [entry for entry in entries if key.fullmatch(entry["key"])]
            if prefix in DOWNLOAD_CACHE_PREFIXES:
                deletes.extend(replaced_downloads(found))
                continue
            matching = [(datetime.fromisoformat(entry["created_at"]), entry["id"]) for entry in found]
            if rid in differing:
                cutoff = datetime.fromisoformat(ended)
                deletes.extend(identifier for created, identifier in matching if created <= cutoff)
            else:
                deletes.extend(identifier for _, identifier in sorted(matching, reverse=True)[KEPT_CACHE_ENTRIES:])
        except (ValueError, TypeError, KeyError) as error:
            problems.append(f"Could not plan cache deletions for {prefix}: {error}")
    return deletes


def delete_cache(identifier):
    command = ["gh", "api", "--include", "-X", "DELETE", f"repos/{repository()}/actions/caches/{identifier}"]
    result = subprocess.run(command, capture_output=True, text=True)
    if result.returncode:
        status = re.match(r"HTTP/\S+ ([0-9]{3})(?:\s|$)", result.stdout)
        if status is None:
            raise ValueError(f"gh exited with code {result.returncode}")
        if status[1] != "404":
            raise ValueError(f"GitHub returned HTTP {status[1]}")


def trim_caches(differing, ended, problems):
    try:
        entries = cached_entries()
        if entries is None:
            message = "The cache listing is incomplete or inconsistent. Skipping deletion."
            if differing:
                problems.append(message)
            else:
                print(f"native-object-report: {message}", file=sys.stderr)
            return
        deletes = cache_deletions(entries, differing, ended, problems)
    except (subprocess.CalledProcessError, OSError, ValueError, TypeError, KeyError) as error:
        problems.append(f"Could not trim the caches: {error}")
        return
    for identifier in deletes:
        try:
            delete_cache(identifier)
        except (OSError, ValueError) as error:
            problems.append(f"Could not delete cache {identifier}: {error}")


def last_equal_commit(rid, run_id):
    """The commit of the newest earlier library run whose byte check of this platform found equal libraries."""
    for run in library_runs(api(LIBRARY_RUNS)["workflow_runs"], repository()):
        if run["id"] >= run_id or run["status"] != "completed" or not SHA.fullmatch(run["head_sha"]):
            continue
        for job in api(f"actions/runs/{int(run['id'])}/jobs?per_page=100")["jobs"]:
            if job["name"] == f"{COMPARE_JOB}{rid}" and any(
                    step["name"] == EQUAL_STEP and step["conclusion"] == "success" for step in job.get("steps", [])):
                return run["head_sha"]
    return None


def landings(good, head):
    """The commits of main after the good one, with their pull request numbers. Subjects are text from outside."""
    log = subprocess.check_output(["git", "log", "--first-parent", "--format=%H%x09%s", f"{good}..{head}"], text=True)
    lines = []
    for commit, _, subject in (row.partition("\t") for row in log.splitlines()[:100]):
        numbers = " ".join(f"#{number}" for number in re.findall(r"#([0-9]{1,7})\b", subject))
        lines.append(f"- {commit[:10]} {numbers}".rstrip())
    return lines


def subject(rid, run_id):
    return f"The byte check of {run_url(run_id)} found that `{rid}` files built from nothing differ from those of "


def switch_body(rid, finding, run_id):
    partner = finding["partner"]
    lines = [
        f"{subject(rid, run_id)}{run_url(partner['run'])}, which reused {partner['reused_objects']} objects.",
        "", "Differing files", "", *(f"- `{name}`" for name in finding["differences"]), "",
        f"Builds of {rid} now compile every object. The pull request that repairs the cause should close this issue.", "",
    ]
    good = last_equal_commit(rid, run_id)
    if good is None:
        return "\n".join([*lines, "No earlier byte-equal library run is known."]) + "\n"
    return "\n".join([*lines, f"Landings since the byte-equal library of {good[:10]}", "",
                      *landings(good, finding["commit"])]) + "\n"


def open_switch(rid, finding, run_id):
    """Report a difference once, also when an earlier job got this far and then failed, or when the issue is closed."""
    issues = [issue for issue in api(f"issues?labels={SWITCH_LABEL}&state=all&per_page=100")
              if "pull_request" not in issue and names(issue["title"], rid)]
    for issue in issues:
        texts = [issue, *api(f"issues/{int(issue['number'])}/comments?per_page=100")]
        if any((text["body"] or "").startswith(subject(rid, run_id)) for text in texts):
            return
    with tempfile.TemporaryDirectory() as temp:
        body = Path(temp) / "body.md"
        body.write_text(switch_body(rid, finding, run_id), encoding="utf-8")
        for issue in issues:
            if issue["state"] == "open":
                gh("issue", "comment", str(int(issue["number"])), "--repo", repository(), "--body-file", str(body))
                return
        gh("label", "create", SWITCH_LABEL, "--repo", repository(), "--color", "b60205", "--force",
           "--description", "Open issues turn off the reuse of native objects")
        gh("issue", "create", "--repo", repository(), "--title",
           f"Native object cache off for {rid} after a byte difference", "--label", SWITCH_LABEL,
           "--label", "kind/backlog", "--label", "confidence/verified", "--body-file", str(body))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("findings", type=Path)
    args = parser.parse_args()
    run_id = int(value) if (value := os.environ.get("LIBRARY_RUN_ID")) else None
    refused, problems = [], []
    findings = (read_findings(args.findings, os.environ["LIBRARY_HEAD_SHA"], refused)
                if run_id and args.findings.is_dir() else {})
    differing = {rid: finding for rid, finding in findings.items() if finding["status"] == "different"}
    # The caches go first, so a switch that cannot be opened still leaves nothing to reuse.
    trim_caches(differing, os.environ.get("LIBRARY_ENDED"), problems)
    for rid, finding in differing.items():
        try:
            open_switch(rid, finding, run_id)
        except (subprocess.CalledProcessError, OSError, ValueError, TypeError, KeyError) as error:
            problems.append(f"Could not open the switch of {rid}: {error}")
    for problem in refused + problems:
        print(f"native-object-report: {problem}", file=sys.stderr)
    if run_id and not problems:
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as stream:
            stream.write("done=true\n")
    return 1 if refused + problems else 0


if __name__ == "__main__":
    sys.exit(main())
