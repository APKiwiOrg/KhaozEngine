"""Render the bounded evidence summaries that accompany the machine receipt."""


def bar_status_text(bar):
    parts = [bar["status"]]
    if "package_smoke" in bar:
        parts.append(f"Package and smoke {bar['package_smoke']['status']}, PR timing {bar['pr_timing']['status']}")
    if "build_scope" in bar:
        parts.append("Exact packaged probe-enabled Release build. Probe-free shipping equivalent unmeasured.")
    return "<br>".join(parts)


def markdown_table(headings, rows):
    return "\n".join("| " + " | ".join(map(str, row)) + " |"
                     for row in (headings, ["---"] * len(headings), *rows))


def cost_summaries(receipt, workload):
    for run_id, run in receipt["runs"].items():
        campaign = run["campaign"]
        if not campaign or campaign["workload"] != workload:
            continue
        for artifact in run["artifacts"].values():
            if "scoring_summary" in artifact:
                host = f"{campaign['host']} w{campaign['window']} ({run_id})"
                yield host, campaign, artifact["scoring_summary"]


def physics_summary(receipt):
    rows = [(host, campaign["determinism"], case, f"{row['medianRatio']:.3f}x", f"{row['p95Ratio']:.3f}x")
            for host, campaign, summary in cost_summaries(receipt, "physics") for case, row in summary.items()]
    if not rows:
        return ""
    return ("\n## Probe-free physics tick score\n\n"
            + markdown_table(("Host, window, run", "Determinism", "Case", "Median / Bepu", "p95 / Bepu"), rows) + "\n")


def cloth_summary(receipt):
    def pair(metrics, scale=1):
        return f"{metrics['median'] / scale:g} / {metrics['p95'] / scale:g}" if metrics else "Unmeasured"

    rows = []
    for host, _, summary in cost_summaries(receipt, "cloth"):
        for phase, score in summary["rungs"]["32"]["phases"].items():
            coverage = score["attributionCoverage"]
            allocation = score["managedBytes"].get("mixed", {})
            rows.append((host, phase, score["accepted"], len(score["refused"]), len(score["referenceEndpointExclusions"]),
                         coverage.get("attributable", 0), coverage.get("refused", 0), coverage.get("missing", 0),
                         pair(score["addedCallerCpuNanoseconds"], 1e6),
                         pair(score["marginalCallerCpuNanoseconds"], 1e6),
                         pair(allocation.get("callerManagedBytes")), pair(allocation.get("processManagedBytes"))))
    if not rows:
        return ""
    return ("\n## Cloth at 32 wearers\n\n"
            "CPU and allocation use paired scoring-accepted frames only. CPU is caller thread time. "
            "The JSON also retains body-only and full-fallback allocation distributions.\n\n"
            + markdown_table(("Host, window, run", "Hz/phase", "Accepted", "Refused", "Reference exclusions",
                              "Attributable", "Attribution refused", "Missing paired proof",
                              "Added CPU ms median / p95", "Marginal CPU ms median / p95",
                              "Caller bytes median / p95", "Process bytes median / p95"), rows) + "\n\n"
            "Complete preparation CPU proof still needs renderer submission and full participating-thread CPU. "
            "Vendor attribution covers identified scopes. T4 GPU execution remains for the renderer gate.\n")


def pr_summary(result):
    if "s0_terminal_queue_estimate_seconds" not in result:
        return ""
    estimate = result["s0_terminal_queue_estimate_seconds"]
    bound = result.get("attributed_upper_bound_seconds")
    rows = [
        ("S0 terminal-queue estimate", f"{estimate:g} s"),
        ("Conservative upper bound with observed baseline job durations",
         f"{bound:g} s" if bound is not None else "Unproven"),
    ]
    for field, label in (
        ("raw_wall_seconds", "Observed PR check span"),
        ("baseline_window_seconds", "Observed baseline-only span"),
        ("terminal_queue_overlap_seconds", "Observed terminal baseline queue overlap"),
        ("other_baseline_queue_overlap_seconds", "Observed other baseline queue overlap"),
    ):
        if field in result:
            rows.append((label, f"{result[field]:g} s"))
    return "\n## PR wall-time attribution\n\n" + markdown_table(("Measure", "Result"), rows) + "\n"
