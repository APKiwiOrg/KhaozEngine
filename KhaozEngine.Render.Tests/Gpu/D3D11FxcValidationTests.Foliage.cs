using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class D3D11FxcValidationTests
{
    public static IEnumerable<object[]> OpaqueFoliageKeys =>
        FoliageFxcKey.Opaque.Select(key => new object[] { key.Id, key.Variant });

    [Fact]
    public void FoliageFxcCasesCoverExactlyTheShippedPrograms()
    {
        var bundle = GpuShaderBundle.FromAssembly(typeof(Render3DShaderBundle).Assembly);
        var shipped = bundle.Programs.Where(key => key.Id.StartsWith("foliage.", StringComparison.Ordinal))
            .Select(key => (key.Id, key.Variant));
        Assert.Equal(FoliageFxcKey.All.Select(key => (key.Id, key.Variant)).Order(), shipped.Order());
    }

    [Theory, MemberData(nameof(OpaqueFoliageKeys))]
    public void BundledOpaqueFoliageOmitsTheMaterialSamplingCost(string id, string variant)
    {
        if (!OperatingSystem.IsWindows()) return;
        VerifyOpaqueFoliageCost(id, variant);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    [SupportedOSPlatform("windows")]
    static void VerifyOpaqueFoliageCost(string id, string variant)
    {
        var opaque = ReadFoliageFxc(new FoliageFxcKey(id, variant));
        var full = ReadFoliageFxc(new FoliageFxcKey(id.Replace("opaque", "lit", StringComparison.Ordinal), variant));
        Assert.True(full.GradientSamples > 0);
        Assert.Equal(0, opaque.GradientSamples);
        Assert.True(opaque.BoundResources < full.BoundResources);
        Assert.True(opaque.Instructions < full.Instructions);
    }

    [SupportedOSPlatform("windows")]
    static FoliageFxcInspection ReadFoliageFxc(FoliageFxcKey key) =>
        FoliageFxcInspection.Read(D3D11ShaderBuild.Program(key.Load(), D3D11ShaderDebug.Optimized, cache: null));
}
