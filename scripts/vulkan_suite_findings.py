"""Classify validation errors using captured VUIDs and test identities."""

from collections import Counter

from vulkan_suite_lifecycle import EXPECTED_VALIDATION_ERROR, SUITE


def validation_findings(devices, rows, provider, known):
    raw, expected = 0, 0
    passed = {(row["assembly"], row["hosts"][0], row["method"]) for row in rows
              if row["outcome"] == "Passed" and len(row["hosts"]) == 1}
    allowances = {(item["assembly"], item["method"], item["vuid"]): item for item in known
                  if type(item["issue"]) is int and item["issue"] > 0 and item["maximum"] > 0}
    reported = Counter()

    for device in devices:
        assembly = device["assembly"]
        pid = device["host"].rsplit("-", 1)[1]
        for pump in device["pumps"]:
            raw += pump["Errors"]
            if pump["Purpose"] == EXPECTED_VALIDATION_ERROR and pump["Errors"] > 0:
                expected += 1
            if provider != "control" or pump["Purpose"] != SUITE or pump.get("Managed") is not True:
                continue
            events = pump.get("ErrorEvents", [])
            if len(events) != pump["Errors"]:
                continue
            for event in events:
                method = event["Method"]
                key = (assembly, method, event["Vuid"])
                allowance = allowances.get(key)
                if allowance and (assembly, pid, method) in passed and reported[key] < allowance["maximum"]:
                    reported[key] += 1

    findings = [{**allowances[key], "count": count} for key, count in sorted(reported.items())]
    return raw - expected - reported.total(), expected, findings
