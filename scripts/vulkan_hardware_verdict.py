"""Read the evidence of the machines on a free runner and say what each red result means."""

from collections import Counter
import json
from pathlib import Path
import re
import statistics

from vulkan_hardware_plan import (COMPLETE, DRIVER_MISSING, HARDWARE, LAYER_MISSING, NAMED, REHEARSAL, RENDER, WATCHED,
                                  required)

SCHEMAS = {HARDWARE: "khaozengine.cpp-vulkan-hardware/1", REHEARSAL: "khaozengine.cpp-vulkan-rehearsal/1"}
ARTIFACTS = {HARDWARE: "cpp-vulkan-hardware-evidence-", REHEARSAL: "REHEARSAL-cpp-vulkan-evidence-"}
# GoldenCompare.Tolerance: the largest channel difference a golden cell may show.
TOLERANCE = 0.01
# GoldenCompare.InSessionTolerance: what two devices may differ by. A fault in many scenes widens the spread that marks
# an outlier, so beyond this distance a scene is marked whatever the others do.
FAR = 0.06
CPP, SHARED, OPEN = "only the C++ backend", "the managed backend", "not compared"
EXPECTED = "the C++ backend, over an issue this commit still has"


def read(path):
    return json.loads(path.read_text(encoding="utf-8")) if path.is_file() else None


def grid(path):
    rows = [line.split() for line in path.read_text(encoding="utf-8").splitlines() if line and line[0] != "#"]
    return [float(value) for row in rows for value in row]


def distance(row):
    return max(row["managed"] or 0, row["cpp"] or 0)


def golden_distances(evidence, committed):
    """How far both backends lie from the committed lavapipe grids, farthest first. Information, never a verdict."""
    ours = {"managed": {path.name: path for path in (evidence / "goldens/grids").glob("*.txt")},
            "cpp": {path.name.replace(".got.txt", ".txt"): path
                    for path in (evidence / "goldens").glob("compare*/pictures/*.got.txt")}}
    rows = []
    for name in sorted(ours["managed"]):
        if not (committed / name).is_file():
            continue
        baseline, row = grid(committed / name), {"scene": name.split(".")[0]}
        for backend, paths in ours.items():
            cells = grid(paths[name]) if name in paths else []
            row[backend] = (round(max(abs(a - b) for a, b in zip(cells, baseline)), 4)
                            if len(cells) == len(baseline) else None)
        rows.append(row)
    rows.sort(key=lambda row: -distance(row))
    seen, limit = [distance(row) for row in rows], FAR
    if len(seen) > 3:
        # The usual fence for a far outlier. Within the tolerance nothing is worth a look.
        lower, _, upper = statistics.quantiles(seen, n=4)
        limit = min(FAR, max(TOLERANCE, upper + 3 * (upper - lower)))
    for row in rows:
        row["look"] = distance(row) > limit
    return rows


def causes(evidence, record, open_issues):
    """Match each red render test with its repeat on the managed backend."""
    repeat = read(evidence / "recheck" / f"{record['stage']}-{record['run']}" / "run.json") or {}
    managed_red = {row["test"] for row in repeat.get("failed", [])}
    managed_green = set(repeat.get("passed", []))
    for row in record.get("failed", []):
        issue = next((issue for name, issue in WATCHED.items() if row["method"].endswith(f".{name}")), None)
        cause = (EXPECTED if issue in open_issues else
                 SHARED if record["provider"] == "control" or row["test"] in managed_red else
                 CPP if row["test"] in managed_green else OPEN)
        yield {"test": row["test"], "cause": cause, "reason": row["reason"][:300]}


def validation_findings(evidence, record):
    """The validation errors of one run by their ID, and whether the managed backend draws the same one."""
    repeat = read(evidence / "recheck" / f"{record['stage']}-{record['run']}" / "run.json")
    managed = {row["vuid"] for row in (repeat or {}).get("validation_errors", [])}
    errors = record.get("validation_errors", [])
    return [{"vuid": vuid, "count": count, "tests": sorted({row["method"] or "" for row in errors if row["vuid"] == vuid}),
             "cause": SHARED if record["provider"] == "control" or vuid in managed else CPP if repeat else OPEN}
            for vuid, count in Counter(row["vuid"] for row in errors).most_common()]


