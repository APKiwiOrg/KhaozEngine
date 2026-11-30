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

public sealed class OutlineShaderFixtureTests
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
    public void OutlineFixtureMatchesTheLivePipeline(string id, string variant)
    {
        var program = OutlineShaderFixtures.Bundle.Get(id, variant);
        var route = OutlineShaderFixtures.Find(id, variant);
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        if (route.Vertex == ShaderSources.SilhouetteVert)
        {
            using var renderer = new SilhouetteRenderer(device, OutlineShaderFixtures.SilhouetteOutputs(
                id == "outline.silhouette-motion", variant.Length != 0));
            var pipeline = Assert.Single(factory.GraphicsPipelines,
                request => request.VertexGlsl == route.Vertex && request.FragmentGlsl == route.Fragment);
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
        using var commands = factory.CreateCommandList();
        outline.EnsureCapacity(1);
        outline.BeginGroup(Matrix4x4.Identity);
        outline.EnqueueRigid(vertices, indices, 3, GpuIndexFormat.UInt16, null, 0, Matrix4x4.Identity,
            alphaCutoff: 0f, dissolve: 0f, dissolveComplement: false, renderOrigin: Vector3.Zero);
        outline.Render(commands, resources, target, Color.White, 1.25f, 1f, pixelated: false,
            styleIndex: 0, occluded: true);

        var live = Assert.Single(factory.GraphicsPipelines,
            request => request.VertexGlsl == route.Vertex && request.FragmentGlsl == route.Fragment);
        Validate(live.Description, program, route.VertexInputs);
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
        ValidateUniformPacking(program, vertex);
    }

    static void ValidateUniformPacking(GpuShaderProgram program, LitModelPackingTests.SpirvPacking vertex)
    {
        var fragment = new LitModelPackingTests.SpirvPacking(program.Fragment.Spirv.Span);
        if (program.Id == "outline.composite")
        {
            fragment.AssertBlock(0, 6, 0, 16, 32);
            return;
        }

        bool linearSkinning = program.Id.StartsWith("outline.skinned-", StringComparison.Ordinal);
        uint[] drawOffsets = linearSkinning ? [0, 64, 128, 144] : [0, 64, 128, 144, 160, 176];
        foreach (var stage in new[] { vertex, fragment })
        {
            var draw = stage.AssertBlock(0, 0, drawOffsets);
            stage.AssertMatrix(draw[0], 0);
            stage.AssertMatrix(draw[0], 1);
        }
        if (linearSkinning)
        {
            var palette = vertex.AssertBlock(2, 0, 0);
            vertex.AssertArray(palette, 0, SkinningMath.MaxBonesPerDraw,
                TargetOutlineSkinningStore.PaletteSlotBytes / SkinningMath.MaxBonesPerDraw, matrix: true);
        }
    }

    [Theory, MemberData(nameof(Keys))]
    public void OutlineFixtureDerivativesPrecedeDiscardAndReturn(string id, string variant)
    {
        SpirvFragmentDerivativeOrder.RequireBeforeDiscardOrReturn(OutlineShaderFixtures.Bundle.Get(id, variant));
    }

    [Fact]
    public void OutlineCompositeUsesImplicitLodOnlyForTheCenterMipChain()
    {
        Assert.Equal(1, SpirvFragmentDerivativeOrder.ImplicitLodSampleCount(
            OutlineShaderFixtures.Bundle.Get("outline.composite")));
    }

    [Fact]
    public void OutlineFixtureContainsEveryRoute()
    {
        var compiled = OutlineShaderFixtures.Bundle.Programs
            .Where(program => program.Id.StartsWith("outline.", StringComparison.Ordinal))
            .Select(program => (program.Id, program.Variant));
        Assert.Equal(OutlineShaderFixtures.Routes.Select(route => (route.Id, route.Variant)).Order(), compiled.Order());
    }
}
