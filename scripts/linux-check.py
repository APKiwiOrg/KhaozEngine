#!/usr/bin/env python3
"""Push this branch and start its hosted Linux or Windows check when runners have room."""

import argparse
import re
import subprocess
import sys
import time


JOB_LIMIT = 40
WAIT_SECONDS = 20 * 60
POLL_SECONDS = 60
READ_SECONDS = 60


def read(*command):
    return subprocess.check_output(command, text=True, timeout=READ_SECONDS).strip()


def pushed(head, ref):
    return f"{head}\t{ref}" in read("git", "ls-remote", "origin", ref).splitlines()


def running_jobs(repo):
    actions = f"repos/{repo}/actions"
    runs = read("gh", "api", f"{actions}/runs?status=in_progress&per_page=100",
                "--paginate", "--jq", ".workflow_runs[].id")
    jobs_filter = '[.jobs[] | select(.status == "in_progress" and (.labels | index("self-hosted") | not))] | length'
    return sum(
        int(count)
        for run in runs.splitlines()
        for count in read("gh", "api", f"{actions}/runs/{int(run)}/jobs?per_page=100",
                          "--paginate", "--jq", jobs_filter).splitlines()
    )


def dispatch(pause, now, tooling, windows):
    symbolic = subprocess.run(["git", "symbolic-ref", "--quiet", "HEAD"],
                              capture_output=True, text=True, check=False)
    ref = symbolic.stdout.strip()
    if symbolic.returncode or not ref.startswith("refs/heads/") or ref == "refs/heads/main":
        raise ValueError("Switch to a branch other than main")
    if read("git", "status", "--porcelain", "--untracked-files=all"):
        raise ValueError("Commit your changes first")

    origin = read("git", "config", "--get", "remote.origin.url")
    destination = re.fullmatch(r"(?:https://github\.com/|git@github\.com:|ssh://git@github\.com/)"
                               r"([\w.-]+/[\w.-]+)", origin.removesuffix(".git"))
    if not destination:
        raise ValueError("Set origin to a GitHub repository")
    repo = destination[1]
    head = read("git", "rev-parse", "HEAD")
    if not pushed(head, ref):
        subprocess.run(["git", "push", "origin", f"HEAD:{ref}"], check=True)

    deadline = now() + WAIT_SECONDS
    while (jobs := running_jobs(repo)) >= JOB_LIMIT:
        remaining = deadline - now()
        if remaining <= 0:
            check = 'Windows' if windows else 'Linux'
            print(f"{jobs} hosted jobs are running. No {check} check started.", file=sys.stderr)
            return 75
        print(f"{jobs} hosted jobs are running. Waiting for fewer than {JOB_LIMIT}.", flush=True)
        pause(min(POLL_SECONDS, remaining))

    if not pushed(head, ref):
        raise ValueError(f"The branch on GitHub is no longer at {head}")
    command = ["gh", "workflow", "run", "linux-check.yml", "--repo", repo,
               "--ref", ref.removeprefix("refs/heads/")]
    if tooling:
        command.extend(["-f", "tooling-only=true"])
    if windows:
        command.extend(["-f", f"windows={windows}"])
    subprocess.run(command, check=True)
    print(f"Asked for {head}, so check that the run shows it.")
    print("Put this run on the live tile with status_watch and end the turn.")
    return 0


def main(pause=time.sleep, now=time.monotonic, *, tooling=False, windows=None):
    check = 'Windows' if windows else 'Linux'
    try:
        return dispatch(pause, now, tooling, windows)
    except subprocess.CalledProcessError as error:
        print(f"{' '.join(error.cmd[:2])} failed (exit {error.returncode}). No {check} check started.",
              file=sys.stderr)
    except (OSError, subprocess.TimeoutExpired, ValueError) as error:
        print(f"{error}. No {check} check started.", file=sys.stderr)
    return 1


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--tooling", action="store_true", help="run only the tooling fixtures")
    mode.add_argument("--windows", choices=("native", "managed"), help="run only the selected Windows check")
    args = parser.parse_args()
    sys.exit(main(tooling=args.tooling, windows=args.windows))
