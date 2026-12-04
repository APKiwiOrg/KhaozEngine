using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class CoverageProjectionGpuTests
{
    const float A = 1f + 1f / 4096f;
    const float Rounded = 1f + 1f / 2048f;
    static readonly Matrix4x4 Projection = new(
        1, 0, 0, 0,
        0, 4, -Rounded / 4, 0,
        0, 0, A / 4, 0,
        0, -3, 0, 1);

    [GpuTheory]
    [InlineData("coverage.cascade", "cascade")]
    [InlineData("coverage.model-motion", "motion")]
    public void Bundled_projection_rounds_each_product_before_cancellation(string programId, string probeVariant)
    {
        using var gpu = GpuDeviceContext.CreateHeadless();
        var vertex = Render3DShaderBundle.Get(programId);
        var fragment = GpuShaderBundle.FromAssembly(typeof(CoverageProjectionGpuTests).Assembly)
            .Get("coverageProjectionProbe.readback", probeVariant).Fragment;
        var program = new GpuShaderProgram(vertex.Id, vertex.Variant, vertex.VertexPreciseMath,
            vertex.Vertex, fragment, vertex.Bindings);
        float[] actual = ReadProjection(gpu.GpuDevice, program, probeVariant == "motion");
        float roundedProduct = (float)((double)A * (A / 4));
        float depth = (float)((double)roundedProduct - Rounded / 4);
        float[] expected = probeVariant == "motion" ? [depth, depth, -.5f, 1f] : [depth, 0, 0, 1f];
        Assert.Equal(expected, actual);
    }

    static float[] ReadProjection(IGpuDevice device, GpuShaderProgram program, bool motion)
    {
        var factory = device.Factory;
        using var output = factory.CreateTexture(GpuTextureDescription.Texture2D(
            1, 1, GpuPixelFormat.R32G32B32A32Float, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, output);
        using var shader = factory.CreateShaders(program);
        var owned = new List<IDisposable>();
        try
        {
            var dummyTexture = Own(factory.CreateTexture(GpuTextureDescription.Texture2D(
                1, 1, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled)));
            var bindings = program.Bindings.GroupBy(binding => binding.Set).Select(group =>
            {
                var layout = Own(factory.CreateResourceLayout(new(group.Select(binding =>
                    new GpuResourceLayoutElement(binding.Name, binding.Kind,
                        UsesVertexBinding(binding.Name) ? GpuShaderStages.Vertex : GpuShaderStages.Fragment)).ToArray())));
                var set = Own(factory.CreateResourceSet(new(layout, group.Select(Resource).ToArray())));
                return (layout, set);
            }).ToArray();
            using var pipeline = factory.CreateGraphicsPipeline(new GpuPipelineDescription
            {
                BlendAttachments = [GpuBlendAttachment.OverrideBlend],
                DepthStencil = GpuDepthStencilState.Disabled,
                Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, false, false),
                Topology = GpuPrimitiveTopology.TriangleList,
                ResourceLayouts = bindings.Select(pair => pair.layout).ToArray(),
                ShaderSet = shader,
                VertexLayouts = [],
                Outputs = framebuffer.Outputs,
            });
            using var commands = factory.CreateCommandList();
            using (GpuRecording.Open(device, commands, nameof(CoverageProjectionGpuTests)))
            {
                commands.SetFramebuffer(framebuffer);
                commands.ClearColorTarget(0, new Color(-1, -1, -1, -1));
                commands.SetPipeline(pipeline);
                for (int set = 0; set < bindings.Length; set++)
                    commands.SetGraphicsResourceSet((uint)set, bindings[set].set);
                commands.Draw(3);
            }
            device.Submit(commands);
            device.WaitForIdle();
            return TemporalTextureIo.Read(device, output);

            IGpuBindableResource Resource(GpuShaderBinding binding) => binding.Kind switch
            {
                GpuResourceKind.UniformBuffer => Uniform(binding.Name),
                GpuResourceKind.StructuredBufferReadOnly => Storage(binding.Name),
                GpuResourceKind.TextureReadOnly => dummyTexture,
                GpuResourceKind.Sampler => device.LinearSampler,
                _ => throw new InvalidOperationException("Unexpected coverage probe binding kind."),
            };
        }
        finally
        {
            for (int index = owned.Count - 1; index >= 0; index--)
                owned[index].Dispose();
        }

        T Own<T>(T resource) where T : IDisposable { owned.Add(resource); return resource; }

        IGpuBuffer Uniform(string name)
        {
            float[] words = new float[name switch
            {
                "U" => (int)ModelRenderer.UboBytes / sizeof(float),
                "VBlock" => motion ? 32 : 40,
                "MotionFrame" => 36,
                "CoverageDraw" => 20,
                _ => 4,
            }];
            switch (name)
            {
                case "U":
                    WriteMatrix(words, 0, new Matrix4x4(
                        1, 0, 0, 0, 0, 4, 0, 0, 0, 0, 0, 0, 0, -3, .5f, 1));
                    break;
                case "VBlock":
                    WriteMatrix(words, 0, motion ? Matrix4x4.Identity : Projection);
                    break;
                case "MotionFrame":
                    WriteMatrix(words, 0, Projection);
                    WriteMatrix(words, 16, Projection);
                    words[32] = 1;
                    break;
                case "CoverageDraw":
                    WriteMatrix(words, 4, Matrix4x4.Identity);
                    break;
            }
            var buffer = Own(factory.CreateBuffer(new((uint)(words.Length * sizeof(float)), GpuBufferUsage.UniformBuffer)));
            device.UpdateBuffer(buffer, 0, words);
            return buffer;
        }

        IGpuBuffer Storage(string name)
        {
            uint[] words = name switch
            {
                "CoverageStatic" => [0, 1, 2],
                "CoverageCurrent" => Vertices(0),
                "CoveragePrevious" => Vertices(.5f),
                _ => [0],
            };
            var buffer = Own(factory.CreateBuffer(new((uint)(words.Length * sizeof(uint)),
                GpuBufferUsage.StructuredBufferReadOnly, sizeof(uint))));
            device.UpdateBuffer(buffer, 0, words);
            return buffer;
        }
    }

    static bool UsesVertexBinding(string name) =>
        name is "U" or "VBlock" or "CoverageDraw" or "CoverageStatic" or "CoverageCurrent" or "CoveragePrevious" or "MotionFrame";

    static uint[] Vertices(float offsetX)
    {
        var vertices = new uint[3 * 16];
        var floats = MemoryMarshal.Cast<uint, float>(vertices.AsSpan());
        ReadOnlySpan<Vector2> triangle = [new(-1, 1), new(3, 1), new(-1, 0)];
        for (int vertex = 0; vertex < triangle.Length; vertex++)
        {
            int start = vertex * 16;
            floats[start] = triangle[vertex].X + offsetX;
            floats[start + 1] = triangle[vertex].Y;
            floats[start + 2] = A;
            floats[start + 4] = 1;
        }
        return vertices;
    }

    static void WriteMatrix(float[] words, int offset, Matrix4x4 matrix) =>
        MemoryMarshal.Write(MemoryMarshal.AsBytes(words.AsSpan(offset, 16)), in matrix);
}
