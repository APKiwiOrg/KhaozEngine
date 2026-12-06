"""Associate failed comparison results with the first typed parity refusal."""
import json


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
        if "caller_chain" in rule and not any(frame and frame.startswith(tuple(rule["caller_chain"]))
                                              for frame in callers):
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
