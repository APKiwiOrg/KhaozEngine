"""Read the evidence of the machines on a free runner and say what each red result means."""

import json
from pathlib import Path

from vulkan_hardware_plan import HARDWARE, KNOWN_RED, REHEARSAL, RENDER

SCHEMAS = {HARDWARE: "khaozengine.cpp-vulkan-hardware/1", REHEARSAL: "khaozengine.cpp-vulkan-rehearsal/1"}
ARTIFACTS = {HARDWARE: "cpp-vulkan-hardware-evidence-", REHEARSAL: "REHEARSAL-cpp-vulkan-evidence-"}
# GoldenCompare.Tolerance: the largest channel difference a golden cell may show.
TOLERANCE = 0.01
CPP, SHARED, KNOWN, OPEN = "only the C++ backend", "the managed backend", "software drivers too", "not compared"


def read(path):
    return json.loads(path.read_text(encoding="utf-8")) if path.is_file() else None


def grid(path):
    rows = [line.split() for line in path.read_text(encoding="utf-8").splitlines() if line and line[0] != "#"]
    return [float(value) for row in rows for value in row]


def golden_drift(reference, committed):
    """How far this GPU's managed pictures lie from the committed lavapipe grids. Information, never a verdict."""
    drift = {}
    for path in sorted(reference.glob("*.txt")):
        baseline = committed / path.name
        if baseline.is_file():
            ours, theirs = grid(path), grid(baseline)
            drift[path.name.split(".")[0]] = (round(max(abs(a - b) for a, b in zip(ours, theirs, strict=True)), 4)
                                              if len(ours) == len(theirs) else None)
    return drift


def causes(evidence, system, record):
    """Match each red render test with its repeat on the managed backend."""
    repeat = read(evidence / "recheck" / f"{record['stage']}-{record['run']}" / "run.json") or {}
    managed_red = {row["test"] for row in repeat.get("failed", [])}
    managed_green = set(repeat.get("passed", []))
    for row in record.get("failed", []):
        cause = (KNOWN if (system, row["test"]) in KNOWN_RED else
                 SHARED if record["provider"] == "control" or row["test"] in managed_red else
                 CPP if row["test"] in managed_green else OPEN)
        yield {"test": row["test"], "cause": cause, "reason": row["reason"][:300]}


def judge_system(folder, kind, system, committed):
    evidence = folder / f"{ARTIFACTS[kind]}{system}"
    facts, session = read(evidence / "bundle.json"), read(evidence / "session.json")
    if facts is None or session is None or (session["kind"], facts["system"]) != (kind, system):
        return {"system": system, "conclusion": "no evidence", "runs": []}
    rows = []
    for run in facts["runs"]:
        if run["kind"] == "recheck":
            continue
        key = f"{run['stage']}/{run['name']}"
        record = read(evidence / run["stage"] / run["name"] / "run.json")
        if record is None:
            rows.append({"run": key, "ended": "never started", "selected": facts["selected"].get(key, 0), "passed": 0,
                         "failed": [], "not_run": facts["selected"].get(key, 0), "seconds": 0, "validation_errors": 0})
            continue
        rows.append({"run": key, "ended": record["ended"], "selected": record["selected"],
                     "passed": record["outcomes"].get("Passed", 0), "skipped": record["outcomes"].get("NotExecuted", 0),
                     "failed": list(causes(evidence, system, record)), "not_run": len(record["not_run"]),
                     "seconds": record.get("seconds", 0), "peak_mb": record.get("peak_mb", 0),
                     "running": record.get("running", []),
                     "validation_errors": sum(row["count"] for row in record.get("validation_errors", []))})
    drift = golden_drift(evidence / "goldens/grids", committed)
    result = {"system": system, "adapter": session["adapter"], "runs": rows,
              "commit": facts["source"]["commit"], "native_sha256": facts["qualification"]["sha256"],
              "product_run": facts["qualification"]["producer"]["run"], "stopped": session["stopped"],
              "validation": session["validation"], "left_out": facts["left_out"], "golden_drift": drift}
    result["conclusion"] = conclude(result)
    return result