def watched(evidence, facts):
    """The result of each test that the verdict names by itself, on the C++ and, if it was repeated, the managed backend."""
    results = {name: {"issue": issue, "cpp": "not run", "managed": "not repeated"} for name, issue in WATCHED.items()}
    names = [(run["stage"], run["name"]) for run in facts["runs"] if run["provider"] == "candidate"]
    for backend, folders in (("cpp", names), ("managed", [("recheck", f"{stage}-{name}") for stage, name in names])):
        for folder in folders:
            for name, outcome in (read(evidence.joinpath(*folder, "run.json")) or {}).get("watched", {}).items():
                results[name][backend] = outcome.lower()
    return results


def named(evidence, facts):
    """The results of the contract tests that the verdict names, on the C++ backend."""
    totals = {name: Counter() for name in NAMED}
    for run in facts["runs"]:
        record = read(evidence / run["stage"] / run["name"] / "run.json") or {}
        if run["provider"] == "candidate":
            for name, counts in record.get("named", {}).items():
                totals[name].update(counts)
    return {name: dict(counts) for name, counts in totals.items()}


def groups(rows):
    """What each group selected and how far it got. The processes of a split run count as one."""
    found = {}
    for row in rows:
        group = found.setdefault(re.sub(r"-\d+$", "", row["run"]), Counter())
        group.update(selected=row["selected"], reached=row["selected"] - row["not_run"], passed=row["passed"],
                     failed=len(row["failed"]), skipped=len(row["skipped"]), not_reached=row["not_run"])
    return {name: dict(counts) for name, counts in found.items()}


def explain(seen, still_open):
    """What a watched result means. Only the C++ providers are affected, so the managed one is green in either case."""
    issue = seen["issue"]
    if seen["cpp"] == "failed":
        return (f"This commit lacks the fix of {issue}, so this failure is expected and is {issue}. Other red shadows of "
                "GPU skins can have the same cause." if still_open else
                f"This commit has the fix of {issue}, so this is a REAL FINDING.")
    if seen["cpp"] == "passed" and still_open:
        return f"This commit lacks the fix of {issue}, so the pass says only that this driver kept the depth."
    return f"This commit {'lacks' if still_open else 'has'} the fix of {issue}."


def judge_system(folder, kind, system, committed):
    evidence = folder / f"{ARTIFACTS[kind]}{system}"
    if not evidence.is_dir():
        # The download step makes no folder for an artifact that is the only one it finds.
        evidence = folder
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
                         "failed": [], "skipped": [], "not_run": facts["selected"].get(key, 0), "seconds": 0,
                         "validation": []})
            continue
        rows.append({"run": key, "ended": record["ended"], "selected": record["selected"],
                     "passed": record["outcomes"].get("Passed", 0), "skipped": record.get("skipped", []),
                     "failed": list(causes(evidence, record, facts["open_issues"])), "not_run": len(record["not_run"]),
                     "seconds": record.get("seconds", 0), "peak_mb": record.get("peak_mb", 0),
                     "unproven": record.get("unproven", 0), "adapters": record.get("adapters", []),
                     "most_instances": record.get("most_instances", 0), "starts": record.get("starts", []),
                     "cache_bytes": record.get("cache_bytes"), "cases": record.get("cases", []), "stacks": record.get("stacks"),
                     "running": record.get("running", []), "windows": record.get("windows", []),
                     "surface_maintenance": record.get("surface_maintenance"),
                     "validation": validation_findings(evidence, record)})
    result = {"system": system, "adapter": session["adapter"], "groups": groups(rows), "runs": rows,
              "named": named(evidence, facts), "gpu_kept_on": session.get("gpu_kept_on"),
              "commit": facts["source"]["commit"], "native_sha256": facts["qualification"]["sha256"],
              "product_run": facts["qualification"]["producer"]["run"], "stopped": session["stopped"],
              "validation": session["validation"], "left_out": facts["left_out"],
              "elsewhere": facts.get("elsewhere", {}),
              "driver_reloads": session.get("driver_reloads"),
              "watched": watched(evidence, facts), "open_issues": facts["open_issues"], "golden_distances": golden_distances(evidence, committed)}
    result["unfinished"] = unfinished(rows, required(system))
    result["conclusion"] = conclude(result)
    return result


