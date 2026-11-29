"""Select the PR check set and measure the spike's share of its elapsed span."""

from datetime import datetime, timezone
import re
import subprocess

from evidence_checks import require


WORKFLOW_PATH = ".github/workflows/m3-jolt-spike.yml"


def workflow_path(run):
    return run["path"].split("@", 1)[0]


def pr_entry(run, number):
    return next((pr for pr in run["pull_requests"] if pr["number"] == number), None)


def pr_identity(pr):
    return (pr["number"], pr["head"]["sha"], pr["base"]["sha"]) if pr else None


def select_pr_runs(spike, runs, number):
    original = pr_identity(pr_entry(spike, number))
    selected = {WORKFLOW_PATH: spike}
    background = []
    for run in runs:
        if run["id"] == spike["id"] or run["head_sha"] != spike["head_sha"]:
            continue
        if run["event"] != "pull_request" or pr_identity(pr_entry(run, number)) != original:
            background.append(run)
            continue
        path = workflow_path(run)
        if path == WORKFLOW_PATH:
            background.append(run)
            continue
        require(path not in selected, "incomplete_run", f"More than one baseline run for {path} in the PR check set")
        selected[path] = run
    return list(selected.values()), background


def require_complete_jobs(run, jobs, known_names):
    require(run["status"] == "completed" and run["conclusion"] in ("success", "failure")
            and jobs and {job.get("name") for job in jobs}.issuperset(known_names),
            "incomplete_run", f"PR run {run['id']} does not have a complete selected attempt")
    require(all(job["conclusion"] == "skipped" or
                job["conclusion"] in ("success", "failure") and job.get("runner_name") for job in jobs),
            "incomplete_run", f"PR run {run['id']} includes a cancelled or runner-less job")


def seconds(value):
    return datetime.fromisoformat(value.replace("Z", "+00:00")).timestamp() if value else None


def runner_pool(labels):
    if len(labels) != 1:
        return None
    label = labels[0].lower()
    if re.fullmatch(r"macos-(latest|15|26)(-intel)?", label):
        return "macos-x64" if label.endswith("-intel") else "macos-arm64"
    if re.fullmatch(r"ubuntu-(latest|22\.04|24\.04|26\.04)(-arm)?", label):
        return "linux-arm64" if label.endswith("-arm") else "linux-x64"
    if re.fullmatch(r"windows-(latest|2022|2025|2025-vs2026)", label):
        return "win-x64"
    return None


def union_seconds(intervals):
    total = 0
    end = float("-inf")
    for start, stop in sorted(intervals):
        total += max(0, stop - max(start, end))
        end = max(end, stop)
    return total


def within_run_attribution(timeline):
    spike = [job for job in timeline if job["spike"]]
    baseline = [job for job in timeline if not job["spike"]]
    require(baseline and spike, "missing_timeline", "PR attribution requires spike and baseline jobs")
    start = min(job["start"] for job in timeline)
    end = max(job["end"] for job in timeline)
    without = max(job["end"] for job in baseline) - min(job["start"] for job in baseline)
    critical = [job for job in baseline if job["end"] == max(row["end"] for row in baseline)]
    require(all(job.get("pool") and job.get("created") is not None for job in critical)
            and all(job.get("pool") for job in spike),
            "missing_pool", "The runner pool or queue interval is unknown")
    contention = overlap(critical, spike)
    direct = end - start - without
    return {
        "raw_wall_seconds": end - start,
        "baseline_window_seconds": without,
        "direct_extension_seconds": direct,
        "contention_upper_bound_seconds": contention,
        "attributed_upper_bound_seconds": direct + contention,
        "spike_runner_minutes": sum(job.get("hold_end", job["end"]) -
                                    job.get("hold_start", job["start"]) for job in spike) / 60,
        "critical_job_ids": [job["id"] for job in critical],
        "jobs": timeline,
    }


def overlap(critical, occupants):
    shared = [(max(job["created"], other.get("hold_start", other["start"])),
               min(job.get("hold_start", job["start"]), other.get("hold_end", other["end"])))
              for job in critical for other in occupants if job["pool"] == other["pool"]]
    return union_seconds((low, high) for low, high in shared if high > low)


