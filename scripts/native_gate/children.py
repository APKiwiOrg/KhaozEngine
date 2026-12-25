"""Commands that end with the part that started them, with all they started themselves, however that part ends."""

import contextlib
import os
import signal
import subprocess
import sys
import time

# Interrupted builds keep what is finished. Whatever ignores that is killed.
PATIENCE = ((signal.SIGINT, 20), (signal.SIGKILL, 10))


def group_exists(group):
    try:
        os.killpg(group, 0)
    except (ProcessLookupError, PermissionError):  # macOS refuses a signal to a group of ended processes only.
        return False
    return True


def end_groups(groups, reap=lambda: None):
    """Stop process groups and return once nothing is left of them."""
    for number, seconds in PATIENCE:
        for group in filter(group_exists, groups):
            with contextlib.suppress(ProcessLookupError, PermissionError):
                os.killpg(group, number)
        deadline = time.monotonic() + seconds
        while time.monotonic() < deadline:
            reap()
            if not any(map(group_exists, groups)):
                return
            time.sleep(0.02)


class Children:
    """Runs commands in groups of their own and keeps the part's locks until all of them are gone.

    A keeper process shares the locks and learns of each group. It reads the end of its input when the part ends,
    and then ends the groups that are left. So a killed part never leaves a build behind that a new one would meet.
    """

    def __init__(self, locks):
        descriptors = [file.fileno() for file in locks]
        self._keeper = subprocess.Popen([sys.executable, "-B", __file__], stdin=subprocess.PIPE, pass_fds=descriptors,
                                        start_new_session=True)

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self._keeper.stdin.close()
        self._keeper.wait()

    def _tell(self, action, group):
        # One short write to a pipe stays whole beside those of other threads.
        os.write(self._keeper.stdin.fileno(), f"{action} {group}\n".encode())

    @contextlib.contextmanager
    def run(self, command, **options):
        process = subprocess.Popen(command, start_new_session=True, **options)
        self._tell("start", process.pid)
        try:
            yield process
        finally:
            if process.poll() is None:
                end_groups([process.pid], process.poll)
                process.wait()
            self._tell("end", process.pid)


def keep():
    groups = set()
    for line in sys.stdin:
        action, group = line.split()
        (groups.add if action == "start" else groups.discard)(int(group))
    end_groups(groups)


if __name__ == "__main__":
    keep()
