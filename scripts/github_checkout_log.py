"""Read the checked-out commit from a pinned checkout action's log."""

import re


def job_log_rows(log):
    rows = []
    for line in log.splitlines():
        record = re.fullmatch(r"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?Z (.*)", line)
        if record:
            rows.append(record[1])
    return rows


def checkout_log_sha(rows, checkout_step, repository, next_step=None, git="/usr/bin/git"):
    starts = [index for index, row in enumerate(rows) if row == f"##[group]{checkout_step}"]
    if len(starts) != 1:
        return None
    start = starts[0]
    end = next((index for index in range(start + 1, len(rows)) if rows[index].startswith("##[group]Run ")), None)
    if end is None or (next_step is not None and rows[end] != f"##[group]{next_step}"):
        return None
    checkout = rows[start + 1:end]
    if f"Syncing repository: {repository}" not in checkout:
        return None
    values = [checkout[index + 1] for index in range(len(checkout) - 1)
              if checkout[index] == f"[command]{git} log -1 --format=%H"]
    if len(values) == 1 and re.fullmatch(r"[0-9a-f]{40}", values[0]):
        return values[0]
    return None
