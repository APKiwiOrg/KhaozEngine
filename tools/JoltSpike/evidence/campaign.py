"""Decode and bind the hosted campaign branch to its checkout and attempt."""

import json
import os
from pathlib import Path
import re


REF = re.compile(
    r"refs/heads/m3-campaign/(?P<workload>physics|cloth|trace)/(?P<host>linux-x64|osx-arm64|all)"
    r"/(?P<determinism>on|off)/(?P<samples>[1-9][0-9]{0,2})/w(?P<window>[1-9][0-9]{0,2})"
)
KEYS = ("workload", "host", "determinism", "samples")


def parse_ref(ref):
    match = REF.fullmatch(ref)
    if not match:
        raise ValueError("Invalid campaign branch")
    record = match.groupdict()
    record["samples"] = samples = int(record["samples"])
    record["window"] = int(record["window"])
    workload, host, variant = (record[name] for name in KEYS[:3])
    if samples > 600 or ((workload == "trace") != (host == "all")):
        raise ValueError("Invalid campaign host or sample count")
    if workload == "trace" and (samples != 3 or variant != "on"):
        raise ValueError("Trace requires three deterministic trials per worker mode")
    if workload == "cloth" and (samples < 3 or variant != "on"):
        raise ValueError("Cloth requires at least three deterministic observations")
    return record


def admit(head, recipe_sha):
    event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_bytes())
    ref = os.environ["GITHUB_REF"]
    if (os.environ["GITHUB_EVENT_NAME"] != "push" or os.environ["RUNNER_ENVIRONMENT"] != "github-hosted"
            or event["deleted"] is not False or event["after"] != head or os.environ["GITHUB_SHA"] != head
            or event["ref"] != ref):
        raise ValueError("The checkout does not match a non-deletion hosted campaign push")
    fields = parse_ref(ref)
    return {**fields, "sha": head, "ref": ref, "recipe_sha256": recipe_sha(fields["workload"]),
            "run": int(os.environ["GITHUB_RUN_ID"]), "attempt": int(os.environ["GITHUB_RUN_ATTEMPT"])}
