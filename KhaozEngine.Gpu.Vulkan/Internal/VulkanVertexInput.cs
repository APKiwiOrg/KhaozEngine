using System;
using System.Collections.Generic;
using System.Globalization;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>
    /// ONE <c>VkVertexInputBindingDescription</c>: a vertex buffer slot, its stride, and whether it advances per
    /// vertex or per instance.
    /// </summary>
    /// <param name="Binding">The buffer slot, which is the layout's index in the pipeline's layout list.</param>
    /// <param name="Stride">Bytes between consecutive elements, the declared stride when the layout gave one and
    /// the packed sum of its element sizes when it did not.</param>
    /// <param name="PerInstance">True for <c>VK_VERTEX_INPUT_RATE_INSTANCE</c>.</param>
    internal readonly record struct VulkanVertexBinding(uint Binding, uint Stride, bool PerInstance);

    /// <summary>
    /// ONE <c>VkVertexInputAttributeDescription</c>: a shader input location, the buffer slot it is read from, its
    /// component format and its byte offset inside that slot.
    /// </summary>
    /// <param name="Location">The SPIR-V location this attribute feeds.</param>
    /// <param name="Binding">The buffer slot it is read from.</param>
    /// <param name="Format">The component format, turned into a <c>VkFormat</c> at the seam.</param>
    /// <param name="Offset">Byte offset within its own slot.</param>
    internal readonly record struct VulkanVertexAttribute(
        uint Location, uint Binding, GpuVertexElementFormat Format, uint Offset);

    /// <summary>Assigns sequential shader locations across Vulkan vertex buffer slots.</summary>
    internal static class VulkanVertexInput
    {
        /// <summary>The one per-instance rate this backend can express. See the type remarks.</summary>
        internal const uint SupportedInstanceStepRate = 1;

        /// <summary>Component size of a vertex element format, which is what packs a slot's elements.</summary>
        /// <exception cref="ArgumentOutOfRangeException">An unmapped format, which is a seam enum this backend
        /// has not been taught.</exception>
        internal static uint SizeInBytes(GpuVertexElementFormat format) => format switch
        {
            GpuVertexElementFormat.Float1 => 4,
            GpuVertexElementFormat.Float2 => 8,
            GpuVertexElementFormat.Float3 => 12,
            GpuVertexElementFormat.Float4 => 16,
            _ => throw new ArgumentOutOfRangeException(nameof(format), format,
                "A GpuVertexElementFormat the native Vulkan backend has no size for."),
        };

        /// <summary>
        /// Flatten <paramref name="layouts"/> into the bindings and the attributes a graphics pipeline is created
        /// with. An empty or null list is the fullscreen case and yields neither, which is a legal and common
        /// vertex input state rather than an error.
        /// </summary>
        /// <param name="layouts">One layout per vertex buffer slot, in slot order.</param>
        /// <param name="attributes">The attributes, in location order.</param>
        /// <returns>The bindings, in slot order.</returns>
        /// <exception cref="VulkanVertexInputException">A layout declares an instance step rate this backend cannot
        /// express.</exception>
        internal static VulkanVertexBinding[] Build(IReadOnlyList<GpuVertexLayoutDescription>? layouts,
            out VulkanVertexAttribute[] attributes)
        {
            if (layouts is null || layouts.Count == 0)
            {
                attributes = [];
                return [];
            }

            int total = 0;
            for (int slot = 0; slot < layouts.Count; slot++) total += ElementsOf(layouts[slot]).Length;

            var bindings = new VulkanVertexBinding[layouts.Count];
            attributes = new VulkanVertexAttribute[total];

            uint location = 0;
            int next = 0;
            for (int slot = 0; slot < layouts.Count; slot++)
            {
                GpuVertexLayoutDescription layout = layouts[slot];
                RequireExpressibleRate(layout.InstanceStepRate, slot);

                GpuVertexElement[] declared = ElementsOf(layout);
                uint offset = 0;
                for (int i = 0; i < declared.Length; i++)
                {
                    attributes[next++] = new VulkanVertexAttribute(
                        location++, (uint)slot, declared[i].Format, offset);
                    offset += SizeInBytes(declared[i].Format);
                }

                bindings[slot] = new VulkanVertexBinding(
                    (uint)slot,
                    layout.Stride != 0 ? layout.Stride : offset,
                    layout.InstanceStepRate != 0);
            }

            return bindings;
        }

        static void RequireExpressibleRate(uint stepRate, int slot)
        {
            if (stepRate <= SupportedInstanceStepRate) return;

            throw new VulkanVertexInputException(VulkanVertexInputRefusal.InstanceDivisorUnsupported,
                "A native Vulkan graphics pipeline was given an instance step rate of "
                + stepRate.ToString(CultureInfo.InvariantCulture) + " at vertex buffer slot "
                + slot.ToString(CultureInfo.InvariantCulture)
                + ". Vulkan's core vertex input rate is two-valued (per vertex or per instance) with no divisor, "
                + "and the divisor extension is not enabled on this backend, so a rate above 1 cannot be honoured "
                + "and is refused rather than flattened to 1, which would draw every instance from the same "
                + "element. Every shipped instance stream declares a rate of 1.",
                nameof(stepRate))
            {
                InstanceStepRate = stepRate,
                Slot = slot,
                MaximumStepRate = SupportedInstanceStepRate,
            };
        }

        static GpuVertexElement[] ElementsOf(in GpuVertexLayoutDescription layout) => layout.Elements ?? [];
    }
}
