using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json.Nodes;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

/// <summary>What a model renderer builds against the base and the temporal model target. Later tasks add a fact per
/// converted path.</summary>
public sealed class ModelMotionPipelineTests
{
    static FakeGraphicsPipelineRequest[] Temporal(FakeGpuResourceFactory factory) =>
        factory.GraphicsPipelines.Where(p => p.Description.Outputs.Colour.Length == 4).ToArray();

    [Theory]
    [InlineData(false, false, false, "")]
    [InlineData(false, true, false, "visibility3")]
    [InlineData(false, false, true, "ambient3")]
    [InlineData(false, true, true, "visibility3-ambient4")]
    [InlineData(true, false, false, "")]
    [InlineData(true, true, false, "visibility4")]
    [InlineData(true, false, true, "ambient4")]
    [InlineData(true, true, true, "visibility4-ambient5")]
    public void EachFramebufferSelectsTheModelProgramsForItsAttachments(
        bool motion, bool visibility, bool ambient, string variant)
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        var colors = (motion ? ModelTargets.Temporal : ModelTargets.Base).Colour.ToList();
        if (visibility) colors.Add(GpuPixelFormat.R8UNorm);
        if (ambient) colors.Add(GpuPixelFormat.R16G16B16A16Float);
        var outputs = new GpuOutputDescription(GpuPixelFormat.D32FloatS8UInt, colors.ToArray());
        using var model = new ModelRenderer(device, outputs, 64, 1);

