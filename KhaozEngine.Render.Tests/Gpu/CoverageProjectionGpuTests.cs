using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("NativeDeviceLifecycle")]
public sealed class CoverageProjectionGpuTests
{
    const float A = 1f + 1f / 4096f;
    const float Rounded = 1f + 1f / 2048f;
    const float BottomY = 1f - 1f / 8388608f;
    static readonly Matrix4x4 Projection = new(
        1, 0, 0, 0,
        0, 16777216, -Rounded / 4, 0,
        0, 0, A / 4, 0,
        0, -16777215, 0, 1);

    static readonly (string Id, CoverageProjectionRoute Route, string FixtureVariant)[] Programs =
    [
        ("coverage.cascade", CoverageProjectionRoute.Cascade, "cascade"),
        ("coverage.cascade-dissolve", CoverageProjectionRoute.CascadeDissolve, "cascade-dissolve"),
        ("coverage.model", CoverageProjectionRoute.Model, "model"),
        ("coverage.model-motion", CoverageProjectionRoute.Motion, "motion"),
        ("coverage.outline-full", CoverageProjectionRoute.Outline, "outline"),
        ("coverage.point", CoverageProjectionRoute.Point, "point"),
        ("coverage.point-dissolve", CoverageProjectionRoute.PointDissolve, "point-dissolve"),
    ];

    public static IEnumerable<object[]> ProgramIds => Programs.Select(program => new object[] { program.Id, program.FixtureVariant });