def complete(row):
    """Whether a run got through all it selected. Its red tests are judged by their cause."""
    ran = row["passed"] or row["failed"]
    return bool(row["ended"] in COMPLETE and ran and not row["skipped"] and not row["not_run"])


def unfinished(rows, names):
    """The runs a pass cannot do without that are missing or did not get through, with the reason."""
    found = {row["run"]: row for row in rows}
    reasons = {}
    for name in names:
        row = found.get(name)
        if row is None:
            reasons[name] = "is not in the archive"
        elif not complete(row):
            reasons[name] = f"ended {row['ended']}, {row['not_run']} of {row['selected']} not run"
    return reasons


def tests_reached(result):
    """How many tests have a result, without the one that names the adapter."""
    return sum(row["passed"] + len(row["failed"]) for row in result["runs"] if not row["run"].startswith("adapter/"))


NOTHING_RAN = {DRIVER_MISSING: "the install of the graphics driver failed or took too long",
               LAYER_MISSING: "the validation layer did not load"}


def conclude(result):
    if result["stopped"]:
        cause = NOTHING_RAN.get(result["stopped"].partition(",")[0])
        return f"no test ran, {cause}" if cause and not tests_reached(result) else "stopped"
    causes = {finding["cause"] for row in result["runs"] for finding in (*row["failed"], *row["validation"])}
    if CPP in causes:
        return "C++ backend fault"
    if OPEN in causes:
        return "red tests to read"
    if any(row["ended"] == "crashed" for row in result["runs"]):
        return "a test process crashed"
    if result["unfinished"] or not all(map(complete, result["runs"])):
        return "incomplete"
    if EXPECTED in causes:
        return f"no new C++ fault, but this commit still has {', '.join(result['open_issues'])}"
    return "red on the managed backend too, no C++ fault" if causes else "clean"


def rehearsal_problems(result):
    """A rehearsal is about the route, so red tests count for nothing and a stage without tests is the failure."""
    if not result["runs"]:
        return ["no evidence"]
    problems = [f"stopped: {result['stopped']}"] if result["stopped"] else []
    problems += [f"{row['run']} ran no test" for row in result["runs"] if not row["passed"]]
    ran = {row["run"] for row in result["runs"]}
    problems += [f"{name} {reason}" for name, reason in result["unfinished"].items() if name not in ran]
    # Software shows the windows as well, and each machine has to take the route it stands for.
    return problems + [f"{row['run']} ended {row['ended']}" for row in result["runs"]
                       if row.get("windows") and row["ended"] != "passed"]


def window_table(row):
    offered = {True: "offers present fences", False: "offers no present fences", None: "was not read"}
    lines = ["", "| Window | Route it took | Expected | Result |", "| --- | --- | --- | --- |"]
    for seen in row["windows"]:
        route = f"{seen['route'] or 'not reported'}{', ' + seen['fence'] if seen['fence'] else ''}"
        lines.append(f"| {seen['window']} | {route} | {seen['expected']} | {cell(' '.join(seen['failures'])) or 'ok'} |")
    loaders = ", ".join(f"{name} {offered[state]}" for name, state in row["surface_maintenance"].items())
    return [*lines, "", f"Vulkan loaders with this driver: {loaders}."]


def part_of_the_whole(result):
    """What a plan leaves to the other system, so nobody takes its result for that of all tests."""
    if not (left := result["elsewhere"]):
        return ""
    ran = sum(row["selected"] for row in result["runs"])
    return (f"This plan is **not everything**. It has {ran} tests and leaves {sum(left.values())} to the pass on the other "
            f"system: {', '.join(f'{count} in {name}' for name, count in left.items())}.")


