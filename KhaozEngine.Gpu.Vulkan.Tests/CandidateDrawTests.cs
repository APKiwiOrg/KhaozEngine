using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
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
        var outside = Assert.Throws<GpuRecordingStateException>(() => commands.SetPipeline(null!));
        Assert.Equal((GpuRecordingStateRefusal.CommandOutsideRecording, "Binding a graphics pipeline"),
            (outside.Reason, outside.Command));
        outside = Assert.Throws<GpuRecordingStateException>(() => commands.SetFramebuffer(null!));
        Assert.Equal((GpuRecordingStateRefusal.CommandOutsideRecording, "Binding a framebuffer"),
            (outside.Reason, outside.Command));

        commands.Begin();
        var unbound = Assert.Throws<GpuRecordingStateException>(() => commands.Draw(3));
        Assert.Equal(GpuRecordingStateRefusal.GraphicsPipelineNotBound, unbound.Reason);
        Assert.Equal(nameof(IGpuCommandList.Draw), unbound.Command);
        Assert.Equal(GpuBackendKind.VulkanNative, unbound.Backend);

        commands.SetPipeline(pipeline);
        commands.SetPipeline(pipeline);
        var framebuffer = Assert.Throws<GpuBoundFramebufferException>(() => commands.Draw(3));
        Assert.Equal(GpuBoundFramebufferRefusal.FramebufferNotBound, framebuffer.Reason);
        Assert.Equal(nameof(IGpuCommandList.Draw), framebuffer.Command);
        var indexed = Assert.Throws<GpuBoundFramebufferException>(() => commands.DrawIndexed(3, 1, 0, 0, 0));
        Assert.Equal((GpuBoundFramebufferRefusal.FramebufferNotBound, nameof(IGpuCommandList.DrawIndexed)),
            (indexed.Reason, indexed.Command));
        commands.End();
        outside = Assert.Throws<GpuRecordingStateException>(() => commands.SetPipeline(pipeline));
        Assert.Equal(GpuRecordingStateRefusal.CommandOutsideRecording, outside.Reason);
        AssertValidated(device);
    }

    [NativeFact]
    public void ADrawWithUnchangedBindingsStillFollowsItsTexture()
    {
        using var device = Open();
        var factory = device.Factory;
        using var green = factory.CreateTexture(new(1, 1, DrawFormat, GpuTextureUsage.Sampled));
        using var source = factory.CreateTexture(new(1, 1, DrawFormat, GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget));
        using var target = factory.CreateTexture(new(2, 1, DrawFormat, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        using var sourceFrame = factory.CreateFramebuffer(null, source);
        using var shaders = factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout));
        using var set = factory.CreateResourceSet(new(layout, source, device.PointSampler));
        using var commands = factory.CreateCommandList();
        device.UpdateTexture(green, [0, 255, 0, 255], 0, 0, 1, 1);
        device.UpdateTexture(source, [255, 0, 0, 255], 0, 0, 1, 1);

        commands.Begin();
        commands.SetGraphicsResourceSet(0, set);
        commands.SetFramebuffer(framebuffer);
        commands.SetPipeline(pipeline);
        commands.SetScissorRect(0, 0, 0, 1, 1);
        commands.Draw(3);
        commands.CopyTexture(green, source);
        commands.SetScissorRect(0, 1, 0, 1, 1);
        commands.Draw(3);
        commands.SetFramebuffer(sourceFrame);
        var refusal = Assert.Throws<GpuBoundFramebufferException>(() => commands.Draw(3));
        Assert.Equal(GpuBoundFramebufferRefusal.AttachmentSampled, refusal.Reason);
        commands.End();
        device.Submit(commands);

        Assert.Equal(new byte[] { 255, 0, 0, 255, 0, 255, 0, 255 }, GpuReadback.ToRgba(device, target, 2, 1));
        AssertValidated(device);
    }

    [NativeFact]
    public void AManagedBindReplacesTheSetThatNativeCodeBound()
    {
        const uint second = 256;
        using var device = (CppGpuDevice)Open();
        var factory = device.Factory;
        using var shaders = factory.CreateShaders(GpuShaderBundle.FromAssembly(typeof(CandidateTests).Assembly).Get("draw-uniform"));
        using var layout = factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("tint", GpuResourceKind.UniformBuffer, GpuShaderStages.Fragment)));
        using var constants = factory.CreateBuffer(new(second + 16, GpuBufferUsage.UniformBuffer));
        using var managed = factory.CreateResourceSet(new(layout, new GpuBufferRange(constants, 0, 16)));
        using var native = factory.CreateResourceSet(new(layout, new GpuBufferRange(constants, second, 16)));
        using var pipeline = factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout));
        using var target = factory.CreateTexture(new(1, 1, DrawFormat, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        using var commands = factory.CreateCommandList();

        commands.Begin();
        commands.UpdateBuffer(constants, 0, new Vector4(1, 0, 0, 1));
        commands.UpdateBuffer(constants, second, new Vector4(0, 1, 0, 1));
        commands.SetFramebuffer(framebuffer);
        commands.SetPipeline(pipeline);
        commands.SetGraphicsResourceSet(0, managed);
        NativeGpuRecording.BindGraphicsSet(device.Handle, ((CppGpuCommands)commands).Handle, ((CppGpuResourceSet)native).Handle);
        (commands as IGpuCommandListNativeRecording)?.AfterNativeRecording();
        commands.SetGraphicsResourceSet(0, managed);
        commands.Draw(3);
        commands.End();
        device.Submit(commands);

        Assert.Equal(new byte[] { 255, 0, 0, 255 }, GpuReadback.ToRgba(device, target, 1, 1));
        AssertValidated(device);
    }

    [NativeFact]
    public void ScissorIndexRefusalCarriesTheIndex()
    {
        using var device = Open();
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        var refusal = Assert.Throws<ArgumentOutOfRangeException>(() => commands.SetScissorRect(1, 0, 0, 1, 1));
        Assert.Equal("index", refusal.ParamName);
        Assert.Equal(1u, refusal.ActualValue);
        commands.SetScissorRect(0, 0, 0, 1, 1);
        commands.End();
        AssertValidated(device);
    }

    [NativeFact]
    public void DrawChecksFramebufferOutputsAndAcceptsEitherBindOrder()
    {
        using var device = Open();
        var factory = device.Factory;
        const GpuPixelFormat otherFormat = GpuPixelFormat.B8G8R8A8UNorm;
        var depthFormat = device.Capabilities.AttachmentUsages!
            .First(entry => entry.Value.Contains(GpuTextureUsage.DepthStencil)).Key;
        Assert.Contains(GpuTextureUsage.RenderTarget, device.Capabilities.GetAttachmentUsages(otherFormat)!);
        using var first = factory.CreateTexture(new(2, 2, DrawFormat, GpuTextureUsage.RenderTarget));
        using var other = factory.CreateTexture(new(2, 2, otherFormat, GpuTextureUsage.RenderTarget));
        using var extra = factory.CreateTexture(new(2, 2, DrawFormat, GpuTextureUsage.RenderTarget));
        using var depth = factory.CreateTexture(new(2, 2, depthFormat, GpuTextureUsage.DepthStencil));
        using var firstFrame = factory.CreateFramebuffer(null, first);
        using var otherFrame = factory.CreateFramebuffer(null, other);
        using var extraFrame = factory.CreateFramebuffer(null, first, extra);
        using var depthFrame = factory.CreateFramebuffer(depth, first);

        using var source = factory.CreateTexture(new(1, 1, DrawFormat, GpuTextureUsage.Sampled));
        device.UpdateTexture(source, [255, 0, 0, 255], 0, 0, 1, 1);
        using var shaders = factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(factory, GpuResourceKind.TextureReadOnly);
        var desc = PipelineDescription(shaders, layout);
        using var firstPipeline = factory.CreateGraphicsPipeline(desc);
        desc.Outputs = new(null, otherFormat);
        using var otherPipeline = factory.CreateGraphicsPipeline(desc);
        using var set = factory.CreateResourceSet(new(layout, source, device.PointSampler));
        using var commands = factory.CreateCommandList();

        commands.Begin();
        commands.SetGraphicsResourceSet(0, set);
        commands.SetFramebuffer(firstFrame);
        commands.SetPipeline(firstPipeline);
        commands.Draw(3);

        commands.SetPipeline(otherPipeline);
        var colour = IncompatibleDrawOutputs(commands);
        Assert.Null(colour.PipelineColourCount);
        Assert.Null(colour.FramebufferColourCount);
        Assert.Equal(0u, colour.ColourAttachmentIndex);
        Assert.Equal(otherFormat, colour.PipelineFormat);
        Assert.Equal(DrawFormat, colour.FramebufferFormat);
        var indexedColour = Assert.Throws<GpuBoundFramebufferException>(() => commands.DrawIndexed(3, 1, 0, 0, 0));
        Assert.Equal(GpuBoundFramebufferRefusal.PipelineOutputsIncompatible, indexedColour.Reason);
        Assert.Equal(nameof(IGpuCommandList.DrawIndexed), indexedColour.Command);
        Assert.Equal(otherFormat, indexedColour.PipelineFormat);
        Assert.Equal(DrawFormat, indexedColour.FramebufferFormat);
        commands.SetFramebuffer(otherFrame);
        commands.Draw(3);

        commands.SetFramebuffer(firstFrame);
        commands.SetPipeline(firstPipeline);
        commands.Draw(3);
        commands.SetFramebuffer(extraFrame);
        var count = IncompatibleDrawOutputs(commands);
        Assert.Equal(1, count.PipelineColourCount);
        Assert.Equal(2, count.FramebufferColourCount);
        Assert.Null(count.ColourAttachmentIndex);
        Assert.Null(count.PipelineFormat);
        Assert.Null(count.FramebufferFormat);
        commands.SetFramebuffer(depthFrame);
        var absentDepth = IncompatibleDrawOutputs(commands);
        Assert.Null(absentDepth.ColourAttachmentIndex);
        Assert.Null(absentDepth.PipelineFormat);
        Assert.Equal(depthFormat, absentDepth.FramebufferFormat);

        commands.SetFramebuffer(firstFrame);
        commands.Draw(3);
        commands.End();
        device.Submit(commands);
        device.WaitForIdle();
        AssertValidated(device);
    }

    static GpuBoundFramebufferException IncompatibleDrawOutputs(IGpuCommandList commands)
    {
        var refusal = Assert.Throws<GpuBoundFramebufferException>(() => commands.Draw(3));
        Assert.Equal(GpuBoundFramebufferRefusal.PipelineOutputsIncompatible, refusal.Reason);
        Assert.Equal(nameof(IGpuCommandList.Draw), refusal.Command);
        return refusal;
    }

    [NativeTheory]
    [InlineData("on", "missing", false)]
    [InlineData("on", "layout", false)]
    [InlineData("on", "attachment", false)]
    [InlineData("off", "missing", false)]
    [InlineData("off", "layout", false)]
    [InlineData("off", "attachment", false)]
    [InlineData("on", "missing", true)]
    [InlineData("off", "missing", true)]
    [InlineData("on", "layout", true)]
    [InlineData("off", "layout", true)]
    [InlineData("on", "attachment", true)]
    [InlineData("off", "attachment", true)]
    public void DrawRefusesInvalidBoundResources(string mode, string scenario, bool indexed)
    {
        const uint slot = 2;
        const uint binding = 1;
        using var audit = VulkanTestAudit.Enter(VulkanTestPurpose.ValidationFixture);
        using var device = OpenWithDrawValidation(mode);
        var factory = device.Factory;
        using var source = factory.CreateTexture(new(1, 1, DrawFormat, GpuTextureUsage.Sampled));
        device.UpdateTexture(source, [255, 0, 0, 255], 0, 0, 1, 1);
        using var target = factory.CreateTexture(new(2, 2, DrawFormat, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        var program = GpuShaderBundle.FromAssembly(typeof(CandidateTests).Assembly).Get("draw-sampled");
        using var shaders = factory.CreateShaders(program);
        using var empty = factory.CreateResourceLayout(new());
        using var layout = factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("pointSampler", GpuResourceKind.Sampler, GpuShaderStages.Fragment),
            new GpuResourceLayoutElement("source", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment)));
        var desc = PipelineDescription(shaders, layout);
        desc.ResourceLayouts = [empty, empty, layout];
        using var pipeline = factory.CreateGraphicsPipeline(desc);
        using var correct = factory.CreateResourceSet(new(layout, device.PointSampler, source));
        using var other = factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("Samp", GpuResourceKind.Sampler, GpuShaderStages.Fragment)));
        using var incorrect = factory.CreateResourceSet(new(other, device.PointSampler));
        using var feedback = factory.CreateResourceSet(new(layout, device.PointSampler, target));
        using var commands = factory.CreateCommandList();
        using var indices = indexed ? factory.CreateBuffer(new(8, GpuBufferUsage.IndexBuffer)) : null;
        string command = indexed ? nameof(IGpuCommandList.DrawIndexed) : nameof(IGpuCommandList.Draw);
        Action draw = indexed ? () => commands.DrawIndexed(3, 1, 0, 0, 0) : () => commands.Draw(3);

        commands.Begin();
        if (indices is not null)
        {
            commands.UpdateBuffer<ushort>(indices, 0, [0, 1, 2, 0]);
            commands.SetIndexBuffer(indices, GpuIndexFormat.UInt16);
        }
        commands.SetFramebuffer(framebuffer);
        commands.SetPipeline(pipeline);
        if (scenario == "attachment")
        {
            commands.SetGraphicsResourceSet(slot, feedback);
            var refusal = Assert.Throws<GpuBoundFramebufferException>(draw);
            Assert.Equal(GpuBoundFramebufferRefusal.AttachmentSampled, refusal.Reason);
            Assert.Equal(command, refusal.Command);
            Assert.Equal(slot, refusal.Slot);
            Assert.Equal(binding, refusal.Binding);
        }
        else
        {
            if (scenario == "layout")
                commands.SetGraphicsResourceSet(slot, incorrect);
            var refusal = Assert.Throws<GpuRecordingStateException>(draw);
            Assert.Equal(scenario == "missing" ? GpuRecordingStateRefusal.ResourceSetNotBound
                : GpuRecordingStateRefusal.ResourceSetIncompatible, refusal.Reason);
            Assert.Equal(GpuBackendKind.VulkanNative, refusal.Backend);
            Assert.Equal(command, refusal.Command);
            Assert.Equal(slot, refusal.Slot);
        }
        commands.SetGraphicsResourceSet(slot, correct);
        draw();
        commands.End();
        device.Submit(commands);
        device.WaitForIdle();
        Assert.Equal(mode == "on", device.ValidationState.Armed);
        Assert.Equal(0u, device.ValidationState.Errors);
    }

    static CppGpuDevice OpenWithDrawValidation(string mode)
    {
        string? previous = Environment.GetEnvironmentVariable(VulkanValidation.EnvVarName);
        try
        {
            Environment.SetEnvironmentVariable(VulkanValidation.EnvVarName, mode);
            return Assert.IsType<CppGpuDevice>(Open());
        }
        finally
        {
            Environment.SetEnvironmentVariable(VulkanValidation.EnvVarName, previous);
        }
    }

    [NativeFact]
    public void FullscreenDrawRestoresDynamicStateAcrossSwitches()
    {
        using var device = Open();
        var factory = device.Factory;
        using var source = factory.CreateTexture(new(1, 2, DrawFormat, GpuTextureUsage.Sampled));
        device.UpdateTexture(source, [255, 0, 0, 255, 0, 255, 0, 255], 0, 0, 1, 2);
        using var first = factory.CreateTexture(new(2, 2, DrawFormat, GpuTextureUsage.RenderTarget));
        using var second = factory.CreateTexture(new(4, 2, DrawFormat, GpuTextureUsage.RenderTarget));
        using var firstFrame = factory.CreateFramebuffer(null, first);
        using var secondFrame = factory.CreateFramebuffer(null, second);
        using var shaders = factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(factory, GpuResourceKind.TextureReadOnly);
        var desc = PipelineDescription(shaders, layout);
        using var firstPipeline = factory.CreateGraphicsPipeline(desc);
        using var secondPipeline = factory.CreateGraphicsPipeline(desc);
        using var set = factory.CreateResourceSet(new(layout, source, device.PointSampler));
        using var commands = factory.CreateCommandList();

        commands.Begin();
        commands.SetFramebuffer(firstFrame);
        commands.SetPipeline(firstPipeline);
        commands.SetGraphicsResourceSet(0, set);
        commands.SetScissorRect(0, 0, 0, 1, 1);
        commands.Draw(3);
        commands.SetFullScissorRects();
        commands.Draw(3);
        commands.SetScissorRect(0, 0, 0, 1, 1);
        commands.SetPipeline(secondPipeline);
        commands.SetFramebuffer(secondFrame);
        commands.Draw(3);
        commands.End();
        device.Submit(commands);

        Assert.Equal(new byte[] { 255, 0, 0, 255, 255, 0, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255 },
            GpuReadback.ToRgba(device, first, 2, 2));
        Assert.Equal(new byte[] {
            255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255,
            0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255 },
            GpuReadback.ToRgba(device, second, 4, 2));
        AssertValidated(device);
    }
}