        string[] ids = motion
            ? ["model.cpu-skinned-dissolve-motion", "model.cpu-skinned-motion", "model.rigid-motion",
                "model.skinned-dissolve-motion", "model.skinned-motion"]
            : ["model.rigid", "model.rigid-dissolve", "model.skinned", "model.skinned-dissolve"];
        var requests = factory.GraphicsPipelines.Where(p => p.Program?.Id.StartsWith("model.", StringComparison.Ordinal) == true)
            .OrderBy(p => p.Program!.Id, StringComparer.Ordinal).ToArray();
        Assert.Equal(ids, requests.Select(p => p.Program!.Id));
        Assert.All(requests, request =>
        {
            Assert.Equal(variant, request.Program!.Variant);
            Assert.Equal(colors, request.Description.Outputs.Colour);
        });
    }

    [Theory]
    [InlineData(false, "ground.relief")]
    [InlineData(true, "ground.relief-motion")]
    public void ARefusedFirstReliefPipelineLeavesItsDefaultAvailableForRetry(bool motion, string id)
    {
        using var rig = new HeadlessSceneRig(maxColorAttachments: 4);
        var factory = rig.Factory;
        using var commands = new RecordingGpuCommandList(factory.CreateCommandList()) { CaptureBindings = true };
        rig.Scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
        rig.Scene.ForceTemporalForTests = motion;
        var geometry = GroundLayerImages.FlatTileMesh();
        var plain = rig.Scene.LoadTileGroundMaterial(4, 4, GroundLayerImages.FlatGroundLayers(4));
        var workingMesh = rig.Scene.LoadMesh(geometry, plain);
        string plainId = motion ? "ground.tile-motion" : "ground.tile";
        FakePipeline Draw(MeshHandle mesh, string program)
        {
            commands.Clear();
            rig.Frame(scene => scene.Draw(mesh, Matrix4x4.Identity), commands);
            return Assert.Single(commands.Bindings.Select(binding => binding.Pipeline).OfType<FakePipeline>(),
                pipeline => pipeline.Request?.ProgramId == program);
        }

        var workingPipeline = Draw(workingMesh, plainId);
        var workingShaders = Assert.IsType<FakeShaderSet>(workingPipeline.Request?.Description.ShaderSet);
        var layers = GroundLayerImages.FlatGroundLayers(4);
        layers[0].HeightMapped = true;
        var failure = new ShaderValidationException(ShaderValidationRefusal.BundleLayoutMismatch,
            "The test refused the relief pipeline.") { Label = id, Set = 1, Binding = 2 };
        bool retiredInOrder = false;
        factory.PipelineReadinessFailure = description =>
        {
            if (description.ShaderSet is not FakeShaderSet { Program: { } program } shader || program.Id != id)
                return null;
            var pipeline = Assert.Single(factory.Pipelines, candidate => candidate.Request?.ProgramId == id);
            pipeline.OnDispose = () =>
            {
                pipeline.OnDispose = null;
                throw new InvalidOperationException();
            };
            shader.OnDispose = () => retiredInOrder = pipeline.Disposed;
            return failure;
        };

        Assert.Same(failure, Assert.Throws<ShaderValidationException>(() => rig.Scene.LoadTileGroundMaterial(4, 4, layers)));
        var rejected = Assert.Single(factory.Pipelines, pipeline => pipeline.Request?.ProgramId == id);
        var rejectedSet = Assert.IsType<FakeShaderSet>(rejected.Request?.Description.ShaderSet);
        Assert.False(rejected.Disposed);
        Assert.False(rejectedSet.Disposed);
        Assert.Same(workingPipeline, Draw(workingMesh, plainId));
        for (int frame = 1; frame < GpuRetireQueue.DefaultFrameDelay; frame++) rig.Scene.Begin();
        Assert.True(rejected.Disposed);
        Assert.True(rejectedSet.Disposed);
        Assert.True(retiredInOrder);
        Assert.False(workingPipeline.Disposed);
        Assert.False(workingShaders.Disposed);
        Assert.Same(workingPipeline, Draw(workingMesh, plainId));

        factory.PipelineReadinessFailure = null;
        var replacement = rig.Scene.LoadTileGroundMaterial(4, 4, layers);
        var live = Draw(rig.Scene.LoadMesh(geometry, replacement), id);
        Assert.NotSame(rejected, live);
        Assert.True(live.DeviceReady);
        var liveSet = Assert.IsType<FakeShaderSet>(live.Request?.Description.ShaderSet);
        Assert.NotSame(rejectedSet, liveSet);
        Assert.False(liveSet.Disposed);
    }

    [Fact]
    public void AReliefRouteFirstUsedDuringAoStaysAvailableAfterAoExits()
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var model = new ModelRenderer(device, ModelTargets.Base, 64, 1);
        var ambient = new GpuOutputDescription(ModelTargets.Base.Depth,
            [.. ModelTargets.Base.Colour, GpuPixelFormat.R16G16B16A16Float]);
        model.ReplaceAmbientOutput(ambient, enabled: true);
        Assert.Contains(factory.GraphicsPipelines, p => p.ProgramId == "ground.relief/ambient3");
        Assert.Contains(factory.GraphicsPipelines, p => p.ProgramId == "ground.relief-hex/ambient3");
        model.EnsureTileGroundRelief(hex: true);
        Assert.DoesNotContain(factory.ShaderSets, set => set.Program is { Id: "ground.relief-hex", Variant: "" });

        model.ReplaceAmbientOutput(ModelTargets.Base, enabled: false);
        using IGpuCommandList commands = factory.CreateCommandList();
        model.BindTileGroundPass(commands, TileGroundProgram.ReliefHex);
        Assert.Contains(factory.Pipelines, p => p.Request?.ProgramId == "ground.relief-hex" && p.DeviceReady && !p.Disposed);
        Assert.DoesNotContain(factory.ShaderSets, set => set.Program is { Id: "ground.relief", Variant: "" });
    }

    [Fact]
    public void TheBaseTargetBuildsNoVariantAndNoMotionResources()
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var model = new ModelRenderer(device, ModelTargets.Base, 64, 1);

        Assert.Null(model.Motion);
        Assert.Empty(Temporal(factory));
        Assert.DoesNotContain(factory.GraphicsPipelines, p => p.Program?.Id.EndsWith("-motion", StringComparison.Ordinal) == true ||
            p.FragmentGlsl.Contains("oMotion", StringComparison.Ordinal));
    }

    [Fact]
    public void TheTemporalTargetBuildsTheRigidVariantAndSizesEveryBlendArray()
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var model = new ModelRenderer(device, ModelTargets.Temporal, 64, 1);

        Assert.NotNull(model.Motion);
        FakeGraphicsPipelineRequest rigid = Assert.Single(factory.GraphicsPipelines,
            p => p.ProgramId == "model.rigid-motion");
        Assert.Equal(2, rigid.Description.ResourceLayouts.Length);
        Assert.Equal(3, rigid.Description.VertexLayouts.Count);
        Assert.Equal(1u, rigid.Description.VertexLayouts[2].InstanceStepRate);
        Assert.Equal(4u, rigid.Description.VertexLayouts[2].Stride);
        Assert.All(Temporal(factory), p =>
        {
            Assert.Equal(4, p.Description.BlendAttachments.Length);
            Assert.All(p.Description.BlendAttachments, b => Assert.False(b.BlendEnabled));
        });
    }

    [Fact]
    public void TheRigidVariantKeepsTheBasePipelinesFixedState()
    {
        using var baseDevice = new FakeGpuDevice();
        using var baseModel = new ModelRenderer(baseDevice, ModelTargets.Base, 64, 1);
        var baseFactory = (FakeGpuResourceFactory)baseDevice.Factory;
        GpuPipelineDescription basePipeline = Assert.Single(baseFactory.GraphicsPipelines,
            p => p.ProgramId == "model.rigid").Description;
        using var device = new FakeGpuDevice();
        using var model = new ModelRenderer(device, ModelTargets.Temporal, 64, 1);
        GpuPipelineDescription rigid = Assert.Single(((FakeGpuResourceFactory)device.Factory).GraphicsPipelines,
            p => p.ProgramId == "model.rigid-motion").Description;

        Assert.Equal(basePipeline.DepthStencil, rigid.DepthStencil);
        Assert.Equal(basePipeline.Rasterizer, rigid.Rasterizer);
        Assert.Equal(basePipeline.Topology, rigid.Topology);
        Assert.Equal(basePipeline.BlendFactor, rigid.BlendFactor);
        Assert.Equal(Shape(basePipeline.VertexLayouts.Take(2)), Shape(rigid.VertexLayouts.Take(2)));   // mesh, instance
    }

    // A vertex layout by value: its stride, step rate and every element's name and format.
    static string[] Shape(IEnumerable<GpuVertexLayoutDescription> layouts) => layouts
        .Select(l => $"{l.Stride}/{l.InstanceStepRate}: "
            + string.Join(", ", l.Elements.Select(e => $"{e.Name} {e.Format}")))
        .ToArray();

    [Fact]
    public void TheTemporalTargetBuildsBothGpuSkinnedVariantsOnFourSets()
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var model = new ModelRenderer(device, ModelTargets.Temporal, 64, 1);

        FakeGraphicsPipelineRequest[] skinned = factory.GraphicsPipelines
            .Where(p => p.ProgramId is "model.skinned-motion" or "model.skinned-dissolve-motion").ToArray();
        Assert.NotEmpty(skinned);
        Assert.All(skinned, p =>
        {
            Assert.Equal(4, p.Description.ResourceLayouts.Length);
            Assert.Same(model.Motion!.SkinnedPalette.Layout, p.Description.ResourceLayouts[3]);
        });
    }

    [Fact]
    public void TheTemporalTargetBuildsBothCpuSkinnedVariantsOverThePreviousPositionStream()
    {
        using var baseDevice = new FakeGpuDevice();
        using var baseModel = new ModelRenderer(baseDevice, ModelTargets.Base, 64, 1);
        GpuPipelineDescription basePipeline = Assert.Single(((FakeGpuResourceFactory)baseDevice.Factory).GraphicsPipelines,
            p => p.ProgramId == "model.rigid").Description;
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var model = new ModelRenderer(device, ModelTargets.Temporal, 64, 1);

        FakeGraphicsPipelineRequest[] cpu = factory.GraphicsPipelines
            .Where(p => p.ProgramId is "model.cpu-skinned-motion" or "model.cpu-skinned-dissolve-motion").ToArray();
        Assert.NotEmpty(cpu);
        Assert.All(cpu, p =>
        {
            Assert.Equal(2, p.Description.ResourceLayouts.Length);
            Assert.Same(model.Motion!.FrameLayout, p.Description.ResourceLayouts[1]);
            Assert.Equal(3, p.Description.VertexLayouts.Count);
            Assert.Equal(Shape(basePipeline.VertexLayouts.Take(2)), Shape(p.Description.VertexLayouts.Take(2)));
            Assert.Equal(0u, p.Description.VertexLayouts[2].InstanceStepRate);   // per vertex, not per instance
            Assert.Equal(12u, p.Description.VertexLayouts[2].Stride);
        });
    }

    [Fact]
    public void TheTemporalTargetBuildsTheFoliageVariantWithTheMotionBlockAtSetTwo()
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var model = new ModelRenderer(device, ModelTargets.Temporal, 64, 1);
        using IGpuCommandList commands = factory.CreateCommandList();
        model.UploadFoliageUniforms(commands, [default]);   // the foliage pipeline builds on its first upload

        FakeGraphicsPipelineRequest foliage = Assert.Single(factory.GraphicsPipelines,
            p => p.VertexGlsl == ShaderSources.FoliageMotionVert);
        Assert.Equal(ShaderSources.ModelMotionFrag, foliage.FragmentGlsl);
        Assert.Equal(3, foliage.Description.ResourceLayouts.Length);
        Assert.Same(model.Motion!.FrameLayout, foliage.Description.ResourceLayouts[2]);
        Assert.DoesNotContain(factory.GraphicsPipelines, p => p.VertexGlsl == ShaderSources.FoliageVert);
    }

    [Theory]
    [InlineData(false, false, false, "")]
    [InlineData(false, true, false, "visibility3")]
    [InlineData(false, false, true, "ambient3")]
    [InlineData(false, true, true, "visibility3-ambient4")]
    [InlineData(true, false, false, "")]
    [InlineData(true, true, false, "visibility4")]
    [InlineData(true, false, true, "ambient4")]
    [InlineData(true, true, true, "visibility4-ambient5")]
    public void GroundPipelinesSelectTheProgramAndLayoutsForTheirOutputs(
        bool motion, bool visibility, bool ambient, string variant)
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        var colors = (motion ? ModelTargets.Temporal : ModelTargets.Base).Colour.ToList();
        if (visibility) colors.Add(GpuPixelFormat.R8UNorm);
        if (ambient) colors.Add(GpuPixelFormat.R16G16B16A16Float);
        var outputs = new GpuOutputDescription(GpuPixelFormat.D32FloatS8UInt, colors.ToArray());
        using var model = new ModelRenderer(device, outputs, 64, 1);

        string suffix = motion ? "-motion" : "";
        var splat = Assert.Single(factory.GraphicsPipelines, p => p.Program?.Id == "ground.splat" + suffix);
        var tile = Assert.Single(factory.GraphicsPipelines, p => p.Program?.Id == "ground.tile" + suffix);
        Assert.Contains(factory.ShaderSets, set => set.Program is { Id: "ground.splat", Variant: "" });
        Assert.Contains(factory.ShaderSets, set => set.Program is { Id: "ground.tile", Variant: "" });
        if (!motion || variant.Length > 0)
            Assert.DoesNotContain(factory.ShaderSets,
                set => set.Program is { Id: "ground.splat-motion" or "ground.tile-motion", Variant: "" });

        GpuResourceKind ubo = GpuResourceKind.UniformBuffer, storage = GpuResourceKind.StructuredBufferReadOnly;
        GpuResourceKind texture = GpuResourceKind.TextureReadOnly, sampler = GpuResourceKind.Sampler;
        AssertGroundLayout(splat, [("SplatParams", ubo), ("AlbedoArray", texture), ("NormalArray", texture),
            ("Sampler", sampler), ("ShadowMap", texture), ("ShadowSamp", sampler), ("PointShadowMap", texture),
            ("PointShadowTransientMap", texture)]);
        AssertGroundLayout(tile, [("TileGroundParams", ubo), ("AlbedoArray", texture), ("Sampler", sampler),
            ("ShadowMap", texture), ("ShadowSamp", sampler), ("PointShadowMap", texture),
            ("PointShadowTransientMap", texture)]);

        Assert.DoesNotContain(factory.ShaderSets, set => set.Program?.Id.StartsWith("ground.relief", StringComparison.Ordinal) == true);
        model.EnsureTileGroundRelief();
        model.EnsureTileGroundRelief(hex: true);
        var relief = Assert.Single(factory.GraphicsPipelines, p => p.Program?.Id == "ground.relief" + suffix);
        var hex = Assert.Single(factory.GraphicsPipelines, p => p.Program?.Id == "ground.relief-hex" + suffix);
        (string Name, GpuResourceKind Kind)[] reliefMaterial =
            [("TileGroundParams", ubo), ("AlbedoArray", texture), ("SurfaceArray", texture), ("Sampler", sampler),
                ("ShadowMap", texture), ("ShadowSamp", sampler), ("PointShadowMap", texture),
                ("PointShadowTransientMap", texture)];
        AssertGroundLayout(relief, reliefMaterial);
        AssertGroundLayout(hex, reliefMaterial);
        Assert.Same(relief.Description.ResourceLayouts[1], hex.Description.ResourceLayouts[1]);

        void AssertGroundLayout(FakeGraphicsPipelineRequest request, (string Name, GpuResourceKind Kind)[] material)
        {
            Assert.Equal(variant, request.Program!.Variant);
            Assert.Equal(colors, request.Description.Outputs.Colour);
            Assert.Equal(2, request.Description.VertexLayouts.Count);
            var layouts = request.Description.ResourceLayouts;
            Assert.Equal(motion ? 3 : 2, layouts.Length);
            var frame = Assert.IsType<FakeResourceLayout>(layouts[0]).Description.Elements;
            Assert.Equal(new[] { ubo, storage, storage, ubo, texture, sampler, storage, texture, sampler },
                frame.Select(element => element.Kind));
            Assert.Equal(GpuShaderStages.Vertex | GpuShaderStages.Fragment, frame[0].Stages);
            Assert.All(frame.Skip(1), element => Assert.Equal(GpuShaderStages.Fragment, element.Stages));
            var elements = Assert.IsType<FakeResourceLayout>(layouts[1]).Description.Elements;
            Assert.Equal(material, elements.Select(element => (element.Name, element.Kind)));
            Assert.Equal(material, request.Program.Bindings.Where(binding => binding.Set == 1)
                .OrderBy(binding => binding.Binding)
                .Select(binding => (binding.Name == "Samp" ? "Sampler" : binding.Name, binding.Kind)));
            Assert.All(elements, element => Assert.Equal(GpuShaderStages.Fragment, element.Stages));
            if (motion)
            {
                Assert.Same(model.Motion!.FrameLayout, layouts[2]);
                var block = Assert.Single(Assert.IsType<FakeResourceLayout>(layouts[2]).Description.Elements);
                Assert.Equal((ubo, GpuShaderStages.Vertex), (block.Kind, block.Stages));
            }
        }
    }

    [Fact]
    public void EveryPipelineATemporalRendererBuildsBindsAtMostVulkansFourGuaranteedSets()
    {
        // maxBoundDescriptorSets is only guaranteed to be 4, so a fifth set would fail pipeline creation on a
        // minimum-spec Vulkan device. The GPU-skinned variant already sits at the ceiling with the motion block at set 3.
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var model = new ModelRenderer(device, ModelTargets.Temporal, 64, 1);
        using IGpuCommandList commands = factory.CreateCommandList();
        model.UploadFoliageUniforms(commands, [default]);   // the foliage pipeline builds on its first upload

        Assert.NotEmpty(Temporal(factory));
        Assert.All(factory.GraphicsPipelines, p => Assert.InRange(p.Description.ResourceLayouts.Length, 1, 4));
    }

    /// <summary>ModelMotionVert clamps an unkeyed slot's index to zero, so the previous transforms the rigid set binds
    /// must never be empty: not before the first upload, and not on a frame whose instances upload slots but no key has
    /// a last frame, which leaves the buffer as it was.</summary>
    [Fact]
    public void TheRigidSetAlwaysBindsAtLeastOnePreviousTransform()
    {
        using var device = new FakeGpuDevice();
        using var model = new ModelRenderer(device, ModelTargets.Temporal, 64, 1);
        ModelMotionResources motion = model.Motion!;
        var previous = Assert.IsType<FakeBuffer>(motion.PreviousTransforms);
        Assert.Same(previous, ((FakeResourceSet)motion.RigidSet).Resources[1]);
        Assert.Equal(64u, previous.StructureByteStride);
        Assert.Equal(GpuBufferUsage.StructuredBufferReadOnly, previous.Usage);
        Assert.True(previous.SizeInBytes >= 64, "the rigid set binds an empty previous-transform buffer");

        model.UploadRigidMotion(new NullGpuCommandList(), new[] { -1f, -1f }, ReadOnlySpan<Matrix4x4>.Empty);
        Assert.Same(motion.PreviousTransforms, ((FakeResourceSet)motion.RigidSet).Resources[1]);
        Assert.True(motion.PreviousTransforms.SizeInBytes >= 64, "the rigid set binds an empty previous-transform buffer");
    }

    [Fact]
    public void ModelConstructionReleasesItsEagerResourcesWhenALaterPipelineRefuses()
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        var refusal = new ShaderValidationException(ShaderValidationRefusal.BundleLayoutMismatch, "Model layout refused.")
            { Label = "model.skinned-dissolve", Set = 1, Binding = 3 };
        factory.PipelineReadinessFailure = pipeline =>
            pipeline.ShaderSet is FakeShaderSet { Program.Id: "model.skinned-dissolve" } ? refusal : null;

        Assert.Same(refusal, Assert.Throws<ShaderValidationException>(() => new ModelRenderer(device, ModelTargets.Base, 64, 1)));
        Assert.Contains(factory.Pipelines, pipeline => pipeline.Request?.ProgramId == "model.rigid");
        Assert.All(factory.Pipelines, pipeline => Assert.True(pipeline.Disposed));
        Assert.All(factory.ShaderSets, shaders => Assert.True(shaders.Disposed));
        Assert.All(factory.ResourceSets, set => Assert.True(set.Disposed));
        Assert.All(factory.ResourceSets.Select(set => set.Layout).OfType<FakeResourceLayout>(), layout => Assert.True(layout.Disposed));
        Assert.All(factory.Textures, texture => Assert.True(texture.Disposed));
        Assert.All(factory.Buffers, buffer => Assert.True(buffer.Disposed));
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, "model.rigid")]
    [InlineData(true, "model.skinned")]
    [InlineData(true, "ground.splat")]
    [InlineData(true, "ground.tile")]
    public void ARefusedOutputReplacementKeepsLiveAmbientAndMotionUntilRetry(bool readiness, string? refusedDisposal)
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        var ambientOutputs = new GpuOutputDescription(GpuPixelFormat.D32FloatS8UInt,
            [.. ModelTargets.Temporal.Colour, GpuPixelFormat.R16G16B16A16Float]);
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        using var model = new ModelRenderer(device, ModelTargets.Temporal, 64, 1, retired);
        model.ReplaceAmbientOutput(ambientOutputs, enabled: true);
        var motion = model.Motion;
        using var commands = new NullGpuCommandList();
        IGpuPipeline? bound = null;
        commands.PipelineBinding = pipeline => bound = pipeline;
        bool ground = refusedDisposal is "ground.splat" or "ground.tile";
        using var material = new FakeResourceSet();
        FakePipeline DrawPipeline()
        {
            if (ground)
                return Assert.IsType<FakePipeline>(ModelMotionBindTests.RecordGroundDraw(
                    device, model, material, splat: refusedDisposal == "ground.splat").Pipeline);
            model.BindPass(commands);
            return Assert.IsType<FakePipeline>(bound);
        }
        var live = DrawPipeline();
        var liveShaders = Assert.IsType<FakeShaderSet>(live.Request!.Value.Description.ShaderSet);

        string refusedProgram = ground ? refusedDisposal! : "model.skinned";
        var refusal = new ShaderValidationException(ShaderValidationRefusal.BundleLayoutMismatch, "Model layout refused.")
            { Label = refusedProgram, Set = 0, Binding = 0 };
        var candidateOutputs = refusedDisposal is null ? ModelTargets.Base : new GpuOutputDescription(
            GpuPixelFormat.D32FloatS8UInt, [.. ModelTargets.Base.Colour, GpuPixelFormat.R8UNorm]);
        FakePipeline? cleanupPipeline = null;
        FakeShaderSet? cleanupShader = null;
        bool releasedInOrder = false;
        Exception? Refuse(GpuPipelineDescription pipeline)
        {
            if (pipeline.ShaderSet is not FakeShaderSet { Program: { } program } || program.Id != refusedProgram)
                return null;
            if (refusedDisposal is not null)
            {
                cleanupPipeline = Assert.Single(factory.Pipelines, p => p.Request?.ProgramId == refusedDisposal + "/visibility3");
                cleanupShader = Assert.IsType<FakeShaderSet>(cleanupPipeline.Request!.Value.Description.ShaderSet);
                cleanupPipeline.OnDispose = () =>
                {
                    cleanupPipeline.OnDispose = null;
                    throw new InvalidOperationException();
                };
                cleanupShader.OnDispose = () => releasedInOrder = cleanupPipeline.Disposed;
            }
            return refusal;
        }
        if (readiness) factory.PipelineReadinessFailure = Refuse;
        else factory.PipelineCreationFailure = Refuse;

        Assert.Same(refusal, Assert.Throws<ShaderValidationException>(() => model.SetOutputs(candidateOutputs)));
        Assert.Same(motion, model.Motion);
        Assert.True(model.AmbientOutputActive);
        Assert.Same(live, DrawPipeline());
        Assert.False(live.Disposed);
        Assert.False(liveShaders.Disposed);
        if (refusedDisposal is null)
            Assert.True(Assert.Single(factory.Pipelines, p => p.Request?.ProgramId == "model.rigid").Disposed);
        else
        {
            Assert.NotNull(cleanupPipeline);
            Assert.NotNull(cleanupShader);
            Assert.False(cleanupPipeline.Disposed);
            Assert.False(cleanupShader.Disposed);
            retired.BeginFrame();
            Assert.True(cleanupPipeline.Disposed);
            Assert.True(cleanupShader.Disposed);
            Assert.True(releasedInOrder);
            Assert.Same(live, DrawPipeline());
        }

        factory.PipelineReadinessFailure = null;
        factory.PipelineCreationFailure = null;
        model.SetOutputs(candidateOutputs);
        Assert.Null(model.Motion);
        Assert.False(model.AmbientOutputActive);
        var replacement = DrawPipeline();
        Assert.NotSame(live, replacement);
        Assert.True(replacement.DeviceReady);
        string replacementId = ground ? refusedProgram : "model.rigid";
        Assert.Equal(replacementId + (refusedDisposal is null ? "" : "/visibility3"), replacement.Request!.Value.ProgramId);
    }

    [Fact]
    public void ARequiredVariantMissingLateKeepsTheBoundGraphUntilTheKeyIsAvailable()
    {
        const string missingId = "model.skinned-dissolve";
        const string missingVariant = "ambient3";
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        var source = new MissingVariantSource(missingId, missingVariant);
        var liveOutputs = new GpuOutputDescription(GpuPixelFormat.D32FloatS8UInt,
            [.. ModelTargets.Temporal.Colour, GpuPixelFormat.R8UNorm, GpuPixelFormat.R16G16B16A16Float]);
        var candidateOutputs = new GpuOutputDescription(GpuPixelFormat.D32FloatS8UInt,
            [.. ModelTargets.Base.Colour, GpuPixelFormat.R16G16B16A16Float]);
        using var model = new ModelRenderer(device, liveOutputs, 64, 1, source);
        FakePipeline[] live = BoundModelPipelines(model);
        var motion = model.Motion;

        var refusal = Assert.Throws<ShaderValidationException>(() => model.SetOutputs(candidateOutputs));
        Assert.Equal(ShaderValidationRefusal.BundleVariantUnknown, refusal.Reason);
        Assert.Equal(missingId, refusal.Label);
        Assert.Equal(live, BoundModelPipelines(model));
        Assert.Same(motion, model.Motion);
        Assert.All(live, pipeline =>
        {
            Assert.False(pipeline.Disposed);
            Assert.False(Assert.IsType<FakeShaderSet>(pipeline.Request!.Value.Description.ShaderSet).Disposed);
        });
        var earlier = Assert.Single(factory.Pipelines, pipeline => pipeline.Request?.ProgramId == "model.skinned/ambient3");
        Assert.True(earlier.Disposed);
        Assert.True(Assert.IsType<FakeShaderSet>(earlier.Request!.Value.Description.ShaderSet).Disposed);

        source.RestoreVariant = true;
        model.SetOutputs(candidateOutputs);
        Assert.Null(model.Motion);
        Assert.All(BoundModelPipelines(model), pipeline =>
        {
            Assert.Equal("ambient3", pipeline.Request!.Value.Program!.Variant);
            Assert.True(pipeline.DeviceReady);
        });
        Assert.Contains(BoundModelPipelines(model), pipeline => pipeline.Request?.ProgramId == missingId + "/" + missingVariant);
    }

    static FakePipeline[] BoundModelPipelines(ModelRenderer model)
    {
        var pipelines = new List<FakePipeline>();
        using var commands = new NullGpuCommandList { PipelineBinding = pipeline => pipelines.Add(Assert.IsType<FakePipeline>(pipeline)) };
        model.BindPass(commands);
        model.BindDissolvePass(commands);
        model.BindCpuSkinnedPass(commands);
        model.BindSkinnedPass(commands);
        model.BindSkinnedDissolvePass(commands);
        return pipelines.ToArray();
    }

    sealed class MissingVariantSource(string id, string variant) : IGpuShaderProgramSource
    {
        readonly GpuShaderBundle _withoutVariant = RemoveVariant(id, variant);
        internal bool RestoreVariant { get; set; }

        public GpuShaderProgram Get(string programId, string variant = "") =>
            (RestoreVariant ? Render3DShaderBundle.Source : _withoutVariant).Get(programId, variant);

        static GpuShaderBundle RemoveVariant(string id, string variant)
        {
            var assembly = typeof(Render3DShaderBundle).Assembly;
            using var stream = assembly.GetManifestResourceStream("KhaozEngine.Render3D.khaoz.shaders.json");
            var root = JsonNode.Parse(Assert.IsAssignableFrom<Stream>(stream))!;
            var programs = root["programs"]!.AsArray();
            programs.Remove(Assert.Single(programs, row =>
                row?["id"]?.GetValue<string>() == id && row?["variant"]?.GetValue<string>() == variant));
            using var filtered = new MemoryStream();
            using (var writer = new System.Text.Json.Utf8JsonWriter(filtered)) root.WriteTo(writer);
            filtered.Position = 0;
            return GpuShaderBundle.Load(filtered, "model fixture with one missing variant");
        }
    }

    [Fact]
    public void LeavingTheTemporalTargetRetiresTheMotionResources()
    {
        using var device = new FakeGpuDevice();
        using var model = new ModelRenderer(device, ModelTargets.Temporal, 64, 1);
        Assert.NotNull(model.Motion);

        model.SetOutputs(ModelTargets.Base);
        Assert.Null(model.Motion);

        model.SetOutputs(ModelTargets.Temporal);
        Assert.NotNull(model.Motion);
    }
}
