"""Attribute observed Metal capability limits and specific verified control defects."""


def classify_contracts(provider, roster, rows, failures, proofs, verified):
    def key(row):
        return row["assembly"], row["case_id"]

    by_case = {key(row): row for row in rows}
    accepted, invalid = known_control_cases(provider, roster, rows, failures, verified)
    unresolved = []
    for failure in failures:
        case = key(failure)
        if case in accepted:
            continue
        evidence = by_case[case].get("metal_contracts", [])
        if provider == "candidate" and case in verified and len(evidence) == 1 and failure["first_refusal"] is None:
            rule = roster["sample_profile_cases"].get(failure["method"])
            if (rule and failure["assembly"] == rule["assembly"]
                    and missing_sample_profile(evidence[0], rule["samples"], proofs[case])):
                failure = {
                    **failure, "family": rule["family"], "owner": rule["owner"],
                    "unsupported_proof": [{
                        "capability": "sampleMask", "requested": rule["samples"],
                        "rendered": evidence[0]["samples"], "observed": device["sampleMask"],
                        "adapter": device["adapter"], "device_class": device["deviceClass"],
                    } for device in proofs[case]],
                }
        unresolved.append(failure)
    return unresolved, list(accepted.values()), invalid


def known_control_cases(provider, roster, rows, failures, verified):
    typed = {(row["assembly"], row["case_id"]) for row in failures if row["first_refusal"] is not None}
    accepted, invalid = {}, []
    for row in rows:
        evidence = row.get("metal_contracts", [])
        if not any(isinstance(item, dict) and item.get("kind") == "known-failure" for item in evidence):
            continue
        case = row["assembly"], row["case_id"]
        rule = roster["known_control_failures"].get(row["method"])
        if (provider == "control" and case in verified and case not in typed and rule
                and row["assembly"] == rule["assembly"] and evidence == [{"kind": "known-failure", "issue": rule["issue"]}]
                and row["outcome"] in {"Passed", "Failed"}):
            accepted[case] = {**{field: row[field] for field in ("assembly", "test", "case_id")},
                              "issue": rule["issue"], "transport_outcome": row["outcome"]}
        else:
            invalid.append(row["test"])
    return accepted, invalid


def missing_sample_profile(marker, requested, devices):
    if type(marker) is not dict or marker.get("kind") != "sample-profile" or marker.get("requested") != requested:
        return False
    rendered = marker.get("samples")
    if type(rendered) is not int or not 0 < rendered < requested:
        return False
    return all(type(mask := device.get("sampleMask")) is int
               and mask & rendered and not mask & requested for device in devices)
