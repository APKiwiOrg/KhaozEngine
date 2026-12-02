#include "dispatch.hpp"
#include "texture.hpp"

namespace khaoz::vulkan {

khaoz_gpu_device_info_v3 device::describe_capabilities(khaoz_gpu_handle owner) {
    require_outside_validation(owner);
    std::lock_guard lock(mutex);

    khaoz_gpu_device_info_v3 result{};
    result.size = static_cast<uint32_t>(sizeof(result));
    result.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    result.legacy = describe();
    result.max_fragment_storage_buffers = physical.properties.limits.maxPerStageDescriptorStorageBuffers;
    result.max_storage_buffer_range_bytes = physical.properties.limits.maxStorageBufferRange;
    result.features = gpu::abi_u32(KHAOZ_GPU_FEATURE_COMPLETION_FENCES);
    result.sample_count_mask = 1;
    for (uint32_t format = 0; format < std::size(result.attachment_samples); ++format) {
        const auto samples = [bit = 1u << format](uint32_t formats) -> uint32_t { return (formats & bit) != 0; };
        result.attachment_samples[format] = {
            samples(result.legacy.color_attachment_formats), samples(result.legacy.sampled_color_attachment_formats),
            samples(result.legacy.depth_attachment_formats), samples(result.legacy.sampled_depth_attachment_formats)};
    }
    return result;
}

gpu::resolve_textures device::inspect_resolve(gpu::resolve_recording recording,
                                              const khaoz_gpu_texture_resolve_desc& request) {
    require_outside_validation(recording.owner);
    std::lock_guard lock(mutex);
    require_live();
    const auto list = commands_for(recording.owner, recording.commands);
    const auto inspect = [&](khaoz_gpu_handle token) {
        const auto value = gpu::registry().get<texture>(recording.owner, token, KHAOZ_GPU_KIND_TEXTURE);
        const auto& desc = value->desc;
        return gpu::resolve_texture{desc.width, desc.height, desc.format, desc.usage, desc.sample_count};
    };
    return {inspect(request.source), inspect(request.destination), list->active != nullptr && !list->sealed};
}

} // namespace khaoz::vulkan
