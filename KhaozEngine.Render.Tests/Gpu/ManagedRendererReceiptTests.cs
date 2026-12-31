using System;
using KhaozEngine.Gpu.TestKit;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class ManagedRendererReceiptTests
{
    [ManagedRendererReceiptFact]
    public void WeeklyRowFinishesAFrameWithTheManagedRenderer()
    {
        Assert.Equal("managed", Environment.GetEnvironmentVariable("KE_RENDERER"));
        using var fixture = new TemporalFixture(64, 64);
        fixture.Frames(1, static (_, _) => { });

        Assert.Equal(RendererKind.Managed, fixture.Scene.LastFrameRenderer);
    }

    sealed class ManagedRendererReceiptFactAttribute : FactAttribute
    {
        public ManagedRendererReceiptFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("KE_VERIFY_MANAGED_RENDERER") != "1")
                Skip = "Requires the weekly managed renderer receipt.";
            else
                _ = GpuTestGate.SkipReason();
        }
    }
}
