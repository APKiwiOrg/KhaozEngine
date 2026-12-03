using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu;

internal static class TemporalBundledMetal
{
    internal enum Failure
    {
        CurrentLoads, HistoryGathers, FastFootprint, RangeGuard, ReleaseArithmetic, ReleaseGate, UnmodeledControlFlow,
    }

    internal static HashSet<Failure> Inspect(GpuShaderProgram program, string source)
    {
        var failures = new HashSet<Failure>();
        var (decisions, releases) = TemporalArtifactRoles.Work(program);
        bool production = program.Id.StartsWith("temporal.", StringComparison.Ordinal);
        if (decisions == 0 && source.Contains(".gather(", StringComparison.Ordinal))
            failures.Add(Failure.HistoryGathers);

        try
        {
            if (production || decisions != 0)
            {
                var flow = new TemporalMetalReadFlow(source);
                if (production && flow.InspectLockRelease(program.Fragment.EntryPoint, releases) is { } failure)
                    failures.Add(failure);
                if (decisions != 0) InspectReads(flow, failures);
            }
        }
        catch (TemporalMetalReadFlow.UnmodeledStatementException)
        {
            failures.Add(Failure.UnmodeledControlFlow);
        }
        return failures;
    }

    static void InspectReads(TemporalMetalReadFlow flow, HashSet<Failure> failures)
    {
        Match[] current = flow.Calls(@"(?:KeyShadowVisibility|inputs_currentVisibility)_\d+");
        if (current.Length == 0 || current.Any(call => !flow.HasFootprint(call, reads: 9, gathers: 0)))
            failures.Add(Failure.CurrentLoads);

        Match[] previous = flow.Calls(@"(?:PreviousKeyShadowVisibility|inputs_previousVisibility)_\d+");
        Match[] depth = flow.Calls(@"(?:PrevDepth|inputs_surface_previousDepth)_\d+");
        if (previous.Length == 0 || previous.Length != depth.Length
            || previous.Concat(depth).Any(call => !flow.HasFootprint(call, reads: 0, gathers: 4)))
            failures.Add(Failure.HistoryGathers);
        else
        {
            if (previous.Zip(depth).Any(pair => !flow.HasFastFootprint(pair.First, pair.Second)))
                failures.Add(Failure.FastFootprint);
            if (current.Length != previous.Length)
                failures.Add(Failure.CurrentLoads);
            else
            {
                for (int i = 0; i < depth.Length; i++)
                {
                    if (!flow.HasRangeExit(current[i], previous[i], depth[i], HasRangeMargin))
                        failures.Add(Failure.RangeGuard);
                }
            }
        }
    }

    static bool HasRangeMargin(string condition)
    {
        var margin = Regex.Match(condition, @"^if\([^\n]*<=\s*\((?<factor>0\.\d+)f\s*\*");
        return margin.Success && float.Parse(margin.Groups["factor"].Value, CultureInfo.InvariantCulture)
            == 0.1f - 1.220703125e-4f;
    }
}
