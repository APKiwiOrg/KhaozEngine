#include "api.hpp"
#include "gpu/texture_sampling_extent.hpp"
#include "image.hpp"
#include "legacy.hpp"
#include "texture_mapping.hpp"

using namespace khaoz::gpu;
using namespace khaoz::metal;

namespace {

void require_texture_region(const texture& target, const khaoz_gpu_texture_region& region) {
    if (region.mip_level >= target.desc.mip_levels || region.array_layer >= target.slices())
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE, "The upload subresource is out of range");
    const auto width = mip_extent(target.desc.width, region.mip_level);
    const auto height = mip_extent(target.desc.height, region.mip_level);
    if (region.x > width || region.y > height || region.width > width - region.x || region.height > height - region.y)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE, "The upload exceeds the Metal texture mip");
}

} // namespace

// The C ABI fixes the order of opaque handles and region sizes.
// NOLINTBEGIN(bugprone-easily-swappable-parameters)
khaoz_status khaoz::metal::legacy::texture_create(khaoz_gpu_handle owner, const khaoz_gpu_texture_desc* input,
                                                  khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal) {
    clear_if_present(id);
    return with_device(owner, refusal, [&](auto& device) {
        auto& result = output(id);
        auto value = device.allocate_texture(descriptor(input));
        result =
            registry().add_memory(owner, KHAOZ_GPU_KIND_TEXTURE, value,
                                  gpu::texture_sampling_extent::from(value->desc).packed, value->readback != nullptr);
    });
}

khaoz_status khaoz::metal::legacy::sampler_create(khaoz_gpu_handle owner, const khaoz_gpu_sampler_desc* input,
                                                  khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal) {
    clear_if_present(id);
    return with_device(owner, refusal, [&](auto& device) {
        auto& result = output(id);
        auto value = make_sampler(device.adapter(), descriptor(input));
        result = registry().add(owner, KHAOZ_GPU_KIND_SAMPLER, value);
    });
}

khaoz_status khaoz::metal::legacy::texture_update(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                  const khaoz_gpu_texture_region* input, const void* data,
                                                  uint32_t length, khaoz_gpu_refusal* refusal) {
    return with_work(owner, refusal, [&](auto& device) {
        const auto target = texture_for(owner, id);
        const auto& region = descriptor(input);
        if (region.width == 0 || region.height == 0)
            return;
        require_texture_region(*target, region);
        const auto row_bytes = uint64_t{region.width} * target->staging_texel_bytes();
        const auto bytes = row_bytes * region.height;
        require_data(data, length);
        if (bytes > length)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_UPLOAD_DATA, "The Metal upload data is incomplete",
                   id);
        if (target->readback) {
            device.route().require_live();
            write_staging_texture(device, {owner, id, *target}, region, data, row_bytes);
            return;
        }
        if (target->desc.sample_count != 1)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_MULTISAMPLED_TRANSFER_IMAGE,
                   "Uploads require a single-sample Metal image", id);
        if (target->format.stencil)
            refuse_texture_format(target->desc, id);

        device.route().require_live();
        const auto upload = allocate_shared(device.adapter(), bytes);
        std::memcpy(upload->contents(), data, bytes);
        device.queue_texture_upload(id, target, region, *upload.get(), row_bytes);
    });
}

khaoz_status khaoz::metal::legacy::commands_generate_mipmaps(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                             khaoz_gpu_handle id, khaoz_gpu_refusal* refusal) {
    return with_work(owner, refusal, [&](auto& device) {
        auto list = list_for(owner, commands);
        auto& work = require_live_recording(device, *list, commands);
        const auto target = texture_for(owner, id);
        if (!target->image || target->format.depth || target->desc.mip_levels < 2) {
            khaoz_gpu_refusal details{};
            details.reason = abi_u32(KHAOZ_GPU_REASON_MIP_CHAIN_REQUIRED);
            details.subject = id;
            details.invalid_value = target->desc.mip_levels;
            details.required_usage = target->readback ? abi_u32(KHAOZ_GPU_TEXTURE_STAGING) : 0;
            details.binding = target->image ? 0u : 1u;
            throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The Metal image needs mip levels"};
        }
        if (work.render.pass.has_pending_color_clear_for(*target))
            work.finish();
        auto encoder = work.open_blit();
        encoder->generateMipmaps(target->image.get());
        encoder->endEncoding();
    });
}

// NOLINTEND(bugprone-easily-swappable-parameters)
