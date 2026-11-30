using System;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    const GpuPixelFormat DrawFormat = GpuPixelFormat.R8G8B8A8UNorm;

    [NativeFact]
    public void FullscreenDrawUsesFramebufferViewportAndScissor()
    {
        using var device = Open();
        var factory = device.Factory;
        using var upload = factory.CreateTexture(new(1, 2, DrawFormat, GpuTextureUsage.Sampled));
        using var source = factory.CreateTexture(new(1, 2, DrawFormat, GpuTextureUsage.Sampled));
        using var target = factory.CreateTexture(new(3, 2, DrawFormat, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        using var shaders = factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout));
        using var set = factory.CreateResourceSet(new(layout, source, device.PointSampler));
        using var commands = factory.CreateCommandList();
        device.UpdateTexture(upload, [255, 0, 0, 255, 0, 255, 0, 255], 0, 0, 1, 2);

        commands.Begin();
        commands.CopyTexture(upload, source);
        commands.SetGraphicsResourceSet(0, set);
        commands.SetFramebuffer(framebuffer);
        commands.ClearColorTarget(0, Color.FromBytes(0, 0, 255));
        commands.SetPipeline(pipeline);
        commands.SetScissorRect(0, 1, 0, 2, 1);
        commands.Draw(3, 1, 0, 0);
        commands.End();
        framebuffer.Dispose();
        pipeline.Dispose();
        set.Dispose();
        source.Dispose();
        device.Submit(commands);

        Assert.Equal(new byte[]
        {
            0, 0, 255, 255, 255, 0, 0, 255, 255, 0, 0, 255,
            0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255, 255,
        }, GpuReadback.ToRgba(device, target, 3, 2));
        AssertValidated(device);
    }

    [NativeFact]
    public void GraphicsDrawRefusesMissingRecordingPipelineAndFramebufferInOrder()
    {
        using var device = Open();
        var factory = device.Factory;
        using var shaders = factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout));
        using var commands = factory.CreateCommandList();

        var recording = Assert.Throws<GpuRecordingStateException>(() => commands.Draw(3));
        Assert.Equal(GpuRecordingStateRefusal.CommandOutsideRecording, recording.Reason);
        Assert.Equal("Drawing", recording.Command);
        Assert.Equal(GpuBackendKind.VulkanNative, recording.Backend);

        commands.Begin();
        var unbound = Assert.Throws<GpuRecordingStateException>(() => commands.Draw(3));
        Assert.Equal(GpuRecordingStateRefusal.GraphicsPipelineNotBound, unbound.Reason);
        Assert.Equal(nameof(IGpuCommandList.Draw), unbound.Command);
        Assert.Equal(GpuBackendKind.VulkanNative, unbound.Backend);

        commands.SetPipeline(pipeline);
        var framebuffer = Assert.Throws<GpuBoundFramebufferException>(() => commands.Draw(3));
        Assert.Equal(GpuBoundFramebufferRefusal.FramebufferNotBound, framebuffer.Reason);
        Assert.Equal(nameof(IGpuCommandList.Draw), framebuffer.Command);
        commands.End();
        AssertValidated(device);
    }

    [NativeFact]
    public void PipelineBindRefusesIncompatibleFramebufferBeforeChangingState()
    {
        using var device = Open();
        var factory = device.Factory;
        using var first = factory.CreateTexture(new(2, 2, DrawFormat, GpuTextureUsage.RenderTarget));
        using var second = factory.CreateTexture(new(2, 2, DrawFormat, GpuTextureUsage.RenderTarget));
        using var compatible = factory.CreateFramebuffer(null, first);
        using var incompatible = factory.CreateFramebuffer(null, first, second);
        using var shaders = factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout));
        using var commands = factory.CreateCommandList();

        commands.Begin();
        commands.SetFramebuffer(incompatible);
        var mismatch = Assert.Throws<GpuPipelineOutputsException>(() => commands.SetPipeline(pipeline));
        Assert.Equal(GpuPipelineOutputsRefusal.FramebufferIncompatible, mismatch.Reason);
        Assert.Equal("p", mismatch.ParamName);
        Assert.Equal(1, mismatch.ColourOutputCount);
        Assert.Equal(2, mismatch.FramebufferColourCount);
        var unbound = Assert.Throws<GpuRecordingStateException>(() => commands.Draw(3));
        Assert.Equal(GpuRecordingStateRefusal.GraphicsPipelineNotBound, unbound.Reason);
        commands.SetFramebuffer(compatible);
        commands.SetPipeline(pipeline);
        commands.SetFramebuffer(incompatible);
        Assert.Throws<GpuPipelineOutputsException>(() => commands.Draw(3));
        commands.End();
        AssertValidated(device);
    }

    [NativeFact]
    public void DrawRefusesASetWithTheWrongLayoutBeforeRendering()
    {
        using var device = Open();
        var factory = device.Factory;
        using var source = factory.CreateTexture(new(1, 1, DrawFormat, GpuTextureUsage.Sampled));
        using var target = factory.CreateTexture(new(2, 2, DrawFormat, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        using var shaders = factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout));
        using var correct = factory.CreateResourceSet(new(layout, source, device.PointSampler));
        using var other = factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("Samp", GpuResourceKind.Sampler, GpuShaderStages.Fragment)));
        using var incorrect = factory.CreateResourceSet(new(other, device.PointSampler));
        using var commands = factory.CreateCommandList();

        commands.Begin();
        commands.SetFramebuffer(framebuffer);
        commands.SetPipeline(pipeline);
        commands.SetGraphicsResourceSet(0, incorrect);
        Assert.Throws<InvalidOperationException>(() => commands.Draw(3));
        commands.SetGraphicsResourceSet(0, correct);
        commands.Draw(3);
        commands.End();
        device.Submit(commands);
        device.WaitForIdle();
        AssertValidated(device);
    }
}
