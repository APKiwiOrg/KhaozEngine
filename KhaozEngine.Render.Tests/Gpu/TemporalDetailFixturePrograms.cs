using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Tests.Gpu;

internal static class TemporalDetailFixturePrograms
{
    internal const string Prefix = "temporalDetailFixture.";
    internal static GpuShaderBundle Bundle { get; } = GpuShaderBundle.FromAssembly(typeof(TemporalDetailFixturePrograms).Assembly);

    internal static GpuShaderProgram Get(string pass, string variant = "") => Bundle.Get(Prefix + pass, variant);

    internal static TemporalProgramResolver ForGate(TemporalDetailGate gate) =>
        (role, usesVisibility) => GateChoice(role, usesVisibility, gate);

    internal static TemporalProgramChoice? GateChoice(TemporalProgramRole role, bool usesVisibility, TemporalDetailGate gate)
    {
        string variant = GateVariant(gate);
        if (role == TemporalProgramRole.DetailTransport) return new(Get("transport", variant), usesVisibility);
        if (variant.Length == 0) return null;
        string? pass = role switch
        {
            TemporalProgramRole.DetailClassify => "classify",
            TemporalProgramRole.DetailClassifyStore => "classify-store",
            TemporalProgramRole.DetailResolve => "resolve",
            TemporalProgramRole.DetailDebug => "debug",
            TemporalProgramRole.DetailProbe => "probe",
            _ => null,
        };
        return pass is null ? null : new(Get(pass, variant), usesVisibility);
    }

    internal static string GateVariant(TemporalDetailGate gate)
    {
        if (gate == TemporalDetailGate.Production) gate = TemporalDetailGateVariants.Selected;
        return gate switch
        {
            TemporalDetailGate.Production => "",
            TemporalDetailGate.Narrower => "narrower",
            TemporalDetailGate.Wider => "wider",
            TemporalDetailGate.Original => "original",
            TemporalDetailGate.MarksOnly => "marks-only",
            _ => throw new ArgumentOutOfRangeException(nameof(gate)),
        };
    }

    internal static TemporalProgramChoice? Nearest(TemporalProgramRole role, bool usesVisibility) =>
        role == TemporalProgramRole.DetailResolve ? new(Get("resolve", "nearest"), usesVisibility)
            : GateChoice(role, usesVisibility, TemporalDetailGate.Production);

    internal static TemporalProgramChoice? Markers(TemporalProgramRole role, bool usesVisibility) =>
        role == TemporalProgramRole.DetailResolve ? new(Get("resolve", "markers"), usesVisibility) : null;

    static string? AccumulationPass(TemporalProgramRole role) => role switch
    {
        TemporalProgramRole.Resolve => "resolve",
        TemporalProgramRole.Accumulate => "accumulate",
        TemporalProgramRole.AccumulateDisplay => "accumulate-display",
        _ => null,
    };

    internal static TemporalProgramResolver VisibilityPaths(string variant) => (role, _) =>
        AccumulationPass(role) is { } pass ? new(Get("paths-" + pass, variant), UsesVisibility: true) : null;

    internal static TemporalProgramChoice? NoCheck(TemporalProgramRole role, bool usesVisibility) =>
        usesVisibility && AccumulationPass(role) is not null ? TemporalProgramChoice.Get(role, usesVisibility: false) : null;

    internal static TemporalProgramChoice? NoBarriers(TemporalProgramRole role, bool _) =>
        AccumulationPass(role) is { } pass ? new(Get("no-barriers-" + pass), UsesVisibility: false) : null;

    internal static TemporalProgramChoice? NoShimmerGate(TemporalProgramRole role, bool usesVisibility)
    {
        string? pass = role == TemporalProgramRole.Debug ? "debug" : AccumulationPass(role);
        return usesVisibility && pass is not null ? new(Get("shimmer-" + pass), UsesVisibility: true) : null;
    }
}
