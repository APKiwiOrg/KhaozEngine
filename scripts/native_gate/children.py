"""Commands that end, with all they started, before the part that ran them gives the worktree free."""

import contextlib
import os
import signal
import subprocess
import sys
import time

# An interrupted build keeps what is finished. What a command that ended left behind gets no such time.
INTERRUPT = ((signal.SIGINT, 20), (signal.SIGKILL, 10))
CLEAR = ((signal.SIGTERM, 3), (signal.SIGKILL, 10))
# A daemon only serves the other commands, so it has nothing to finish.
AT_ONCE = ((signal.SIGKILL, 10),)


def group_exists(group):
    try:
        os.killpg(group, 0)
    except (ProcessLookupError, PermissionError):  # macOS refuses a signal to a group of ended processes only.
        return False
    return True


def end_groups(groups, signals, reap=lambda: None):
    """Stop process groups and return once nothing is left of them."""
    for number, seconds in signals:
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
    """Runs commands in groups of their own and keeps the part's lock until all of them are gone.

    A keeper process shares the lock and learns of each group. It reads the end of its input when the part ends, also
    when it was killed, and then ends the groups that are left.
    """

    def __init__(self, lock):
        self._keeper = subprocess.Popen([sys.executable, "-B", "-E", "-S", __file__], stdin=subprocess.PIPE, pass_fds=[lock.fileno()],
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
    def run(self, command, daemon=False, **options):
        process = subprocess.Popen(command, start_new_session=True, **options)
        self._tell("daemon" if daemon else "start", process.pid)
        try:
            yield process
        finally:
            end_groups([process.pid], AT_ONCE if daemon else CLEAR if process.poll() is not None else INTERRUPT, process.poll)
            process.wait()
            self._tell("end", process.pid)


def keep():
    left = {}
    for line in sys.stdin:
        action, group = line.split()
        if action == "end":
            left.pop(int(group), None)
        else:
            left[int(group)] = action
    end_groups([group for group, action in left.items() if action == "daemon"], AT_ONCE)
    end_groups([group for group, action in left.items() if action == "start"], INTERRUPT)


if __name__ == "__main__":
    keep()
