using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("NativeDeviceLifecycle")]
public sealed class ImportedResourceParameterGpuTests
{
    [Theory]
    [InlineData(1, 4)]
    [InlineData(7, 10)]
    public void Emitted_spirv_uses_every_descriptor_in_the_fragment_layout(int tailBase, int slotCount)
    {
        var program = ProbeProgram(tailBase);
        var descriptors = SpirvResourceDecorations.Read(program.Fragment.Spirv.ToArray(), program.Id);
        Assert.Equal(Enumerable.Range(0, slotCount).Select(slot => (0u, (uint)slot)),
            descriptors.Values.Select(slot => (slot.Set, slot.Binding)).Order());
    }

    [GpuTheory]
    [InlineData(1, 96, 108, 120)]
    [InlineData(7, 120, 140, 176)]
    public void Imported_helper_samples_the_bound_tail_after_each_prefix(int tailBase, int r, int g, int b)
    {
        using var gpu = GpuDeviceContext.CreateHeadless();
        var device = gpu.GpuDevice;
        var factory = device.Factory;
        using var prefix = CreateUniform(device, new Vector4(8, 12, 16, 0) / 255);
        using var tail = CreateUniform(device, new Vector4(4, 8, 12, 0) / 255);
        using var tailTex = CreateTexture(device, [64, 64, 64, 255, 128, 128, 128, 255]);
        using var red = tailBase == 7 ? CreateTexture(device, [16, 0, 0, 255, 48, 0, 0, 255]) : null;
        using var green = tailBase == 7 ? CreateTexture(device, [0, 32, 0, 255, 0, 64, 0, 255]) : null;
        using var blue = tailBase == 7 ? CreateTexture(device, [0, 0, 48, 255, 0, 0, 80, 255]) : null;

        using var layout = factory.CreateResourceLayout(new GpuResourceLayoutDescription(
        [
            Element("Prefix", GpuResourceKind.UniformBuffer),
            .. tailBase == 7 ? new[]
            {
                Element("RedTex", GpuResourceKind.TextureReadOnly), Element("RedSampler", GpuResourceKind.Sampler),
                Element("GreenTex", GpuResourceKind.TextureReadOnly), Element("GreenSampler", GpuResourceKind.Sampler),
                Element("BlueTex", GpuResourceKind.TextureReadOnly), Element("BlueSampler", GpuResourceKind.Sampler),
            } : [],
            Element("Tail", GpuResourceKind.UniformBuffer),
            Element("TailTex", GpuResourceKind.TextureReadOnly),
            Element("TailSampler", GpuResourceKind.Sampler),
        ]));
        using var set = factory.CreateResourceSet(new GpuResourceSetDescription(layout,
            tailBase == 7
                ? [prefix, red!, device.LinearSampler, green!, device.PointSampler, blue!, device.LinearSampler,
                    tail, tailTex, device.LinearSampler]
                : [prefix, tail, tailTex, device.LinearSampler]));
        using var target = factory.CreateTexture(GpuTextureDescription.Texture2D(1, 1,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        using var shaders = factory.CreateShaders(ProbeProgram(tailBase));
        using var pipeline = factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            BlendAttachments = [GpuBlendAttachment.OverrideBlend],
            DepthStencil = GpuDepthStencilState.Disabled,
            Rasterizer = new GpuRasterizerState(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, false, false),
            Topology = GpuPrimitiveTopology.TriangleList,
            ResourceLayouts = [layout],
            ShaderSet = shaders,
            VertexLayouts = [new(new GpuVertexElement("Position", GpuVertexElementFormat.Float2))],
            Outputs = framebuffer.Outputs,
        });
        using var vertices = factory.CreateBuffer(new GpuBufferDescription(24, GpuBufferUsage.VertexBuffer));
        device.UpdateBuffer<Vector2>(vertices, 0, [new(-1, -1), new(3, -1), new(-1, 3)]);
        using var commands = factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(ImportedResourceParameterGpuTests)))
        {
            commands.SetFramebuffer(framebuffer);
            commands.ClearColorTarget(0, Color.Transparent);
            commands.SetPipeline(pipeline);
            commands.SetGraphicsResourceSet(0, set);
            commands.SetVertexBuffer(0, vertices);
            commands.Draw(3);
        }
        device.Submit(commands);
        device.WaitForIdle();

        var pixel = GpuReadback.ToRgba(device, target, 1, 1);
        Assert.InRange(pixel[0], r - 1, r + 1);
        Assert.InRange(pixel[1], g - 1, g + 1);
        Assert.InRange(pixel[2], b - 1, b + 1);
        Assert.Equal(255, pixel[3]);
    }

    private static GpuShaderProgram ProbeProgram(int tailBase) =>
        GpuShaderBundle.FromAssembly(typeof(ImportedResourceParameterGpuTests).Assembly)
            .Get($"resourceProbe.base{tailBase}");

    private static GpuResourceLayoutElement Element(string name, GpuResourceKind kind) =>
        new(name, kind, GpuShaderStages.Fragment);

    private static IGpuBuffer CreateUniform(IGpuDevice device, Vector4 colour)
    {
        var buffer = device.Factory.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.UniformBuffer));
        device.UpdateBuffer(buffer, 0, colour);
        return buffer;
    }

    private static IGpuTexture CreateTexture(IGpuDevice device, byte[] texels)
    {
        var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            2, 1, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
        device.UpdateTexture(texture, texels, 0, 0, 2, 1);
        return texture;
    }
}