def job_times(job, run, check, spike):
    created, start, end = map(seconds, (job.get("created_at"), check["started_at"], check["completed_at"]))
    hold_start, hold_end = map(seconds, (job["started_at"], job["completed_at"]))
    require(start is not None and end is not None and start <= end
            and hold_start is not None and hold_end is not None and hold_start <= hold_end
            and (created is None or created <= hold_start),
            "missing_timeline", f"Invalid job times for {job['id']}")
    return {
        "id": job["id"], "name": job["name"], "run": run["id"], "attempt": run["run_attempt"],
        "spike": spike, "pool": runner_pool(job["labels"]), "labels": job["labels"],
        "created": created, "start": start, "end": end, "hold_start": hold_start, "hold_end": hold_end,
        "queue_seconds": hold_start - created if created is not None else None,
    }


def attribution(api, spike_run):
    number = api.pr_number(spike_run)
    runs = api.pages(f"actions/runs?head_sha={api.head}&per_page=100", "workflow_runs")
    runs = [run for run in runs if run["head_repository"]["id"] == spike_run["head_repository"]["id"]]
    selected, other = select_pr_runs(spike_run, runs, number)
    spike_event = api.event_sha(spike_run, number)
    suites, timeline = set(), []
    for run in selected:
        suite_path = f"check-suites/{run['check_suite_id']}"
        suite = api.get(suite_path)
        suite_head = suite["head_sha"]
        suites.add(suite_head)
        require(suite_head in (api.head, spike_event),
                "incomplete_run", f"PR run {run['id']} uses a different source or merge revision")
        jobs = api.jobs(run)
        known = [job["name"] for job in api.pages(
            f"actions/runs/{run['id']}/jobs?filter=all&per_page=100", "jobs")] if run["run_attempt"] > 1 else []
        require_complete_jobs(run, jobs, known)
        checks = api.pages(f"{suite_path}/check-runs?filter=all&per_page=100", "check_runs")
        by_id = {check["id"]: check for check in checks if check["app"]["slug"] == "github-actions"}
        for job in jobs:
            if job["conclusion"] == "skipped":
                continue
            check = by_id.get(int(job["check_run_url"].rsplit("/", 1)[-1]))
            require(check and check["status"] == "completed" and check["head_sha"] == suite_head,
                    "missing_timeline", f"Missing completed check for job {job['id']}")
            timeline.append(job_times(job, run, check, run["id"] == spike_run["id"]))

    result = within_run_attribution(timeline)
    critical = [job for job in timeline if job["id"] in result["critical_job_ids"]]
    result["check_suite_heads"] = sorted(suites)
    result["known_background_overlap"] = background_overlap(api, selected, other, critical)
    return result


def background_overlap(api, selected, known, critical):
    started = min(job["created"] for job in critical)
    ended = max(job["hold_start"] for job in critical)
    if ended <= started:
        return {"seconds": 0, "jobs": []}
    def date(value):
        return datetime.fromtimestamp(value, timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")

    opening, closing = date(started - 86400), date(ended)
    unknown = []
    try:
        nearby = api.pages(f"actions/runs?created={opening}..{closing}&per_page=100", "workflow_runs")
    except (subprocess.CalledProcessError, ValueError, OSError) as error:
        nearby = []
        unknown.append(str(error))
    excluded = {run["id"] for run in selected}
    runs = {run["id"]: run for run in [*nearby, *known] if run["id"] not in excluded}
    occupants = []
    for run in runs.values():
        if run["status"] != "completed" or (
                run.get("updated_at") and seconds(run["updated_at"]) < started):
            continue
        try:
            jobs = api.jobs(run)
        except (subprocess.CalledProcessError, ValueError, OSError) as error:
            unknown.append(str(error))
            continue
        for job in jobs:
            if not job["runner_name"] or not job["started_at"] or not job["completed_at"]:
                continue
            try:
                row = job_times(job, run, job, False)
            except (KeyError, ValueError) as error:
                unknown.append(str(error))
                continue
            shared = overlap(critical, [row])
            if shared:
                occupants.append({**row, "event": run["event"], "source": run["head_sha"], "overlap_seconds": shared})
    return {"seconds": overlap(critical, occupants), "jobs": occupants, "searched_runs_created": [opening, closing],
            "unavailable": unknown}
