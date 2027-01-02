#!/usr/bin/env python3
"""Maintain main's object, shader and download caches, taking library findings as untrusted data."""

import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile

from native_cache_copies import api, cached_entries, copies_until, delete_cache, gh, replaced_copies, repository
from native_object_policy import (CACHE_KINDS, COMPARE_JOB, COMPARED_RIDS, DIGEST, EQUAL_STEP, FINDING, LIBRARY_RUNS, MAC_RID,
                                  SAVED_STATUSES, STORE_JOBS, STORED_RIDS, SWITCH_LABEL, WINDOWS_RID, library_runs, names,
                                  store_artifacts, store_key)

# A finding of a run from before these fields has neither of the last two.
FIRST_FIELDS = {"rid", "status", "commit", "differences", "partner"}
STATUSES = ("equal", "different", "no-partner", "unreadable")
SHA = re.compile(r"[0-9a-f]{40}")
FILES = {MAC_RID: rf"objects/{MAC_RID}/[A-Za-z0-9._+/-]+\.o",
         WINDOWS_RID: rf"objects/{WINDOWS_RID}/[A-Za-z0-9._+/-]+\.obj|planted/[A-Za-z0-9 /]+"}


def run_url(run):
    return f"https://github.com/{repository()}/actions/runs/{run}"


def summarize(text):
    print(text)
    with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as stream:
        stream.write(text + "\n")


def checked_finding(path, rid, head, run_id):
    if path.stat().st_size > 64 * 1024:
        raise ValueError(f"The {rid} finding is too large")
    record = json.loads(path.read_text(encoding="utf-8"))
    if rid != WINDOWS_RID and set(record) == FIRST_FIELDS:
        record = {**record, "key": None, "artifacts": None}
    if set(record) != FIRST_FIELDS | {"key", "artifacts"}:
        raise ValueError(f"The {rid} finding has unexpected fields")
    if record["rid"] != rid or record["commit"] != head or record["status"] not in STATUSES:
        raise ValueError(f"The {rid} finding does not describe the {rid} library of {head}")
    asset = re.compile(FILES.get(rid, rf"(lib|symbols)/{rid}/[A-Za-z0-9._/-]+"))
    differences = record["differences"]
    if (not isinstance(differences, list) or len(differences) > 32 or bool(differences) != (record["status"] == "different")
            or not all(isinstance(name, str) and asset.fullmatch(name) and ".." not in name for name in differences)):
        raise ValueError(f"The {rid} finding does not list the files of {rid}")
    if not (compared_stores(record) if rid == WINDOWS_RID else compared_library(record)):
        raise ValueError(f"The {rid} finding names no valid partner")
    key, artifacts = record["key"], record["artifacts"]
    if artifacts is not None and not (isinstance(artifacts, dict) and set(artifacts) == set(STORE_JOBS)
                                      and all(type(number) is int and number > 0 for number in artifacts.values())):
        raise ValueError(f"The {rid} finding does not number the artifacts of its objects")
    if key is not None and (record["status"] not in SAVED_STATUSES or rid not in STORED_RIDS or artifacts is None
                            or not re.fullmatch(store_key(rid, DIGEST, run_id), key)):
        raise ValueError(f"The {rid} finding names a key that run {run_id} may not save")
    return record


def compared_library(record):
    """Whether the finding names the run with the library it compared, which only a run without a partner leaves out."""
    partner = record["partner"]
    if partner is None:
        return record["status"] not in ("equal", "different")
    return (set(partner) == {"run", "attempt", "commit", "reused_objects"} and SHA.fullmatch(str(partner["commit"])) is not None
            and all(type(partner[key]) is int and partner[key] >= 0 for key in ("run", "attempt", "reused_objects")))


def compared_stores(record):
    """Whether the finding says what it compared, which it only leaves out where no store was filled."""
    partner, status = record["partner"], record["status"]
    if partner is None:
        planted = all(name.startswith("planted/") for name in record["differences"])
        return record["key"] is None and status != "equal" and planted
    if set(partner) != {"stored", "stored_objects", "job_objects"}:
        return False
    stored, *counts = (partner[key] for key in ("stored", "stored_objects", "job_objects"))
    return (all(type(count) is int and count >= 0 for count in counts) and any(counts)
            and (stored is None and not counts[0] or type(stored) is int and stored > 0) and (status != "equal" or counts[0] > 0))


def read_findings(folder, head, run_id, problems):
    findings = {}
    for rid in COMPARED_RIDS:
        for path in folder.rglob(f"{FINDING}-{rid}.json"):
            try:
                findings[rid] = checked_finding(path, rid, head, run_id)
            except (OSError, ValueError, TypeError) as error:
                problems.append(str(error))
    return findings


