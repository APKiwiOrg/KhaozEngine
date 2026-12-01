using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Gpu.Performance;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

[Collection("NativeDeviceLifecycle")]
public sealed class CompiledModelOutputShadersTests
{
    const string Ordinary = "modelOutputs.ordinary";
    const string Motion = "modelOutputs.motion";
    const string Preserver = "modelOutputs.preserver";
    const int Size = 4;
    const byte Seed = 64;
    static readonly Lazy<GpuShaderBundle> Fixture =
        new(() => GpuShaderBundle.FromAssembly(typeof(CompiledModelOutputShadersTests).Assembly));

    static readonly (bool Motion, int VisibilitySlot, int AmbientSlot, string Variant)[] OutputShapes =
    [
        (false, -1, -1, ""),
        (false, 3, -1, "visibility3"),
        (false, -1, 3, "ambient3"),
        (false, 3, 4, "visibility3-ambient4"),
        (true, -1, -1, ""),
        (true, 4, -1, "visibility4"),
        (true, -1, 4, "ambient4"),
        (true, 4, 5, "visibility4-ambient5"),
    ];

    public static TheoryData<bool, int, int, string> Shapes
    {
        get
        {
            var data = new TheoryData<bool, int, int, string>();
            foreach (var (motion, visibility, ambient, variant) in OutputShapes)
                data.Add(motion, visibility, ambient, variant);
            return data;
        }
    }

    [Fact]
    public void The_bundle_contains_the_independent_model_output_roster()
    {
        var expected = OutputShapes.Select(shape => (shape.Motion ? Motion : Ordinary, shape.Variant))
            .Append((Preserver, "visibility3"));
        var actual = Fixture.Value.Programs.Where(program => program.Id.StartsWith("modelOutputs.", StringComparison.Ordinal))
            .Select(program => (program.Id, program.Variant));

        Assert.Equal(expected.Order(), actual.Order());
    }

    [Theory, MemberData(nameof(Shapes))]
    public void Selects_the_documented_key_for_each_model_framebuffer(
        bool motion, int visibilitySlot, int ambientSlot, string variant)
    {
        using var device = new FakeGpuDevice();
        using var targets = MakeTargets(device, motion, visibilitySlot >= 0);
        using var ao = ambientSlot >= 0 ? new OpaqueAmbientOcclusion(device, targets) : null;
        var outputs = (ao?.ModelFramebuffer ?? targets.ModelFB).Outputs;
        var key = ModelShaderOutputs.From(outputs);
        Assert.Equal((motion, visibilitySlot, ambientSlot, variant), (key.Motion, key.VisibilitySlot, key.AmbientSlot, key.Variant));

        string id = motion ? Motion : Ordinary;
        using var selector = new CompiledModelOutputShaders(device.Factory, Fixture.Value);
        if (variant.Length == 0)
        {
            using var owned = Assert.IsType<FakeShaderSet>(device.Factory.CreateShaders(Fixture.Value.Get(id)));
            IGpuShaderSet ReturnOwned() => owned;
            Assert.Same(owned, selector.Select(outputs, Ordinary, Motion,
                motion ? UnexpectedDefault : ReturnOwned, motion ? ReturnOwned : UnexpectedDefault));
            selector.Release(null);
            Assert.False(owned.Disposed);
        }
        else
        {
            var selected = Assert.IsType<FakeShaderSet>(SelectExtra(selector, outputs));
            Assert.Same(Fixture.Value.Get(id, variant), selected.Program);
            Assert.Same(selected, SelectExtra(selector, outputs));
        }
    }

    [Fact]
    public void The_four_color_capability_fallback_selects_the_motion_default()
    {
        using var device = new FakeGpuDevice(GpuBackendKind.VulkanNative, maxColorAttachments: 4);
        using var targets = MakeTargets(device, motion: true, visibility: true);
        var outputs = targets.ModelFB.Outputs;
        Assert.Equal(4, outputs.Colour.Length);
        var key = ModelShaderOutputs.From(outputs);
        Assert.Equal((true, -1, -1, ""), (key.Motion, key.VisibilitySlot, key.AmbientSlot, key.Variant));

        using var owned = device.Factory.CreateShaders(Fixture.Value.Get(Motion));
        using var selector = new CompiledModelOutputShaders(device.Factory, Fixture.Value);
        Assert.Same(owned, selector.Select(outputs, Ordinary, Motion, UnexpectedDefault, () => owned));
    }

