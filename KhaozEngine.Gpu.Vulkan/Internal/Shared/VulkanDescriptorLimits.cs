using System;
using System.Globalization;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>Checks a pipeline layout against the device limit that dynamic uniform buffers spend.</summary>
    internal static class VulkanDescriptorLimits
    {
        /// <summary>
        /// Vulkan's REQUIRED MINIMUM for <c>maxDescriptorSetUniformBuffersDynamic</c>, 8. The same constant the
        /// support probe gates on, referenced rather than restated so the probe's bar and the device-free layout
        /// test's bar cannot drift apart.
        /// </summary>
        internal const uint SpecRequiredMinimum = VulkanDeviceRequirements.RequiredDynamicUniformBuffers;

        /// <summary>The reported limit, or <see cref="SpecRequiredMinimum"/> for a 0, which means that nothing was read.</summary>
        internal static uint EffectiveLimit(uint reportedLimit)
            => reportedLimit == 0 ? SpecRequiredMinimum : reportedLimit;

        /// <summary>
        /// THE COUNTING DEFENCE AT PIPELINE-LAYOUT CREATION. Refuse a pipeline layout whose set layouts spend
        /// more dynamic uniform descriptors between them than the device allows.
        /// <para>
        /// It is checked HERE rather than at set-layout creation because the limit is a PIPELINE LAYOUT limit:
        /// one set layout with two dynamic uniform buffers is legal on every device, and eight pipelines each
        /// combining it differently is where the ceiling is really reached.
        /// </para>
        /// </summary>
        /// <param name="dynamicUniformCount">The sum over the pipeline's set layouts.</param>
        /// <param name="reportedLimit">The device's <c>maxDescriptorSetUniformBuffersDynamic</c>, or 0 when it
        /// was never read.</param>
        /// <param name="setLayoutCount">How many set layouts the pipeline layout carries, for the message.</param>
        /// <exception cref="NotSupportedException">The count is above the limit.</exception>
        internal static void RequirePipelineWithinLimit(int dynamicUniformCount, uint reportedLimit,
            int setLayoutCount)
        {
            if (dynamicUniformCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(dynamicUniformCount), dynamicUniformCount,
                    "A pipeline layout cannot spend a negative number of dynamic uniform descriptors.");
            }

            uint limit = EffectiveLimit(reportedLimit);
            if ((ulong)dynamicUniformCount <= limit) return;

            throw new VulkanDescriptorLimitException(VulkanDescriptorLimitRefusal.DynamicUniformLimitExceeded,
                "A native Vulkan pipeline layout over "
                + setLayoutCount.ToString(CultureInfo.InvariantCulture)
                + " descriptor set layouts needs "
                + dynamicUniformCount.ToString(CultureInfo.InvariantCulture)
                + " dynamic uniform buffer descriptors, and this device reports "
                + "maxDescriptorSetUniformBuffersDynamic = "
                + limit.ToString(CultureInfo.InvariantCulture)
                + ". EVERY uniform buffer in every layout is a dynamic one on this backend (decision V-D4), "
                + "because the per-frame uniform ring's base is applied at bind and the dynamic offset is the "
                + "only bind-time knob Vulkan offers on a uniform buffer, so this count is the pipeline's uniform "
                + "buffer count rather than its declared-dynamic count. Vulkan's required minimum for this limit "
                + "is " + SpecRequiredMinimum.ToString(CultureInfo.InvariantCulture)
                + ", and every pipeline the shipped renderers declare is asserted at or under it by a device-free "
                + "test, so reaching this message means either a new layout combination or a device below the "
                + "required minimum. Split the uniform data into fewer buffers.")
            {
                LimitName = "maxDescriptorSetUniformBuffersDynamic",
                RequestedCount = dynamicUniformCount,
                Limit = limit,
                SetLayoutCount = setLayoutCount,
            };
        }
    }
}
