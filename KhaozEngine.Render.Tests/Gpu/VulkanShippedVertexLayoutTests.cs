using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Compares shipped shader vertex inputs with the attributes of real renderer pipeline requests.</summary>
    public sealed class VulkanShippedVertexLayoutTests
    {
        [Theory]
        [InlineData("water.surface")]
        [InlineData("water.clipmap")]
        [InlineData("water.triangle")]
        [InlineData("water.clipmap-triangle")]
        [InlineData("water.bounded")]
        public void BundledWaterVertexInputsMatchTheActualPipelineAttributes(string id)
        {
            using var device = new FakeGpuDevice();
            FakeGraphicsPipelineRequest request;
            if (id == "water.bounded")
            {
                using var scene = new Scene3D(device, new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm), renderer: RendererKind.Managed);
                CaptureBoundedWaterPipeline(scene);
                var factory = (FakeGpuResourceFactory)device.Factory;
                request = Assert.Single(factory.GraphicsPipelines, p => p.ProgramId == id);
            }
            else
                request = WaterColumnShaderTests.CapturePreparedSurface(device,
                    clipmap: id is "water.clipmap" or "water.clipmap-triangle",
                    triangle: id is "water.triangle" or "water.clipmap-triangle");

            Assert.Equal(id, request.ProgramId);
            VulkanVertexInput.Build(request.Description.VertexLayouts, out VulkanVertexAttribute[] attributes);
            ReadOnlySpan<byte> spirv = request.Program!.Vertex.Spirv.Span;
            var reflected = new OceanSpirvMetadata(spirv);
            AssertVertexInputsMatch(reflected, attributes);

            var wrong = (VulkanVertexAttribute[])attributes.Clone();
            wrong[0] = wrong[0] with { Format = wrong[0].Format == GpuVertexElementFormat.Float3
                ? GpuVertexElementFormat.Float2 : GpuVertexElementFormat.Float3 };
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertVertexInputsMatch(reflected, wrong));
            var integerInput = OceanSpirvMetadata.WithIntegerVertexComponents(spirv);
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertVertexInputsMatch(integerInput, attributes));
        }

        static void AssertVertexInputsMatch(OceanSpirvMetadata shader, VulkanVertexAttribute[] attributes)
        {
            var reflected = shader.VertexInputs();
            Assert.NotEmpty(reflected);
            Assert.Equal(reflected, attributes.Select(a => (a.Location, a.Format)));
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
        public void BoundedWaterResourceCatalogMatchesTheRendererPipelineLayouts()
        {
            using var device = new FakeGpuDevice();
            var factory = (FakeGpuResourceFactory)device.Factory;
            using IGpuTexture target = factory.CreateTexture(GpuTextureDescription.Texture2D(
                64, 64, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
            using IGpuFramebuffer framebuffer = factory.CreateFramebuffer(null, target);
            using var scene = new Scene3D(device, framebuffer.Outputs, renderer: RendererKind.Managed);
            CaptureBoundedWaterPipeline(scene);
            var bounded = Assert.Single(factory.GraphicsPipelines, p => p.ProgramId == "water.bounded");
            Assert.Equal(2, bounded.Description.ResourceLayouts.Length);
            Assert.Equal(VulkanDescriptorLimitTests.ShippedLayouts["Water"].Elements,
                Assert.IsType<FakeResourceLayout>(bounded.Description.ResourceLayouts[0]).Description.Elements);
            Assert.Equal(VulkanDescriptorLimitTests.ShippedLayouts["BoundedWater"].Elements,
                Assert.IsType<FakeResourceLayout>(bounded.Description.ResourceLayouts[1]).Description.Elements);
        }

        [Theory]
        [InlineData("foliage.prepared-cascade", 0)]
        [InlineData("foliage.prepared-cascade-cutout", 2)]
        public void PreparedFoliageShadowLayoutsMatchMetalReflectionIncludingTheOpaqueGap(
            string id, int materialResources)
        {
            using var device = new FakeGpuDevice();
            var factory = (FakeGpuResourceFactory)device.Factory;
            CapturePreparedFoliagePipelines(device);
            var request = Assert.Single(factory.GraphicsPipelines, pipeline => pipeline.ProgramId == id);
            var program = Assert.IsType<GpuShaderProgram>(request.Program);
            var layouts = request.Description.ResourceLayouts
                .Select(layout => Assert.IsType<FakeResourceLayout>(layout).Description).ToArray();
            MetalBundledProgram.Msl(program).Table.RequireLayoutShape(layouts, id);
            Assert.Equal(new[] { 1, 1, materialResources, 1 },
                layouts.Select(layout => layout.Elements?.Length ?? 0));
        }

        static void CapturePreparedFoliagePipelines(FakeGpuDevice device)
        {
            using var host = new KhaozEngine.Tests.MapDoc.NativeUploadTestScene(device);
            var scene = host.Scene;
            KhaozEngine.Tests.MapDoc.NativeResourceUploadTests.LoadParts(scene);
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

        static void CaptureBoundedWaterPipeline(Scene3D scene)
        {
            var mesh = new GltfMesh(new[] { new ModelVertex(new(0, 0, 0), Vector3.UnitY, Vector4.One),
                new ModelVertex(new(0, 0, 2), Vector3.UnitY, Vector4.One), new ModelVertex(new(2, 0, 0), Vector3.UnitY, Vector4.One) }, new uint[] { 0, 1, 2 });
            var handle = scene.LoadWaterMesh(mesh, WaterSurfaceDomain.Encode(new[] { new Vector2(0, 0), new(0, 2), new(2, 0) }));
            scene.UnloadMesh(handle);
        }
    }
}
