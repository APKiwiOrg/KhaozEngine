using KhaozEngine.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    [Trait("Issue", "2029")]
    public void CubeArrayShaderSamplesTheSecondCube()
    {
        using var device = Open();
        var factory = device.Factory;
        using var cube = factory.CreateTexture(new(1, 1, MipFormat,
            GpuTextureUsage.Sampled | GpuTextureUsage.Cubemap, arrayLayers: 2));
        byte[] first = [191, 23, 7, 255];
        byte[] second = [11, 79, 173, 255];
        for (uint face = 0; face < 12; face++)
            device.UpdateTexture(cube, face < 6 ? first : second, 0, 0, 1, 1, 0, face);

        AssertSampled(device, "draw-cube-array", cube, second);
    }

    [NativeFact]
    public void AOneLayerArrayShaderSamplesTheArrayTexture()
    {
        using var device = Open();
        using var array = device.Factory.CreateTexture(GpuTextureDescription.Texture2DArray(
            1, 1, MipFormat, GpuTextureUsage.Sampled, arrayLayers: 1, mipLevels: 1));
        byte[] texel = [11, 79, 173, 255];
        device.UpdateTexture(array, texel, 0, 0, 1, 1);
        AssertSampled(device, "draw-array", array, texel);
    }

    static void AssertSampled(IGpuDevice device, string id, IGpuTexture source, byte[] expected)
    {
        var factory = device.Factory;
        using var target = factory.CreateTexture(new(1, 1, MipFormat, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        var program = GpuShaderBundle.FromAssembly(typeof(CandidateTests).Assembly).Get(id);
        using var shaders = factory.CreateShaders(program);
        using var empty = factory.CreateResourceLayout(new());
        using var layout = factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("pointSampler", GpuResourceKind.Sampler, GpuShaderStages.Fragment),
            new GpuResourceLayoutElement("source", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment)));
        var desc = PipelineDescription(shaders, layout);
        desc.ResourceLayouts = [empty, empty, layout];
        using var pipeline = factory.CreateGraphicsPipeline(desc);
        using var set = factory.CreateResourceSet(new(layout, device.PointSampler, source));
        using var commands = factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, id))
        {
            commands.SetFramebuffer(framebuffer);
            commands.SetPipeline(pipeline);
            commands.SetGraphicsResourceSet(2, set);
            commands.Draw(3);
        }
        device.Submit(commands);
        Assert.Equal(expected, GpuReadback.ToRgba(device, target, 1, 1));
        AssertValidated(device);
    }
}
