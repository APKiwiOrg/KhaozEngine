using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D.Internal;

internal enum TemporalProgramRole
{
    Resolve,
    Prepare,
    Accumulate,
    AccumulateDisplay,
    DepthStore,
    Debug,
    Probe,
    Sharpen,
}

internal delegate TemporalProgramChoice? TemporalProgramResolver(TemporalProgramRole role, bool usesVisibility);

internal readonly record struct TemporalProgramChoice(GpuShaderProgram Program, bool UsesVisibility)
{
    internal static TemporalProgramChoice Get(TemporalProgramRole role, bool usesVisibility = false)
    {
        (string id, bool paired) = role switch
        {
            TemporalProgramRole.Resolve => ("temporal.resolve", true),
            TemporalProgramRole.Prepare => ("temporal.prepare", false),
            TemporalProgramRole.Accumulate => ("temporal.accumulate", true),
            TemporalProgramRole.AccumulateDisplay => ("temporal.accumulate-display", true),
            TemporalProgramRole.DepthStore => ("temporal.depth-store", false),
            TemporalProgramRole.Debug => ("temporal.debug", true),
            TemporalProgramRole.Probe => ("temporal.probe", true),
            TemporalProgramRole.Sharpen => ("temporal.sharpen", false),
            _ => throw new ArgumentOutOfRangeException(nameof(role)),
        };
        return new(Render3DShaderBundle.Get(id, paired ? usesVisibility ? "checked" : "certified" : ""), usesVisibility);
    }
}

internal readonly record struct TemporalPrograms(
    IGpuDevice Device, Func<string, string>? LegacyRewrite, TemporalProgramResolver? ResolveOverride)
{
    internal TemporalVisibilityPipelinePair CreatePair(TemporalProgramRole role, Func<TemporalResolvePrecision, string> legacy,
        IGpuResourceLayout[] checkedLayouts, IGpuResourceLayout[] certifiedLayouts, GpuOutputDescription outputs)
    {
        if (LegacyRewrite is { } rewrite)
            return TemporalVisibilityPipelinePair.CreateLegacy(Device, legacy(TemporalResolvePrecisionPolicy.For(Device)),
                rewrite, checkedLayouts, certifiedLayouts, outputs);

        return new TemporalVisibilityPipelinePair(Device.Factory, Select(role, true), Select(role, false),
            checkedLayouts, certifiedLayouts, outputs);
    }

    internal IGpuShaderSet CreateFixed(TemporalProgramRole role, string legacy, out GpuShaderProgram? program)
    {
        if (LegacyRewrite is { } rewrite)
        {
            program = null;
            return Device.Factory.CreateShadersFromSpirv(ShaderSources.FullscreenVert,
                TemporalVisibilityGatherPolicy.ForBackend(rewrite(legacy), Device.Backend));
        }
        program = Select(role, false).Program;
        return Device.Factory.CreateShaders(program);
    }

    TemporalProgramChoice Select(TemporalProgramRole role, bool usesVisibility) =>
        ResolveOverride?.Invoke(role, usesVisibility) ?? TemporalProgramChoice.Get(role, usesVisibility);
}
