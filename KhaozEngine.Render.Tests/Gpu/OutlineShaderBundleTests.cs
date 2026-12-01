using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class OutlineShaderBundleTests
{
    public static TheoryData<string, string> Keys
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var route in OutlineShaderFixtures.Routes)
                data.Add(route.Id, route.Variant);
            return data;
        }
    }

    [Theory, MemberData(nameof(Keys))]
    public void BundledOutlineMatchesTheLivePipeline(string id, string variant)
    {
        var program = Render3DShaderBundle.Get(id, variant);
        var route = OutlineShaderFixtures.Find(id, variant);
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        if (id.StartsWith("outline.silhouette", StringComparison.Ordinal))
        {
            using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
            using var renderer = new SilhouetteRenderer(device, OutlineShaderFixtures.SilhouetteOutputs(
                id == "outline.silhouette-motion", variant.Length != 0), retired);
            var pipeline = Assert.Single(factory.GraphicsPipelines,
                request => request.Program is { } actual && actual.Id == id && actual.Variant == variant);
            Assert.Same(program, pipeline.Program);
            Validate(pipeline.Description, program, route.VertexInputs);
            return;
        }

        using var resources = new RenderResources(device, 64, 64, hdrColor: false);
        using var output = factory.CreateTexture(GpuTextureDescription.Texture2D(
            64, 64, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = factory.CreateFramebuffer(null, output);
        using var outline = new TargetOutlineRenderer(device, target.Outputs);
        using var vertices = factory.CreateBuffer(new GpuBufferDescription(
            3 * ModelVertex.SizeInBytes, GpuBufferUsage.VertexBuffer));
        using var indices = factory.CreateBuffer(new GpuBufferDescription(
            3 * sizeof(ushort), GpuBufferUsage.IndexBuffer));
        using var cut = factory.CreateTexture(GpuTextureDescription.Texture2D(
            4, 4, GpuPixelFormat.R8UNorm, GpuTextureUsage.Sampled));
        outline.SetInteriorCut(cut, default);
        using var skinned = factory.CreateBuffer(new GpuBufferDescription(
            3 * SkinnedVertex.SizeInBytes, GpuBufferUsage.VertexBuffer));
        using var commands = new RecordingGpuCommandList(factory.CreateCommandList())
        {
            CaptureBindings = true,
            CommandTrace = [],
        };
        outline.EnsureCapacity(2);
        outline.BeginGroup(Matrix4x4.Identity);
        outline.EnqueueRigid(vertices, indices, 3, GpuIndexFormat.UInt16, null, 0, Matrix4x4.Identity,
            alphaCutoff: 0f, dissolve: 0f, dissolveComplement: false, renderOrigin: Vector3.Zero, cutInsideInteriors: true);
        outline.EnqueueSkinnedGpu(skinned, indices, 3, GpuIndexFormat.UInt16, null, [Matrix4x4.Identity], 1,
            Matrix4x4.Identity, alphaCutoff: 0f, dissolve: 0f, dissolveComplement: false, renderOrigin: Vector3.Zero);
        outline.Render(commands, resources, target, Color.White, 1.25f, 1f, pixelated: false,
            styleIndex: 0, occluded: true);

        var command = Assert.Single(commands.CommandTrace!, entry =>
            entry.Kind == "draw" && (entry.Pipeline as FakePipeline)?.Request?.Program?.Id == id);
        var live = Assert.IsType<FakePipeline>(command.Pipeline).Request!.Value;
        Assert.Same(program, live.Program);
        Validate(live.Description, program, route.VertexInputs);
        if (id == "outline.composite") return;

        var draw = Assert.Single(commands.Bindings, entry => ReferenceEquals(entry.Pipeline, command.Pipeline));
        for (uint set = 0; set < live.Description.ResourceLayouts.Length; set++)
            Assert.Same(live.Description.ResourceLayouts[set], Assert.IsType<FakeResourceSet>(draw.Sets[set].Set).Layout);
        if (id.StartsWith("outline.rigid-", StringComparison.Ordinal))
            Assert.Same(cut, Assert.IsType<FakeResourceSet>(draw.Sets[2].Set).Resources[0]);
        if (id.StartsWith("outline.skinned-", StringComparison.Ordinal))
        {
            var palette = Assert.IsType<FakeResourceSet>(draw.Sets[2].Set);
            Assert.Equal(TargetOutlineSkinningStore.PaletteSlotBytes,
                Assert.IsType<GpuBufferRange>(Assert.Single(palette.Resources)).Size);
        }
    }

    static void Validate(GpuPipelineDescription description, GpuShaderProgram program, int vertexInputs)
    {
        var layouts = description.ResourceLayouts.Cast<FakeResourceLayout>().Select(layout => layout.Description).ToArray();
        GpuShaderBindingCheck.RequireMatches(program, layouts);
        MetalShaderIndexTable.FromEntries(program.Bindings, program.Id).RequireLayoutShape(layouts, program.Id);
        D3D11RegisterScheme.RequireBundleRegisters(program, layouts.Select(layout => new D3D11ResourceLayout(layout)).ToArray());

        VulkanVertexInput.Build(description.VertexLayouts, out VulkanVertexAttribute[] attributes);
        var vertex = new LitModelPackingTests.SpirvPacking(program.Vertex.Spirv.Span);
        var reflectedInputs = vertex.VertexInputs().OrderBy(input => input.Location);
        // The live rigid vertex stride also carries a tangent that the mask never reads.
        Assert.Equal(attributes.Take(vertexInputs).Select(attribute => (attribute.Location, attribute.Format)), reflectedInputs);
    }
}
