"""Associate failed comparison results with the first typed parity refusal."""
import json

from vulkan_suite_results import case_identity


def parity_family(refusal, rules, shared_helpers=()):
    operation = (refusal.get("call") or "").rsplit(".", 1)[-1]
    values = {"reason": refusal["reason"], "operation": operation,
              "feature": refusal.get("identifiers", {}).get("FeatureName")}
    callers = refusal.get("callers") or [refusal.get("caller")]
    producer = next((frame for frame in callers if frame and frame not in shared_helpers), "")
    for rule in rules:
        if any(key in rule and value not in rule[key] for key, value in values.items()):
            continue
        if "caller_prefix" in rule and not producer.startswith(tuple(rule["caller_prefix"])):
            continue
        return rule["family"], rule["owner"]
    return "unattributed", "unattributed"


def classify(rows, rules, shared_helpers=()):
    refusals, unattributed, failures = [], [], []
    for result in rows:
        boundaries = result["boundary"]
        identity = {"assembly": result["assembly"], "test": result["test"]}
        if result["outcome"] != "Failed":
            if boundaries:
                unattributed.append({**identity, "issue": "BOUNDARY_ON_NONFAILURE"})
            continue

        first = None
        if len(boundaries) != 1:
            issue = "AMBIGUOUS_FAILURE_BOUNDARY" if boundaries else "UNMATCHED_FAILURE"
            unattributed.append({**identity, "issue": issue})
        else:
            entries = json.loads(boundaries[0])
            for entry in entries:
                if entry.get("reason"):
                    if first is None:
                        first = entry
                    refusals.append({**identity, **entry})
            if first is None:
                unattributed.append({**identity, "issue": "UNCLASSIFIED_EXCEPTION",
                                     "type": entries[0]["type"] if entries else None})
        family, owner = parity_family(first, rules, shared_helpers) if first else ("unattributed", "unattributed")
        failures.append({**identity, "method": result["method"], "execution": result["execution"],
                         "case_id": result["case_id"], "family": family, "owner": owner, "first_refusal": first})
    return refusals, unattributed, failures


def skip_approvals(rows, providers):
    return {(row["assembly"], method, row["reason"]) for row in rows
            if row.get("assembly") and "windows_compiler" not in row and row.get("provider") in providers
            for method in row["methods"]}


def compiled_by(adapter, compiler):
    return adapter.startswith(f"llvmpipe ({compiler},")


def compiler_skip_approvals(rows, devices):
    """Exact cases that may skip on Windows while every device of their assembly reports the named compiler."""
    adapters = {}
    for entry in devices:
        adapters.setdefault(entry["assembly"], []).append(entry["device"]["Adapter"])
    return {(row["assembly"], case, row["reason"]) for row in rows
            if "windows_compiler" in row and row["assembly"] in adapters
            and all(compiled_by(adapter, row["windows_compiler"]) for adapter in adapters[row["assembly"]])
            for case in row["cases"]}


def case_outcomes(rows):
    outcomes = []
    for row in rows:
        outcome = row["outcome"]
        case = {"case": case_identity(row), "outcome": outcome}
        if outcome == "Failed":
            if len(row["boundary"]) != 1 or not (entries := json.loads(row["boundary"][0])):
                raise ValueError(f"Unproven failure boundary for {row['test']}")
            case["signature"] = [
                {name: entry[name] for name in ("type", "reason", "call", "identifiers") if name in entry}
                for entry in entries
            ]
            message = row["reason"]
            if message.startswith("golden '") and " regressed:" in message:
                case["message"] = message.split("Evidence PNGs:", 1)[0].strip()
            elif any(entry["type"].startswith("Xunit.Sdk.") for entry in entries):
                case["message"] = message.strip()
        elif outcome == "NotExecuted":
            case["message"] = row["reason"]
        elif outcome != "Passed":
            raise ValueError(f"Unsupported test outcome {outcome} for {row['test']}")
        outcomes.append(case)
    return sorted(outcomes, key=lambda row: row["case"])
