using System.Linq;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    public sealed class SpriteBatchMaskedShaderValidationTests
    {
        [Fact]
        public void MaskedBindingsMatchPipelineLayouts()
        {
            Assert.Equal(new[] { "Tex", "Samp", "Mask", "MaskSamp" },
                VulkanDescriptorLimitTests.ShippedLayouts["SpriteBatch.maskedTexture"].Elements.Select(e => e.Name));
            Assert.Equal(79, VulkanDescriptorLimitTests.ShippedLayouts.Count);
            Assert.Equal(97, VulkanDescriptorLimitTests.ShippedPipelines.Count);
            Assert.Equal(new[] { "SpriteBatch.maskedTexture", "SpriteBatch.vp" },
                Assert.Single(VulkanDescriptorLimitTests.ShippedPipelines,
                    p => p.Pipeline == "SpriteBatch masked").Slots);
        }
    }
}