    [Theory]
    [InlineData(Preserver, ShaderValidationRefusal.BundleVariantUnknown)]
    [InlineData("modelOutputs.unknown", ShaderValidationRefusal.BundleProgramUnknown)]
    public void A_missing_extra_key_keeps_the_bundle_refusal_through_selection(string id, ShaderValidationRefusal reason)
    {
        using var device = new FakeGpuDevice();
        using var targets = MakeTargets(device, motion: false, visibility: true);
        using var ao = new OpaqueAmbientOcclusion(device, targets);
        var source = new ObservedSource(Fixture.Value);
        using var selector = new CompiledModelOutputShaders(device.Factory, source);

        var refusal = Assert.Throws<ShaderValidationException>(() => selector.Select(
            ao.ModelFramebuffer.Outputs, id, Motion, UnexpectedDefault, UnexpectedDefault));

        Assert.Equal((reason, id), (refusal.Reason, refusal.Label));
        Assert.Equal((id, "visibility3-ambient4"), source.LastGraphicsKey);
    }

    [Fact]
    public void A_failed_creation_leaves_the_extra_key_available_for_retry()
    {
        using var device = new FakeGpuDevice();
        var factory = Assert.IsType<FakeGpuResourceFactory>(device.Factory);
        using var targets = MakeTargets(device, motion: false, visibility: true);
        using var selector = new CompiledModelOutputShaders(factory, Fixture.Value);
        factory.ThrowOnShaderCreate = 1;

        Assert.Throws<InvalidOperationException>(() => SelectExtra(selector, targets.ModelFB.Outputs));
        factory.ThrowOnShaderCreate = 0;

        var selected = Assert.IsType<FakeShaderSet>(SelectExtra(selector, targets.ModelFB.Outputs));
        Assert.Same(Fixture.Value.Get(Ordinary, "visibility3"), selected.Program);
        Assert.Same(selected, SelectExtra(selector, targets.ModelFB.Outputs));
    }

