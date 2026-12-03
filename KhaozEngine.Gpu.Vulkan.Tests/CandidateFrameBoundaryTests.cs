using System;
using KhaozEngine.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void PresentRetainsABufferUntilItsSubmissionCompletes()
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        using var source = device.Factory.CreateBuffer(new(BufferSize, GpuBufferUsage.VertexBuffer));
        using var target = Staging(device);
        using var commands = device.Factory.CreateCommandList();
        SubmitObservedCopy(fixture, device, commands, source, target);
        source.Dispose();

        device.Present();
        Assert.Equal(CandidateFixture.TransferSource.Live, fixture.ObservedTransferSource());

        Assert.True(fixture.TryCompleteSubmittedWork());
        Assert.Equal(CandidateFixture.TransferSource.Live, fixture.ObservedTransferSource());
        device.Present();
        Assert.Equal(CandidateFixture.TransferSource.Released, fixture.ObservedTransferSource());
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void PresentReclaimsDisposedBuffersEveryCompletedFrame()
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        using var target = Staging(device);
        using var commands = device.Factory.CreateCommandList();
        for (int frame = 0; frame < 64; frame++)
        {
            using var source = device.Factory.CreateBuffer(new(BufferSize, GpuBufferUsage.VertexBuffer));
            SubmitObservedCopy(fixture, device, commands, source, target);
            source.Dispose();
            Assert.True(fixture.TryCompleteSubmittedWork());
            device.Present();
            Assert.Equal(CandidateFixture.TransferSource.Released, fixture.ObservedTransferSource());
        }
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void PresentDoesNotSubmitQueuedAttachmentSetup()
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        using var attachment = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            8, 8, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        device.Present();
        Assert.False(fixture.TryCompleteSubmittedWork());

        device.WaitForIdle();
        Assert.True(fixture.TryCompleteSubmittedWork());
        AssertValidated(device);
    }

    [NativeFact]
    public void HeadlessPresentRefusesDisposal()
    {
        using var device = Open();
        device.Dispose();
        Assert.Throws<ObjectDisposedException>(device.Present);
    }

    [NativeFact]
    public void HeadlessResizeIsIgnoredEvenAfterDisposal()
    {
        using var device = Open();
        device.ResizeSwapchain(0, 0);
        Assert.Null(device.SwapchainFramebuffer);
        device.Dispose();
        device.ResizeSwapchain(8, 8);
        Assert.Null(device.SwapchainFramebuffer);
    }

    static void SubmitObservedCopy(CandidateFixture fixture, IGpuDevice device, IGpuCommandList commands,
        IGpuBuffer source, IGpuBuffer target)
    {
        commands.Begin();
        commands.UpdateBuffer(source, 0, Data);
        fixture.Invoke(CandidateFixture.Command.ObserveTransferSource);
        commands.CopyBuffer(source, 0, target, 0, sizeof(uint));
        commands.End();
        device.Submit(commands);
    }
}
