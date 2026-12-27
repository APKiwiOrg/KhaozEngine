using System;
using System.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.GpuMemoryTotals;

namespace KhaozEngine.Tests.Gpu;

[Trait("NativeRendererGpu", "Required")]
public sealed class StreamedUploadBlocksGpuTests(ITestOutputHelper output)
{
    const int Width = 640, Height = 400, Characters = 24, FramesInFlight = 3;

    [GpuTheory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void ASteadyStreamedFrameStaysInsideItsUploadAllocationBudget(bool gpuSkinning, int maxBuffers)
    {
        using var context = GpuDeviceContext.CreateHeadless();
        IGpuDevice device = context.GpuDevice;
        bool supportsUploadBlocks = device.Backend switch
        {
            GpuBackendKind.MetalNative => MetalTestProvider.RunsCpp,
            GpuBackendKind.VulkanNative => VulkanTestProvider.RunsCpp,
            _ => false,
        };
        if (!supportsUploadBlocks) return;

        using var target = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            Width, Height, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var framebuffer = device.Factory.CreateFramebuffer(null, target);
        using var scene = new Scene3D(device, framebuffer.Outputs, StreamedWorldSceneContent.Shadows());
        scene.Post.Starfield = false;
        scene.Post.Outline = false;
        scene.UseGpuSkinning = gpuSkinning;
        StreamedWorldSceneContent.FrameCamera(scene);
        var content = new StreamedWorldSceneContent(scene);
        using var commands = device.Factory.CreateCommandList();
        var diagnostics = Assert.IsAssignableFrom<IGpuResourceMemoryDiagnostics>(device);
        device.WaitForIdle();
        ulong initialCapacity = Value(diagnostics.ReadMemorySnapshot().StagingCapacityBytes);

        for (int frame = 0; frame < FramesInFlight; ++frame)
        {
            Prepare(scene, content);
            Record(device, scene, commands, framebuffer);
            device.Submit(commands);
            device.Present();
        }
        device.WaitForIdle();

        Prepare(scene, content);
        var before = diagnostics.ReadMemorySnapshot();
        long start = Stopwatch.GetTimestamp();
        Record(device, scene, commands, framebuffer);
        double milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        var after = diagnostics.ReadMemorySnapshot();
        ulong newBuffers = Value(after.LiveResourceCount) - Value(before.LiveResourceCount);
        ulong retainedCapacity = Value(before.StagingCapacityBytes) - initialCapacity;
        output.WriteLine($"{device.Backend} GPU skinning={gpuSkinning} new buffers={newBuffers} " +
            $"capacity growth after warmup={retainedCapacity} bytes and during recording=" +
            $"{Value(after.StagingCapacityBytes) - Value(before.StagingCapacityBytes)} bytes, recording={milliseconds:F3} ms");
        device.Submit(commands);
        device.WaitForIdle();

        Assert.True(scene.LastFrameStats.InstanceUploadBytes > 0);
        Assert.Equal(gpuSkinning, scene.LastFrameStats.SkinnedUploadBytes == 0);
        Assert.InRange(newBuffers, 0UL, (ulong)maxBuffers);
    }

    static void Prepare(Scene3D scene, StreamedWorldSceneContent content)
    {
        scene.Begin();
        content.Draw(scene, Characters, StreamedWorldSceneContent.ChunkMeshes);
        scene.PrepareFrame(Width, Height);
    }

    static void Record(IGpuDevice device, Scene3D scene, IGpuCommandList commands, IGpuFramebuffer framebuffer)
    {
        using (GpuRecording.Open(device, commands, nameof(StreamedUploadBlocksGpuTests)))
            scene.RenderInternal(commands, Width, Height, framebuffer);
    }
}
