using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class MetalCandidateRefusalTests
{
    sealed class ForeignFence : IGpuFence
    {
        public bool Signaled => true;
        public void Reset() { }
        public void Dispose() { }
    }

    [MetalCandidateTheory]
    [InlineData("map-buffer", "staging")]
    [InlineData("unmap-buffer", "staging")]
    [InlineData("update-buffer", "b")]
    [InlineData("read-buffer", "staging")]
    [InlineData("read-fence", "completion")]
    [InlineData("map-texture", "staging")]
    [InlineData("fenced-map", "staging")]
    [InlineData("fenced-map-fence", "fence")]
    [InlineData("unmap-texture", "staging")]
    [InlineData("update-texture", "texture")]
    public void AnotherProvidersResourceIsRefusedAsForeign(string operation, string parameter)
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        var readback = Assert.IsAssignableFrom<IGpuFencedReadback>(device);
        using var buffer = device.Factory.CreateBuffer(new(16, GpuBufferUsage.Staging));
        using var staging = device.Factory.CreateTexture(
            GpuTextureDescription.Texture2D(1, 1, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Staging));
        using var fence = device.Factory.CreateFence();
        using var foreignBuffer = new FakeBuffer(16);
        using var foreignTexture = new FakeTexture(1, 1, 1, 1, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Staging);
        using var foreignFence = new ForeignFence();
        object foreign = operation switch
        {
            "read-fence" or "fenced-map-fence" => foreignFence,
            "map-buffer" or "unmap-buffer" or "update-buffer" or "read-buffer" => foreignBuffer,
            _ => foreignTexture,
        };

        void Apply()
        {
            switch (operation)
            {
                case "map-buffer": device.Map(foreignBuffer, GpuMapMode.Write); break;
                case "unmap-buffer": device.Unmap(foreignBuffer); break;
                case "update-buffer": device.UpdateBuffer<byte>(foreignBuffer, 0, new byte[4]); break;
                case "read-buffer": device.TryReadBuffer(foreignBuffer, fence, 0, new byte[4]); break;
                case "read-fence": device.TryReadBuffer(buffer, foreignFence, 0, new byte[4]); break;
                case "map-texture": device.Map(foreignTexture, GpuMapMode.Read); break;
                case "fenced-map": readback.MapForRead(foreignTexture, fence); break;
                case "fenced-map-fence": readback.MapForRead(staging, foreignFence); break;
                case "unmap-texture": device.Unmap(foreignTexture); break;
                case "update-texture": device.UpdateTexture(foreignTexture, new byte[4], 0, 0, 1, 1); break;
                default: throw new ArgumentOutOfRangeException(nameof(operation));
            }
        }

        var refusal = Assert.Throws<GpuResourceOwnershipArgumentException>(Apply);
        Assert.Equal((GpuResourceOwnershipRefusal.ForeignBackend, parameter, GpuBackendKind.MetalNative),
            (refusal.Reason, refusal.ParamName, refusal.ExpectedBackend));
        Assert.Equal(foreign.GetType(), refusal.ActualType);
    }

    [MetalCandidateTheory]
    [InlineData(GpuResourceKind.UniformBuffer)]
    [InlineData(GpuResourceKind.TextureReadOnly)]
    [InlineData(GpuResourceKind.Sampler)]
    public void AnotherProvidersResourceOfTheDeclaredKindIsRefusedFromASet(GpuResourceKind kind)
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        using var buffer = device.Factory.CreateBuffer(new(256, GpuBufferUsage.UniformBuffer));
        using var texture = device.Factory.CreateTexture(
            GpuTextureDescription.Texture2D(1, 1, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
        using var layout = device.Factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("Resource", kind, GpuShaderStages.Fragment)));
        using var foreignBuffer = new FakeBuffer(256);
        using var foreignTexture = new FakeTexture(1, 1, 1, 1, GpuPixelFormat.R8G8B8A8UNorm);
        using var foreignSampler = new FakeSampler();
        var (own, foreign, expected) = kind switch
        {
            GpuResourceKind.UniformBuffer => ((IGpuBindableResource)buffer, (IGpuBindableResource)foreignBuffer,
                typeof(CppMetalBuffer)),
            GpuResourceKind.TextureReadOnly => (texture, foreignTexture, typeof(CppMetalTexture)),
            _ => (device.PointSampler, foreignSampler, typeof(CppMetalSampler)),
        };

        var refusal = Assert.Throws<GpuResourceOwnershipArgumentException>(
            () => device.Factory.CreateResourceSet(new(layout, foreign)));
        Assert.Equal((GpuResourceOwnershipRefusal.ForeignBackend, "resource", GpuBackendKind.MetalNative),
            (refusal.Reason, refusal.ParamName, refusal.ExpectedBackend));
        Assert.Equal(foreign.GetType(), refusal.ActualType);
        Assert.Equal(expected, refusal.ExpectedType);
        Assert.Equal(("Resource", 0, kind.ToString(), "resource set"),
            (refusal.ElementName, refusal.ResourceIndex, refusal.ResourceKind, refusal.Context));
        using var valid = device.Factory.CreateResourceSet(new(layout, own));
    }

    [MetalCandidateTheory]
    [InlineData("staging", "staging")]
    [InlineData("completion", "completion")]
    public void AReadbackNamingAnotherDevicesResourceIsRefused(string borrowed, string parameter)
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        using IGpuDevice other = MetalTestProvider.CreateHeadless();
        using var staging = device.Factory.CreateBuffer(new(16, GpuBufferUsage.Staging));
        using var fence = device.Factory.CreateFence();
        using var otherStaging = other.Factory.CreateBuffer(new(16, GpuBufferUsage.Staging));
        using var otherFence = other.Factory.CreateFence();

        var refusal = Assert.Throws<GpuResourceOwnershipArgumentException>(() => device.TryReadBuffer(
            borrowed == "staging" ? otherStaging : staging, borrowed == "completion" ? otherFence : fence, 0, new byte[4]));
        Assert.Equal((GpuResourceOwnershipRefusal.DifferentDevice, parameter), (refusal.Reason, refusal.ParamName));
    }

    [MetalCandidateFact]
    public void AFencedTextureReadRefusesAnUnsignaledFenceAndANonStagingTexture()
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        var readback = Assert.IsAssignableFrom<IGpuFencedReadback>(device);
        var description = GpuTextureDescription.Texture2D(1, 1, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Staging);
        using var staging = device.Factory.CreateTexture(description);
        using var sampled = device.Factory.CreateTexture(
            GpuTextureDescription.Texture2D(1, 1, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
        using var fence = device.Factory.CreateFence();

        var unsignaled = Assert.Throws<GpuStagingMapStateException>(() => readback.MapForRead(staging, fence));
        Assert.Equal((GpuStagingMapRefusal.CompletionNotSignaled, nameof(IGpuFencedReadback.MapForRead)),
            (unsignaled.Reason, unsignaled.Command));
        var usage = Assert.Throws<GpuStagingMapArgumentException>(() => readback.MapForRead(sampled, fence));
        Assert.Equal((GpuStagingMapRefusal.StagingUsageRequired, "staging"), (usage.Reason, usage.ParamName));
    }

    [MetalCandidateTheory]
    [InlineData(GpuResourceKind.StructuredBufferReadOnly, true)]
    [InlineData(GpuResourceKind.StructuredBufferReadWrite, true)]
    [InlineData(GpuResourceKind.TextureReadOnly, false)]
    [InlineData(GpuResourceKind.Sampler, false)]
    public void ADynamicOffsetIsAdmittedOnBuffersOnly(GpuResourceKind kind, bool admitted)
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        var description = new GpuResourceLayoutDescription(
            new GpuResourceLayoutElement("window", kind, GpuShaderStages.Fragment, dynamic: true));
        if (admitted)
        {
            using var layout = device.Factory.CreateResourceLayout(description);
            return;
        }

        var refusal = Assert.Throws<GpuResourceLayoutException>(() => device.Factory.CreateResourceLayout(description));
        Assert.Equal((GpuResourceLayoutRefusal.DynamicOffsetUnsupportedForKind, (GpuResourceKind?)kind),
            (refusal.Reason, refusal.ResourceKind));
    }

    [MetalCandidateFact]
    public void AConsumerDisposingTheSharedSamplersLeavesTheDeviceTheOwner()
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        IGpuSampler point = device.PointSampler, linear = device.LinearSampler;
        point.Dispose();
        linear.Dispose();
        Assert.Same(point, device.PointSampler);
        Assert.Same(linear, device.LinearSampler);
        using var layout = device.Factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("pointSampler", GpuResourceKind.Sampler, GpuShaderStages.Fragment),
            new GpuResourceLayoutElement("linearSampler", GpuResourceKind.Sampler, GpuShaderStages.Fragment)));
        using var set = device.Factory.CreateResourceSet(new(layout, point, linear));
    }

    [MetalCandidateFact]
    public void RecordingWithoutABoundFramebufferNamesTheRefusedCommand()
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        using var colour = device.Factory.CreateTexture(
            GpuTextureDescription.Texture2D(4, 4, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var depth = device.Factory.CreateTexture(
            GpuTextureDescription.Texture2D(4, 4, GpuPixelFormat.D32FloatS8UInt, GpuTextureUsage.DepthStencil));
        using var framebuffer = device.Factory.CreateFramebuffer(depth, colour);
        using var shaders = device.Factory.CreateShaders(LoadWitnessProgram(("unbound", "")));
        using var pipeline = device.Factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            ShaderSet = shaders,
            Topology = GpuPrimitiveTopology.TriangleList,
            Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, true, false),
            DepthStencil = GpuDepthStencilState.Disabled,
            BlendAttachments = [GpuBlendAttachment.OverrideBlend],
            ResourceLayouts = [],
            VertexLayouts = [],
            Outputs = new(GpuPixelFormat.D32FloatS8UInt, GpuPixelFormat.R8G8B8A8UNorm),
        });
        using var indices = device.Factory.CreateBuffer(new(16, GpuBufferUsage.IndexBuffer));
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        commands.SetPipeline(pipeline);
        commands.SetIndexBuffer(indices, GpuIndexFormat.UInt16);
        (string Command, Action Record)[] records =
        [
            (nameof(IGpuCommandList.ClearColorTarget), () => commands.ClearColorTarget(0, Color.White)),
            (nameof(IGpuCommandList.ClearDepthStencil), () => commands.ClearDepthStencil(1f)),
            (nameof(IGpuCommandList.Draw), () => commands.Draw(3)),
            (nameof(IGpuCommandList.DrawIndexed), () => commands.DrawIndexed(3, 1, 0, 0, 0)),
        ];
        foreach (var (command, record) in records)
        {
            var refusal = Assert.Throws<GpuBoundFramebufferException>(record);
            Assert.Equal((GpuBoundFramebufferRefusal.FramebufferNotBound, command), (refusal.Reason, refusal.Command));
        }
        commands.SetFramebuffer(framebuffer);
        commands.ClearColorTarget(0, Color.White);
        commands.ClearDepthStencil(1f);
        commands.End();
        device.Submit(commands);
        device.WaitForIdle();
    }
}
