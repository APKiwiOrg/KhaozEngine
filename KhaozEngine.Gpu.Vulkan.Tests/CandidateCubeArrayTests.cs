using KhaozEngine.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [Trait("Issue", "2029")]
    [InlineData(false)]
    [InlineData(true)]
    public void CubeArrayShaderSamplesTheSecondCube(bool managed)
    {
        using var device = OpenTextureParityDevice(managed);
        var factory = device.Factory;
        using var cube = factory.CreateTexture(new(1, 1, MipFormat,
            GpuTextureUsage.Sampled | GpuTextureUsage.Cubemap, arrayLayers: 2));
        byte[] first = [191, 23, 7, 255];
        byte[] second = [11, 79, 173, 255];
        for (uint face = 0; face < 12; face++)
            device.UpdateTexture(cube, face < 6 ? first : second, 0, 0, 1, 1, 0, face);

        using var target = factory.CreateTexture(new(1, 1, MipFormat, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        var program = GpuShaderBundle.FromAssembly(typeof(CandidateTests).Assembly).Get("draw-cube-array");
        using var shaders = factory.CreateShaders(program);
        using var empty = factory.CreateResourceLayout(new());
        using var layout = factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("pointSampler", GpuResourceKind.Sampler, GpuShaderStages.Fragment),
            new GpuResourceLayoutElement("source", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment)));
        var desc = PipelineDescription(shaders, layout);
        desc.ResourceLayouts = [empty, empty, layout];
        using var pipeline = factory.CreateGraphicsPipeline(desc);
        using var set = factory.CreateResourceSet(new(layout, device.PointSampler, cube));
        using var commands = factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(CubeArrayShaderSamplesTheSecondCube)))
        {
            commands.SetFramebuffer(framebuffer);
            commands.SetPipeline(pipeline);
            commands.SetGraphicsResourceSet(2, set);
            commands.Draw(3);
        }
        device.Submit(commands);
        Assert.Equal(second, GpuReadback.ToRgba(device, target, 1, 1));
        AssertTextureParityValidated(device);
    }
}
