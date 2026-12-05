using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using Xunit;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Gpu;

public sealed class ObservedGraphicsShaderSetTests
{
    static readonly GpuShaderRequest Request = new(GpuBackendKind.MetalNative,
        GpuShaderRequestRoute.Bundled, "fixture.mask", "rigid", default, []);

    [Fact]
    public void RepeatedNotificationsKeepOneProgramIdentity()
    {
        Assert.Equal(("fixture.mask", "rigid"), ObservedGraphicsShaderSet.RequireKey([Request, Request]));
    }

    [Fact]
    public void ConflictingNotificationsRefuseAnAmbiguousIdentity()
    {
        Assert.ThrowsAny<XunitException>(() =>
            ObservedGraphicsShaderSet.RequireKey([Request, Request with { Variant = "skinned" }]));
    }

    [Fact]
    public void MissingNotificationsRefuseAnUnobservedIdentity()
    {
        Assert.ThrowsAny<XunitException>(() => ObservedGraphicsShaderSet.RequireKey([]));
    }
}
