using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class FoliagePipelinePreparationTests
{
    public static TheoryData<bool, bool, bool, string, bool, bool> ColourRoutes
    {
        get
        {
            var cases = new TheoryData<bool, bool, bool, string, bool, bool>();
            foreach (var shape in CompiledModelOutputShadersTests.Shapes)
            {
                var motion = (bool)shape[0];
                var visibility = (int)shape[1];
                var ambient = (int)shape[2];
                var variant = (string)shape[3];
                foreach (bool prepared in new[] { false, true })
                {
                    cases.Add(motion, visibility >= 0, ambient >= 0, variant, false, prepared);
                    cases.Add(motion, visibility >= 0, ambient >= 0, variant, true, prepared);
                }
            }
            return cases;
        }
    }

    [Theory, MemberData(nameof(ColourRoutes))]
    public void ColourDrawsUseTheirReflectedLayoutsAfterReceiverReplacement(
        bool motion, bool visibility, bool ambient, string variant, bool opaque, bool prepared)
    {
        var outputs = ColourOutputs(motion, visibility, ambient);
        using var rig = new ColourRig(outputs);
        var before = rig.Draw(opaque, prepared: prepared);
        using var atlas = rig.Device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            16, 16, GpuPixelFormat.R32Float, GpuTextureUsage.Sampled));
        rig.Model.BindPointShadowAtlas(atlas, [], static _ => { });

        var draw = rig.Draw(opaque, prepared: prepared);
        var request = Assert.IsType<FakePipeline>(draw.Pipeline).Request!.Value;
        var program = Assert.IsType<GpuShaderProgram>(request.Program);
        Assert.Equal($"foliage.{(prepared ? "prepared-" : "")}{(opaque ? "opaque" : "lit")}{(motion ? "-motion" : "")}", program.Id);
        Assert.Equal(variant, program.Variant);
        Assert.Equal(outputs.Colour, request.Description.Outputs.Colour);
        var layouts = request.Description.ResourceLayouts;
        string[] expectedSlots = [opaque ? "Model.foliageOpaque" : "Model", "Foliage"];
        if (motion) expectedSlots = [.. expectedSlots, "Motion.frame"];
        if (prepared) expectedSlots = [.. expectedSlots, "SceneAnchor"];
        Assert.Equal(Enumerable.Range(0, expectedSlots.Length).Select(slot => (uint)slot), draw.Sets.Keys.Order());
        Assert.Equal(expectedSlots.Length, layouts.Length);
        for (uint set = 0; set < layouts.Length; set++)
        {
            var layout = Assert.IsType<FakeResourceLayout>(layouts[set]);
            Assert.Equal(VulkanDescriptorLimitTests.ShippedLayouts[expectedSlots[set]].Elements, layout.Description.Elements);
            Assert.Same(layout, Assert.IsType<FakeResourceSet>(draw.Sets[set].Set).Layout);
        }

        var receiver = Assert.IsType<FakeResourceSet>(draw.Sets[0].Set);
        Assert.Same(atlas, receiver.Bound("PointShadowMap"));
        Assert.NotSame(before.Sets[0].Set, receiver);
        if (prepared) Assert.Same(before.Sets[(uint)layouts.Length - 1].Set, draw.Sets[(uint)layouts.Length - 1].Set);
    }

    [Theory]
    [InlineData("")]
    [InlineData("prepared-")]
    public void RefusedOutputReplacementRollsBackNewRowsInAnExistingSelector(string prefix)
    {
        var visible = ColourOutputs(motion: false, visibility: true, ambient: false);
        var ambient = ColourOutputs(motion: false, visibility: true, ambient: true);
        using var rig = new ColourRig(visible);
        rig.Model.ReplaceAmbientOutput(ambient, enabled: true);
        bool prepared = prefix.Length != 0;
        string opaqueId = $"foliage.{prefix}opaque";
        string litKey = $"foliage.{prefix}lit/visibility3";
        var live = rig.Draw(opaque: false, prepared: prepared);
        var liveOpaque = rig.Draw(opaque: true, prepared: prepared);
        var refusal = new InvalidOperationException();
        rig.Factory.PipelineCreationFailure = description =>
            description.ShaderSet is FakeShaderSet { Program: { Variant: "visibility3" } program } && program.Id == opaqueId
                ? refusal : null;

        Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() =>
            rig.Model.ReplaceAmbientOutput(visible, enabled: false)));
        var candidate = Assert.Single(rig.Factory.Pipelines,
            pipeline => pipeline.Request?.ProgramId == litKey);
        Assert.True(candidate.Disposed);
        Assert.True(Assert.IsType<FakeShaderSet>(candidate.Request!.Value.Description.ShaderSet).Disposed);
        Assert.True(rig.Model.AmbientOutputActive);
        Assert.Same(live.Pipeline, rig.Draw(opaque: false, prepared: prepared).Pipeline);
        var retained = rig.Draw(opaque: true, prepared: prepared);
        Assert.Same(liveOpaque.Pipeline, retained.Pipeline);
        Assert.Same(liveOpaque.Sets[0].Set, retained.Sets[0].Set);
        Assert.False(Assert.IsType<FakeResourceSet>(retained.Sets[0].Set).Disposed);
        if (prepared) Assert.Same(liveOpaque.Sets[2].Set, retained.Sets[2].Set);

        rig.Factory.PipelineCreationFailure = null;
        rig.Model.ReplaceAmbientOutput(visible, enabled: false);
        var visibleDraw = Assert.IsType<FakePipeline>(rig.Draw(opaque: false, prepared: prepared).Pipeline);
        var visibleShaders = Assert.IsType<FakeShaderSet>(visibleDraw.Request!.Value.Description.ShaderSet);
        Assert.False(visibleShaders.Disposed);
        rig.Model.ReplaceAmbientOutput(ambient, enabled: true);
        rig.Model.ReplaceAmbientOutput(visible, enabled: false);
        Assert.Same(visibleShaders,
            Assert.IsType<FakePipeline>(rig.Draw(opaque: false, prepared: prepared).Pipeline).Request!.Value.Description.ShaderSet);
    }

    [Fact]
    public void RefusedPreparedDefaultLeavesTheLiveSiblingAndAnchorAvailableForRetry()
    {
        using var rig = new ColourRig(ModelTargets.Base);
        var live = rig.Draw(opaque: false, prepared: true);
        var refusal = new InvalidOperationException();
        rig.Factory.PipelineReadinessFailure = description =>
            description.ShaderSet is FakeShaderSet { Program: { Id: "foliage.prepared-opaque", Variant: "" } }
                ? refusal : null;

        Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() => rig.Draw(opaque: true, prepared: true)));
        var rejected = Assert.Single(rig.Factory.Pipelines,
            pipeline => pipeline.Request?.ProgramId == "foliage.prepared-opaque");
        Assert.True(rejected.Disposed);
        Assert.True(Assert.IsType<FakeShaderSet>(rejected.Request!.Value.Description.ShaderSet).Disposed);
        Assert.Same(live.Pipeline, rig.Draw(opaque: false, prepared: true).Pipeline);
        Assert.False(Assert.IsType<FakeResourceSet>(live.Sets[2].Set).Disposed);

        rig.Factory.PipelineReadinessFailure = null;
        var drawn = rig.Draw(opaque: true, prepared: true);
        Assert.True(Assert.IsType<FakePipeline>(drawn.Pipeline).DeviceReady);
        Assert.Same(live.Sets[2].Set, drawn.Sets[2].Set);
    }

    [Fact]
    public void RefusedUniformGrowthKeepsTheLiveSetAndRetiresTheRejectedBufferAfterAFailedDrain()
    {
        using var rig = new ColourRig(ModelTargets.Base);
        var original = Assert.IsType<FakeResourceSet>(rig.Draw(opaque: false).Sets[1].Set);
        var initialRange = Assert.IsType<GpuBufferRange>(original.Bound("Foliage"));
        var live = Assert.IsType<FakeBuffer>(initialRange.Buffer);
        var uniforms = new ModelRenderer.FoliageUniforms[checked((int)(live.SizeInBytes / initialRange.Size + 1))];
        var refusal = new InvalidOperationException();
        var drainFailure = new InvalidOperationException();
        FakeBuffer? rejected = null;
        rig.Factory.ResourceSetCreationFailure = set =>
        {
            if (!ReferenceEquals(set.Layout, original.Layout)) return null;
            var range = Assert.IsType<GpuBufferRange>(Assert.Single(set.Resources));
            rejected = Assert.IsType<FakeBuffer>(range.Buffer);
            return refusal;
        };
        bool refusedDrain = false;
        rig.Device.OnWaitForIdle = () =>
        {
            refusedDrain = true;
            throw drainFailure;
        };
        using var commands = new NullGpuCommandList();
        try
        {
            Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() =>
                rig.Model.UploadFoliageUniforms(commands, uniforms)));
            Assert.True(refusedDrain);
            Assert.NotNull(rejected);
            Assert.False(rejected.Disposed);
            Assert.Same(original, rig.Draw(opaque: false).Sets[1].Set);
            Assert.False(original.Disposed);
            Assert.False(live.Disposed);
        }
        finally
        {
            rig.Device.OnWaitForIdle = null;
            rig.Factory.ResourceSetCreationFailure = null;
        }

        rig.Retired.BeginFrame();
        Assert.True(rejected.Disposed);
        Assert.False(original.Disposed);
        Assert.False(live.Disposed);

        rig.Model.UploadFoliageUniforms(commands, uniforms);
        var draw = rig.Draw(opaque: false, uniformSlot: (uint)uniforms.Length - 1);
        var replacement = Assert.IsType<FakeResourceSet>(draw.Sets[1].Set);
        var replacementRange = Assert.IsType<GpuBufferRange>(replacement.Bound("Foliage"));
        Assert.NotSame(original, replacement);
        Assert.NotSame(rejected, replacementRange.Buffer);
        Assert.Equal((uint)(uniforms.Length - 1) * initialRange.Size, draw.Sets[1].DynamicOffset);
        Assert.True(replacementRange.Buffer.SizeInBytes >= draw.Sets[1].DynamicOffset + replacementRange.Size);
        rig.Retired.BeginFrame();
        Assert.True(original.Disposed);
        Assert.True(live.Disposed);
        Assert.False(replacement.Disposed);
        Assert.False(Assert.IsType<FakeBuffer>(replacementRange.Buffer).Disposed);
    }

    internal static GpuOutputDescription ColourOutputs(bool motion, bool visibility, bool ambient)
    {
        var colors = (motion ? ModelTargets.Temporal : ModelTargets.Base).Colour.ToList();
        if (visibility) colors.Add(GpuPixelFormat.R8UNorm);
        if (ambient) colors.Add(GpuPixelFormat.R16G16B16A16Float);
        return new GpuOutputDescription(GpuPixelFormat.D32FloatS8UInt, colors.ToArray());
    }

    internal sealed class ColourRig : IDisposable
    {
        readonly IGpuBuffer _vertices, _indices;
        IGpuBuffer? _anchorBuffer;
        IGpuResourceSet? _anchor;
        bool _uploaded;
        internal FakeGpuDevice Device { get; } = new();
        internal FakeGpuResourceFactory Factory => (FakeGpuResourceFactory)Device.Factory;
        internal GpuRetireQueue Retired { get; }
        internal ModelRenderer Model { get; }

        internal ColourRig(GpuOutputDescription outputs)
        {
            Retired = GpuRetireQueue.CreateFrameCounted(Device, frameDelay: 1);
            Model = new ModelRenderer(Device, outputs, 64, 1, Retired);
            _vertices = Factory.CreateBuffer(new(96, GpuBufferUsage.VertexBuffer));
            _indices = Factory.CreateBuffer(new(6, GpuBufferUsage.IndexBuffer));
        }

        internal RecordingGpuCommandList.DrawBindings Draw(bool opaque, uint uniformSlot = 0, bool prepared = false)
        {
            using var commands = new RecordingGpuCommandList(new NullGpuCommandList()) { CaptureBindings = true };
            if (!_uploaded)
            {
                Model.UploadFoliageUniforms(commands, [default]);
                _uploaded = true;
            }
            if (prepared)
            {
                _anchorBuffer ??= Factory.CreateBuffer(new(256, GpuBufferUsage.UniformBuffer));
                _anchor ??= Model.CreatePreparedFoliageAnchorSet(_anchorBuffer);
                Model.DrawPreparedFoliageMesh(commands, _vertices, _indices, 3, GpuIndexFormat.UInt16, _vertices, 0, 1,
                    uniformSlot, material: null, _anchor, opaqueMaterial: opaque);
            }
            else
                Model.DrawFoliageMesh(commands, _vertices, _indices, 3, GpuIndexFormat.UInt16, _vertices, 0, 1, uniformSlot,
                    materialSet: null, opaqueMaterial: opaque);
            return Assert.Single(commands.Bindings);
        }

        public void Dispose()
        {
            Retired.Dispose();
            _anchor?.Dispose();
            _anchorBuffer?.Dispose();
            Model.Dispose();
            _indices.Dispose();
            _vertices.Dispose();
            Device.Dispose();
        }
    }

    [Fact]
    public void CascadeUpload_QueuesBothDepthProgramsBeforeTheFirstDraw()
    {
        using var device = new FakeGpuDevice();
        using var retired = GpuRetireQueue.CreateFrameCounted(device, 3);
        using var palette = new SkinnedBonePalette(device);
        using var shadows = new ShadowMapRenderer(device, 16, 1, palette, retired);
        using var layout = device.Factory.CreateResourceLayout(new([]));
        using var renderer = new FoliageShadowRenderer(device, shadows, layout, retired);
        var factory = Assert.IsType<FakeGpuResourceFactory>(device.Factory);
        int before = factory.ShaderRequests.Count;
        using var commands = new RecordingGpuCommandList(new NullGpuCommandList());
        renderer.UploadCascades(commands, [Matrix4x4.Identity], Matrix4x4.Identity, Vector3.Zero);
        Assert.Equal(2, factory.ShaderRequests.Count - before);
        Assert.Equal(0, commands.DrawCount);
        renderer.UploadCascades(commands, [Matrix4x4.Identity], Matrix4x4.Identity, Vector3.Zero);
        Assert.Equal(2, factory.ShaderRequests.Count - before);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 4)]
    public void CascadeUpload_PreparesOnlyDemandedCoordinateSpaces(bool ordinary, int expected)
    {
        using var device = new FakeGpuDevice();
        using var retired = GpuRetireQueue.CreateFrameCounted(device, 3);
        using var palette = new SkinnedBonePalette(device);
        using var shadows = new ShadowMapRenderer(device, 16, 1, palette, retired);
        using var foliage = device.Factory.CreateResourceLayout(new([]));
        using var anchor = device.Factory.CreateResourceLayout(new([]));
        using var renderer = new FoliageShadowRenderer(device, shadows, foliage, retired);
        var factory = Assert.IsType<FakeGpuResourceFactory>(device.Factory);
        int before = factory.ShaderRequests.Count;
        using var commands = new RecordingGpuCommandList(new NullGpuCommandList());
        renderer.UploadCascades(commands, [Matrix4x4.Identity], Matrix4x4.Identity, Vector3.Zero, ordinary, anchor);
        Assert.Equal(expected, factory.ShaderRequests.Count - before);
        Assert.Equal(0, commands.DrawCount);
        renderer.UploadCascades(commands, [Matrix4x4.Identity], Matrix4x4.Identity, Vector3.Zero, ordinary, anchor);
        Assert.Equal(expected, factory.ShaderRequests.Count - before);
    }

    [Fact]
    public void PointShadowPreparation_QueuesAnchoredProgramBeforeAnyFaceBindAndReusesIt()
    {
        using var device = new FakeGpuDevice();
        using var palette = new SkinnedBonePalette(device);
        using var renderer = new PointShadowRenderer(device, palette.Layout);
        using var anchor = device.Factory.CreateResourceLayout(new([]));
        var factory = Assert.IsType<FakeGpuResourceFactory>(device.Factory);
        int before = factory.ShaderRequests.Count;
        renderer.PrepareFoliagePipeline(anchor);
        Assert.Equal(1, factory.ShaderRequests.Count - before);
        renderer.PrepareFoliagePipeline(anchor);
        Assert.Equal(1, factory.ShaderRequests.Count - before);
    }
}
