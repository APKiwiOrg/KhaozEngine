using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Metal.Internal.ObjC;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Render3D.Internal;
using Xunit;
using VkFormat = Silk.NET.Vulkan.Format;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>The temporal history formats and what each backend maps them to, device-free.</summary>
    public sealed class TemporalFormatsTests
    {
        [Fact]
        public void TheMetalAndVulkanMapsMapEveryHistoryFormatAsAColourTarget()
        {
            Assert.Equal(MTLPixelFormat.RGBA16Float, MetalFormats.ToPixelFormat(TemporalFormats.HistoryColor, false));
            Assert.Equal(MTLPixelFormat.RGBA16Float, MetalFormats.ToPixelFormat(TemporalFormats.HistoryConfidence, false));
            Assert.Equal(MTLPixelFormat.R32Float, MetalFormats.ToPixelFormat(TemporalFormats.PreviousDepth, false));

            Assert.Equal(VkFormat.R16G16B16A16Sfloat, VulkanFormats.ToVkFormat(TemporalFormats.HistoryColor, false));
            Assert.Equal(VkFormat.R16G16B16A16Sfloat, VulkanFormats.ToVkFormat(TemporalFormats.HistoryConfidence, false));
            Assert.Equal(VkFormat.R32Sfloat, VulkanFormats.ToVkFormat(TemporalFormats.PreviousDepth, false));
        }

        [Fact]
        public void TheStagingLayoutsSizeEveryHistoryFormatForReadback()
        {
            Assert.Equal((uint)TemporalFormats.HistoryColorBytesPerPixel, MetalStagingLayout.BytesPerTexel(TemporalFormats.HistoryColor));
            Assert.Equal((uint)TemporalFormats.HistoryConfidenceBytesPerPixel, MetalStagingLayout.BytesPerTexel(TemporalFormats.HistoryConfidence));
            Assert.Equal((uint)TemporalFormats.PreviousDepthBytesPerPixel, MetalStagingLayout.BytesPerTexel(TemporalFormats.PreviousDepth));
            Assert.Equal((uint)TemporalFormats.HistoryColorBytesPerPixel, VulkanStagingLayout.BytesPerTexel(TemporalFormats.HistoryColor));
            Assert.Equal((uint)TemporalFormats.HistoryConfidenceBytesPerPixel, VulkanStagingLayout.BytesPerTexel(TemporalFormats.HistoryConfidence));
            Assert.Equal((uint)TemporalFormats.PreviousDepthBytesPerPixel, VulkanStagingLayout.BytesPerTexel(TemporalFormats.PreviousDepth));
        }

        [Fact]
        public void AQualityHistoryAtA3456By2234DisplayHolds275Megabytes()
        {
            // Two colour and two confidence targets at 3456x2234, two previous depths at 2304x1489 (Quality, 1 / 1.5).
            Assert.Equal(274_507_776L, TemporalFormats.HistoryBytes(3456, 2234, 2304, 1489));
        }

        [Fact]
        public void TheSplitsTargetsAtQualityOnA3456By2234DisplayHold82Megabytes()
        {
            // The byte count a texel is the targets' own formats, and the internal size is the one the scene sizes.
            long perTexel = 0;
            foreach (GpuPixelFormat format in TemporalSplitFormats.Targets) perTexel += MetalStagingLayout.BytesPerTexel(format);
            Assert.Equal(TemporalSplitFormats.BytesPerTexel, perTexel);
            var settings = new KhaozEngine.Render3D.PixelPostProcessSettings();
            settings.Quality.AntiAliasing = KhaozEngine.Render3D.AntiAliasing.Temporal;
            settings.Temporal.Upscale = KhaozEngine.Render3D.TemporalUpscale.Quality;
            (int width, int height) = KhaozEngine.Render3D.Scene3D.ComputeTargetSize(settings, 3456, 2234);
            Assert.Equal((2304, 1489), (width, height));
            Assert.Equal(82_335_744L, TemporalSplitFormats.Bytes(width, height));   // 82.3 MB, the figure the docs cite
        }
    }
}
