using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.MapDoc;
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

    [Theory]
    [InlineData(false, false, "foliage.cascade", "FoliageShadow,Foliage")]
    [InlineData(false, true, "foliage.cascade-cutout", "FoliageShadow,Foliage,Shadow.cutout")]
    [InlineData(true, false, "foliage.prepared-cascade", "FoliageShadow,Foliage,FoliageShadow.emptyCutout,SceneAnchor")]
    [InlineData(true, true, "foliage.prepared-cascade-cutout", "FoliageShadow,Foliage,Shadow.cutout,SceneAnchor")]
    public void CascadePreparationAndDrawUseTheBundledCaster(
        bool prepared, bool cutout, string id, string layoutNames)
    {
        using var rig = new CascadeRig();
        using var commands = rig.RecordCommands();
        using var preparation = rig.Prepare(commands, prepared);

        var owned = rig.Factory.Pipelines.Where(pipeline =>
            pipeline.Request?.Description is { } description
            && description.Outputs.Colour is [GpuPixelFormat.R32Float]
            && description.ResourceLayouts.Contains(rig.Model.FoliageLayout)).ToArray();
        string prefix = prepared ? "foliage.prepared-cascade" : "foliage.cascade";
        Assert.Equal(new[] { prefix, prefix + "-cutout" },
            owned.Select(pipeline => pipeline.Request!.Value.ProgramId).Order(StringComparer.Ordinal));
        Assert.All(owned, pipeline => Assert.False(pipeline.DeviceReady));
        Assert.NotEmpty(commands.Uploads);

        rig.Draw(commands, prepared, cutout, preparation);
        using var repeated = rig.Prepare(commands, prepared);
        Assert.Null(repeated);
        var draw = Assert.Single(commands.Bindings);
        AssertCaster(draw, id, layoutNames.Split(','));
        Assert.Contains(draw.Pipeline, owned);
        Assert.True(Assert.IsType<FakePipeline>(draw.Pipeline).DeviceReady);
        Assert.Equal(FoliageShadowRenderer.CascadeSlotBytes, draw.Sets[0].DynamicOffset);
        Assert.Equal(ModelRenderer.FoliageUniforms.SlotBytes, draw.Sets[1].DynamicOffset);
        if (cutout) Assert.Same(rig.Material, draw.Sets[2].Set);
        if (prepared) Assert.Same(rig.Anchor, draw.Sets[3].Set);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CulledFoliageShadowPassReusesItsPipelinesWithoutDraining(bool pointShadow)
    {
        var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var host = new NativeUploadTestScene(device);
        var scene = host.Scene;
        var anchor = new RenderAnchor(10000, 0, 10000);
        var mesh = scene.LoadMesh(NativeResourceUploadTests.Triangle());
        var source = new SceneFoliageSource(anchor, new[] { Matrix4x4.Identity }, new[] { .1f }, new[] { 0 },
            [new("caster", [mesh], default, true)], SceneFoliageTransformSpace.AnchorLocal);
        var handle = NativeResourceUploadTests.Publish(scene, new(null, null, source, default));

        void AddLight() => scene.AddLight(new(0, 2, 0), Color.White, 6, 1, LightShadow.Dynamic);
        void RenderCulledPass()
        {
            scene.Begin();
            Assert.Equal(1, scene.DrawPreparedFoliage(handle, Vector3.Zero, new(), anchor, colour: false));
            if (pointShadow) AddLight();
            host.Render();
            if (pointShadow)
            {
                Assert.Equal(1, scene.LastShadowPassDiagnostics.PointDynamicRenders);
                Assert.Equal(0, scene.FoliagePointShadowDrawCalls);
            }
            else
            {
                Assert.False(scene.ShadowPassSkippedLastFrame);
                Assert.Equal(0, scene.FoliageShadowDrawCalls);
            }
        }

        FakePipeline[] CasterPipelines() => factory.Pipelines.Where(pipeline => pointShadow
            ? pipeline.Request?.ProgramId == "foliage.prepared-point"
            : pipeline.Request?.ProgramId is "foliage.prepared-cascade" or "foliage.prepared-cascade-cutout").ToArray();

        if (pointShadow)
        {
            scene.Begin();
            AddLight();
            host.Render();
        }
        else scene.Post.Quality.Shadows.Mode = ShadowMode.ShadowMap;

        RenderCulledPass();
        var first = CasterPipelines();
        Assert.NotEmpty(first);
        bool drained = false;
        device.OnWaitForIdle = () => drained = true;
        try { RenderCulledPass(); }
        finally { device.OnWaitForIdle = null; }

        Assert.Multiple(
            () => Assert.Equal(first, CasterPipelines()),
            () => Assert.False(drained, "The second caster pass drained the device."));
        Assert.All(first, pipeline =>
        {
            Assert.True(pipeline.DeviceReady);
            Assert.False(pipeline.Disposed);
        });
        scene.ReleaseResource(handle);
    }

    [Fact]
    public void RefusedCascadeUploadReleasesItsUnpublishedPipelines()
    {
        using var rig = new CascadeRig();
        var refusal = new InvalidOperationException();
        using var commands = new NullGpuCommandList { BufferUpload = _ => throw refusal };

        Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() =>
        {
            using var preparation = rig.Prepare(commands, prepared: true);
        }));
        var candidates = rig.Factory.Pipelines.Where(pipeline =>
            pipeline.Request?.ProgramId is "foliage.prepared-cascade" or "foliage.prepared-cascade-cutout").ToArray();
        Assert.NotEmpty(candidates);
        Assert.All(candidates, pipeline =>
        {
            Assert.False(pipeline.DeviceReady);
            Assert.True(pipeline.Disposed);
            Assert.True(Assert.IsType<FakeShaderSet>(pipeline.Request!.Value.Description.ShaderSet).Disposed);
        });
    }

    [Fact]
    public void RefusedPreparedCascadeReplacementPreservesLiveDrawsAndRetiresCandidates()
    {
        using var rig = new CascadeRig();
        using var commands = rig.RecordCommands();
        using var livePreparation = rig.Prepare(commands, prepared: true, ordinary: true);
        rig.Draw(commands, prepared: true, cutout: false, livePreparation);
        rig.Draw(commands, prepared: false, cutout: true, livePreparation);
        var live = commands.Bindings.Select(draw => Assert.IsType<FakePipeline>(draw.Pipeline)).ToArray();

        using var replacement = rig.Factory.CreateResourceLayout(VulkanDescriptorLimitTests.ShippedLayouts["SceneAnchor"]);
        var refusal = new InvalidOperationException();
        rig.Factory.PipelineReadinessFailure = description =>
            description.ResourceLayouts.Contains(replacement)
            && description.ShaderSet is FakeShaderSet { Program.Id: "foliage.prepared-cascade-cutout" }
                ? refusal : null;
        rig.Device.OnWaitForIdle = () => throw new InvalidOperationException();
        try
        {
            Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() =>
            {
                using var preparation = rig.Prepare(commands, prepared: true, anchor: replacement);
                Assert.NotNull(preparation);
                preparation.Publish();
            }));
        }
        finally
        {
            rig.Device.OnWaitForIdle = null;
            rig.Factory.PipelineReadinessFailure = null;
        }

        var candidates = rig.Factory.Pipelines
            .Where(pipeline => pipeline.Request?.Description.ResourceLayouts.Contains(replacement) == true).ToArray();
        Assert.Equal(new[] { "foliage.prepared-cascade", "foliage.prepared-cascade-cutout" },
            candidates.Select(pipeline => pipeline.Request!.Value.ProgramId).Order(StringComparer.Ordinal));
        Assert.All(candidates, pipeline => Assert.False(pipeline.Disposed));
        rig.Retired.BeginFrame();
        Assert.All(candidates, pipeline => Assert.True(pipeline.Disposed));
        Assert.All(live, pipeline => Assert.False(pipeline.Disposed));

        using var next = rig.RecordCommands();
        rig.Draw(next, prepared: true, cutout: false);
        rig.Draw(next, prepared: false, cutout: true);
        Assert.Equal(live, next.Bindings.Select(draw => draw.Pipeline));
    }

    [Fact]
    public void PointShadowPreparationReusesTheBundledCasterAtTheFirstFace()
    {
        using var rig = new ColourRig(ModelTargets.Base);
        using var palette = new SkinnedBonePalette(rig.Device);
        using var renderer = new PointShadowRenderer(rig.Device, palette.Layout);
        using var atlas = PointShadowAtlas.TryCreate(rig.Device, 16, 1)!;
        using var vertices = rig.Factory.CreateBuffer(new(96, GpuBufferUsage.VertexBuffer));
        using var indices = rig.Factory.CreateBuffer(new(6, GpuBufferUsage.IndexBuffer));
        using var anchorBuffer = rig.Factory.CreateBuffer(new(256, GpuBufferUsage.UniformBuffer));
        using var anchor = rig.Model.CreatePreparedFoliageAnchorSet(anchorBuffer);
        var anchorLayout = rig.Model.PreparedAnchorLayout;
        using var preparation = renderer.PrepareFoliagePipeline(anchorLayout);
        var queued = Assert.Single(rig.Factory.Pipelines,
            pipeline => pipeline.Request?.Description.ResourceLayouts.Contains(anchorLayout) == true);
        Assert.Equal("foliage.prepared-point", queued.Request!.Value.ProgramId);
        Assert.False(queued.DeviceReady);

        using var commands = new RecordingGpuCommandList(new NullGpuCommandList
        {
            PipelineBinding = pipeline =>
            {
                if (ReferenceEquals(pipeline, queued)) Assert.True(queued.DeviceReady);
            }
        }) { CaptureBindings = true };
        renderer.BeginPass(commands, atlas);
        renderer.ClearRow(commands, atlas, 0);
        Assert.False(queued.DeviceReady);
        renderer.BeginFace(commands, atlas, 1, 1, 0, ShadowCastKind.Opaque);
        renderer.DrawPreparedFoliage(commands, vertices, indices, 3, GpuIndexFormat.UInt16, vertices, 0, 1,
            anchor, preparation);
        using var repeated = renderer.PrepareFoliagePipeline(anchorLayout);
        Assert.Null(repeated);

        var draw = Assert.Single(commands.Bindings);
        AssertCaster(draw, "foliage.prepared-point", ["PointShadow", "SceneAnchor"]);
        Assert.Same(queued, draw.Pipeline);
        Assert.True(queued.DeviceReady);
        Assert.Equal(PointShadowRenderer.FaceSlotBytes, draw.Sets[0].DynamicOffset);
        Assert.Same(anchor, draw.Sets[1].Set);
    }

    [Fact]
    public void RefusedPointRowClearReleasesTheUnpublishedFoliagePipeline()
    {
        using var rig = new ColourRig(ModelTargets.Base);
        using var palette = new SkinnedBonePalette(rig.Device);
        using var renderer = new PointShadowRenderer(rig.Device, palette.Layout);
        using var atlas = PointShadowAtlas.TryCreate(rig.Device, 16, 1)!;
        var refusal = new InvalidOperationException();
        using var commands = new NullGpuCommandList
        {
            PipelineBinding = pipeline =>
            {
                if (pipeline is FakePipeline { Request: { ProgramId: "shadow.point-clear" } })
                    throw refusal;
            }
        };

        Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() =>
        {
            using var preparation = renderer.PrepareFoliagePipeline(rig.Model.PreparedAnchorLayout);
            renderer.BeginPass(commands, atlas);
            renderer.ClearRow(commands, atlas, 0);
        }));
        var candidate = Assert.Single(rig.Factory.Pipelines,
            pipeline => pipeline.Request?.ProgramId == "foliage.prepared-point");
        Assert.False(candidate.DeviceReady);
        Assert.True(candidate.Disposed);
        Assert.True(Assert.IsType<FakeShaderSet>(candidate.Request!.Value.Description.ShaderSet).Disposed);
    }

    [Fact]
    public void RefusedPreparedPointPipelinesLeaveNoPublishedCandidate()
    {
        using var rig = new ColourRig(ModelTargets.Base);
        using var palette = new SkinnedBonePalette(rig.Device);
        var renderer = new PointShadowRenderer(rig.Device, palette.Layout);
        var refusal = new InvalidOperationException();
        rig.Factory.PipelineReadinessFailure = description =>
            description.ShaderSet is FakeShaderSet { Program.Id: "foliage.prepared-point" } ? refusal : null;
        rig.Device.OnWaitForIdle = () => throw new InvalidOperationException();
        FakePipeline rejected;
        FakeShaderSet shaders;
        try
        {
            try
            {
                Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() =>
                {
                    using var preparation = renderer.PrepareFoliagePipeline(rig.Model.PreparedAnchorLayout);
                    Assert.NotNull(preparation);
                    preparation.Publish();
                }));
            }
            finally
            {
                rig.Device.OnWaitForIdle = null;
                rig.Factory.PipelineReadinessFailure = null;
            }
            rejected = Assert.Single(rig.Factory.Pipelines, pipeline => pipeline.Request?.ProgramId == "foliage.prepared-point");
            shaders = Assert.IsType<FakeShaderSet>(rejected.Request!.Value.Description.ShaderSet);
            Assert.False(rejected.Disposed);
            Assert.False(shaders.Disposed);

            using var acceptedPreparation = renderer.PrepareFoliagePipeline(rig.Model.PreparedAnchorLayout);
            Assert.NotNull(acceptedPreparation);
            acceptedPreparation.Publish();
            var accepted = Assert.Single(rig.Factory.Pipelines,
                pipeline => pipeline.Request?.ProgramId == "foliage.prepared-point" && pipeline.DeviceReady);
            Assert.NotSame(shaders, accepted.Request!.Value.Description.ShaderSet);
        }
        finally { renderer.Dispose(); }

        Assert.True(rejected.Disposed);
        Assert.True(shaders.Disposed);
    }

    static void AssertCaster(RecordingGpuCommandList.DrawBindings draw, string id, string[] layoutNames)
    {
        var request = Assert.IsType<FakePipeline>(draw.Pipeline).Request!.Value;
        var program = Assert.IsType<GpuShaderProgram>(request.Program);
        Assert.Equal(id, program.Id);
        Assert.Empty(program.Variant);
        var layouts = request.Description.ResourceLayouts;
        Assert.Equal(layoutNames.Length, layouts.Length);
        Assert.Equal(new uint[] { 0, 1 }, draw.VertexBuffers.Keys.Order());
        VulkanVertexInput.Build(request.Description.VertexLayouts, out VulkanVertexAttribute[] attributes);
        var reflected = new LitModelPackingTests.SpirvPacking(program.Vertex.Spirv.Span).VertexInputs()
            .OrderBy(input => input.Location);
        Assert.Equal(reflected, attributes.Select(attribute => (attribute.Location, attribute.Format)));
        Assert.Equal(Enumerable.Range(0, layouts.Length).Where(slot => layoutNames[slot] != "FoliageShadow.emptyCutout")
            .Select(slot => (uint)slot), draw.Sets.Keys.Order());
        for (uint slot = 0; slot < layouts.Length; slot++)
        {
            var layout = Assert.IsType<FakeResourceLayout>(layouts[slot]);
            Assert.Equal(VulkanDescriptorLimitTests.ShippedLayouts[layoutNames[slot]].Elements,
                layout.Description.Elements);
            if (layout.Description.Elements.Length == 0) Assert.DoesNotContain(slot, draw.Sets.Keys);
            else Assert.Same(layout, Assert.IsType<FakeResourceSet>(draw.Sets[slot].Set).Layout);
        }
    }

    sealed class CascadeRig : IDisposable
    {
        readonly ColourRig _colour = new(ModelTargets.Base);
        readonly SkinnedBonePalette _palette;
        readonly ShadowMapRenderer _shadows;
        readonly FoliageShadowRenderer _renderer;
        readonly IGpuBuffer _vertices, _indices, _anchorBuffer;
        readonly IGpuTexture _albedo;

        internal ModelRenderer Model => _colour.Model;
        internal FakeGpuDevice Device => _colour.Device;
        internal FakeGpuResourceFactory Factory => _colour.Factory;
        internal GpuRetireQueue Retired => _colour.Retired;
        internal IGpuResourceSet Anchor { get; }
        internal IGpuResourceSet Material { get; }

        internal CascadeRig()
        {
            using var commands = new NullGpuCommandList();
            Model.UploadFoliageUniforms(commands, [default, default]);
            _palette = new SkinnedBonePalette(_colour.Device);
            _shadows = new ShadowMapRenderer(_colour.Device, 16, 2, _palette, _colour.Retired);
            _renderer = new FoliageShadowRenderer(_colour.Device, _shadows, Model.FoliageLayout, _colour.Retired);
            _vertices = Factory.CreateBuffer(new(96, GpuBufferUsage.VertexBuffer));
            _indices = Factory.CreateBuffer(new(6, GpuBufferUsage.IndexBuffer));
            _anchorBuffer = Factory.CreateBuffer(new(256, GpuBufferUsage.UniformBuffer));
            Anchor = Model.CreatePreparedFoliageAnchorSet(_anchorBuffer);
            _albedo = Factory.CreateTexture(GpuTextureDescription.Texture2D(1, 1,
                GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
            Material = _shadows.CreateCutoutMaterialSet(_albedo);
        }

        internal RecordingGpuCommandList RecordCommands() =>
            new(new NullGpuCommandList
            {
                PipelineBinding = pipeline => Assert.True(Assert.IsType<FakePipeline>(pipeline).DeviceReady)
            }) { CaptureBindings = true };

        internal FoliageShadowPreparation? Prepare(IGpuCommandList commands, bool prepared, bool ordinary = false,
            IGpuResourceLayout? anchor = null) =>
            _renderer.UploadCascades(commands, [Matrix4x4.Identity, Matrix4x4.Identity], Matrix4x4.Identity,
                Vector3.Zero, ordinary || !prepared, prepared ? anchor ?? Model.PreparedAnchorLayout : null);

        internal void Draw(IGpuCommandList commands, bool prepared, bool cutout, FoliageShadowPreparation? preparation = null)
        {
            var material = cutout ? Material : null;
            if (prepared)
                _renderer.DrawPrepared(commands, 1, _vertices, _indices, 3, GpuIndexFormat.UInt16, _vertices, 0, 1,
                    Model.FoliageSet, 1, material, Anchor, preparation);
            else
                _renderer.Draw(commands, 1, _vertices, _indices, 3, GpuIndexFormat.UInt16, _vertices, 0, 1,
                    Model.FoliageSet, 1, material, preparation);
        }

        public void Dispose()
        {
            _renderer.Dispose();
            Material.Dispose();
            _albedo.Dispose();
            Anchor.Dispose();
            _anchorBuffer.Dispose();
            _indices.Dispose();
            _vertices.Dispose();
            _shadows.Dispose();
            _palette.Dispose();
            _colour.Dispose();
        }
    }
}
