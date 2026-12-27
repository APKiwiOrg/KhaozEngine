using System;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class WaterColumnShaderTests
{
    [Theory]
    [InlineData("water.surface")]
    [InlineData("water.clipmap")]
    [InlineData("water.triangle")]
    [InlineData("water.clipmap-triangle")]
    [InlineData("water.bounded")]
    public void BundledColumnReadsTheModelShadowPrefixAndCopiedColour(string id)
    {
        var fragment = Render3DShaderBundle.Get(id).Fragment.Spirv.Span;
        uint tail = ModelRenderer.ShadowTailOffset;
        BackgroundUboLayoutTests.VerifyUniformBlock(fragment, 14, (int)ModelRenderer.RenderOriginOffset,
            new("LitPrefix", 0, tail, tail / 16),
            new("ColumnShadowMat", tail, 64u * ModelRenderer.MaxCascades, ModelRenderer.MaxCascades, 4),
            new("ColumnShadowParams", tail + (uint)Marshal.OffsetOf<ModelRenderer.ShadowUbo>(nameof(ModelRenderer.ShadowUbo.Params)), 16),
            new("ColumnShadowParams2", tail + (uint)Marshal.OffsetOf<ModelRenderer.ShadowUbo>(nameof(ModelRenderer.ShadowUbo.Params2)), 16),
            new("ColumnShadowNormalOffsets", tail + (uint)Marshal.OffsetOf<ModelRenderer.ShadowUbo>(nameof(ModelRenderer.ShadowUbo.NormalOffsets)), 16));
        new OceanSpirvMetadata(fragment).AssertTexelFetch(15);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CopiedColourRejectsAChangedPixelOrMip(bool mip)
    {
        var fragment = Render3DShaderBundle.Get("water.triangle").Fragment.Spirv.Span;
        byte[] changed = OceanSpirvMetadata.WithChangedPixelFetch(fragment, 15, mip);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => new OceanSpirvMetadata(changed).AssertTexelFetch(15));
    }

    [Theory]
    [InlineData(false, false, "water.surface")]
    [InlineData(false, true, "water.triangle")]
    [InlineData(true, false, "water.clipmap")]
    [InlineData(true, true, "water.clipmap-triangle")]
    public void PreparedSurfaceUsesTheBundleForItsGeometryAndOptics(bool clipmap, bool triangle, string id)
    {
        using var device = new FakeGpuDevice();
        var request = CapturePreparedSurface(device, clipmap, triangle);
        Assert.Equal(id, request.ProgramId);
        Assert.Equal(clipmap ? 4 : 1, Assert.Single(request.Description.VertexLayouts).Elements.Length);
        Assert.All(request.Program!.Bindings, b => Assert.Equal(0, b.Set));
    }

    internal static FakeGraphicsPipelineRequest CapturePreparedSurface(FakeGpuDevice device, bool clipmap, bool triangle)
    {
        using var scene = new Scene3D(device, new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm), renderer: RendererKind.Managed);
        scene.Post.Water.GridMode = clipmap ? WaterGridMode.Clipmap : WaterGridMode.CameraFocused;
        var binding = triangle
            ? new WaterOpticsBinding(scene.LoadWaterOpticsTriangles(WaterOpticsTriangleResourceTests.Field()), Vector3.Zero, new Vector2(2))
            : default;
        scene.Begin();
        scene.DrawWater(new WaterPlane(1, 0, 1, .25f,
            look: new WaterLook { SwellAmplitude = .01f, SwellSteepness = 0f }, optics: binding));
        scene.PrepareFrame(96, 64);
        using var commands = new RecordingGpuCommandList(new NullGpuCommandList()) { CaptureBindings = true };
        using var target = device.Factory.CreateFramebuffer(null, scene.ResolvedDepthTarget);
        scene.RenderInternal(commands, 96, 64, target);
        var draw = Assert.Single(commands.Bindings, d => d.Pipeline is FakePipeline { Request: { } p }
            && p.Description.ResourceLayouts.FirstOrDefault() is FakeResourceLayout layout
            && layout.Description.Elements.Any(e => e.Name == "ColumnSceneColor"));
        return Assert.IsType<FakePipeline>(draw.Pipeline).Request!.Value;
    }

    [Fact]
    public void BoundedDrawUsesTwoDynamicSetsAndPacksItsInverseInEachSlot()
    {
        using var device = new FakeGpuDevice();
        using var targets = new RenderResources(device, 96, 64, false);
        using var retired = GpuRetireQueue.CreateFrameCounted(device, 2);
        using var renderer = new WaterRenderer(device, targets.ColorDepthFB.Outputs, retired);
        using var commands = new RecordingGpuCommandList(new NullGpuCommandList())
            { CaptureBindings = true, CapturePayloads = true };
        using var vertices = device.Factory.CreateBuffer(new((uint)ModelVertex.SizeInBytes * 3, GpuBufferUsage.VertexBuffer));
        using var indices = device.Factory.CreateBuffer(new(6, GpuBufferUsage.IndexBuffer));
        var mesh = new MeshHandle(1, 1);
        byte[] domain = WaterSurfaceDomain.Encode([new(-2, -3), new(2, -3), new(-2, 1)]);
        renderer.RegisterBoundedDomain(mesh, domain);
        var first = Matrix4x4.CreateTranslation(2, 1, -4);
        var second = Matrix4x4.CreateRotationY(.5f) * Matrix4x4.CreateTranslation(4, 2, -7);
        var look = new WaterLook { SwellAmplitude = 0 };
        BoundedWaterDraw[] bounded =
        [
            new(new(mesh, default, first, look), vertices, indices, 3, GpuIndexFormat.UInt16, 0),
            new(new(mesh, default, second, look), vertices, indices, 3, GpuIndexFormat.UInt16, 0)
        ];
        WaterPlane[] planes = [new(0, 0, 0, 2)];
        var settings = new WaterSettings { SwellAmplitude = 0 };
        var demand = WaterRenderer.LegacyPlanesWithBoundedDemand(planes, [bounded[0].Surface, bounded[1].Surface]);
        renderer.PrepareFrame(new FramePrepare(settings, demand, 0));
        renderer.Draw(commands, targets, planes, WaterTestFrames.TopDown, WaterTestFrames.TopDown,
            -Vector3.UnitY, Color.White, Vector3.UnitY * 100, settings, new SkySettings(), 0, bounded: bounded);
        var draws = commands.Bindings.Where(d => d.Sets.ContainsKey(1)).ToArray();
        Assert.Equal(2, draws.Length);
        var program = Render3DShaderBundle.Get("water.bounded");
        foreach (var stage in new[] { program.Vertex, program.Fragment })
            BackgroundUboLayoutTests.VerifyUniformBlock(stage.Spirv.Span, 1, 0, 128,
                new("LocalToRender", 0, 64, Columns: 4), new("RenderToLocal", 64, 64, Columns: 4));
        for (int row = 0; row < draws.Length; row++)
        {
            var draw = draws[row];
            var request = Assert.IsType<FakePipeline>(draw.Pipeline).Request!.Value;
            Assert.Equal("water.bounded", request.ProgramId);
            var bindings = request.Program!.Bindings.Where(b => b.Set == 1);
            Assert.Collection(bindings,
                b => Assert.Equal((0, GpuResourceKind.UniformBuffer, 3), (b.Binding, b.Kind, b.HlslRegister)),
                b => Assert.Equal((1, GpuResourceKind.StructuredBufferReadOnly, 7), (b.Binding, b.Kind, b.HlslRegister)));
            Assert.Equal(ModelVertex.SizeInBytes, Assert.Single(request.Description.VertexLayouts).Stride);
            Assert.Equal((uint)(1 + row) * 1280, draw.Sets[0].DynamicOffset);
            Assert.Equal((uint)row * 256, draw.Sets[1].DynamicOffset);
            var set = Assert.IsType<FakeResourceSet>(draw.Sets[1].Set);
            var range = Assert.IsType<GpuBufferRange>(set.Resources[0]);
            Assert.Equal(256u, range.Size);
            var upload = Assert.Single(commands.Uploads, u => ReferenceEquals(u.Buffer, range.Buffer));
            Matrix4x4 expected = row == 0 ? first : second;
            Assert.True(Matrix4x4.Invert(expected, out var inverse));
            Assert.Equal(expected, MemoryMarshal.Read<Matrix4x4>(upload.Data!.AsSpan(row * 256)));
            Assert.Equal(inverse, MemoryMarshal.Read<Matrix4x4>(upload.Data!.AsSpan(row * 256 + 64)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BoundedReadinessRefusalPreservesTheLivePipelineUntilRetry(bool replace)
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var targets = new RenderResources(device, 96, 64, false);
        using var retired = GpuRetireQueue.CreateFrameCounted(device, 2);
        using var renderer = new WaterRenderer(device, targets.ColorDepthFB.Outputs, retired);
        var mesh = new MeshHandle(1, 1);
        byte[] domain = WaterSurfaceDomain.Encode([new(-2, -3), new(2, -3), new(-2, 1)]);
        FakePipeline? live = null;
        if (replace)
        {
            renderer.RegisterBoundedDomain(mesh, domain);
            live = CurrentBounded();
            targets.Resize(96, 64, false, 1, false, true);
        }

        var refusal = new InvalidOperationException();
        factory.PipelineReadinessFailure = p => p.ResourceLayouts.Length == 2 ? refusal : null;
        Assert.Same(refusal, Assert.Throws<InvalidOperationException>(Create));
        Assert.True(CurrentBounded().Disposed);
        Assert.Equal(replace, renderer.HasBoundedDomain(mesh));
        if (live is not null) Assert.False(live.Disposed);

        factory.PipelineReadinessFailure = null;
        Create();
        var active = CurrentBounded();
        Assert.True(active.DeviceReady);
        Assert.Equal(targets.ColorDepthFB.Outputs.Colour, active.Request!.Value.Description.Outputs.Colour);
        Assert.True(renderer.HasBoundedDomain(mesh));
        if (live is not null)
        {
            Assert.False(live.Disposed);
            retired.BeginFrame();
            retired.BeginFrame();
            Assert.True(live.Disposed);
        }

        FakePipeline CurrentBounded() => factory.Pipelines.Last(p => p.Request?.ProgramId == "water.bounded");
        void Create()
        {
            if (replace) renderer.SetOutputs(targets.ColorDepthFB.Outputs);
            else renderer.RegisterBoundedDomain(mesh, domain);
        }
    }

    [Fact]
    public void ColourSourceIdentityAndGenerationInvalidatePreparedSets()
    {
        using var device = new FakeGpuDevice();
        using var targets = new RenderResources(device, 96, 64, false);
        using var retired = GpuRetireQueue.CreateFrameCounted(device, GpuRetireQueue.DefaultFrameDelay);
        using var renderer = new WaterRenderer(device, targets.ColorDepthFB.Outputs, retired);
        using var source = new WaterColumnColorSource(device, retired);
        var settings = new WaterSettings { WaterColumnLight = true, SwellAmplitude = 0f };
        WaterPlane[] planes = [new(0f, 0f, 0f, 5f)];
        var frame = new FramePrepare(settings, planes, 0f);
        source.Prepare(targets, true);
        renderer.ColumnShadows.SetColor(source.Texture, source.Generation);
        renderer.PrepareFrame(frame);
        renderer.PrepareOpticsFrame(targets, frame);
        var factory = (FakeGpuResourceFactory)device.Factory;
        FakeResourceSet first = factory.ResourceSets.Last(s => s.Resources.Length == 17);
        Assert.Same(source.Texture, first.Resources[15]);
        Assert.Equal("ColumnSceneColor", ((FakeResourceLayout)first.Layout!).Description.Elements[15].Name);
        Assert.Equal("ColumnColorSampler", ((FakeResourceLayout)first.Layout!).Description.Elements[16].Name);
        renderer.ColumnShadows.SetColor(source.Texture, source.Generation + 1);
        Assert.Equal(WaterFrameRefusal.OpticsInputsChangedOrUnprepared,
            Assert.Throws<WaterFrameStateException>(() => renderer.VerifyOpticsFrame(targets, planes, settings, 0f)).Reason);
        renderer.PrepareOpticsFrame(targets, frame);
        FakeResourceSet second = factory.ResourceSets.Last(s => s.Resources.Length == 17);
        Assert.NotSame(first, second);
        source.Prepare(targets, false);
        renderer.ColumnShadows.SetColor(source.Texture, source.Generation);
        Assert.Equal(WaterFrameRefusal.OpticsInputsChangedOrUnprepared,
            Assert.Throws<WaterFrameStateException>(() => renderer.VerifyOpticsFrame(targets, planes, settings, 0f)).Reason);
        renderer.PrepareOpticsFrame(targets, frame);
        Assert.Same(source.Texture, factory.ResourceSets.Last(s => s.Resources.Length == 17).Resources[15]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void PhaseUsesLatchedFrameOnlyForTheRenderThatResolves(bool temporal, bool motionOnly)
    {
        using var device = new FakeGpuDevice();
        using var scene = new Scene3D(device, new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm), renderer: RendererKind.Managed);
        using var commands = new RecordingGpuCommandList(new NullGpuCommandList()) { CapturePayloads = true };
        scene.Post.Water.WaterColumnLight = true;
        scene.Post.Water.SwellAmplitude = 0f;
        scene.Post.Temporal.HistoryDetail = TemporalHistoryDetail.Display;
        scene.Post.Quality.AntiAliasing = temporal ? AntiAliasing.Temporal : AntiAliasing.Off;
        scene.ForceTemporalForTests = motionOnly;
        scene.Begin();
        scene.DrawWater(new WaterPlane(0f, 0f, 0f, 100f));
        scene.PrepareFrame(96, 64);
        using IGpuFramebuffer target = device.Factory.CreateFramebuffer(null, scene.ResolvedDepthTarget);
        scene.RenderInternal(commands, 96, 64, target);
        AssertPhase(temporal ? (float)(scene.CurrentFrameView.FrameIndex % 64) : 0f);

        void AssertPhase(float expected)
        {
            var upload = Assert.Single(commands.Uploads, u => u.Data is { Length: >= 1136 }
                && u.Buffer is FakeBuffer b && b.Usage.HasFlag(GpuBufferUsage.UniformBuffer)
                && u.Data.Length % 1280 == 0);
            Assert.Equal(expected, MemoryMarshal.Read<Vector4>(upload.Data!.AsSpan(1120)).W);
        }
    }

    [Theory]
    [InlineData(0L, 0u)]
    [InlineData(63L, 63u)]
    [InlineData(64L, 0u)]
    [InlineData(129L, 1u)]
    public void NoisePhaseWrapsAndUnresolvedRendersKeepThePatternFixed(long frame, uint expected)
    {
        Assert.Equal(expected, WaterColumnPacking.NoisePhase(frame, true));
        Assert.Equal(0u, WaterColumnPacking.NoisePhase(frame, false));
    }
}
