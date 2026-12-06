using System;
using KhaozEngine.Gpu.Internal;
using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>Constructs the device for tests using caller-provided driver seams.</summary>
    internal sealed unsafe partial class VulkanGpuDevice
    {
        /// <summary>Builds a device with the supplied seams and an optional test instance lease.</summary>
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
            VulkanStagingMaps? stagingMaps = null,
            VulkanInstanceLease<VulkanInstance>? instance = null, Device device = default)
        {
            ArgumentNullException.ThrowIfNull(liveness);
            ArgumentNullException.ThrowIfNull(timeline);

            return new VulkanGpuDevice(
                instance,
                device,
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
