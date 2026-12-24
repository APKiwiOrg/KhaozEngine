"""Check that a native stack names the right place of a crash."""

import os
from pathlib import Path
import resource
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import vulkan_crash_stack
from vulkan_crash_stack import WITH_DUMPS, crashing_frames, dumps_in, library_events, place, unloaded_code

LOADED = """\
     77:	file=libGLX_nvidia.so.0 [0];  dynamically loaded by /opt/libvulkan.so.1 [0]
     77:	file=libGLX_nvidia.so.0 [0];  generating link map
     77:	  dynamic: 0x00007f0000100e00  base: 0x00007f0000100000   size: 0x0000000000002000
     77:	    entry: 0x00007f0000100040  phdr: 0x00007f0000100040  phnum:                  9
     77:	calling init: /usr/lib/x86_64-linux-gnu/libGLX_nvidia.so.0
"""
UNLOADED = """\
     77:	calling fini: /usr/lib/x86_64-linux-gnu/libGLX_nvidia.so.0 [0]
     77:	file=/usr/lib/x86_64-linux-gnu/libGLX_nvidia.so.0 [0];  destroying link map
"""
IN_DRIVER = 0x00007F0000100123


def stack(*frames):
    return "\n".join(["[New LWP 77]", "== crashing thread", *frames, "== registers", "rip 0x1", "== every thread",
                      "#0  0x00007f0000300000 in vkDestroyInstance () from /opt/libvulkan.so.1"])


class PlaceTests(unittest.TestCase):
    def test_the_call_that_destroys_the_instance_is_named_through_the_drivers_own_frames(self):
        text = stack(f"#0  {IN_DRIVER:#018x} in ?? () from /usr/lib/x86_64-linux-gnu/libGLX_nvidia.so.0",
                     "#1  0x00007f0000200010 in vkDestroyInstance () from /opt/libvulkan.so.1",
                     "#2  0x00007f0000400000 in ?? ()")
        self.assertEqual("vkDestroyInstance", place(crashing_frames(text), library_events(LOADED.splitlines())))

    def test_code_of_a_library_that_left_the_process_is_named_with_its_offset(self):
        frames = crashing_frames(stack(f"#0  {IN_DRIVER:#018x} in ?? ()"))
        self.assertEqual("unloaded code: libGLX_nvidia.so.0+0x123",
                         place(frames, library_events((LOADED + UNLOADED).splitlines())))

    def test_a_library_that_came_back_is_not_unloaded_code(self):
        events = library_events((LOADED + UNLOADED + LOADED).splitlines())
        self.assertEqual("other", place(crashing_frames(stack(f"#0  {IN_DRIVER:#018x} in ?? ()")), events))
        self.assertIsNone(unloaded_code(IN_DRIVER + 0x2000, library_events((LOADED + UNLOADED).splitlines())))

    def test_another_thread_in_the_call_does_not_decide_the_place(self):
        self.assertEqual("other", place(crashing_frames(stack("#0  0x00007f0000500000 in raise () from /lib/libc.so.6")), []))

    def test_the_crash_lies_below_the_runtimes_signal_handler(self):
        frames = crashing_frames(stack("#0  0x00007f0000500000 in abort () from /lib/libc.so.6",
                                       "#1  <signal handler called>", f"#2  {IN_DRIVER:#018x} in ?? ()"))
        self.assertEqual(f"{IN_DRIVER:#018x}", frames[0][0])

    def test_a_stack_that_could_not_be_read_leaves_the_place_open(self):
        self.assertEqual("unknown", place(crashing_frames(""), library_events((LOADED + UNLOADED).splitlines())))


class CorePatternTests(unittest.TestCase):
    def test_the_machines_core_pattern_comes_back_after_a_failed_run(self):
        with tempfile.TemporaryDirectory() as folder:
            pattern = Path(folder) / "core_pattern"
            pattern.write_bytes(b"|/usr/share/apport/apport -p%p\n")
            write = lambda command, input: Path(command[1]).write_bytes(input)
            with patch.object(vulkan_crash_stack, "CORE_PATTERN", pattern), patch.object(vulkan_crash_stack, "sudo", write):
                with self.assertRaises(KeyError), dumps_in("/tmp/dumps"):
                    self.assertEqual(b"/tmp/dumps/core.%s.%p.%E", pattern.read_bytes())
                    raise KeyError
            self.assertEqual(b"|/usr/share/apport/apport -p%p\n", pattern.read_bytes())

    def test_a_machine_that_refuses_the_core_pattern_still_runs_the_test(self):
        with tempfile.TemporaryDirectory() as folder:
            pattern = Path(folder) / "core_pattern"
            pattern.write_bytes(b"core")
            refused = subprocess.CalledProcessError(1, "sudo")
            with patch.object(vulkan_crash_stack, "CORE_PATTERN", pattern), \
                    patch.object(vulkan_crash_stack, "sudo", side_effect=refused), dumps_in("/tmp/dumps") as problem:
                self.assertIsNotNone(problem)

    def test_a_machine_that_limits_core_dumps_is_asked_for_more_and_runs_the_test_either_way(self):
        program = "import os, resource; print(os.getpid(), resource.getrlimit(resource.RLIMIT_CORE)[0])"
        for hard, refused in ((0, 1), (4096, 1), (4096, 0)):
            with self.subTest(hard=hard, refused=refused), tempfile.TemporaryDirectory() as folder:
                sudo = Path(folder) / "sudo"
                sudo.write_text(f'#!/bin/sh\nprintf %s "$*" > "{folder}/asked"\nexit {refused}\n')
                sudo.chmod(0o755)
                done = subprocess.run([*WITH_DUMPS, sys.executable, "-c", program], capture_output=True, text=True,
                                      env={**os.environ, "PATH": f"{folder}:{os.environ['PATH']}"},
                                      preexec_fn=lambda: resource.setrlimit(resource.RLIMIT_CORE, (0, hard)))
                process, soft = done.stdout.split()
                self.assertEqual(f"-n prlimit --pid {process} --core=unlimited:unlimited",
                                 (Path(folder) / "asked").read_text())
                self.assertEqual(hard if refused else 0, int(soft))


if __name__ == "__main__":
    unittest.main()
