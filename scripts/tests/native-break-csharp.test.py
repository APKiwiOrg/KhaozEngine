#!/usr/bin/env python3
"""Exercise the break runner on faults that take care with processes, files and test results."""

import unittest

from native_break_csharp_sample import FIRST, SampleCase, fault, row_fault

# Each list runs in order in one runner.
LISTS = [
    [
        (FIRST, "caught"),
        (row_fault("bundle", "rows[0]", "rows[1]", "Resources_are_usable"), "caught"),
        (row_fault("diagnostic", "rows[0]", "rows[1]", "Bad_input"), "unclear"),
        (row_fault("native-query", "rows[0]", "rows[1]", "Native_query"), "caught"),
        (row_fault("join", "rows[0]", "rows[1]", "Worker_finishes"), "caught"),
        (row_fault("only-first", "rows[0]", "rows[1]", "First_is_first", "Last_is_last"), "caught"),
    ],
    [
        (row_fault("printed", "Unused() => 1", "Unused() => 2", "Output_is_not_a_crash"), "survived"),
        (row_fault("separate", "Unused() => 1", "Unused() => 2", "A_fresh_process", "~Another_process"), "survived"),
        (row_fault("mapped", "Unused() => 1", "Unused() => 2", "Caller_is_mapped"), "survived"),
        (fault("different-row", "Rows.Tests/RowTests.cs", "InlineData(3)", "InlineData(4)", "Identified"), "unclear"),
        (row_fault("FOLD", "rows[0]", "rows[1]", "First_is_first"), "caught"),
        (row_fault("fold", "rows[0]", "rows[1]", "First_is_first"), "caught"),
    ],
    [
        (row_fault("writes", "rows[0]", "rows[1]", "Prepare"), "caught"),
        (row_fault("clean", "Unused() => 1", "Unused() => 2", "Starts_clean"), "survived"),
        (row_fault("order", "Unused() => 1", "Unused() => 2", "Requires_prepare"), "unclear"),
    ],
    [
        *((row_fault(name, "Unused() => 1", "Unused() => 2", "Exclusive"), "survived")
          for name in ("one", "two", "three")),
        *((row_fault(name, "rows[0]", "rows[1]", "First_is_first", name), "unclear")
          for name in ("Failing", "Absent")),
    ],
]


class CSharpRuns(SampleCase):
    def test_every_fault_gets_its_outcome_and_the_tree_stays_as_it_was(self):
        output = self.check_outcomes(*LISTS)
        with self.subTest(fault="diagnostic"):
            evidence = next(line for line in output.splitlines() if " diagnostic: " in line)
            self.assertIn("System.IO.InvalidDataException", evidence)
            self.assertIn("missing row 109", evidence)
            self.assertIn("at Rows.Tests.RowTests.Bad_input()", evidence)
        evidence = next(line for line in output.splitlines() if " only-first: " in line)
        self.assertIn("First_is_first [pass, fail, pass, fail]", evidence)
        self.assertIn("Last_is_last [pass, pass, pass, pass] did not fail", evidence)


if __name__ == "__main__":
    unittest.main()
