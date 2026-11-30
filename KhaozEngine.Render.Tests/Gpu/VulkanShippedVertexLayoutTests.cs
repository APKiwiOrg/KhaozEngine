using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// Grounds Vulkan's flat vertex-location derivation in the GLSL and pipeline descriptions the renderers
    /// actually ship. The factory captures each real renderer request, so neither side repeats its layouts in a
    /// handwritten inventory.
    /// </summary>
    public sealed class VulkanShippedVertexLayoutTests
    {
        static readonly Regex VertexInput = new(
            @"layout\s*\(\s*location\s*=\s*(\d+)[^)]*\)\s*in\s+(float|vec2|vec3|vec4)\s+(\w+)",
            RegexOptions.CultureInvariant);

        [Fact]
        public void ShippedVertexDeclarationsMatchActualRendererPipelineLayouts()
        {
            using var device = new FakeGpuDevice();
            var factory = (FakeGpuResourceFactory)device.Factory;
            using IGpuTexture target = factory.CreateTexture(GpuTextureDescription.Texture2D(
                64, 64, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
            using IGpuFramebuffer framebuffer = factory.CreateFramebuffer(null, target);
            using var scene = new Scene3D(device, framebuffer.Outputs);
            using var sprites = new SpriteBatch(device, framebuffer.Outputs);
            using var model = new ModelRenderer(device, framebuffer.Outputs, 64, 1);
            using IGpuCommandList commands = factory.CreateCommandList();
            using var sprite = Texture2D.Wrap(factory.CreateTexture(GpuTextureDescription.Texture2D(
                1, 1, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled)), 1, 1);
            // Masked pipelines are lazy, so capture them by recording a real masked draw.
            sprites.NewFrame(commands, 64, 64);
            sprites.Begin();
            sprites.DrawMasked(sprite, new Vector4(0, 0, 1, 1), new Vector4(0, 0, 1, 1),
                sprite, new Vector4(0, 0, 1, 1), Color.White);
            sprites.End();
            model.UploadFoliageUniforms(commands, [default]);
            using (IGpuBuffer dummy = factory.CreateBuffer(new GpuBufferDescription(256, GpuBufferUsage.VertexBuffer | GpuBufferUsage.IndexBuffer)))
                model.DrawFoliageMesh(commands, dummy, dummy, 0, GpuIndexFormat.UInt16, dummy, 0, 0, 0, null, true);
            // The relief tile-ground pipelines are built by the first relief material loads, which is these calls.
            model.EnsureTileGroundRelief(hex: false);
            model.EnsureTileGroundRelief(hex: true);
            CaptureClipmapPipeline(device, framebuffer.Outputs, commands);
            // The point-shadow pass is allocated lazily, so a scene that is never asked for one builds none of its
            // four pipelines and the three caster programs would read here as uncaptured.
            Assert.True(scene.EnsurePointShadowAtlas(PointShadowAtlas.MinFaceResolution, 1));
            CaptureTargetOutlinePipelines(scene, framebuffer, commands);
            CaptureTemporalPipelines(device, commands, framebuffer.Outputs);
            CaptureTemporalPipelines(device, commands);
            CaptureTemporalPipelines(device, commands, KhaozEngine.Tests.Render3D.TemporalVisibilityLayoutTests.Layout(false, true));
            CaptureTemporalPipelines(device, commands, KhaozEngine.Tests.Render3D.TemporalVisibilityLayoutTests.Layout(true, true));
            CaptureFoliageShadowPipelines(scene, framebuffer, commands);
            CapturePreparedFoliagePipelines(device);
            // Built at a scene's first participating body, which this scene never queues.
            using (GpuRetireQueue retired = GpuRetireQueue.CreateFrameCounted(device, 3))
            using (new WaterCausticRenderer(device, retired)) { }

            ShippedGraphicsProgram[] expectedPrograms = ShippedShaderPrograms.GraphicsPrograms()
                .Where(program => Parse(program.VertexGlsl).Count > 0)
                .ToArray();
            var namesByPair = expectedPrograms.ToDictionary(
                program => PairOf(program), program => program.Name);
            var problems = new List<string>();

            foreach (FakeGraphicsPipelineRequest request in factory.GraphicsPipelines)
            {
                IReadOnlyList<VertexDeclaration> declared = Parse(request.VertexGlsl);
                if (declared.Count == 0) continue;

                ShaderPair pair = PairOf(request);
                VulkanVertexInput.Build(request.Description.VertexLayouts,
                    out VulkanVertexAttribute[] attributes);
                var byLocation = attributes.ToDictionary(attribute => attribute.Location);
                string program = namesByPair.TryGetValue(pair, out string? name)
                    ? name
                    : "unknown shipped pipeline";

                foreach (VertexDeclaration expected in declared)
                {
                    if (!byLocation.TryGetValue(expected.Location, out VulkanVertexAttribute actual))
                    {
                        problems.Add($"{program}: GLSL {expected.Name} at location {expected.Location} has no "
                            + "attribute in the actual pipeline layout.");
                    }
                    else if (expected.Format != actual.Format)
                    {
                        problems.Add($"{program}: GLSL {expected.Name} is location {expected.Location} "
                            + $"{expected.Format}, but the actual pipeline attribute is {actual.Format} from "
                            + $"binding {actual.Binding} offset {actual.Offset}.");
                    }
                }
            }

            foreach (string missing in MissingPrograms(expectedPrograms, factory.GraphicsPipelines))
                problems.Add($"{missing}: no actual renderer pipeline was captured.");

            Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
        }

        [Theory]
        [InlineData("water.triangle")]
        [InlineData("water.clipmap-triangle")]
        [InlineData("water.bounded")]
        public void BundledWaterVertexInputsMatchTheActualPipelineAttributes(string id)
        {
            using var device = new FakeGpuDevice();
            var factory = (FakeGpuResourceFactory)device.Factory;
            using var target = factory.CreateTexture(GpuTextureDescription.Texture2D(
                64, 64, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
            using var framebuffer = factory.CreateFramebuffer(null, target);
            if (id == "water.bounded")
            {
                using var scene = new Scene3D(device, framebuffer.Outputs);
                CaptureBoundedWaterPipeline(scene);
            }
            else
                CaptureTriangleOpticsPipelines(device, framebuffer.Outputs);

            var request = Assert.Single(factory.GraphicsPipelines, p => p.ProgramId == id);
            VulkanVertexInput.Build(request.Description.VertexLayouts, out VulkanVertexAttribute[] attributes);
            var reflected = new OceanSpirvMetadata(request.Program!.Vertex.Spirv.Span).VertexInputs();
            Assert.NotEmpty(reflected);
            Assert.Equal(reflected, attributes.Select(a => (a.Location, a.Format)));

            var wrong = (VulkanVertexAttribute[])attributes.Clone();
            wrong[0] = wrong[0] with { Format = wrong[0].Format == GpuVertexElementFormat.Float3
                ? GpuVertexElementFormat.Float2 : GpuVertexElementFormat.Float3 };
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Assert.Equal(reflected, wrong.Select(a => (a.Location, a.Format))));
        }

        [Fact]
        public void ShippedModelVertexInputsMatchActualRendererRequests()
        {
            using var device = new FakeGpuDevice();
            var factory = (FakeGpuResourceFactory)device.Factory;
            foreach (bool motion in new[] { false, true })
            foreach (bool visibility in new[] { false, true })
            foreach (bool ambient in new[] { false, true })
            {
                var colors = TemporalVisibilityLayoutTests.Layout(motion, visibility).Colour;
                if (ambient) colors = [.. colors, GpuPixelFormat.R16G16B16A16Float];
                using var model = new ModelRenderer(device, new(GpuPixelFormat.D32FloatS8UInt, colors), 64, 1);
            }

            var captured = factory.GraphicsPipelines.Where(request =>
                request.Program?.Id.StartsWith("model.", StringComparison.Ordinal) == true)
                .ToDictionary(request => (request.Program!.Id, request.Program.Variant));
            var bundle = GpuShaderBundle.FromAssembly(typeof(ModelRenderer).Assembly);
            var programs = bundle.Programs.Where(program => program.Id.StartsWith("model.", StringComparison.Ordinal)).ToArray();
            Assert.Equal(programs.Select(program => (program.Id, program.Variant)).Order(), captured.Keys.Order());
            foreach (var program in programs)
            {
                var pipeline = captured[(program.Id, program.Variant)].Description;
                VulkanVertexInput.Build(pipeline.VertexLayouts, out VulkanVertexAttribute[] attributes);
                var expected = new LitModelPackingTests.SpirvPacking(program.Vertex.Spirv.Span).VertexInputs()
                    .OrderBy(input => input.Location).ToArray();
                var actual = attributes.Select(attribute => (attribute.Location, attribute.Format));
                Assert.Equal(expected, actual);
                if (program.Id == "model.rigid-motion")
                    Assert.Contains((15u, GpuVertexElementFormat.Float1), expected);
                if (program.Id is "model.cpu-skinned-motion" or "model.cpu-skinned-dissolve-motion")
                    Assert.Contains((15u, GpuVertexElementFormat.Float3), expected);
            }
        }

        [Fact]
        public void R8aResourceCatalogMatchesActualRendererPipelineLayouts()
        {
            using var device = new FakeGpuDevice();
            var factory = (FakeGpuResourceFactory)device.Factory;
            using IGpuTexture target = factory.CreateTexture(GpuTextureDescription.Texture2D(
                64, 64, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
            using IGpuFramebuffer framebuffer = factory.CreateFramebuffer(null, target);
            using var scene = new Scene3D(device, framebuffer.Outputs);
            CaptureBoundedWaterPipeline(scene);
            using IGpuCommandList commands = factory.CreateCommandList();
            CaptureTemporalPipelines(device, commands, framebuffer.Outputs);
            CaptureTemporalPipelines(device, commands);
            CaptureTemporalPipelines(device, commands, KhaozEngine.Tests.Render3D.TemporalVisibilityLayoutTests.Layout(false, true));
            CapturePreparedFoliagePipelines(device);

            string[] programs = ["PreparedFoliage", "PreparedFoliageMotion",
                "PreparedFoliageDepth", "PreparedFoliageDepthCutout", "PreparedFoliagePoint",
                "PreparedFoliageVisibility", "PreparedFoliageMotionVisibility",
                "PreparedFoliageOpaque", "PreparedFoliageOpaqueMotion", "PreparedFoliageOpaqueVisibility", "PreparedFoliageOpaqueMotionVisibility"];
            var catalog = ShippedShaderPrograms.GraphicsPrograms().ToDictionary(program => program.Name);
            var bounded = Assert.Single(factory.GraphicsPipelines, p => p.ProgramId == "water.bounded");
            Assert.Equal(2, bounded.Description.ResourceLayouts.Length);
            Assert.Equal(VulkanDescriptorLimitTests.ShippedLayouts["Water"].Elements,
                Assert.IsType<FakeResourceLayout>(bounded.Description.ResourceLayouts[0]).Description.Elements);
            Assert.Equal(VulkanDescriptorLimitTests.ShippedLayouts["BoundedWater"].Elements,
                Assert.IsType<FakeResourceLayout>(bounded.Description.ResourceLayouts[1]).Description.Elements);
            foreach (string name in programs)
            {
                var problems = new List<string>();
                string[] slots = VulkanShaderBindingTableTests.SlotsOf(name, problems);
                Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
                var program = catalog[name];
                var captured = factory.GraphicsPipelines.Where(request => PairOf(request) == PairOf(program)).ToArray();
                Assert.NotEmpty(captured);
                foreach (var request in captured)
                {
                    Assert.Equal(slots.Length, request.Description.ResourceLayouts.Length);
                    for (int slot = 0; slot < slots.Length; slot++)
                    {
                        var actual = Assert.IsType<FakeResourceLayout>(request.Description.ResourceLayouts[slot]);
                        Assert.Equal(VulkanDescriptorLimitTests.ShippedLayouts[slots[slot]].Elements,
                            actual.Description.Elements);
                    }
                }
            }
        }

        [Fact]
        public void PreparedFoliageShadowLayoutsMatchMetalReflectionIncludingTheOpaqueGap()
        {
            using var device = new FakeGpuDevice();
            var factory = (FakeGpuResourceFactory)device.Factory;
            CapturePreparedFoliagePipelines(device);
            var programs = ShippedShaderPrograms.GraphicsPrograms()
                .Where(p => p.Name is "PreparedFoliageDepth" or "PreparedFoliageDepthCutout").ToArray();
            Assert.Equal(2, programs.Length); // Both shipped cascade variants must be exercised.
            foreach (var program in programs)
            {
                var captured = factory.GraphicsPipelines.Where(r => PairOf(r) == PairOf(program)).ToArray();
                Assert.NotEmpty(captured);
                var reflected = MetalShaderBuild.Pair(program.VertexGlsl, program.FragmentGlsl, null, program.Name);
                foreach (var request in captured)
                {
                    var layouts = request.Description.ResourceLayouts
                        .Select(layout => Assert.IsType<FakeResourceLayout>(layout).Description).ToArray();
                    // Real pipeline declarations must agree with the shader before any Metal device is created.
                    reflected.Table.RequireLayoutShape(layouts, program.Name);
                    Assert.Equal(program.Name == "PreparedFoliageDepth" ? new[] { 1, 1, 0, 1 } : new[] { 1, 1, 2, 1 },
                        layouts.Select(layout => layout.Elements?.Length ?? 0));
                }
            }
        }

        [Fact]
        public void CompletenessDistinguishesProgramsThatShareAVertexSource()
        {
            var opaque = ShippedShaderPrograms.GraphicsPrograms().Single(program => program.Name == "FoliageOpaque");
            var cutout = ShippedShaderPrograms.GraphicsPrograms().Single(program => program.Name == "Foliage");
            Assert.Equal(opaque.VertexGlsl, cutout.VertexGlsl);
            FakeGraphicsPipelineRequest[] captured = [new(opaque.VertexGlsl, opaque.FragmentGlsl, default)];

            Assert.Equal(["Foliage"], MissingPrograms([opaque, cutout], captured));
        }

        static string[] MissingPrograms(IEnumerable<ShippedGraphicsProgram> programs,
            IEnumerable<FakeGraphicsPipelineRequest> captured)
        {
            var capturedPairs = captured.Select(PairOf).ToHashSet();
            return programs
                .Where(program => Parse(program.VertexGlsl).Count > 0
                    && !capturedPairs.Contains(PairOf(program)))
                .Select(program => program.Name)
                .ToArray();
        }

        static ShaderPair PairOf(ShippedGraphicsProgram program)
            => new(program.VertexGlsl, program.FragmentGlsl);

        static ShaderPair PairOf(FakeGraphicsPipelineRequest request)
            => new(request.VertexGlsl, request.FragmentGlsl);

        static void CaptureClipmapPipeline(FakeGpuDevice device, GpuOutputDescription outputs,
            IGpuCommandList commands)
        {
            using var resources = new RenderResources(device, 64, 64, false);
            using var water = new WaterRenderer(device, outputs);
            var settings = new WaterSettings
            {
                GridMode = WaterGridMode.Clipmap,
                WaveSource = WaterWaveSource.Procedural,
            };
            WaterPlane[] planes = [new WaterPlane(0f, 0f, 0f, 16f)];
            water.PrepareFrame(new FramePrepare(settings, planes, 0f));
            water.Draw(commands, resources, planes, Matrix4x4.Identity, Matrix4x4.Identity, -Vector3.UnitY, Color.White,
                new Vector3(0f, 4f, 0f), settings, new SkySettings(), 0f);
        }

        // The triangle optics programs are created only when a bound triangle field is prepared, once per geometry.
        static void CaptureTriangleOpticsPipelines(FakeGpuDevice device, GpuOutputDescription outputs)
        {
            using var resources = new RenderResources(device, 64, 64, false);
            using var water = new WaterRenderer(device, outputs);
            WaterOpticsHandle field = water.Optics.LoadTriangles(KhaozEngine.Tests.Render3D.WaterOpticsTriangleResourceTests.Field());
            var look = new WaterLook { SwellAmplitude = .01f, SwellSteepness = 0f };
            WaterPlane[] planes = [new WaterPlane(1f, 0f, 1f, .25f, look: look,
                optics: new WaterOpticsBinding(field, Vector3.Zero, new Vector2(2f)))];
            foreach (WaterGridMode mode in new[] { WaterGridMode.CameraFocused, WaterGridMode.Clipmap })
            {
                var settings = new WaterSettings { GridMode = mode, WaveSource = WaterWaveSource.Procedural };
                var frame = new FramePrepare(settings, planes, 0f);
                water.PrepareFrame(frame);
                water.PrepareOpticsFrame(resources, frame);
            }
        }

        static void CaptureTargetOutlinePipelines(Scene3D scene, IGpuFramebuffer framebuffer,
            IGpuCommandList commands)
        {
            MeshHandle rigid = scene.LoadMesh(MeshPrimitives.Box(1f));
            SkinnedGltfMesh tube = SkinnedMeshBuilder.BuildTube(0.25f, 2f, 4, 6, 3, Axis.Z);
            SkinnedMeshHandle skinned = scene.LoadSkinnedMesh(tube);
            scene.Post.Starfield = false;
            scene.Post.Quality.Shadows.Mode = ShadowMode.Off;
            scene.Begin();
            MeshOutlineGroup group = scene.BeginMeshOutline(Color.White, 1.25f);
            scene.DrawMeshOutline(group, rigid, Matrix4x4.Identity);
            scene.DrawSkinnedOutline(group, skinned, tube.RestPose, Matrix4x4.Identity);
            scene.PrepareFrame();
            scene.RenderInternal(commands, 64, 64, framebuffer);
        }

        // The temporal variants are built only against a model target that carries the motion attachment, so a scene
        // that never renders temporally captures none of them. Building the renderers against that target captures all.
        static void CaptureTemporalPipelines(FakeGpuDevice device, IGpuCommandList commands, GpuOutputDescription? outputs = null)
        {
            GpuOutputDescription target = outputs ?? ModelTargets.Temporal;
            using var model = new ModelRenderer(device, target, 64, 1);
            model.UploadFoliageUniforms(commands, [default]);
            model.EnsureTileGroundRelief(hex: false);
            model.EnsureTileGroundRelief(hex: true);
            using var anchorBuffer = device.Factory.CreateBuffer(new(32, GpuBufferUsage.UniformBuffer));
            using var anchor = model.CreatePreparedFoliageAnchorSet(anchorBuffer);
            using var vertices = device.Factory.CreateBuffer(new(3 * ModelVertex.SizeInBytes, GpuBufferUsage.VertexBuffer));
            using var instances = device.Factory.CreateBuffer(new(ModelRenderer.FoliageInstanceData.SizeInBytes, GpuBufferUsage.VertexBuffer));
            using var indices = device.Factory.CreateBuffer(new(6, GpuBufferUsage.IndexBuffer));
            model.DrawPreparedFoliageMesh(commands, vertices, indices, 3, GpuIndexFormat.UInt16,
                instances, 0, 1, 0, null, anchor, false);
            model.DrawPreparedFoliageMesh(commands, vertices, indices, 3, GpuIndexFormat.UInt16,
                instances, 0, 1, 0, null, anchor, true);
            using (IGpuBuffer dummy = device.Factory.CreateBuffer(new GpuBufferDescription(256,
                GpuBufferUsage.VertexBuffer | GpuBufferUsage.IndexBuffer)))
                model.DrawFoliageMesh(commands, dummy, dummy, 0, GpuIndexFormat.UInt16, dummy, 0, 0, 0, null, true);
            using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
            using var billboards = new TexturedBillboardRenderer(device, target, retired);
            using var beams = new BeamRenderer(device, target, retired);
            using var trails = new TrailRenderer(device, target, retired);
            using var overlays = new OverlayMeshRenderer(device, target, retired);
            using var silhouettes = new SilhouetteRenderer(device, target, retired);
        }

        static void CaptureFoliageShadowPipelines(Scene3D scene, IGpuFramebuffer framebuffer,
            IGpuCommandList commands)
        {
            MeshHandle opaque = scene.LoadMesh(MeshPrimitives.Tile(.8f, 2f));
            var texture = scene.LoadTexture([255, 255, 255, 255], 1, 1);
            MeshHandle cutout = scene.LoadMesh(MeshPrimitives.Tile(.8f, 2f),
                new Scene3D.SurfaceMaps(texture, alphaCutoff: .5f));
            using FoliageBatch casters = scene.CreateFoliageBatch(
                [new(opaque, Matrix4x4.Identity, .1f, CastsShadows: true),
                 new(cutout, Matrix4x4.Identity, .1f, CastsShadows: true)]);
            scene.Post.Quality.Shadows.Mode = ShadowMode.ShadowMap;
            scene.Camera.Frame(Vector3.Zero, new Vector3(4f));
            scene.Begin();
            scene.DrawFoliage(casters, Vector3.Zero,
                new FoliageRenderSettings { DrawRadius = 100f, DistantDensity = 1f });
            scene.PrepareFrame();
            scene.RenderInternal(commands, 64, 64, framebuffer);
            Assert.True(scene.FoliageShadowDrawCalls > 0);
        }

        // Mapped and opaque foliage materials create different prepared programs, so both material sets are drawn.
        static void CapturePreparedFoliagePipelines(FakeGpuDevice device)
        {
            CapturePreparedFoliagePipelines(device, opaque: false);
            CapturePreparedFoliagePipelines(device, opaque: true);
        }

        static void CapturePreparedFoliagePipelines(FakeGpuDevice device, bool opaque)
        {
            using var host = new KhaozEngine.Tests.MapDoc.NativeUploadTestScene(device);
            var scene = host.Scene;
            KhaozEngine.Tests.MapDoc.NativeResourceUploadTests.LoadParts(scene, opaque);
            var data = new SceneUploadData(null, null,
                KhaozEngine.Tests.MapDoc.NativeRenderAssetFixtures.FoliageSource(), default);
            var handle = KhaozEngine.Tests.MapDoc.NativeResourceUploadTests.Publish(scene, data);
            scene.Post.Quality.Shadows.Mode = ShadowMode.ShadowMap;
            scene.Begin();
            scene.DrawPreparedFoliage(handle, Vector3.Zero, new() { DrawRadius = 100, DistantDensity = 1 }, default);
            scene.AddLight(new(1, 2, 1), Color.White, 6, 1, LightShadow.Static(71));
            host.Render();
            Assert.True(scene.FoliageShadowDrawCalls > 0);
            // The first request admits the atlas at the next explicit frame boundary.
            scene.Begin();
            scene.DrawPreparedFoliage(handle, Vector3.Zero, new() { DrawRadius = 100, DistantDensity = 1 }, default);
            scene.AddLight(new(1, 2, 1), Color.White, 6, 1, LightShadow.Static(71));
            host.Render();
            Assert.True(scene.FoliagePointShadowDrawCalls > 0);
            scene.ForceTemporalForTests = true;
            scene.Begin();
            scene.DrawPreparedFoliage(handle, Vector3.Zero, new() { DrawRadius = 100, DistantDensity = 1 }, default);
            host.Render();
            scene.ReleaseResource(handle);
        }

        static IReadOnlyList<VertexDeclaration> Parse(string glsl)
        {
            var declarations = new List<VertexDeclaration>();
            foreach (Match match in VertexInput.Matches(glsl))
            {
                declarations.Add(new VertexDeclaration(
                    uint.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture),
                    FormatOf(match.Groups[2].Value),
                    match.Groups[3].Value));
            }
            return declarations;
        }

        static void CaptureBoundedWaterPipeline(Scene3D scene)
        {
            var mesh = new GltfMesh(new[] { new ModelVertex(new(0, 0, 0), Vector3.UnitY, Vector4.One),
                new ModelVertex(new(0, 0, 2), Vector3.UnitY, Vector4.One), new ModelVertex(new(2, 0, 0), Vector3.UnitY, Vector4.One) }, new uint[] { 0, 1, 2 });
            var handle = scene.LoadWaterMesh(mesh, WaterSurfaceDomain.Encode(new[] { new Vector2(0, 0), new(0, 2), new(2, 0) }));
            scene.UnloadMesh(handle);
        }

        static GpuVertexElementFormat FormatOf(string glslType) => glslType switch
        {
            "float" => GpuVertexElementFormat.Float1,
            "vec2" => GpuVertexElementFormat.Float2,
            "vec3" => GpuVertexElementFormat.Float3,
            "vec4" => GpuVertexElementFormat.Float4,
            _ => throw new ArgumentOutOfRangeException(nameof(glslType), glslType, null),
        };

        readonly record struct VertexDeclaration(uint Location, GpuVertexElementFormat Format, string Name);
        readonly record struct ShaderPair(string VertexGlsl, string FragmentGlsl);
    }
}
