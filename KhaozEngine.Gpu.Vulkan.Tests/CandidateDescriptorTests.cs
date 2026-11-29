using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    public void ResourceSetCreatesGraphicsDescriptors()
    {
        using var device = Open();
        var factory = device.Factory;
        using var uniform = factory.CreateBuffer(new(64, GpuBufferUsage.UniformBuffer));
        using var storage = factory.CreateBuffer(new(64, GpuBufferUsage.StructuredBufferReadOnly, 16));
        using var image = factory.CreateTexture(new(1, 1, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
        using var sampler = factory.CreateSampler(GpuSamplerDescription.Point);
        using var layout = factory.CreateResourceLayout(new(
            new("Uniform", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex, dynamic: true),
            new("Storage", GpuResourceKind.StructuredBufferReadOnly, GpuShaderStages.Vertex | GpuShaderStages.Fragment),
            new("Image", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment),
            new("Sampler", GpuResourceKind.Sampler, GpuShaderStages.Fragment)));
        using var set = factory.CreateResourceSet(new(layout, new GpuBufferRange(uniform, 0, 16), storage, image, sampler));

        Assert.NotNull(set);
        AssertValidated(device);
    }

    [NativeTheory]
    [InlineData(GpuResourceKind.StructuredBufferReadWrite)]
    [InlineData(GpuResourceKind.TextureReadWrite)]
    public void GraphicsLayoutRefusesWritableDescriptors(GpuResourceKind kind)
    {
        using var device = Open();
        var error = Assert.Throws<VulkanFeatureException>(() => device.Factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("Writable", kind, GpuShaderStages.Fragment))));
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, error.Reason);
        Assert.Equal(kind.ToString(), error.FeatureName);

        using var control = device.Factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("ReadOnly", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment)));
        AssertValidated(device);
    }

    [NativeFact]
    public void ResourceSetRefusesAWindowOutsideItsBuffer()
    {
        using var device = Open();
        var factory = device.Factory;
        using var buffer = factory.CreateBuffer(new(64, GpuBufferUsage.UniformBuffer));
        using var layout = factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("Constants", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex)));
        var error = Assert.Throws<GpuResourceSetException>(() =>
            factory.CreateResourceSet(new(layout, new GpuBufferRange(buffer, 0, 65))));
        Assert.Equal(GpuResourceSetRefusal.BufferWindowOutsideResource, error.Reason);
        Assert.Equal("Constants", error.ElementName);
        Assert.Equal(0, error.Binding);
        Assert.Equal(0u, error.RangeOffset);
        Assert.Equal(65u, error.RangeBytes);
        Assert.Equal(64u, error.BufferBytes);

        using var control = factory.CreateResourceSet(new(layout, buffer));
        AssertValidated(device);
    }

    [NativeFact]
    public void ResourceSetReportsMissingBufferUsage()
    {
        using var device = Open();
        var factory = device.Factory;
        using var vertex = factory.CreateBuffer(new(64, GpuBufferUsage.VertexBuffer));
        using var storage = factory.CreateBuffer(new(64, GpuBufferUsage.StructuredBufferReadOnly, 16));
        using var layout = factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("Storage", GpuResourceKind.StructuredBufferReadOnly, GpuShaderStages.Fragment)));
        var error = Assert.Throws<GpuResourceSetException>(() => factory.CreateResourceSet(new(layout, vertex)));
        Assert.Equal(GpuResourceSetRefusal.BufferUsageMissing, error.Reason);
        Assert.Equal("Storage", error.ElementName);
        Assert.Equal(0, error.Binding);
        Assert.Equal(GpuResourceKind.StructuredBufferReadOnly, error.ResourceKind);
        Assert.Equal(GpuBufferUsage.VertexBuffer, error.ActualBufferUsage);
        Assert.Equal(GpuBufferUsage.StructuredBufferReadOnly, error.RequiredBufferUsage);

        using var control = factory.CreateResourceSet(new(layout, storage));
        AssertValidated(device);
    }

    [NativeFact]
    public void UniformLayoutRefusesNonUniformBufferWithControlReason()
    {
        using var device = Open();
        var factory = device.Factory;
        using var vertex = factory.CreateBuffer(new(64, GpuBufferUsage.VertexBuffer));
        using var uniform = factory.CreateBuffer(new(64, GpuBufferUsage.UniformBuffer));
        using var layout = factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("Constants", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex)));

        var error = Assert.Throws<VulkanResourceSetRingException>(() => factory.CreateResourceSet(new(layout, vertex)));
        Assert.Equal(VulkanResourceSetRingRefusal.UniformBufferNotRingBacked, error.Reason);
        Assert.Equal("resource", error.ParamName);
        Assert.Equal("Constants", error.ElementName);
        Assert.Equal(0, error.Binding);
        Assert.Equal(GpuBufferUsage.VertexBuffer, error.ActualUsage);

        using var control = factory.CreateResourceSet(new(layout, uniform));
        AssertValidated(device);
    }

    [NativeFact]
    public void StorageLayoutRefusesUniformOnlyBufferWithControlReason()
    {
        using var device = Open();
        var factory = device.Factory;
        using var uniform = factory.CreateBuffer(new(64, GpuBufferUsage.UniformBuffer));
        using var storage = factory.CreateBuffer(new(64, GpuBufferUsage.StructuredBufferReadOnly, 16));
        using var layout = factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("Storage", GpuResourceKind.StructuredBufferReadOnly, GpuShaderStages.Fragment)));

        var error = Assert.Throws<VulkanResourceSetRingException>(() => factory.CreateResourceSet(new(layout, uniform)));
        Assert.Equal(VulkanResourceSetRingRefusal.RingBufferUsedAsStorage, error.Reason);
        Assert.Equal("resource", error.ParamName);
        Assert.Equal("Storage", error.ElementName);
        Assert.Equal(0, error.Binding);
        Assert.Equal(GpuResourceKind.StructuredBufferReadOnly, error.ResourceKind);

        using var control = factory.CreateResourceSet(new(layout, storage));
        AssertValidated(device);
    }

    [NativeFact]
    public void DynamicWritableLayoutReportsUniformOnlyOptionFirst()
    {
        using var device = Open();
        var error = Assert.Throws<GpuResourceLayoutException>(() => device.Factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("Writable", GpuResourceKind.TextureReadWrite, GpuShaderStages.Fragment, dynamic: true))));
        Assert.Equal(GpuResourceLayoutRefusal.DynamicOffsetUnsupportedForKind, error.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, error.Backend);
        Assert.Equal("element", error.ParamName);
        Assert.Equal("Writable", error.ElementName);
        Assert.Equal(0, error.Binding);
        Assert.Equal(GpuResourceKind.TextureReadWrite, error.ResourceKind);
        AssertValidated(device);
    }

    [NativeFact]
    public void GraphicsLayoutRefusesComputeVisibility()
    {
        using var device = Open();
        var error = Assert.Throws<VulkanFeatureException>(() => device.Factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("Image", GpuResourceKind.TextureReadOnly, GpuShaderStages.Compute))));
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, error.Reason);
        Assert.Equal(nameof(GpuShaderStages.Compute), error.FeatureName);

        using var control = device.Factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("Image", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment)));
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public async Task ParkedDescriptorAllocationLeavesQueueOperationsAvailable()
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        var factory = device.Factory;
        using var sampler = factory.CreateSampler(GpuSamplerDescription.Point);
        using var layout = factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("Sampler", GpuResourceKind.Sampler, GpuShaderStages.Fragment)));
        using var commands = factory.CreateCommandList();
        using var ready = factory.CreateFence();
        using var completion = factory.CreateFence();
        commands.Begin();
        commands.End();
        device.Submit(commands, ready);
        device.WaitForIdle();
        commands.Begin();
        commands.End();

        fixture.Invoke(CandidateFixture.Command.HoldDescriptorAllocation);
        Task entered = Task.Run(() => fixture.Invoke(CandidateFixture.Command.AwaitDescriptorAllocation));
        Task<IGpuResourceSet> creating = Task.Run(() => factory.CreateResourceSet(new(layout, sampler)));
        try
        {
            Assert.Same(entered, await Task.WhenAny(entered, creating));
            Assert.True(ready.Signaled);
            device.Submit(commands, completion);
            device.WaitForIdle();
            Assert.True(completion.Signaled);
            Assert.False(creating.IsCompleted);
        }
        finally
        {
            fixture.Invoke(CandidateFixture.Command.ReleaseDescriptorAllocation);
            await entered;
            using var set = await creating;
        }
        AssertValidated(device);
    }
}
