using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D
{
    public sealed class ShadowMapDetailTests
    {
        [Fact]
        public void EagerCascadesAndLazyPointAtlasUseTheShippedShadowLayouts()
        {
            using var device = new FakeGpuDevice();
            var factory = (FakeGpuResourceFactory)device.Factory;
            using var scene = new Scene3D(device,
                new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm),
                new ShadowSettings { ShadowMapResolution = 64 }, renderer: RendererKind.Managed);

            AssertShadowPipelines(factory, "cascade");
            Assert.DoesNotContain(factory.GraphicsPipelines, request =>
                request.Program?.Id.StartsWith("shadow.point", StringComparison.Ordinal) == true);
            Assert.True(scene.EnsurePointShadowAtlas(PointShadowAtlas.MinFaceResolution, 1));
            AssertShadowPipelines(factory, "point");
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void RefusedNativePipelineKeepsTheLiveShadowAtlas(bool point)
        {
            using var device = new FakeGpuDevice();
            var factory = (FakeGpuResourceFactory)device.Factory;
            var settings = new ShadowSettings { ShadowMapResolution = 256, ShadowCascadeCount = 2 };
            using var scene = new Scene3D(device, new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm), settings, renderer: RendererKind.Managed);
            if (point) Assert.True(scene.EnsurePointShadowAtlas(64, 1));
            bool Replace() => point ? scene.EnsurePointShadowAtlas(128, 2) : scene.ReplaceShadowLayout(512, 2);
            var live = point ? scene.PointShadowTexture : factory.Textures.Single(texture =>
                texture.Format == GpuPixelFormat.R32Float && texture.Width == 512 && texture.Height == 256);
            int firstCandidate = factory.Textures.Count;
            int firstPipeline = factory.Pipelines.Count;
            int firstSet = factory.ResourceSets.Count;
            bool setupPending = false;
            bool? setupPendingAtRelease = null;
            device.OnWaitForIdle = () => setupPending = false;
            string refused = point ? "shadow.point-skinned-dissolve-inverted" : "shadow.cascade-skinned-dissolve-inverted";
            int candidateFramebuffer = factory.Framebuffers.Count;
            factory.PipelineReadinessFailure = description =>
            {
                if (description.ShaderSet is not FakeShaderSet { Program.Id: var id } || id != refused) return null;
                setupPending = true;
                factory.Textures[firstCandidate].OnDispose = () => setupPendingAtRelease = setupPending;
                factory.Framebuffers[candidateFramebuffer].OnDispose =
                    () => throw new InvalidOperationException("refused framebuffer disposal");
                return new InvalidOperationException("refused shadow pipeline");
            };

            Assert.False(Replace());
            Assert.False(Assert.IsType<FakeTexture>(live).Disposed);
            if (point) Assert.Same(live, scene.PointShadowTexture);
            else Assert.Equal(256, settings.ShadowMapResolution);
            Assert.False(setupPendingAtRelease);
            Assert.NotEmpty(factory.Pipelines.Skip(firstPipeline));
            Assert.All(factory.Pipelines.Skip(firstPipeline), pipeline => Assert.True(pipeline.Disposed));
            if (point)
            {
                Assert.NotEmpty(factory.ResourceSets.Skip(firstSet));
                Assert.All(factory.ResourceSets.Skip(firstSet), set => Assert.True(set.Disposed));
            }
            Assert.NotEmpty(factory.Textures.Skip(firstCandidate));
            Assert.All(factory.Textures.Skip(firstCandidate), texture => Assert.True(texture.Disposed));

            factory.PipelineReadinessFailure = null;
            Assert.True(Replace());
        }

        static void AssertShadowPipelines(FakeGpuResourceFactory factory, string family)
        {
            string prefix = $"shadow.{family}";
            var expected = VulkanShaderBindingTableTests.ShadowPrograms
                .Where(row => row.Id.StartsWith(prefix, StringComparison.Ordinal))
                .ToDictionary(row => (row.Id, row.Variant), row => row.Pipeline);
            var requests = factory.GraphicsPipelines.Where(request =>
                request.Program?.Id.StartsWith(prefix, StringComparison.Ordinal) == true).ToArray();
            Assert.Equal(expected.Keys.Order(), requests
                .Select(request => (request.Program!.Id, request.Program.Variant)).Distinct().Order());
            foreach (var request in requests)
            {
                var program = request.Program!;
                string pipeline = expected[(program.Id, program.Variant)];
                string[] slots = Assert.Single(VulkanDescriptorLimitTests.ShippedPipelines, row => row.Pipeline == pipeline).Slots;
                var layouts = request.Description.ResourceLayouts;
                Assert.Equal(slots.Length, layouts.Length);
                for (int set = 0; set < slots.Length; set++)
                {
                    var actual = ((IFakeDescribedLayout)layouts[set]).Description;
                    var pinned = VulkanDescriptorLimitTests.ShippedLayouts[slots[set]];
                    Assert.Equal(pinned.Elements.Select(element => (element.Kind, element.Stages, element.Dynamic)),
                        actual.Elements.Select(element => (element.Kind, element.Stages, element.Dynamic)));
                }

                VulkanVertexInput.Build(request.Description.VertexLayouts, out VulkanVertexAttribute[] attributes);
                Assert.Equal(new LitModelPackingTests.SpirvPacking(program.Vertex.Spirv.Span).VertexInputs()
                        .OrderBy(input => input.Location),
                    attributes.Select(attribute => (attribute.Location, attribute.Format)));
            }
        }

        [Theory]
        [InlineData(ShadowMapDetail.Low, 1024)]
        [InlineData(ShadowMapDetail.Default, 2048)]
        [InlineData(ShadowMapDetail.High, 3072)]
        public void EveryDetailBuildsAFullDirectionalShadowMap(ShadowMapDetail detail, int resolution)
        {
            ShadowSettings settings = ShadowSettings.ForDetail(detail);
            Assert.Equal(ShadowMode.ShadowMap, settings.Mode);
            Assert.Equal(resolution, settings.ShadowMapResolution);
            Assert.Equal(3, settings.ShadowCascadeCount);
            Assert.Equal(130f, settings.ShadowMaxDistance);
        }

        [Fact]
        public void UnknownDetailFallsBackToDefault()
        {
            ShadowSettings settings = ShadowSettings.ForDetail((ShadowMapDetail)99);
            Assert.Equal(ShadowMode.ShadowMap, settings.Mode);
            Assert.Equal(2048, settings.ShadowMapResolution);
        }

        [Fact]
        public void FactoryReturnsFreshUncommittedSettings()
        {
            ShadowSettings first = ShadowSettings.ForDetail(ShadowMapDetail.Low);
            ShadowSettings second = ShadowSettings.ForDetail(ShadowMapDetail.Low);
            Assert.NotSame(first, second);
            first.ShadowMapResolution = 512;
            Assert.Equal(1024, second.ShadowMapResolution);
        }
    }
}
