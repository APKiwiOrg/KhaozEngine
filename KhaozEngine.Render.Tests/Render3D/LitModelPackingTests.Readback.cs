using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class LitModelPackingTests
{
    static readonly Vector4 Probe = new(2, -1, 3, 1);

    [GpuFact]
    public void LitModelPackingRecoversHostMatricesArraysAndMixedStorage()
    {
        var program = Bundle().Get("litPacking.readback");
        using var gpu = GpuDeviceContext.CreateHeadless();
        var device = gpu.GpuDevice;
        var factory = device.Factory;

        var frame = new byte[ModelRenderer.UboBytes];
        Store(frame, 0, Matrix(0));
        Store(frame, (int)ModelRenderer.HeaderBytes, Marker(1));
        Store(frame, (int)(ModelRenderer.HeaderBytes + ModelRenderer.LightArrayBytes - 16), Marker(2));
        Store(frame, (int)(ModelRenderer.HeaderBytes + 2 * ModelRenderer.LightArrayBytes - 16), Marker(3));
        Store(frame, (int)(ModelRenderer.ShadowTailOffset + 3 * 64), Matrix(4));
        Store(frame, (int)ShadowOffset(nameof(ModelRenderer.ShadowUbo.Params)), Marker(5));
        Store(frame, (int)ShadowOffset(nameof(ModelRenderer.ShadowUbo.Params2)), Marker(37));
        Store(frame, (int)ShadowOffset(nameof(ModelRenderer.ShadowUbo.NormalOffsets)), Marker(38));
        Store(frame, (int)ModelRenderer.RenderOriginOffset, Marker(6));
        Store(frame, (int)(ModelRenderer.PointShadowTailOffset + ModelRenderer.LightArrayBytes - 16), Marker(7));
        Store(frame, (int)(ModelRenderer.PointShadowTailOffset + ModelRenderer.LightArrayBytes), Marker(8));
        Store(frame, (int)(ModelRenderer.PointShadowTailOffset + ModelRenderer.LightArrayBytes + 16), Marker(9));
        Store(frame, (int)ModelRenderer.PointShadowTransientTailOffset, Marker(10));
        Store(frame, (int)ModelRenderer.ClusterTailOffset, Marker(11));
        Store(frame, (int)(ModelRenderer.ClusterTailOffset + 16), Marker(12));
        Store(frame, (int)ModelRenderer.InteriorCutWindowOffset, Marker(13));
        Store(frame, (int)(ModelRenderer.InteriorCutWindowOffset + 16), Marker(14));
        Store(frame, (int)IndirectUniforms.TailOffset, Marker(15));
        Store(frame, frame.Length - 16, Marker(16));

        uint drawOffset = ModelRenderer.SkinnedMainSlotBytes;
        var draw = new byte[drawOffset * 2];
        Store(draw, (int)drawOffset, Matrix(17));
        Store(draw, (int)drawOffset + 64, new Matrix4x4(
            17, -18, 19, -20, 21, -22, 23, -24, 25, -26, 27, -28, 29, -30, 31, -32));
        var palette = new Matrix4x4[SkinningMath.MaxBonesPerDraw];
        palette[126] = Matrix(18);
        palette[127] = Matrix(21);
        var previousPalette = new byte[SkinnedMotionPalette.SlotBytes];
        uint previousModelBytes = SkinnedMotionPalette.PayloadBytes - SkinnedBonePalette.SlotBytes;
        Store(previousPalette, 0, Matrix(35));
        Store(previousPalette, (int)(previousModelBytes + SkinnedBonePalette.SlotBytes - 64), Matrix(36));
        var material = new[] { new ModelRenderer.MaterialParamsUbo { Emissive = Marker(24) } };
        ModelRenderer.PointLightData[] lights =
        [
            new() { PosRadius = Marker(25), ColorIntensity = Marker(26) },
            new() { PosRadius = Marker(27), ColorIntensity = Marker(28) },
        ];
        var pointLights = new ModelRenderer.PointLightGpuData[lights.Length];
        ModelRenderer.BuildPointLightRecords(lights, pointLights, [-1, 7], [-1, 9], .125f, .25f);
        var clusters = new uint[(PointLightClusterBuilder.HeaderRegionUvec4s + 2) * 4];
        clusters[5] = (7u << PointLightClusterBuilder.CountBits) | 3u;
        clusters[^1] = unchecked((uint)-13);
        var water = new uint[WaterVolumeClusterBuilder.RecordRegionUInts + 2 * WaterVolumeClusterBuilder.RecordStrideUInts];
        for (int i = 0; i < 6; i++)
            Store(MemoryMarshal.AsBytes(water.AsSpan()), (WaterVolumeClusterBuilder.RecordRegionUInts + i * 4) * 4, Marker(29 + i));

        using var frameBuffer = Upload(device, frame);
        using var pointBuffer = Upload(device, pointLights, ModelRenderer.PointLightRecordBytes);
        using var clusterBuffer = Upload(device, clusters, 16);
        using var drawBuffer = Upload(device, draw);
        using var waterBuffer = Upload(device, water, 16);
        using var paletteBuffer = Upload(device, palette);
        using var previousPaletteBuffer = Upload(device, previousPalette);
        using var materialBuffer = Upload(device, material);
        using var image = factory.CreateTexture(GpuTextureDescription.Texture2D(1, 1,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
        device.UpdateTexture(image, [255, 0, 255, 255], 0, 0, 1, 1);

        const GpuShaderStages v = GpuShaderStages.Vertex, f = GpuShaderStages.Fragment;
        using var layout = factory.CreateResourceLayout(new GpuResourceLayoutDescription(
            new GpuResourceLayoutElement("Frame", GpuResourceKind.UniformBuffer, v | f),
            new GpuResourceLayoutElement("PointLights", GpuResourceKind.StructuredBufferReadOnly, f),
            new GpuResourceLayoutElement("PointLightClusters", GpuResourceKind.StructuredBufferReadOnly, f),
            new GpuResourceLayoutElement("DrawBlock", GpuResourceKind.UniformBuffer, v, dynamic: true),
            new GpuResourceLayoutElement("MarkerImage", GpuResourceKind.TextureReadOnly, f),
            new GpuResourceLayoutElement("MarkerSampler", GpuResourceKind.Sampler, f),
            new GpuResourceLayoutElement("WaterVolumes", GpuResourceKind.StructuredBufferReadOnly, f),
            new GpuResourceLayoutElement("Material", GpuResourceKind.UniformBuffer, f)));
        using var paletteLayout = factory.CreateResourceLayout(new GpuResourceLayoutDescription(
            new GpuResourceLayoutElement("Palette", GpuResourceKind.UniformBuffer, v),
            new GpuResourceLayoutElement("PreviousPalette", GpuResourceKind.UniformBuffer, v)));
        using var set = factory.CreateResourceSet(new GpuResourceSetDescription(layout, frameBuffer, pointBuffer,
            clusterBuffer, new GpuBufferRange(drawBuffer, 0, drawOffset), image, device.PointSampler, waterBuffer, materialBuffer));
        using var paletteSet = factory.CreateResourceSet(new GpuResourceSetDescription(paletteLayout, paletteBuffer, previousPaletteBuffer));

        Vector4[] expected =
        [
            Vector4.Transform(Probe, Matrix(0)), Marker(1), Marker(2), Marker(3),
            Vector4.Transform(Probe, Matrix(4)), Marker(5), Marker(6), Marker(7), Marker(8), Marker(9),
            Marker(10), Marker(11), Marker(12), Marker(13), Marker(14), Marker(15), Marker(16),
            Vector4.Transform(Probe, Matrix(17)), new(17, -18, 19, -20), new(21, -22, 23, -24),
            new(25, -26, 27, -28), new(29, -30, 31, -32),
            Vector4.Transform(Probe, Matrix(18)), Vector4.Transform(Probe, Matrix(21)), Marker(24),
            Marker(25), Marker(26), new(-1, .125f, .25f, -1), Marker(27), Marker(28), new(7, .125f, .25f, 9),
            new(7, 3, -13, 1), new(1, 0, 1, 1), Marker(29), Marker(30), Marker(31), Marker(32), Marker(33), Marker(34),
            Vector4.Transform(Probe, Matrix(35)), Vector4.Transform(Probe, Matrix(36)),
            Marker(37), Marker(38),
        ];
        using var target = factory.CreateTexture(GpuTextureDescription.Texture2D((uint)expected.Length, 1,
            GpuPixelFormat.R16G16B16A16Float, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        using var shaders = factory.CreateShaders(program);
        using var pipeline = factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            BlendAttachments = [GpuBlendAttachment.OverrideBlend],
            DepthStencil = GpuDepthStencilState.Disabled,
            Rasterizer = new GpuRasterizerState(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, false, false),
            Topology = GpuPrimitiveTopology.TriangleList,
            ResourceLayouts = [layout, paletteLayout],
            ShaderSet = shaders,
            VertexLayouts = [],
            Outputs = framebuffer.Outputs,
        });
        using var commands = factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(LitModelPackingTests)))
        {
            commands.SetFramebuffer(framebuffer);
            commands.ClearColorTarget(0, Color.Transparent);
            commands.SetPipeline(pipeline);
            commands.SetGraphicsResourceSet(0, set, drawOffset);
            commands.SetGraphicsResourceSet(1, paletteSet);
            commands.Draw(3);
        }
        device.Submit(commands);
        device.WaitForIdle();

        var pixels = TemporalTextureIo.Read(device, target);
        Assert.Equal(expected, Enumerable.Range(0, pixels.Length / 4).Select(i => new Vector4(pixels.AsSpan(i * 4, 4))));
    }

    static Vector4 Marker(int index) => new(index + .125f, -index - .25f, index + .5f, -index - .75f);

    static Matrix4x4 Matrix(int index) => new(
        index + 1, 2, 3, -4, 5, index + 6, -7, 8, 9, 10, index + 11, 12, -13, 14, 15, index + 16);

    static void Store<T>(Span<byte> target, int offset, T value) where T : unmanaged
        => MemoryMarshal.Write(target[offset..], in value);

    static IGpuBuffer Upload<T>(IGpuDevice device, T[] data, uint stride = 0) where T : unmanaged
    {
        var bytes = checked((uint)MemoryMarshal.AsBytes(data.AsSpan()).Length);
        var usage = stride == 0 ? GpuBufferUsage.UniformBuffer : GpuBufferUsage.StructuredBufferReadOnly;
        var buffer = device.Factory.CreateBuffer(new GpuBufferDescription(bytes, usage, stride));
        try
        {
            device.UpdateBuffer(buffer, 0, data);
            return buffer;
        }
        catch
        {
            try
            {
                buffer.Dispose();
            }
            catch
            {
                // Preserve the upload failure if the device also rejects disposal.
            }
            throw;
        }
    }
}
