using System;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>
    /// One <c>VkWriteDescriptorSet</c>'s worth of decisions, resolved at SET CREATION and never again (V-D1).
    /// <para>
    /// THE RANGE IS THE BIND WINDOW AND IS NEVER <c>VK_WHOLE_SIZE</c> AND NEVER THE STRIDE (V-M6). See
    /// <see cref="VulkanResourceSet"/> for the whole argument and for which of <see cref="BufferOffset"/> and the
    /// bind-time dynamic offset carries a <see cref="GpuBufferRange.Offset"/>.
    /// </para>
    /// </summary>
    /// <param name="Binding">The binding number this write targets.</param>
    /// <param name="Type">The descriptor type, which decides which of the three payloads below is read.</param>
    /// <param name="Buffer">The <c>VkBuffer</c> for a buffer descriptor, else 0.</param>
    /// <param name="BufferOffset">The descriptor's own offset. ZERO for a dynamic uniform buffer, whose whole
    /// offset travels in <c>pDynamicOffsets</c> at bind time.</param>
    /// <param name="BufferRange">The bind window in bytes. Never 0, never <c>VK_WHOLE_SIZE</c>, never the ring
    /// stride.</param>
    /// <param name="ImageView">The <c>VkImageView</c> for an image descriptor, else 0.</param>
    /// <param name="ImageLayout">The layout an image descriptor is read in.</param>
    /// <param name="Sampler">The <c>VkSampler</c> for a sampler descriptor, else 0.</param>
    internal readonly record struct VulkanDescriptorWrite(
        uint Binding, VulkanDescriptorType Type, ulong Buffer, ulong BufferOffset, ulong BufferRange,
        ulong ImageView, VulkanDescriptorImageLayout ImageLayout, ulong Sampler);

    /// <summary>
    /// What one <c>VkDescriptorPool</c> is created with: how many sets it can hand out and how many descriptors
    /// of each type it holds. Decision V-D3's whole departure from the incumbent lived in these numbers being
    /// computed from demand rather than being the constants 1000 and 100.
    /// </summary>
    /// <param name="MaxSets"><c>VkDescriptorPoolCreateInfo.maxSets</c>.</param>
    /// <param name="Counts">The per-type budget. A type whose count is 0 contributes no
    /// <c>VkDescriptorPoolSize</c> entry at all, because the spec requires every entry's
    /// <c>descriptorCount</c> to be non-zero.</param>
    internal readonly record struct VulkanDescriptorPoolSize(uint MaxSets, VulkanDescriptorCounts Counts);

    /// <summary>
    /// A live <c>VkDescriptorSet</c> and the pool it came out of, which is what
    /// <c>vkFreeDescriptorSets</c> needs and what the pool's accounting is keyed on.
    /// </summary>
    /// <param name="Set">The <c>VkDescriptorSet</c> handle.</param>
    /// <param name="Pool">The <c>VkDescriptorPool</c> it was allocated from.</param>
    internal readonly record struct VulkanDescriptorSetToken(ulong Set, ulong Pool);

    /// <summary>
    /// THE NINE REAL DRIVER CALLS THE DESCRIPTOR SUBSYSTEM IS, behind an interface for the same reason
    /// <see cref="IVulkanResourceApi"/> is one: everything that can be WRONG about a descriptor (which Vulkan type
    /// an element maps to, which layouts share a handle, how a pool is sized, which per-type budget an allocation
    /// spends and which one a free restores, what range a descriptor is written with) is engine logic, and it runs
    /// under <c>dotnet test</c> on a machine with no Vulkan loader.
    ///
    /// <para><b>HANDLES ARE <c>ulong</c></b>, as they are on the resource seam. <c>VkDescriptorSetLayout</c>,
    /// <c>VkPipelineLayout</c>, <c>VkDescriptorPool</c> and <c>VkDescriptorSet</c> are all non-dispatchable
    /// handles and are 64-bit integers on the native side.</para>
    ///
    /// <para><b>THIS SEAM IS UNREACHABLE FROM THE RECORDING TYPE, AND THAT IS DECISION V-D2 (6.3).</b>
    /// <see cref="AllocateSet"/> and <see cref="UpdateSet"/> are <c>vkAllocateDescriptorSets</c> and
    /// <c>vkUpdateDescriptorSets</c>, and NEITHER is a bind, a draw or a barrier, so the native-call budget sink
    /// cannot see them and no counting seam ever will. The enforcement is that a recorder cannot reach this
    /// interface at all, asserted over the type graph by
    /// <c>VulkanRecordingUnreachabilityTests</c> alongside V-M11's view factory. Do not hand this interface, the
    /// pool manager, or <see cref="VulkanDescriptors"/> to a recorder to save a parameter.</para>
    /// </summary>
    internal interface IVulkanDescriptorApi
    {
        /// <summary><c>vkCreateDescriptorSetLayout</c> over <paramref name="bindings"/> in order. Called ONLY by
        /// <see cref="VulkanDescriptorSetLayoutCache"/>, which is what makes the handles content-shared
        /// (V-D5).</summary>
        /// <returns>The <c>VkDescriptorSetLayout</c> handle. Never 0 on success.</returns>
        ulong CreateSetLayout(ReadOnlySpan<VulkanDescriptorBinding> bindings);

        /// <summary><c>vkDestroyDescriptorSetLayout</c>. Called ONLY at device teardown, because a handle is
        /// shared by every layout with the same content and no single one of them may end it.</summary>
        void DestroySetLayout(ulong setLayout);

        /// <summary><c>vkCreatePipelineLayout</c> over <paramref name="setLayouts"/> in slot order, with NO push
        /// constant ranges at all (V-D8).</summary>
        /// <returns>The <c>VkPipelineLayout</c> handle. Never 0 on success.</returns>
        ulong CreatePipelineLayout(ReadOnlySpan<ulong> setLayouts);

        /// <summary><c>vkDestroyPipelineLayout</c>. Called ONLY at device teardown, for the same sharing reason
        /// as <see cref="DestroySetLayout"/>.</summary>
        void DestroyPipelineLayout(ulong pipelineLayout);

        /// <summary><c>vkCreateDescriptorPool</c> with <c>VK_DESCRIPTOR_POOL_CREATE_FREE_DESCRIPTOR_SET_BIT</c>
        /// and the budget <paramref name="size"/> carries (V-D3).</summary>
        /// <returns>The <c>VkDescriptorPool</c> handle. Never 0 on success.</returns>
        ulong CreatePool(in VulkanDescriptorPoolSize size);

        /// <summary><c>vkDestroyDescriptorPool</c>, which implicitly frees every set still in it.</summary>
        void DestroyPool(ulong pool);

        /// <summary><c>vkAllocateDescriptorSets</c> for exactly ONE set (V-D1).</summary>
        /// <returns>The <c>VkDescriptorSet</c> handle. Never 0 on success.</returns>
        ulong AllocateSet(ulong pool, ulong setLayout);

        /// <summary><c>vkFreeDescriptorSets</c> for exactly one set, which the <c>FREE_DESCRIPTOR_SET</c> flag is
        /// what makes legal.</summary>
        void FreeSet(ulong pool, ulong set);

        /// <summary>ONE <c>vkUpdateDescriptorSets</c> covering EVERY binding of one set (V-D1). Called exactly
        /// once per set, at its creation, and never again for its whole life.</summary>
        void UpdateSet(ulong set, ReadOnlySpan<VulkanDescriptorWrite> writes);
    }
}
