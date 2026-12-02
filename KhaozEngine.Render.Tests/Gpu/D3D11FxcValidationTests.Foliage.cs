using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Render3D.Internal;
using Vortice.Direct3D;
using Xunit;
using Xunit.Sdk;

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

    [Theory]
    [InlineData("TEXCOORD", 0, new int[] { 3, 3, 4, 2, 4, 4, 4, 4, 4, 4, 4 })]
    [InlineData("SV_TARGET", 3, new int[] { 4, 4, 4, 1 })]
    public void FoliageFxcEndpointsRejectEqualWidthIntegerComponents(string semantic, int changedIndex, int[] widths)
    {
        var signature = widths.Select((width, index) => new FoliageFxcInspection.Signature(
            semantic, index, index, (1u << width) - 1, RegisterComponentType.Float32)).ToArray();
        FoliageFxcInspection.AssertEndpoint(semantic, widths, signature);

        signature[changedIndex] = signature[changedIndex] with { ComponentType = RegisterComponentType.UInt32 };

        Assert.ThrowsAny<XunitException>(() => FoliageFxcInspection.AssertEndpoint(semantic, widths, signature));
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
