using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    [Trait("Issue", "506")]
    public void AConsumerDisposingTheSharedSamplersLeavesTheDeviceTheOwner()
    {
        using var device = Assert.IsType<CppGpuDevice>(Open());
        using var source = device.Factory.CreateTexture(GpuTextureDescription.Texture2DArray(
            1, 1, MipFormat, GpuTextureUsage.Sampled, arrayLayers: 1, mipLevels: 1));
        byte[] texel = [191, 23, 7, 255];
        device.UpdateTexture(source, texel, 0, 0, 1, 1);
        var point = device.PointSampler;
        var linear = device.LinearSampler;
        point.Dispose();
        linear.Dispose();

        Assert.Same(point, device.PointSampler);
        Assert.Same(linear, device.LinearSampler);
        AssertSampled(device, "draw-array", source, texel);
        using var layout = device.Factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("linearSampler", GpuResourceKind.Sampler, GpuShaderStages.Fragment)));
        device.Factory.CreateResourceSet(new(layout, linear)).Dispose();

        // The close still destroys the pair, which the validation layer reports when it does not.
        source.Dispose();
        layout.Dispose();
        device.Dispose();
        var validation = device.ValidationState;
        Assert.Equal((true, 0u), (validation.Armed, validation.Errors));
    }
}
