using System;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>
    /// THE DEVICE-FREE CONSTRUCTION HOOK, and the one caller that passes no instance lease. It holds the factory
    /// and NOTHING a shipped path depends on: the <see cref="Instance"/> guard every read of that lease goes
    /// through lives on the main partial, beside the field it guards, because the two members that read it are
    /// shipped ones (teardown and command-list creation) and a shipped member's dependency does not belong in a
    /// file named for a test hook. It exists
    /// because <see cref="VulkanGpuDevice"/>'s constructor is private and reachable only through
    /// <c>CreateHeadless</c> and <c>CreateForWindow</c>, both of which need a Vulkan loader, so until this landed
    /// NO TEST ANYWHERE CONSTRUCTED THIS TYPE and every claim about the device's own WIRING was carried by
    /// inspection (https://github.com/APKiwiOrg/KhaozEngine/issues/550).
    ///
    /// <para><b>WHAT IT IS FOR: the wiring, and nothing below it.</b> The subsystems this device assembles all
    /// have their own device-free suites already, driven through <c>VulkanResourceFixture</c>, which builds the
    /// same graph out of the same fakes and never builds the device. What that rig cannot see is the half-dozen
    /// lines INSIDE the device that decide the ORDER those subsystems are called in: that every device-level read
    /// flushes the setup command buffer before it reads (V-M10), and that a READ map then drains the timeline
    /// (V-C8). Both are one call each, both are invisible to every test that drives the subsystems directly, and
    /// both fail silently in the field as an intermittently wrong golden.</para>
    ///
    /// <para><b>WHY A FACTORY RATHER THAN A WIDER CONSTRUCTOR.</b> Nothing here weakens the shipped surface: the
    /// constructor stays private, every seam stays internal, and the only difference between the device this
    /// builds and the device <c>CreateHeadless</c> builds is that this one holds NO INSTANCE LEASE and NO DISK
    /// PIPELINE CACHE. Both absences are honest rather than convenient. There is no loader under a test device,
    /// so there are no entry points to hand a command list (see <see cref="Instance"/>), and the disk cache's
    /// open also prunes, which no test may do to a developer's cache folder.</para>
    ///
    /// <para><b>IT IS THE FIRST OF ITS KIND IN THE THREE NATIVE BACKENDS.</b> Neither <c>MetalGpuDevice</c> nor
    /// <c>D3D11GpuDevice</c> has a device-over-fakes hook: both are covered by real-device <c>[GpuFact]</c>s on
    /// their own leg plus device-free suites over their subsystems, which is exactly the split that left this gap
    /// here. A backend adding one should copy this shape rather than invent a second: one internal factory, on the
    /// device's own partial, taking the seams the constructor already takes.</para>
    /// </summary>
    internal sealed unsafe partial class VulkanGpuDevice
    {
        /// <summary>A loader-free device over caller seams. Its timeline must read the given liveness token.</summary>
        internal static VulkanGpuDevice CreateOverSeams(
            DeviceLiveness liveness,
            VulkanTimeline timeline,
            IVulkanDeviceMemoryApi memoryApi,
            VulkanMemoryFacts memoryFacts,
            IVulkanCommandApi commands,
            IVulkanResourceApi resourceApi,
            IVulkanSetupSink setupSink,
            IVulkanDescriptorApi descriptorApi,
            IVulkanShaderApi shaderApi,
            IVulkanPipelineApi pipelineApi,
            GpuCapabilities capabilities,
            int framesInFlight = 3,
            uint maxDynamicUniformBuffers = 0,
            VulkanWindowedParts? windowed = null,
            VulkanDeviceLossLatch? loss = null,
            VulkanStagingMaps? stagingMaps = null)
        {
            ArgumentNullException.ThrowIfNull(liveness);
            ArgumentNullException.ThrowIfNull(timeline);

            return new VulkanGpuDevice(
                instance: null,
                device: default,
                graphicsQueue: default,
                graphicsQueueFamily: 0,
                capabilities,
                softwareAdapter: false,
                liveness,
                loss ?? new VulkanDeviceLossLatch(liveness),
                timeline,
                memoryApi,
                memoryFacts,
                commands,
                resourceApi,
                setupSink,
                descriptorApi,
                shaderApi,
                pipelineApi,
                pipelineCache: null,
                spirvBytes: null,
                maxDynamicUniformBuffers,
                framesInFlight, GpuDispatchLimits.FullUIntRange,
                windowed, stagingMaps: stagingMaps);
        }
    }
}
