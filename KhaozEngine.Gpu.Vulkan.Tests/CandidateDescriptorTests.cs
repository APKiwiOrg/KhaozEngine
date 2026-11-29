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
}
