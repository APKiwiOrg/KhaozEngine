using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Vulkan.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>What a dynamic resource layout element guarantees on each backend, device-free.</summary>
    public sealed class DynamicOffsetContractTests
    {
        static GpuResourceLayoutElement Dynamic(GpuResourceKind kind)
            => new("Windowed", kind, GpuShaderStages.Vertex | GpuShaderStages.Fragment, dynamic: true);

        /// <summary>A dynamic uniform buffer is accepted everywhere, which is all the contract promises.</summary>
        [Fact]
        public void ADynamicUniformBuffer_IsAcceptedByEveryBackend()
        {
            GpuResourceLayoutElement element = Dynamic(GpuResourceKind.UniformBuffer);

            using var vulkan = new VulkanResourceLayout(
                new VulkanDescriptorSetLayoutCache(new FakeVulkanDescriptorApi()),
                new GpuResourceLayoutDescription(element));
            Assert.Equal(1, vulkan.ElementCount);

            using var metal = new MetalResourceLayout(
                new FakeMetalDeviceLiveness(), new GpuResourceLayoutDescription(element));
            Assert.True(metal.ElementAt(0).Dynamic);
        }

        /// <summary>A dynamic structured element is outside the contract and is refused at layout creation.</summary>
        [Theory]
        [InlineData(GpuResourceKind.StructuredBufferReadOnly)]
        [InlineData(GpuResourceKind.StructuredBufferReadWrite)]
        public void ADynamicStructuredElement_IsRefusedByVulkan(GpuResourceKind kind)
        {
            var description = new GpuResourceLayoutDescription(Dynamic(kind));

            Assert.Throws<GpuResourceLayoutException>(() => new VulkanResourceLayout(
                new VulkanDescriptorSetLayoutCache(new FakeVulkanDescriptorApi()), description));
        }

        /// <summary>Metal takes it as a documented superset, which makes such a consumer macOS only.</summary>
        [Theory]
        [InlineData(GpuResourceKind.StructuredBufferReadOnly)]
        [InlineData(GpuResourceKind.StructuredBufferReadWrite)]
        public void ADynamicStructuredElement_IsAcceptedByMetalAsADocumentedSuperset(GpuResourceKind kind)
        {
            using var metal = new MetalResourceLayout(
                new FakeMetalDeviceLiveness(), new GpuResourceLayoutDescription(Dynamic(kind)));

            Assert.True(metal.ElementAt(0).Dynamic);
        }
    }
}
