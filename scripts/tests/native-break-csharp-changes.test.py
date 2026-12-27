#!/usr/bin/env python3
"""Exercise the break runner on changes of C# source that the compiler carries into other projects, or refuses."""

import unittest

from native_break_csharp_sample import SampleCase, fault, row_fault

STOPS = ("=> rows[0];", "{ System.Environment.Exit(0); return 0; }", "First_is_first")
LISTS = [
    [
        # Only the second row of the theory can see this one.
        (row_fault("width-stops-at-four", "columns * 2", "System.Math.Min(columns * 2, 4)",
                   "~Width_is_double(columns: 3"), "caught"),
        # The compiler puts these four into the projects that use them.
        (row_fault("limit-is-five", "Limit = 4", "Limit = 5", "Limit_is_four"), "caught"),
        (row_fault("limit-is-five-on-a-board", "Limit = 4", "Limit = 5", "Limit_is_one_more_on_a_board"), "caught"),
        (row_fault("hidden-is-eight", "Hidden = 7", "Hidden = 8", "Hidden_is_seven"), "caught"),
        (row_fault("step-is-three", "step = 2", "step = 3", "Step_is_two"), "caught"),
    ],
    [
        (fault("stride-is-four", "Rows/Strides.cs", "3", "4", "Stride_is_three_on_a_board"), "caught"),
        (row_fault("crash-as-expected", *STOPS, expect="crash"), "caught"),
        (row_fault("limit-is-five-everywhere", "Limit = 4", "Limit = 5", "Limit_is_the_same_everywhere"), "survived"),
        (row_fault("width-is-long", "int Width(int columns)", "long Width(long columns)", "Width_is_double"), "survived"),
        (row_fault("last-takes-more", "rows.Length > 0", "rows.Length > 1", "Last_is_last"), "survived"),
    ],
    [
        (row_fault("unused-is-two", "Unused() => 1", "Unused() => 2", "First_is_first"), "survived"),
        (row_fault("another-comment", "The first of the rows.", "The row that comes first.", "First_is_first"),
         "same code"),
        (row_fault("first-is-text", "rows[0]", '"text"', "First_is_first"), "not built"),
        (row_fault("last-of-text", "Last(int[] rows)", "Last(string rows)", "Last_is_last"), "not built"),
        (row_fault("first-ends-the-host", *STOPS), "unclear"),
    ],
]


class SourceChanges(SampleCase):
    def test_every_change_of_source_gets_its_outcome(self):
        self.check_outcomes(*LISTS)


if __name__ == "__main__":
    unittest.main()