def conclude(result):
    if result["stopped"]:
        return "stopped"
    red = [failure for row in result["runs"] for failure in row["failed"] if failure["cause"] != KNOWN]
    if any(failure["cause"] == CPP for failure in red):
        return "C++ backend fault"
    if any(failure["cause"] == OPEN for failure in red):
        return "red tests to read"
    if any(row["not_run"] for row in result["runs"]):
        return "incomplete"
    return "red on the managed backend" if red else "clean"


def rehearsal_problems(result):
    """A rehearsal is about the route, so red tests count for nothing and a stage without tests is the failure."""
    if not result["runs"]:
        return ["no evidence"]
    problems = [f"stopped: {result['stopped']}"] if result["stopped"] else []
    problems += [f"{row['run']} ran no test" for row in result["runs"] if not row["passed"]]
    return problems


def table(result, kind):
    adapter = result.get("adapter") or {}
    title = "REHEARSAL on software, no statement about NVIDIA" if kind == REHEARSAL else "C++ Vulkan on a real driver"
    lines = [f"## {title}: {result['system']}", "", f"Conclusion: **{result['conclusion']}**", ""]
    if not result["runs"]:
        return lines
    lines += [f"Adapter {adapter.get('name')}, {adapter.get('driver_name')} {adapter.get('driver_info')}. Commit "
              f"{result['commit']}, library {result['native_sha256']} from Product CI run {result['product_run']}. "
              f"Validation layer {'on where asked' if result['validation'] else 'unavailable'}.", "",
              "| Run | Ended | Selected | Passed | Skipped | Red | Not run | Validation errors | Seconds | Peak MB |",
              "| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |"]
    for row in result["runs"]:
        lines.append(f"| {row['run']} | {row['ended']} | {row['selected']} | {row['passed']} | {row.get('skipped', 0)} | "
                     f"{len(row['failed'])} | {row['not_run']} | {row['validation_errors']} | {row['seconds']:.0f} | {row.get('peak_mb', 0)} |")
    lines += [f"- {row['run']} ended ({row['ended']}) during {', '.join(row['running'])}"
              for row in result["runs"] if row.get("running")]
    red = [(row["run"], failure) for row in result["runs"] for failure in row["failed"]]
    if red:
        lines += ["", "| Red test | Run | Red on | Reason |", "| --- | --- | --- | --- |"]
        for name, failure in red[:200]:
            reason = failure["reason"].splitlines()[0][:160].replace("|", "/") if failure["reason"] else ""
            lines.append(f"| {failure['test'].replace('|', '/')} | {name} | {failure['cause']} | {reason} |")
    drift = result["golden_drift"]
    if drift:
        moved = {name: value for name, value in drift.items() if value is None or value > TOLERANCE}
        lines += ["", f"Managed pictures of this GPU against the committed lavapipe grids: {len(drift) - len(moved)} of "
                  f"{len(drift)} scenes within {TOLERANCE}. Moved: "
                  + (", ".join(f"{name} {value}" for name, value in moved.items()) or "none") + "."]
    lines += ["", "Left out of this run: " + ", ".join(f"{count} {name}" for name, count in result["left_out"].items()) + "."]
    return lines


def verdict(folder, kind, systems, checkout):
    committed = checkout / RENDER / "Gpu/goldens"
    results = [judge_system(folder, kind, system, committed) for system in systems]
    good = bool(results)
    text = []
    for result in results:
        text += [*table(result, kind), ""]
        if kind == REHEARSAL:
            problems = rehearsal_problems(result)
            text += [f"- {problem}" for problem in problems] + [""] * bool(problems)
            good &= not problems
        else:
            good &= result["conclusion"] == "clean"
    return {"schema": SCHEMAS[kind], "class": kind, "good": good, "systems": results}, "\n".join(text)
