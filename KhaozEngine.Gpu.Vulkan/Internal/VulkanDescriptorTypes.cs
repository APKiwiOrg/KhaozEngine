namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>
    /// The seven <c>VkDescriptorType</c>s this backend can ever produce or account for, as an engine enum so
    /// every type above the seam names no Silk.NET type.
    /// <para>
    /// SEVEN IS THE POOL'S NUMBER RATHER THAN VULKAN'S. Vulkan has eleven core descriptor types, and these are
    /// the seven the incumbent's pool counted. A pool that counts a type it can never hand out is harmless while a
    /// pool that fails to count one it does hand out is an allocation failure nobody can explain. The layout
    /// policy of <see cref="VulkanDescriptorPolicy"/> can produce only five of them today (V-D4 turns every
    /// uniform buffer dynamic, and a dynamic structured buffer is refused), and the other two are still counted,
    /// because the whole point of decision V-D3 is that the accounting is complete rather than nearly complete.
    /// </para>
    /// </summary>
    internal enum VulkanDescriptorType
    {
        /// <summary><c>VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER</c>. Counted, and never produced by this backend's own
        /// layout policy: V-D4 makes every uniform element the DYNAMIC form.</summary>
        UniformBuffer,

        /// <summary><c>VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC</c>, which is what EVERY
        /// <see cref="GpuResourceKind.UniformBuffer"/> element becomes (V-D4).</summary>
        UniformBufferDynamic,

        /// <summary><c>VK_DESCRIPTOR_TYPE_STORAGE_BUFFER</c>, which BOTH structured kinds map to.</summary>
        StorageBuffer,

        /// <summary><c>VK_DESCRIPTOR_TYPE_STORAGE_BUFFER_DYNAMIC</c>. Counted and never produced: see
        /// <see cref="VulkanDescriptorPolicy.TypeFor"/> for why a declared-dynamic structured buffer is refused
        /// at layout creation rather than mapped here.</summary>
        StorageBufferDynamic,

        /// <summary><c>VK_DESCRIPTOR_TYPE_SAMPLED_IMAGE</c>, separate from the sampler and never
        /// <c>COMBINED_IMAGE_SAMPLER</c>.</summary>
        SampledImage,

        /// <summary><c>VK_DESCRIPTOR_TYPE_STORAGE_IMAGE</c>.</summary>
        StorageImage,

        /// <summary><c>VK_DESCRIPTOR_TYPE_SAMPLER</c>, separate from the image.</summary>
        Sampler,
    }

    /// <summary>
    /// The image layout a sampled or storage image descriptor is written with. Two values, because the seam can
    /// express exactly two image bindings and each has one legal resting layout on this backend.
    /// </summary>
    internal enum VulkanDescriptorImageLayout
    {
        /// <summary>Not an image descriptor at all.</summary>
        None,

        /// <summary><c>VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL</c>, for a sampled image.</summary>
        ShaderReadOnlyOptimal,

        /// <summary><c>VK_IMAGE_LAYOUT_GENERAL</c>, for a storage image.</summary>
        General,
    }

    /// <summary>
    /// One <c>VkDescriptorSetLayoutBinding</c>'s worth of decisions, and the unit the content-dedup key of
    /// decision V-D5 is built out of.
    /// <para>
    /// IT CARRIES EXACTLY WHAT <c>vkCreateDescriptorSetLayout</c> READS AND NOTHING ELSE, which is what makes
    /// "content-keyed" a checkable claim rather than a hopeful one. The element's NAME is deliberately absent:
    /// Vulkan binds by number, so two layouts differing only in the names their elements were declared with are
    /// the same object to the driver, and giving them separate handles would break the pipeline-layout
    /// compatibility prefix compare that row 11 (https://github.com/APKiwiOrg/KhaozEngine/issues/521) turns into a
    /// pointer compare.
    /// </para>
    /// </summary>
    /// <param name="Binding">The binding number, which is always the element's index (8.1).</param>
    /// <param name="Type">The descriptor type, which is where Vulkan's own notion of dynamic lives.</param>
    /// <param name="DescriptorCount">Always 1 (8.1). Carried rather than assumed so the key is literally the
    /// create-info's content.</param>
    /// <param name="Stages">Which shader stages see the binding.</param>
    internal readonly record struct VulkanDescriptorBinding(
        uint Binding, VulkanDescriptorType Type, uint DescriptorCount, GpuShaderStages Stages);
}
