using System;
using System.Collections.Generic;

namespace KhaozEngine.Tests.Gpu;

// Original is the first production gate: it also distrusted the followed and band marks (mask 3) and kept the lock
// rule, so the gate study can regenerate that gate's row.
public enum TemporalDetailGate { Production, Narrower, Wider, Original, MarksOnly }

/// <summary>Selects bundled temporal detail gate variants for diagnostic comparisons.</summary>
internal static class TemporalDetailGateVariants
{
    // Test-process selection reaches every fixture and resolve-only rig. No engine setting is added.
    internal static TemporalDetailGate Selected => Enum.TryParse<TemporalDetailGate>(
        Environment.GetEnvironmentVariable("KE_TEMPORAL_DETAIL_TEST_GATE"), out var gate) ? gate : TemporalDetailGate.Production;

    internal static IEnumerable<TemporalDetailGate> ReportGates
    {
        get
        {
            string? selection = Environment.GetEnvironmentVariable("KE_TEMPORAL_DETAIL_REPORT_GATES");
            if (selection is null) return Enum.GetValues<TemporalDetailGate>();
            return Array.ConvertAll(selection.Split(','), Enum.Parse<TemporalDetailGate>);
        }
    }

}