    [Fact]
    public void Readback_rows_cover_each_distinct_shipped_pulled_vertex_on_every_target()
    {
        var shipped = ((GpuShaderBundle)Render3DShaderBundle.Source).Programs
            .Where(program => program.Id.StartsWith("coverage.", StringComparison.Ordinal))
            .Select(program => program.Vertex).ToArray();
        var probes = Programs.Select(program => Render3DShaderBundle.Get(program.Id).Vertex).ToArray();
        var fragments = Programs.Select(program => CoverageProjectionReadback.Program(program.Route).Fragment).ToArray();
        Check(stage => Convert.ToHexString(SHA256.HashData(stage.Spirv.Span)));
        Check(stage => stage.Hlsl);
        Check(stage => stage.Msl);

        void Check(Func<GpuShaderStageCode, string> payload)
        {
            var tested = probes.Select(payload).Order(StringComparer.Ordinal);
            Assert.Equal(shipped.Select(payload).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), tested);
            Assert.Equal(Programs.Length, fragments.Select(payload).Distinct(StringComparer.Ordinal).Count());
        }
    }

    [GpuTheory, MemberData(nameof(ProgramIds))]
    public void Bundled_projection_rounds_each_product_before_cancellation(string programId, string expectedVariant)
    {
        using var gpu = GpuDeviceContext.CreateHeadless();
        var vertex = Render3DShaderBundle.Get(programId);
        var route = Programs.Single(item => item.Id == programId).Route;
        var selected = CoverageProjectionReadback.Program(route);
        var program = new GpuShaderProgram(selected.Id, selected.Variant, vertex.VertexPreciseMath,
            vertex.Vertex, selected.Fragment, vertex.Bindings);
        var expected = GpuShaderBundle.FromAssembly(typeof(CoverageProjectionGpuTests).Assembly)
            .Get("coverageProjectionProbe.projection", expectedVariant);
        var backend = gpu.GpuDevice.Backend;
        var request = new GpuShaderRequest(backend, GpuShaderRequestRoute.Bundled, expected.Id, expected.Variant,
            new GpuShaderCompileOptions(vertex.VertexPreciseMath),
            [GpuShaderRequestObservation.BundleStage(backend, GpuShaderStages.Vertex, vertex.Vertex),
             GpuShaderRequestObservation.BundleStage(backend, GpuShaderStages.Fragment, expected.Fragment)]);
        float[] actual = ReadProjection(gpu.GpuDevice, program, route, request);
        float top = RoundedDepth(1), bottom = RoundedDepth(BottomY);
        // The centre pixel is halfway between the two clip-space Y edges.
        double centre = ((double)top + bottom) / 2;
        double fusedResidual = DepthProduct - (float)DepthProduct;
        // Interpolated depth may round within Vulkan's floating-point computation rules and D3D11.3 section 3.1.3.2,
        // so the centre need only sit nearer than a quarter of the residual a fused depth product keeps.
        Assert.InRange(actual[0], centre - fusedResidual / 4, centre + fusedResidual / 4);
        float[] flat = route switch
        {
            CoverageProjectionRoute.Cascade or CoverageProjectionRoute.CascadeDissolve => [top, 0, 1],
            CoverageProjectionRoute.Motion => [top, top, -.5f],
            _ => [0, 0, 1],
        };
        Assert.Equal(flat, actual[1..]);
    }

    const double DepthProduct = (double)A * (A / 4);

    static float RoundedDepth(float y)
    {
        float yProduct = (float)((double)y * (-Rounded / 4));
        return (float)((double)yProduct + (float)DepthProduct);
    }

    static float[] ReadProjection(IGpuDevice device, GpuShaderProgram program, CoverageProjectionRoute route,
        GpuShaderRequest expected)
    {
        var factory = device.Factory;
        using var output = factory.CreateTexture(GpuTextureDescription.Texture2D(
            1, 1, GpuPixelFormat.R32G32B32A32Float, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, output);
        var requests = new List<GpuShaderRequest>();
        var previousObserver = GpuShaderRequestObservation.Observer;
        IGpuShaderSet created;
        try
        {
            GpuShaderRequestObservation.Observer = requests.Add;
            created = factory.CreateShaders(program);
        }
        finally
        {
            GpuShaderRequestObservation.Observer = previousObserver;
        }
        using var shader = created;
        Assert.NotEmpty(requests);
        foreach (var observed in requests)
        {
            Assert.Equal((expected.Backend, expected.Route, expected.ProgramId, expected.Variant, expected.Options),
                (observed.Backend, observed.Route, observed.ProgramId, observed.Variant, observed.Options));
            Assert.Equal(expected.Stages.ToArray(), observed.Stages.ToArray());
        }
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
            bool cascade = route is CoverageProjectionRoute.Cascade or CoverageProjectionRoute.CascadeDissolve;
            bool point = route is CoverageProjectionRoute.Point or CoverageProjectionRoute.PointDissolve;
            float[] words = new float[name switch
            {
                "U" => point ? 36 : (int)ModelRenderer.UboBytes / sizeof(float),
                "VBlock" => cascade ? 40 : 32,
                "Draw" => 40,
                "Caster" => 20,
                "MotionFrame" => 36,
                "CoverageDraw" => 20,
                _ => 4,
            }];
            switch (name)
            {
                case "U":
                    WriteMatrix(words, 0, Projection);
                    break;
                case "VBlock":
                    WriteMatrix(words, 0, cascade ? Projection : Matrix4x4.Identity);
                    if (cascade) WriteMatrix(words, 16, Matrix4x4.Identity);
                    break;
                case "Draw":
                    WriteMatrix(words, 0, Projection);
                    WriteMatrix(words, 16, Matrix4x4.Identity);
                    break;
                case "Caster":
                    WriteMatrix(words, 0, Matrix4x4.Identity);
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
        name is "U" or "VBlock" or "Draw" or "Caster" or "CoverageDraw" or "CoverageStatic" or "CoverageCurrent"
            or "CoveragePrevious" or "MotionFrame";

    static uint[] Vertices(float offsetX)
    {
        var vertices = new uint[3 * 16];
        var floats = MemoryMarshal.Cast<uint, float>(vertices.AsSpan());
        ReadOnlySpan<Vector2> triangle = [new(-1, 1), new(3, 1), new(-1, BottomY)];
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
