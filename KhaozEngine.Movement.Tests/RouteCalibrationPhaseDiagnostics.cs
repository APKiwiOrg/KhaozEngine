using System;
using System.Collections.Generic;
using System.Globalization;
using KhaozEngine.Navigation;

namespace KhaozEngine.Tests.Movement;

public sealed partial class RouteCalibrationDiagnosticsTests
{
    void ReportPhases<TClock>(List<string> invalidWindows) where TClock : struct, ISampleClock
    {
        var fixture = RouteCalibrationFixture.LongReconstruction();
        using var pool = fixture.CreatePool();
        foreach (var slice in RouteCalibrationPhases.Reconstruction)
        {
            var window = MeasureWindow(1,
                samples => RunReconstruction<UntimedClock>(fixture, pool, slice, samples),
                samples => RunReconstruction<TClock>(fixture, pool, slice, samples));
            ReportPhase(slice.Phase.ToString(), slice.Phase.ToString(), slice.Units, 1, window);
        }

        void ReportPhase(string name, string kind, int units, int samplesPerBatch, SampleWindow window)
        {
            string key = $"name={name} mode=phase";
            string? rawTicks = TClock.IsTimed ? string.Join(",", window.Samples) : null;
            string timing = TClock.IsTimed ? TimingFields(window.Samples) : "";
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{key} kind={kind} units_per_sample={units} samples_per_batch={samplesPerBatch} " +
                $"{timing}{window.ValidityFields()} units={kind}={units * samplesPerBatch}"));
            if (rawTicks is not null)
                output.WriteLine($"{key} raw_ticks={rawTicks}");
            if (!window.IsValid && !TClock.IsTimed)
                invalidWindows.Add(name);
        }
    }

    static void RunReconstruction<TClock>(RouteCalibrationFixture fixture, PathPlanWorkspaces pool,
        RouteCalibrationPhases.ReconstructionSlice slice, Span<long> samples) where TClock : struct, ISampleClock
    {
        using var request = fixture.BeginGrid(pool);
        slice.Prepare(request);
        var budget = slice.Budget;
        long prior = request.WorkSpent;
        long start = TClock.GetTimestamp();
        request.Advance(budget);
        long end = TClock.GetTimestamp();
        samples[0] = end - start;

        if (request.NextPhaseForTests != slice.Next || request.WorkSpent - prior != slice.Units)
            throw new InvalidOperationException($"The {slice.Phase} advance did not spend exactly its phase.");
    }
}