    [Fact]
    public void Failed_shader_release_leaves_only_the_failed_key_owned_for_retry()
    {
        using var device = new FakeGpuDevice();
        using var targets = MakeTargets(device, motion: false, visibility: true);
        using var selector = new CompiledModelOutputShaders(device.Factory, Fixture.Value);
        var outputs = targets.ModelFB.Outputs;
        var failed = Assert.IsType<FakeShaderSet>(SelectExtra(selector, outputs));
        var sibling = Assert.IsType<FakeShaderSet>(
            selector.Select(outputs, Preserver, Motion, UnexpectedDefault, UnexpectedDefault));
        var refusal = new InvalidOperationException();
        failed.OnDispose = () => throw refusal;

        try
        {
            Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() => selector.Release(null)));
            Assert.True(sibling.Disposed);
            Assert.False(failed.Disposed);
            Assert.Same(failed, SelectExtra(selector, outputs));
            Assert.NotSame(sibling, selector.Select(outputs, Preserver, Motion, UnexpectedDefault, UnexpectedDefault));
        }
        finally
        {
            failed.OnDispose = null;
        }

        selector.Dispose();
        Assert.True(failed.Disposed);
    }

    [Fact]
    public void Ambient_eviction_waits_for_frame_completion_and_keeps_visibility_only_sets()
    {
        using var device = new GpuPerfTimestampTestDevice
        {
            Features = new(false, true, supportsCompletionFences: true) { MaxColorAttachments = 8 },
        };
        using var targets = MakeTargets(device, motion: false, visibility: true);
        using var fallback = MakeTargets(device, motion: false, visibility: false);
        using var ao = new OpaqueAmbientOcclusion(device, targets);
        using var host = new GpuFrameSubmission(device);
        using var retired = GpuRetireQueue.Create(device);
        using var commands = device.Factory.CreateCommandList();
        using var owned = device.Factory.CreateShaders(Fixture.Value.Get(Ordinary));
        using var selector = new CompiledModelOutputShaders(device.Factory, Fixture.Value);
        var outputs = targets.ModelFB.Outputs;
        var ambientOutputs = ao.ModelFramebuffer.Outputs;
        var visible = Assert.IsType<FakeShaderSet>(SelectExtra(selector, outputs));
        var ambient = Assert.IsType<FakeShaderSet>(SelectExtra(selector, ambientOutputs));
        var other = Assert.IsType<FakeShaderSet>(
            selector.Select(outputs, Preserver, Motion, UnexpectedDefault, UnexpectedDefault));
        Assert.Same(Fixture.Value.Get(Preserver, "visibility3"), other.Program);
        Assert.Same(owned, selector.Select(fallback.ModelFB.Outputs, Ordinary, Motion, () => owned, UnexpectedDefault));
        Assert.Same(ambient, SelectExtra(selector, ambientOutputs));

        host.Begin();
        selector.ReleaseAmbientVariants(retired);
        retired.BeginFrame(host);
        host.Submit(commands);

        host.Begin();
        retired.BeginFrame(host);
        Assert.False(ambient.Disposed);
        var replacement = Assert.IsType<FakeShaderSet>(SelectExtra(selector, ambientOutputs));
        Assert.NotSame(ambient, replacement);
        Assert.Same(visible, SelectExtra(selector, outputs));
        host.Abandon();

        Assert.IsType<SubmissionTestFence>(device.SubmittedFences[0]).Signaled = true;
        host.Begin();
        retired.BeginFrame(host);
        Assert.True(ambient.Disposed);
        Assert.False(visible.Disposed);
        Assert.False(other.Disposed);
        Assert.False(replacement.Disposed);
        host.Abandon();

        selector.Dispose();
        Assert.True(visible.Disposed);
        Assert.True(other.Disposed);
        Assert.True(replacement.Disposed);
    }

    [GpuTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_native_pipeline_writes_opaque_outputs_or_preserves_visibility(bool opaque)
    {
        using var gpu = GpuDeviceContext.CreateHeadless();
        var device = gpu.GpuDevice;
        var factory = device.Factory;
        using var targets = MakeTargets(device, motion: opaque, visibility: true);
        using var ambient = opaque ? factory.CreateTexture(GpuTextureDescription.Texture2D(
            Size, Size, AmbientDiffuseTarget.Format, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled)) : null;
        using var opaqueFramebuffer = ambient is null ? null :
            targets.CreateModelFramebuffer(targets.ColorTex, targets.NormalTex, targets.DepthColorTex, ambient);
        var framebuffer = opaqueFramebuffer ?? targets.ModelFB;
        var outputs = framebuffer.Outputs;
        using var selector = new CompiledModelOutputShaders(factory, Fixture.Value);
        var shaders = selector.Select(outputs, Preserver, Motion, UnexpectedDefault, UnexpectedDefault);
        selector.EnsureCompilationReady();

        var blends = Enumerable.Repeat(GpuBlendAttachment.OverrideBlend, outputs.Colour.Length).ToArray();
        if (!opaque) blends[3] = GpuBlendAttachment.PreserveDestination;
        using var pipeline = factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            BlendAttachments = blends,
            DepthStencil = GpuDepthStencilState.Disabled,
            Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, false, false),
            Topology = GpuPrimitiveTopology.TriangleList,
            ResourceLayouts = [],
            ShaderSet = shaders,
            VertexLayouts = [new(new GpuVertexElement("Position", GpuVertexElementFormat.Float2))],
            Outputs = outputs,
        });
        pipeline.EnsureDeviceReady();

        using var vertices = factory.CreateBuffer(new GpuBufferDescription(24, GpuBufferUsage.VertexBuffer));
        device.UpdateBuffer<Vector2>(vertices, 0, [new(-1, -1), new(3, -1), new(-1, 3)]);
        using var commands = factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(CompiledModelOutputShadersTests)))
        {
            commands.SetFramebuffer(framebuffer);
            for (uint slot = 0; slot < outputs.Colour.Length; slot++)
                commands.ClearColorTarget(slot, new Color(Seed / 255f, 0, 0, 0));
            commands.SetPipeline(pipeline);
            commands.SetVertexBuffer(0, vertices);
            commands.Draw(3);
        }
        device.Submit(commands);
        device.WaitForIdle();

        Assert.All(TemporalTextureIo.Read(device, targets.DepthColorTex), depth => Assert.Equal(0.5f, depth));
        Assert.All(TemporalVisibilityHistoryGpuTests.Read(device, targets.LitVisibilityTex!),
            value => Assert.Equal(opaque ? byte.MaxValue : Seed, value));
        if (ambient is not null)
        {
            var pixels = TemporalTextureIo.Read(device, ambient);
            for (int pixel = 0; pixel < Size * Size; pixel++)
                Assert.Equal(new[] { 0.25f, 0.5f, 0.75f, 1f }, pixels.AsSpan(pixel * 4, 4).ToArray());
        }
    }

    static RenderResources MakeTargets(IGpuDevice device, bool motion, bool visibility)
    {
        var targets = new RenderResources(device, Size, Size, hdrColor: true, visibility: visibility);
        targets.Resize(Size, Size, mipped: false, sampleCount: 1, bloomEnabled: false,
            hdrColor: true, motion: motion, pings: false, visibility: visibility);
        return targets;
    }

    static IGpuShaderSet SelectExtra(CompiledModelOutputShaders selector, in GpuOutputDescription outputs) =>
        selector.Select(outputs, Ordinary, Motion, UnexpectedDefault, UnexpectedDefault);

    static IGpuShaderSet UnexpectedDefault() => throw new InvalidOperationException("A default shader was not requested.");

    sealed class ObservedSource(IGpuShaderProgramSource inner) : IGpuShaderProgramSource
    {
        internal (string Id, string Variant) LastGraphicsKey { get; private set; }

        public GpuShaderProgram Get(string id, string variant = "")
        {
            LastGraphicsKey = (id, variant);
            return inner.Get(id, variant);
        }

        public GpuComputeProgram GetCompute(string id, string variant = "") => inner.GetCompute(id, variant);
    }
}
