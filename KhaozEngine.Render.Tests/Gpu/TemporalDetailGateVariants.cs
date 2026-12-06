using System;
using System.Collections.Generic;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Tests.Gpu;

// Original is the first production gate: it also distrusted the followed and band marks (mask 3) and kept the lock
// rule, so the gate study can regenerate that gate's row.
public enum TemporalDetailGate { Production, Narrower, Wider, Original, MarksOnly }

/// <summary>Diagnostic interventions in the test source seam. The shipped gate and setting stay unchanged.</summary>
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

    internal static string Rewrite(string source, TemporalDetailGate gate)
    {
        if (gate == TemporalDetailGate.Production) gate = Selected;
        if (gate == TemporalDetailGate.Production || !source.Contains(FrozenTemporalDetailSource.GateGlsl, StringComparison.Ordinal))
            return source;
        string replacement = gate switch
        {
            TemporalDetailGate.Narrower => FrozenTemporalDetailSource.GateGlsl
                .Replace($"const uint distrustMask = {TemporalDetailMath.DistrustMask}u;", "const uint distrustMask = 1u;", StringComparison.Ordinal)
                .Replace(" && !(locked && motion <= ShimmerStillPixels)", "", StringComparison.Ordinal),
            TemporalDetailGate.Original => FrozenTemporalDetailSource.GateGlsl
                .Replace($"const uint distrustMask = {TemporalDetailMath.DistrustMask}u;", "const uint distrustMask = 3u;", StringComparison.Ordinal),
            TemporalDetailGate.MarksOnly => FrozenTemporalDetailSource.GateGlsl
                .Replace($"const uint distrustMask = {TemporalDetailMath.DistrustMask}u;", "const uint distrustMask = 3u;", StringComparison.Ordinal)
                .Replace(" && !(locked && motion <= ShimmerStillPixels)", "", StringComparison.Ordinal),
            TemporalDetailGate.Wider => FrozenTemporalDetailSource.GateGlsl
                .Replace($"const uint distrustMask = {TemporalDetailMath.DistrustMask}u;", "const uint distrustMask = 31u;", StringComparison.Ordinal),
            _ => throw new ArgumentOutOfRangeException(nameof(gate)),
        };
        return source.Replace(FrozenTemporalDetailSource.GateGlsl, replacement, StringComparison.Ordinal);
    }
}