def cache_deletions(entries, differing, ended, problems):
    deletes = []
    for kind in CACHE_KINDS:
        try:
            deletes.extend(copies_until(entries, kind, ended) if kind.rid in differing else replaced_copies(entries, kind))
        except (ValueError, TypeError, KeyError) as error:
            problems.append(f"Could not plan cache deletions for {kind.prefix}: {error}")
    return deletes


def trim_caches(differing, ended, problems):
    """Delete what is replaced or differs, and return the keys that main held before, or nothing when a copy may be left."""
    known = len(problems)
    try:
        entries = cached_entries()
        if entries is None:
            message = "The cache listing is incomplete or inconsistent. Skipping deletion."
            if differing:
                problems.append(message)
            else:
                print(f"native-object-report: {message}", file=sys.stderr)
            return None
        deletes = cache_deletions(entries, differing, ended, problems)
    except (subprocess.CalledProcessError, OSError, ValueError, TypeError, KeyError) as error:
        problems.append(f"Could not trim the caches: {error}")
        return None
    for identifier in deletes:
        try:
            delete_cache(identifier)
        except (OSError, ValueError) as error:
            problems.append(f"Could not delete cache {identifier}: {error}")
    return {entry["key"] for entry in entries} if len(problems) == known else None


def artifact_lives(name, number, run_id):
    """Whether the run still has this very artifact. A rerun replaces it by another one with the same name."""
    listed = api(f"actions/runs/{run_id}/artifacts?name={name}&per_page=100")["artifacts"]
    return any(artifact["id"] == number and artifact["expired"] is False for artifact in listed)


def stores_to_save(findings, held, run_id):
    """The key and the artifacts of each platform that is still to be saved. What GitHub no longer has is given up."""
    stores = {}
    for rid, finding in findings.items():
        if finding["key"] is None or finding["key"] in held:
            continue
        artifacts = finding["artifacts"]
        if gone := [name for job, name in zip(STORE_JOBS, store_artifacts(rid))
                    if not artifact_lives(name, artifacts[job], run_id)]:
            summarize(f"`{rid}`: the objects of {run_url(run_id)} are not saved, because GitHub no longer has {', '.join(gone)}.")
        else:
            stores.update({rid: finding["key"], **{f"{rid}-{job}": artifacts[job] for job in STORE_JOBS}})
    return stores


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
    if rid == WINDOWS_RID:
        return f"The byte check of {run_url(run_id)} refused the `{rid}` object cache. "
    return f"The byte check of {run_url(run_id)} found that `{rid}` files built from nothing differ from those of "


def compared(rid, partner):
    """What stood against what, after the subject."""
    if rid != WINDOWS_RID:
        return f"{run_url(partner['run'])}, which reused {partner['reused_objects']} objects."
    if partner is None:
        return "The cases below were planted on the real cl, and ccache or the comparison did not see them."
    stored = f" {partner['stored_objects']} with the copy that {run_url(partner['stored'])} stored and" if partner["stored"] else ""
    return (f"Objects with one key differ in more than `cl` may change by itself. It compared{stored} {partner['job_objects']} of the build job "
            "with those of the world data job, all compiled from nothing.")


def switch_body(rid, finding, run_id):
    lines = [
        f"{subject(rid, run_id)}{compared(rid, finding['partner'])}",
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
    findings = (read_findings(args.findings, os.environ["LIBRARY_HEAD_SHA"], run_id, refused)
                if run_id and args.findings.is_dir() else {})
    differing = {rid: finding for rid, finding in findings.items() if finding["status"] == "different"}
    # The caches go first, so a switch that cannot be opened still leaves nothing to reuse.
    held = trim_caches(differing, os.environ.get("LIBRARY_ENDED"), problems)
    for rid, finding in differing.items():
        try:
            open_switch(rid, finding, run_id)
        except (subprocess.CalledProcessError, OSError, ValueError, TypeError, KeyError) as error:
            problems.append(f"Could not open the switch of {rid}: {error}")
    stores = {}
    try:
        # A save while an older copy may be left would put a second copy of one store beside that of another.
        if held is not None:
            stores = stores_to_save(findings, held, run_id)
    except (subprocess.CalledProcessError, OSError, ValueError, TypeError, KeyError) as error:
        problems.append(f"Could not look for the objects to save: {error}")
    readonly = stores and os.environ["CACHE_WRITES"] != "true"
    if readonly:
        summarize(f"GitHub lets this job only read the caches, so a later one saves the objects of {run_url(run_id)}.")
        stores = {}
    for problem in refused + problems:
        print(f"native-object-report: {problem}", file=sys.stderr)
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as stream:
        stream.writelines(f"{name}={value}\n" for name, value in stores.items())
        if run_id and held is not None and not problems and not readonly:
            stream.write("done=true\n")
    return 1 if refused + problems else 0


if __name__ == "__main__":
    sys.exit(main())
