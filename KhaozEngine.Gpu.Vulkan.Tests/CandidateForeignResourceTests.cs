using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    sealed class ForeignBuffer : IGpuBuffer
    {
        public uint SizeInBytes => BufferSize;
        public void Dispose() { }
    }

    sealed class ForeignSampler : IGpuSampler
    {
        public void Dispose() { }
    }

    [NativeTheory]
    [InlineData("map-buffer", "staging")]
    [InlineData("unmap-buffer", "staging")]
    [InlineData("update-buffer", "b")]
    [InlineData("read-buffer", "staging")]
    [InlineData("read-fence", "completion")]
    public void AnotherProvidersResourceIsRefusedAsForeign(string operation, string parameter)
    {
        using var device = Open();
        using var staging = Staging(device);
        using var fence = device.Factory.CreateFence();
        using var foreignBuffer = new ForeignBuffer();
        using var foreignFence = new ForeignFence();
        bool foreignCompletion = operation == "read-fence";

        void Apply(IGpuBuffer buffer, IGpuFence completion)
        {
            switch (operation)
            {
                case "map-buffer": device.Map(buffer, GpuMapMode.Write); device.Unmap(buffer); break;
                case "unmap-buffer": device.Unmap(buffer); break;
                case "update-buffer": device.UpdateBuffer<byte>(buffer, 0, new byte[4]); break;
                case "read-buffer":
                case "read-fence": device.TryReadBuffer(buffer, completion, 0, new byte[4]); break;
                default: throw new ArgumentOutOfRangeException(nameof(operation));
            }
        }

        if (operation == "unmap-buffer") device.Map(staging, GpuMapMode.Write);
        var refusal = Assert.Throws<GpuResourceOwnershipArgumentException>(() =>
            Apply(foreignCompletion ? staging : foreignBuffer, foreignCompletion ? foreignFence : fence));
        Assert.Equal(GpuResourceOwnershipRefusal.ForeignBackend, refusal.Reason);
        Assert.Equal(parameter, refusal.ParamName);
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.ExpectedBackend);
        Assert.Equal(foreignCompletion ? typeof(ForeignFence) : typeof(ForeignBuffer), refusal.ActualType);
        Assert.Equal(foreignCompletion ? typeof(CppGpuFence) : typeof(CppGpuBuffer), refusal.ExpectedType);
        Apply(staging, fence);
        AssertValidated(device);
    }

    [NativeTheory]
    [InlineData("map")]
    [InlineData("fenced-map")]
    [InlineData("unmap")]
    [InlineData("update")]
    public void AnotherProvidersTextureIsRefusedAsForeign(string operation)
    {
        using var device = Open();
        using var staging = CreateTexture(device, GpuTextureUsage.Staging);
        using var fence = device.Factory.CreateFence();
        using var foreign = new ForeignTexture();
        var readback = Assert.IsAssignableFrom<IGpuFencedReadback>(device);

        void Apply(IGpuTexture texture)
        {
            switch (operation)
            {
                case "map": device.Map(texture, GpuMapMode.Read); device.Unmap(texture); break;
                case "fenced-map": readback.MapForRead(texture, fence); device.Unmap(texture); break;
                case "unmap": device.Unmap(texture); break;
                case "update": device.UpdateTexture(texture, new byte[4], 0, 0, 1, 1); break;
                default: throw new ArgumentOutOfRangeException(nameof(operation));
            }
        }

        var refusal = Assert.Throws<GpuResourceOwnershipArgumentException>(() => Apply(foreign));
        Assert.Equal((GpuResourceOwnershipRefusal.ForeignBackend, "texture", GpuBackendKind.VulkanNative),
            (refusal.Reason, refusal.ParamName, refusal.ExpectedBackend));
        Assert.Equal(typeof(ForeignTexture), refusal.ActualType);
        Assert.Equal(typeof(CppGpuTexture), refusal.ExpectedType);
        if (operation == "fenced-map")
        {
            using var commands = device.Factory.CreateCommandList();
            commands.Begin();
            commands.End();
            device.Submit(commands, fence);
            device.WaitForIdle();
        }
        if (operation == "unmap") device.Map(staging, GpuMapMode.Read);
        Apply(staging);
        AssertValidated(device);
    }

    [NativeTheory]
    [InlineData(GpuResourceKind.UniformBuffer)]
    [InlineData(GpuResourceKind.TextureReadOnly)]
    [InlineData(GpuResourceKind.Sampler)]
    public void AnotherProvidersResourceOfTheDeclaredKindIsRefusedFromASet(GpuResourceKind kind)
    {
        using var device = Open();
        using var buffer = device.Factory.CreateBuffer(new(256, GpuBufferUsage.UniformBuffer));
        using var texture = device.Factory.CreateTexture(new(1, 1, MipFormat, GpuTextureUsage.Sampled));
        using var layout = device.Factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("Resource", kind, GpuShaderStages.Fragment)));
        var (own, foreign, expected) = kind switch
        {
            GpuResourceKind.UniformBuffer => ((IGpuBindableResource)buffer,
                (IGpuBindableResource)new ForeignBuffer(), typeof(CppGpuBuffer)),
            GpuResourceKind.TextureReadOnly => (texture, new ForeignTexture(), typeof(CppGpuTexture)),
            _ => (device.PointSampler, new ForeignSampler(), typeof(CppGpuSampler)),
        };

        var refusal = Assert.Throws<GpuResourceOwnershipArgumentException>(
            () => device.Factory.CreateResourceSet(new(layout, foreign)));
        Assert.Equal(GpuResourceOwnershipRefusal.ForeignBackend, refusal.Reason);
        Assert.Equal("resource", refusal.ParamName);
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.ExpectedBackend);
        Assert.Equal(foreign.GetType(), refusal.ActualType);
        Assert.Equal(expected, refusal.ExpectedType);
        Assert.Equal("Resource", refusal.ElementName);
        Assert.Equal(0, refusal.ResourceIndex);
        Assert.Equal(kind.ToString(), refusal.ResourceKind);
        Assert.Equal("resource set", refusal.Context);
        device.Factory.CreateResourceSet(new(layout, own)).Dispose();
        AssertValidated(device);
    }

    [NativeFact]
    public void APipelineWithAMissingLayoutSlotIsRefused()
    {
        using var device = Open();
        var factory = device.Factory;
        using var shaders = factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(factory, GpuResourceKind.TextureReadOnly);
        var description = PipelineDescription(shaders, layout);
        description.ResourceLayouts = [layout, null!];

        var refusal = Assert.Throws<GpuResourceOwnershipArgumentException>(
            () => factory.CreateGraphicsPipeline(description));
        Assert.Equal(GpuResourceOwnershipRefusal.MissingResource, refusal.Reason);
        Assert.Equal("layout", refusal.ParamName);
        Assert.Equal("resource layout", refusal.ResourceKind);
        AssertValidated(device);
    }
}
