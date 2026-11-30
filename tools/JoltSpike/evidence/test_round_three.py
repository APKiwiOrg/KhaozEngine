from datetime import datetime, timedelta, timezone
import unittest

from pr_attribution import additional_occupancy
from test_collect_ci import collector
from test_round_one import RUN


COST_SKIP = ("Test: cost-${{ needs.campaign-inputs.outputs.workload }}-"
             "${{ needs.campaign-inputs.outputs.host }}-${{ needs.campaign-inputs.outputs.determinism }}")
TRACE_SKIP = "Test: trace-repeat-${{ matrix.rid }}"
TRACE_JOBS = {
    "Scope", "Package / Package: native",
    *(f"Package / Build: native-{rid}" for rid in ("linux-x64", "linux-arm64", "osx-arm64", "win-x64")),
    *(f"Test: trace-repeat-{rid}" for rid in ("linux-x64", "linux-arm64", "osx-arm64", "win-x64")),
}
COST_JOB = "Test: cost-cloth-linux-x64-on"


def campaign_attempt(ref, active, skipped=()):
    run = {**RUN, "event": "push", "head_branch": f"m3-campaign/{ref}"}
    jobs = [{"name": name, "run_id": run["id"], "run_attempt": run["run_attempt"], "conclusion": conclusion}
            for names, conclusion in ((active, "success"), (skipped, "skipped")) for name in sorted(names)]
    return collector.RunArtifacts(None, run, jobs, [])


START = datetime(2026, 11, 30, tzinfo=timezone.utc)


def instant(seconds):
    return (START + timedelta(seconds=seconds)).isoformat()


def runner_job(identifier, attempt, start, end):
    return {
        "id": identifier, "name": "build", "runner_name": "host", "run_attempt": attempt,
        "labels": ["macos-26"], "created_at": instant(0), "started_at": instant(start),
        "completed_at": instant(end), "conclusion": "success",
    }


class OccupancyReads:
    def __init__(self, run, latest, earlier=(), failure=None):
        self.run = run
        self.latest = latest
        self.earlier = earlier
        self.failure = failure

    def jobs(self, run):
        if self.failure == "jobs":
            raise OSError("jobs query failed")
        return self.latest

    def pages(self, path, key):
        if key == "workflow_runs" and path.startswith("actions/runs?created="):
            if self.failure == "runs":
                raise OSError("run-list query failed")
            return [self.run]
        if key == "jobs" and path == f"actions/runs/{self.run['id']}/jobs?filter=all&per_page=100":
            return [*self.jobs(self.run), *self.earlier]
        raise AssertionError(path)


class RoundThreeContracts(unittest.TestCase):
    def test_trace_attempt_accepts_skipped_cost_placeholder(self):
        for name in (COST_SKIP, "Test: cost-trace-all-on"):
            with self.subTest(name=name):
                campaign_attempt("trace/all/on/3/w1", TRACE_JOBS, [name]).require_attempt()

    def test_cost_attempt_accepts_skipped_package_and_trace_placeholder(self):
        evidence = campaign_attempt("cloth/linux-x64/on/3/w1", {"Scope", COST_JOB}, ["Package", TRACE_SKIP])
        evidence.require_attempt()

    def test_expected_active_job_cannot_be_skipped(self):
        evidence = campaign_attempt("cloth/linux-x64/on/3/w1", {"Scope"}, [COST_JOB])
        with self.assertRaises(collector.EvidenceError) as caught:
            evidence.require_attempt()
        self.assertEqual(caught.exception.reason, "incomplete_run")

    def test_inactive_job_must_be_expected_and_skipped(self):
        for row in ("an unrelated job", TRACE_SKIP):
            with self.subTest(row=row):
                active = {"Scope", COST_JOB}
                evidence = (campaign_attempt("cloth/linux-x64/on/3/w1", active, [row])
                            if row == "an unrelated job" else
                            campaign_attempt("cloth/linux-x64/on/3/w1", active | {row}))
                with self.assertRaises(collector.EvidenceError) as caught:
                    evidence.require_attempt()
                self.assertEqual(caught.exception.reason, "incomplete_run")

    def test_trace_attempt_refuses_two_names_for_the_same_inactive_job(self):
        evidence = campaign_attempt("trace/all/on/3/w1", TRACE_JOBS, [COST_SKIP, "Test: cost-trace-all-on"])
        with self.assertRaises(collector.EvidenceError) as caught:
            evidence.require_attempt()
        self.assertEqual(caught.exception.reason, "incomplete_run")

    def read_occupancy(self, source):
        critical = [{"created": START.timestamp() + 10, "start": START.timestamp() + 60,
                     "hold_start": START.timestamp() + 60, "pool": "macos-arm64"}]
        return additional_occupancy(source, [], [], critical)

    def test_finished_spike_job_counts_while_superseded_run_is_in_progress(self):
        run = {**RUN, "id": 11, "status": "in_progress"}
        job = runner_job(100, 2, 20, 50)
        spike, background = self.read_occupancy(OccupancyReads(run, [job]))
        self.assertEqual([(row["id"], row["overlap_seconds"]) for row in spike], [(100, 30)])
        self.assertEqual(background["seconds"], 0)

    def test_running_spike_job_counts_until_the_queue_ends(self):
        run = {**RUN, "id": 11, "status": "in_progress"}
        job = {**runner_job(100, 2, 20, 50), "completed_at": None, "conclusion": None}
        spike, _ = self.read_occupancy(OccupancyReads(run, [job]))
        self.assertEqual([(row["id"], row["overlap_seconds"]) for row in spike], [(100, 40)])

    def test_earlier_attempt_job_counts_when_latest_attempt_is_outside_queue(self):
        run = {**RUN, "id": 11}
        earlier = runner_job(100, 1, 20, 50)
        latest = runner_job(101, 2, 70, 80)
        spike, _ = self.read_occupancy(OccupancyReads(run, [latest], [earlier]))
        self.assertEqual([(row["id"], row["attempt"], row["overlap_seconds"]) for row in spike], [(100, 1, 30)])

    def test_prior_attempt_of_selected_spike_run_counts_in_queue(self):
        earlier = runner_job(100, 1, 20, 50)
        selected = dict(RUN)
        latest = runner_job(101, 2, 70, 80)
        source = OccupancyReads(selected, [latest], [earlier])
        critical = [{"created": START.timestamp() + 10, "start": START.timestamp() + 60,
                     "hold_start": START.timestamp() + 60, "pool": "macos-arm64"}]
        spike, _ = additional_occupancy(source, [selected], [], critical)
        self.assertEqual([(row["id"], row["attempt"], row["overlap_seconds"]) for row in spike], [(100, 1, 30)])

    def test_failed_run_list_holds_instead_of_scoring_empty_occupancy(self):
        with self.assertRaises(collector.EvidenceError) as caught:
            self.read_occupancy(OccupancyReads(RUN, [], failure="runs"))
        self.assertEqual(caught.exception.reason, "missing_timeline")

    def test_failed_jobs_query_holds_even_for_background_run(self):
        background = {**RUN, "path": ".github/workflows/product-ci.yml"}
        with self.assertRaises(collector.EvidenceError) as caught:
            self.read_occupancy(OccupancyReads(background, [], failure="jobs"))
        self.assertEqual(caught.exception.reason, "missing_timeline")
