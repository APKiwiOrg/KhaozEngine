using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;
using D = KhaozEngine.Tests.Gpu.TemporalVisibilityFrozenDClosure;

namespace KhaozEngine.Tests.Gpu;

// Install before the scene's first resolve. The scene owns and disposes the renderer as usual.
internal static class TemporalTestResolve
{
    internal static void Install(TemporalFixture fx, Func<string, string> rewrite,
        TemporalDetailStores detailStores = TemporalDetailStores.Folded)
    {
        Assert.Null(fx.Scene.TemporalResolveRendererForTests);
        fx.Scene.InstallTemporalResolveForTests(rewrite, detailStores);
    }

    internal static void Install(TemporalFixture fx, TemporalProgramResolver resolver,
        TemporalDetailStores detailStores = TemporalDetailStores.Folded)
    {
        Assert.Null(fx.Scene.TemporalResolveRendererForTests);
        fx.Scene.InstallTemporalResolveForTests(resolver, detailStores);
    }

    internal static TemporalProgramChoice? ForceChecked(TemporalProgramRole role, bool usesVisibility) =>
        !usesVisibility && role is TemporalProgramRole.Resolve or TemporalProgramRole.Accumulate
            or TemporalProgramRole.AccumulateDisplay or TemporalProgramRole.Debug or TemporalProgramRole.Probe
            ? TemporalProgramChoice.Get(role, usesVisibility: true) : null;

    internal static TemporalProgramResolver FrozenOrdered(IGpuDevice device) => Frozen(device, D.Lock.Ordered);

    internal static TemporalProgramResolver FrozenPrecise(IGpuDevice device) => Frozen(device, D.Lock.Precise);

    internal static TemporalProgramResolver Frozen(IGpuDevice device, D.Lock release, bool precisionFloor = false,
        bool neverReleases = false) => (role, _) =>
    {
        D.Role? frozenRole = role switch
        {
            TemporalProgramRole.Resolve => D.Role.Resolve,
            TemporalProgramRole.Accumulate => D.Role.Accumulate,
            TemporalProgramRole.AccumulateDisplay => D.Role.AccumulateDisplay,
            TemporalProgramRole.Prepare => D.Role.Prepare,
            TemporalProgramRole.DepthStore => D.Role.DepthStore,
            _ => null,
        };
        if (frozenRole is not { } selected) return null;
        return new(TemporalFrozenOraclePrograms.OrdinaryProgram(selected, TemporalResolvePrecisionPolicy.For(device),
            release, precisionFloor, neverReleases), selected is not (D.Role.Prepare or D.Role.DepthStore));
    };

    internal static (string Id, string Variant)[] FrozenEntryKeys(IGpuDevice device, TemporalResolveEntry entry,
        bool upscales, D.Lock release, bool precisionFloor = false, bool neverReleases = false)
    {
        var precision = TemporalResolvePrecisionPolicy.For(device);
        (string, string) Key(D.Role role) =>
            TemporalFrozenOraclePrograms.OrdinaryKey(role, precision, release, precisionFloor, neverReleases);
        return entry == TemporalResolveEntry.Fused ? [Key(D.Role.Resolve), Key(D.Role.DepthStore)]
            : [Key(D.Role.Prepare), Key(upscales ? D.Role.Accumulate : D.Role.AccumulateDisplay)];
    }
}
