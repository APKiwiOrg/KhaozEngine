using System.Globalization;
using Silk.NET.Core;
using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>What every Vulkan device must offer before the engine opens it.</summary>
    internal static partial class VulkanDeviceRequirements
    {
        /// <summary>
        /// The version floor, from the binding's own constant rather than from the packed arithmetic rewritten
        /// here (decision V-N2). A device below it is rejected with its version named, which is what "fails
        /// loudly on a 1.2 machine instead of crashing on frame one" means in practice: the three feature bits
        /// below are mandatory on a 1.3 device, so on a conformant driver this is the only version-shaped
        /// requirement that can ever fail.
        /// </summary>
        internal static readonly uint MinimumApiVersion = Vk.Version13;

        /// <summary>
        /// The dynamic-uniform descriptor count the engine's layouts are allowed to spend across one pipeline
        /// layout, which is 8.3's fourth defence and the only one of that section's four defences that answers
        /// FOR THE MACHINE at runtime.
        /// <para>
        /// It is Vulkan's own REQUIRED MINIMUM for <c>maxDescriptorSetUniformBuffersDynamic</c>, used here as the
        /// engine's budget rather than as a measured demand, and that is deliberate in both directions. No
        /// conformant device can fail this check, so the probe never rejects a machine that could have run the
        /// backend. And the engine can never need more, because 8.3's SECOND defence is a device-free test over
        /// every shipped pipeline asserting the count stays at or under this same number, landing with the
        /// descriptor row (https://github.com/APKiwiOrg/KhaozEngine/issues/520). Tightening this to the real
        /// per-pipeline maximum would only ever reject fewer devices, so it is the safe direction to be
        /// conservative in and there is nothing to revisit unless that test's bound moves.
        /// </para>
        /// </summary>
        internal const uint RequiredDynamicUniformBuffers = 8;

        /// <summary>
        /// A packed Vulkan version as <c>major.minor.patch</c>, for a message a human reads. Goes through the
        /// binding's own <see cref="Version32"/> rather than re-deriving the bit layout, because the variant
        /// field 1.2 added to the encoding is exactly the kind of detail a hand-rolled shift gets wrong once and
        /// then prints wrong forever.
        /// </summary>
        internal static string FormatApiVersion(uint packed)
        {
            var version = (Version32)packed;
            return version.Major.ToString(CultureInfo.InvariantCulture) + "."
                + version.Minor.ToString(CultureInfo.InvariantCulture) + "."
                + version.Patch.ToString(CultureInfo.InvariantCulture);
        }
    }
}
