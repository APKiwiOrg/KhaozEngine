"""Measure the memory of one process tree, and say when the machine is about to run out of it."""

import os
from pathlib import Path
import signal

# A kernel that has to kill a test can take the runner's service with it. The tree is stopped before that.
RESERVE_MB = 1536


class LinuxTree:
    """Every process of the session that the started process leads."""

    def __init__(self, process):
        self.session = process.pid
        self.kills = self.kernel_kills()

    @staticmethod
    def field(path, name):
        rows = (line.split() for line in Path(path).read_text().splitlines())
        return next((int(row[1]) for row in rows if row[0].rstrip(":") == name), 0)

    def kernel_kills(self):
        return self.field("/proc/vmstat", "oom_kill")

    def free_mb(self):
        return self.field("/proc/meminfo", "MemAvailable") >> 10

    def used_mb(self):
        pages = 0
        for path in Path("/proc").glob("[0-9]*/stat"):
            try:
                fields = path.read_text(errors="replace").rpartition(")")[2].split()
            except OSError:
                continue
            if fields and int(fields[3]) == self.session:
                pages += int(fields[21])
        return pages * os.sysconf("SC_PAGE_SIZE") >> 20

    def killed_by_kernel(self):
        return self.kernel_kills() > self.kills

    def stop(self):
        try:
            os.killpg(self.session, signal.SIGKILL)
        except ProcessLookupError:
            pass


class WindowsTree:
    """A job object, which holds the started process and every child of it."""

    def __init__(self, process):
        import ctypes
        from ctypes import wintypes

        class Limits(ctypes.Structure):
            _fields_ = [("times", ctypes.c_int64 * 2), ("flags", wintypes.DWORD), ("working_set", ctypes.c_size_t * 2),
                        ("processes", wintypes.DWORD), ("affinity", ctypes.c_size_t), ("classes", wintypes.DWORD * 2),
                        ("transfers", ctypes.c_uint64 * 6), ("limits", ctypes.c_size_t * 2),
                        ("process_peak", ctypes.c_size_t), ("job_peak", ctypes.c_size_t)]

        class Status(ctypes.Structure):
            _fields_ = [("length", wintypes.DWORD), ("load", wintypes.DWORD), ("total", ctypes.c_uint64),
                        ("free", ctypes.c_uint64), ("rest", ctypes.c_uint64 * 5)]

        self.ctypes, self.limits, self.status = ctypes, Limits, Status
        self.kernel = ctypes.WinDLL("kernel32", use_last_error=True)
        self.kernel.CreateJobObjectW.restype = wintypes.HANDLE
        self.job = wintypes.HANDLE(self.kernel.CreateJobObjectW(None, None))
        self.process = process
        # Refused for a process that has ended already.
        self.held = self.kernel.AssignProcessToJobObject(self.job, wintypes.HANDLE(int(process._handle)))

    def used_mb(self):
        record = self.limits()
        extended_limit_information = 9
        if not self.kernel.QueryInformationJobObject(self.job, extended_limit_information, self.ctypes.byref(record),
                                                     self.ctypes.sizeof(record), None):
            raise self.ctypes.WinError(self.ctypes.get_last_error())
        return record.job_peak >> 20

    def free_mb(self):
        record = self.status(length=self.ctypes.sizeof(self.status))
        self.kernel.GlobalMemoryStatusEx(self.ctypes.byref(record))
        return record.free >> 20

    def killed_by_kernel(self):
        return False

    def stop(self):
        if self.held:
            self.kernel.TerminateJobObject(self.job, 1)
        else:
            self.process.kill()


Tree = WindowsTree if os.name == "nt" else LinuxTree
