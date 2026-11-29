using System;
using KhaozEngine.Render3D;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

/// <summary>One asserted moving-protocol cell per line, in the form the hosted run's reader parses.</summary>
internal static class TemporalModeReport
{
    internal static void Cell(ITestOutputHelper output, string family, string cell, TemporalHistoryDetail detail,
        double value, double? bound) => output.WriteLine(FormattableString.Invariant(
            $"REPORT|{family}|{TemporalDetailGateVariants.Selected}|{cell}|{detail}={value:R}|bound={bound:R}"));
}
