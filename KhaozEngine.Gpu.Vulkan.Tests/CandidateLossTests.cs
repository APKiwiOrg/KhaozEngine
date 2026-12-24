using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Tests.Native;
using Silk.NET.Vulkan;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    const string LossCall = "vkQueueSubmit2";

    readonly record struct LossRow(string Read, string? Site, int? Result, string? Reason);

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void ASubmitLossIsQuietAndEveryLaterReadReportsItLikeTheControl()
    {
        using var fixture = new CandidateFixture();
        var profile = new VulkanDiagnosticDeviceProfile(new(true, true, false, null, "fixture"));
        var settings = VulkanHeadlessDiagnosticSettings.Resolve(new(true, false), _ => null);
        using var control = VulkanGpuDevice.CreateHeadless(settings, profile).Device;
        using var candidate = OpenWithExecutableFixture(fixture, CandidateFixture.Command.OmitPipelineExecutableFeature);

        var expected = LoseAtSubmit(control, () => Assert.True(profile.Loss.Check(Result.ErrorDeviceLost, LossCall)));
        var actual = LoseAtSubmit(candidate, () => fixture.Invoke(CandidateFixture.Command.LoseNextSubmit));

        // Every read names the call that lost the device. A compiler report carries no reason text of its own.
        const string reason = "VK_ERROR_DEVICE_LOST at " + LossCall;
        LossRow[] reported =
        [
            new("Map buffer", LossCall, -4, reason),
            new("Map texture", LossCall, -4, reason),
            new(nameof(IGpuFencedReadback.MapForRead), LossCall, -4, reason),
            new(nameof(IGpuDevice.TryReadBuffer), LossCall, -4, reason),
            new(nameof(IGpuPipelineDiagnostics.ReadCompilerReport), LossCall, -4, null),
        ];
        Assert.Equal(reported, expected);
        Assert.Equal(reported, actual);
    }

    // Holds one backend only, so a driver that crashes when the process lets go of it names the backend.
    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData("cpp")]
    [InlineData("managed")]
    public void ALostDeviceClosesWithItsPipelineAndNoOtherBackend(string backend)
    {
        using var fixture = backend == "cpp" ? new CandidateFixture() : null;
        var profile = new VulkanDiagnosticDeviceProfile(new(true, true, false, null, "fixture"));
        using var device = fixture is not null ? Open()
            : VulkanGpuDevice.CreateHeadless(VulkanHeadlessDiagnosticSettings.Resolve(new(true, false), _ => null), profile).Device;
        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = device.Factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout));
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        commands.End();
        if (fixture is not null) fixture.Invoke(CandidateFixture.Command.LoseNextSubmit);
        else Assert.True(profile.Loss.Check(Result.ErrorDeviceLost, LossCall));
        device.Submit(commands);

        Assert.True(device.Diagnostics.IsDeviceLost);
        device.Dispose();
        Assert.Equal("VK_ERROR_DEVICE_LOST at " + LossCall, device.Diagnostics.DeviceLossReason);
    }

    static LossRow[] LoseAtSubmit(IGpuDevice device, Action arm)
    {
        const string reason = "VK_ERROR_DEVICE_LOST at " + LossCall;
        using var log = new LogCapture();
        var factory = device.Factory;
        using var source = factory.CreateBuffer(new(BufferSize, GpuBufferUsage.VertexBuffer));
        using var staging = Staging(device);
        using var texture = CreateTexture(device, GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget);
        using var pixels = CreateTexture(device, GpuTextureUsage.Staging);
        using var shaders = factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout));
        using var fence = factory.CreateFence();
        using var commands = factory.CreateCommandList();
        Record();
        arm();
        device.Submit(commands, fence);

        Assert.True(fence.Signaled);
        fence.Reset();
        device.UpdateBuffer(source, 0, Data);
        device.UpdateTexture(texture, new byte[texture.Width * texture.Height * 4], 0, 0, texture.Width, texture.Height);
        device.WaitForIdle();
        if (device is IGpuCloseDrain drain) drain.DrainForClose();
        device.Present();
        Record();
        device.Submit(commands, fence);
        Assert.True(fence.Signaled);
        factory.CreateFence().Dispose();
        factory.CreateFramebuffer(null, texture).Dispose();
        Action[] creations =
        [
            () => factory.CreateBuffer(new(BufferSize, GpuBufferUsage.VertexBuffer)),
            () => CreateTexture(device, GpuTextureUsage.Sampled),
            () => factory.CreateSampler(GpuSamplerDescription.Point),
            () => factory.CreateCommandList(),
            () => factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout)),
        ];
        Assert.All(creations, create => Assert.ThrowsAny<InvalidOperationException>(create));
        Assert.Throws<ArgumentException>(() => device.UpdateTexture(texture, [], 0, 0, texture.Width, texture.Height));
        Assert.ThrowsAny<InvalidOperationException>(commands.End);

        var readback = Assert.IsAssignableFrom<IGpuFencedReadback>(device);
        var rows = new List<LossRow>
        {
            Map("Map buffer", () => device.Map(staging, GpuMapMode.Read)),
            Map("Map texture", () => device.Map(pixels, GpuMapMode.Read)),
            Map(nameof(IGpuFencedReadback.MapForRead), () => readback.MapForRead(pixels, fence)),
            Map(nameof(IGpuDevice.TryReadBuffer), () => device.TryReadBuffer(staging, fence, 0, new byte[4])),
        };
        var report = Assert.IsAssignableFrom<IGpuBudgetedPipelineDiagnostics>(pipeline)
            .ReadCompilerReport(VulkanPipelineDiagnostics.MaximumRequest, _ => { }, default);
        var failure = Assert.IsType<VulkanResultException>(Assert.Single(report.Failures).Error);
        rows.Add(new(nameof(IGpuPipelineDiagnostics.ReadCompilerReport), failure.Call, failure.ResultCode, null));

        Assert.Equal(reason, device.Diagnostics.DeviceLossReason);
        device.Dispose();
        Assert.Equal(reason, device.Diagnostics.DeviceLossReason);
        var error = Assert.Single(log.Entries, entry => entry.Level >= LogLevel.Error);
        Assert.Contains(LossCall, error.Message, StringComparison.Ordinal);
        Assert.Contains("VK_ERROR_DEVICE_LOST", error.Message, StringComparison.Ordinal);
        return [.. rows];

        void Record()
        {
            commands.Begin();
            commands.CopyBuffer(source, 0, staging, 0, sizeof(uint));
            commands.End();
        }

        static LossRow Map(string read, Action act)
        {
            var refusal = Assert.Throws<VulkanDeviceMapException>(act);
            Assert.Equal(VulkanDeviceMapRefusal.LossLatched, refusal.Reason);
            return new(read, refusal.LossSite, refusal.ResultCode, refusal.LossReason);
        }
    }

    [NativeTheory]
    [Trait("VulkanFixture", "Window")]
    [InlineData("window-surface-loss-fixture")]
    [InlineData("window-device-loss-fixture")]
    public Task ManagedWindowLossSaysWhyOnceAndLetsTheWindowClose(string scenario) => RunWindowFrameFixture(scenario);

    static int VerifyWindowLoss(bool wholeDevice)
    {
        using var log = new LogCapture();
        VerifyWindowFrameFixture(wholeDevice ? WindowFrameFixture.DeviceLostAtPresent : WindowFrameFixture.SurfaceLostAtPresent,
            device =>
            {
                var framebuffer = Assert.IsAssignableFrom<IGpuFramebuffer>(device.SwapchainFramebuffer);
                using var writer = device.Factory.CreateCommandList();
                for (int frame = 0; frame < 3; frame++)
                {
                    RecordClear(writer, framebuffer);
                    device.Submit(writer);
                    device.Present();
                    device.ResizeSwapchain(framebuffer.Width + 1, framebuffer.Height);
                    device.SyncToVerticalBlank = !device.SyncToVerticalBlank;
                }
                Assert.Equal(wholeDevice ? "VK_ERROR_DEVICE_LOST at vkQueuePresentKHR" : null, device.Diagnostics.DeviceLossReason);
                Assert.IsAssignableFrom<IGpuCloseDrain>(device).DrainForClose();
                device.Dispose();
            });
        var error = Assert.Single(log.Entries, entry => entry.Level >= LogLevel.Error);
        Assert.Contains("vkQueuePresentKHR", error.Message, StringComparison.Ordinal);
        return 0;
    }
}