def required_lines(result):
    if not result["unfinished"]:
        return ["What a pass has to finish is **complete**.", ""]
    return ["What a pass has to finish is **not complete**:", "",
            *(f"- {name} {reason}" for name, reason in result["unfinished"].items()), ""]


def group_table(result):
    keys = "selected", "reached", "passed", "failed", "skipped", "not_reached"
    return ["| Group | Selected | Reached | Passed | Failed | Skipped | Not reached |",
            "| --- | ---: | ---: | ---: | ---: | ---: | ---: |",
            *(f"| {name} | {' | '.join(str(counts[key]) for key in keys)} |" for name, counts in result["groups"].items()),
            ""]


def named_table(result):
    return ["", "| Contract test | Passed | Failed | Not run |", "| --- | ---: | ---: | ---: |",
            *(f"| {name} | {counts.get('Passed', 0)} | {counts.get('Failed', 0)} | {counts.get('NotRun', 0)} |"
              for name, counts in result["named"].items())]


def cache_table(row):
    lines = ["", "| Pipeline cache | Test took | Saved bytes | Vendor in its header | Given to the driver, answer | Result |",
             "| --- | ---: | ---: | --- | --- | --- |"]
    for start in row["starts"]:
        vendor = "none" if start["vendor"] is None else f"0x{start['vendor']:04X}"
        seeds = ", ".join(f"{size} bytes, {'taken' if answer == 0 else answer}" for size, answer, _ in start["seeds"])
        result = "not run" if start["ended"] == "dropped" else cell(". ".join(start["failures"])) or "ok"
        lines.append(f"| {start['start']} | {start['seconds']} s | {start['bytes']} | {vendor} | {seeds or 'nothing'} | {result} |")
    return lines


def stack_table(rows):
    """Where each process that may crash did so, or that it did not."""
    lines = ["", "| May crash | Ended | Driver kept loaded | Crash |", "| --- | --- | --- | --- |"]
    for row in rows:
        seen = row["stacks"]
        crashes = [f"{crash['signal']} in {crash['place']}, stack-{crash['process']}.txt"
                   f"{', ' + crash['error'] if 'error' in crash else ''}" for crash in seen["crashes"]]
        missing = [seen["error"]] if "error" in seen else ["no core dump"] if row["ended"] == "crashed" else []
        others = [f"{seen['unread']} dumps of unknown processes deleted unread"] if seen.get("unread") else []
        lines.append(f"| {row['run']} | {row['ended']} | {'yes' if seen['driver_kept'] else 'no'} | "
                     f"{cell('. '.join([*(crashes or missing), *others])) or 'none'} |")
    return lines


def cache_text(seen):
    return f"{seen['first']}, {seen['last']} bytes" if seen else "not recorded"


def cell(text):
    return (text.splitlines() or [""])[0][:160].replace("|", "/")


def reload_text(seen):
    if "error" in seen:
        return cell(seen["error"])
    refused = f", then no more ({seen['refused']})" if seen["refused"] is not None else ""
    gone = ", ".join(f"{name} {count} times" for name, count in sorted(seen["unloaded"].items()))
    return (f"{seen['opened']} instances, {seen['loads']} loads and {seen['unloads']} unloads of the driver{refused}, "
            f"unloaded libraries: {gone or 'none'}")


