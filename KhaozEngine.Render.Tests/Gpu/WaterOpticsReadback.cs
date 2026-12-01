using System;
using System.IO;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;

namespace KhaozEngine.Tests.Gpu;

internal static class WaterOpticsReadback
{
    static readonly GpuShaderBundle Bundle = GpuShaderBundle.FromAssembly(typeof(WaterOpticsReadback).Assembly);

    internal static GpuShaderProgram Program(string id) => Bundle.Get(id);

    internal static uint[] Read(IGpuDevice device, string id, int pixels, IGpuBuffer input, IGpuTexture? optics = null)
    {
        var factory = device.Factory;
        GpuResourceLayoutElement[] elements = optics is null
            ? [new("Inputs", GpuResourceKind.StructuredBufferReadOnly, GpuShaderStages.Fragment)]
            : [new("Queries", GpuResourceKind.UniformBuffer, GpuShaderStages.Fragment),
                new("Optics", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment)];
        IGpuBindableResource[] bindings = optics is null ? [input] : [input, optics];
        using var layout = factory.CreateResourceLayout(new GpuResourceLayoutDescription(elements));
        using var set = factory.CreateResourceSet(new GpuResourceSetDescription(layout, bindings));
        using var target = factory.CreateTexture(GpuTextureDescription.Texture2D((uint)pixels, 1,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        using var shaders = factory.CreateShaders(Program(id));
        using var pipeline = factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            BlendAttachments = [GpuBlendAttachment.OverrideBlend],
            DepthStencil = GpuDepthStencilState.Disabled,
            Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, false, false),
            Topology = GpuPrimitiveTopology.TriangleList,
            ResourceLayouts = [layout],
            ShaderSet = shaders,
            VertexLayouts = [],
            Outputs = framebuffer.Outputs,
        });
        using var commands = factory.CreateCommandList();
        commands.Begin();
        commands.SetFramebuffer(framebuffer);
        commands.ClearColorTarget(0, Color.Black);
        commands.SetPipeline(pipeline);
        commands.SetGraphicsResourceSet(0, set);
        commands.Draw(3);
        commands.End();
        device.Submit(commands);
        device.WaitForIdle();
        return MemoryMarshal.Cast<byte, uint>(GpuReadback.ToRgba(device, target, pixels, 1)).ToArray();
    }

    internal static string? EvidenceDirectory(string name)
    {
        string? root = Environment.GetEnvironmentVariable("KE_WATER_EMISSION_EVIDENCE_DIR");
        if (string.IsNullOrWhiteSpace(root)) return null;
        string directory = Path.Combine(root, name);
        Directory.CreateDirectory(directory);
        return directory;
    }
}