def table(result, kind):
    adapter = result.get("adapter") or {}
    title = "REHEARSAL on software, no statement about NVIDIA" if kind == REHEARSAL else "C++ Vulkan on a real driver"
    why = f", {result['stopped']}. Tests that ran before that: {tests_reached(result)}" if result.get("stopped") else ""
    lines = [f"## {title}: {result['system']}", "", f"Conclusion: **{result['conclusion']}**{why}", ""]
    if not result["runs"]:
        return lines
    if note := part_of_the_whole(result):
        lines += [note, ""]
    lines += [f"Adapter {adapter.get('name')}, {adapter.get('driver_name')} {adapter.get('driver_info')}. Commit "
              f"{result['commit']}, library {result['native_sha256']} from Product CI run {result['product_run']}. "
              f"Validation layer {'on where asked' if result['validation'] else 'unavailable'}.", "", *required_lines(result), *group_table(result),
              "| Run | Ended | Selected | Passed | Skipped | Red | Not run | Validation errors | Seconds | Peak MB | "
              "Cache of the first and last device |",
              "| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |"]
    for row in result["runs"]:
        errors = sum(finding["count"] for finding in row["validation"])
        lines.append(f"| {row['run']} | {row['ended']} | {row['selected']} | {row['passed']} | {len(row['skipped'])} | "
                     f"{len(row['failed'])} | {row['not_run']} | {errors} | {row['seconds']:.0f} | {row.get('peak_mb', 0)} | "
                     f"{cache_text(row.get('cache_bytes'))} |")
    lines += [f"- {row['run']} ended ({row['ended']}) during {', '.join(row['running'])}"
              for row in result["runs"] if row.get("running")]
    busiest = max(result["runs"], key=lambda row: row.get("most_instances", 0))
    if busiest.get("most_instances"):
        lines += ["", f"One process opened up to {busiest['most_instances']} Vulkan instances, in {busiest['run']}."]
    if reloads := result.get("driver_reloads"):
        lines += ["", "The driver library in one process that opens instances one after another. "
                  f"With the loader's switch: {reload_text(reloads['kept'])}. Without it: {reload_text(reloads['unloading'])}."]
    if unproven := [row for row in result["runs"] if row.get("unproven")]:
        counts = ", ".join(f"{row['unproven']} of {row['selected']} in {row['run']}" for row in unproven)
        lines += ["", f"Without a report of their adapter: {counts}. These tests run without the audit library."]
    for row in result["runs"]:
        lines += window_table(row) if row.get("windows") else cache_table(row) if row.get("starts") else []
    if stacks := [row for row in result["runs"] if row.get("stacks")]:
        lines += stack_table(stacks)
    lines += named_table(result)
    for name, seen in result["watched"].items():
        lines += ["", f"`{name}`: **{seen['cpp']}** on C++, {seen['managed']} on managed. "
                  f"{explain(seen, seen['issue'] in result['open_issues'])}"]
    red = [(row["run"], failure) for row in result["runs"] for failure in row["failed"]]
    if red:
        lines += ["", "| Red test | Run | Red on | Reason |", "| --- | --- | --- | --- |"]
        for name, failure in red[:200]:
            lines.append(f"| {cell(failure['test'])} | {name} | {failure['cause']} | {cell(failure['reason'])} |")
    if skipped := [(row["run"], test) for row in result["runs"] for test in row["skipped"]]:
        lines += ["", "| Skipped test | Run | Reason |", "| --- | --- | --- |"]
        lines += [f"| {cell(test['test'])} | {name} | {cell(test['reason'])} |" for name, test in skipped[:200]]
    findings = [(row["run"], finding) for row in result["runs"] for finding in row["validation"]]
    if findings:
        lines += ["", "| Validation error | Run | Count | On | Tests |", "| --- | --- | ---: | --- | --- |"]
        lines += [f"| {finding['vuid']} | {name} | {finding['count']} | {finding['cause']} | "
                  f"{', '.join(finding['tests'][:3])} |" for name, finding in findings]
    return lines + distance_table(result["golden_distances"]) + [
        "", "Left out of this run: " + ", ".join(f"{count} {name}" for name, count in result["left_out"].items()) + "."]


def distance_table(rows):
    if not rows:
        return []
    look = [row["scene"] for row in rows if row["look"]]
    above = sum(distance(row) > TOLERANCE for row in rows)
    return ["", "Pictures of this GPU against the committed lavapipe grids, farthest first. "
            f"{above} of {len(rows)} lie more than {TOLERANCE} away, the farthest {distance(rows[0])}. "
            f"LOOK: {', '.join(look) or 'none'}. Both backends draw what the renderer asks for, so a fault of the "
            "renderer shows only here.", "",
            "<details><summary>Distances</summary>", "", "| Scene | Managed | C++ | |", "| --- | ---: | ---: | --- |",
            *(f"| {row['scene']} | {row['managed']} | {row['cpp']} | {'LOOK' if row['look'] else ''} |" for row in rows),
            "", "</details>"]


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
