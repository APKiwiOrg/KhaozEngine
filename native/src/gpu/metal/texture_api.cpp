#include "api.hpp"
#include "image.hpp"
#include "legacy.hpp"

using namespace khaoz::gpu;
using namespace khaoz::metal;

namespace {

constexpr uint32_t read_mode = abi_u32(KHAOZ_GPU_MAP_READ);

void require_texture_region(const texture& target, const khaoz_gpu_texture_region& region) {
    if (!target.image || target.format.depth || region.mip_level >= target.desc.mip_levels || region.array_layer != 0)
        refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED,
               "The Metal upload needs a color image and valid mip");
    const auto width = mip_extent(target.desc.width, region.mip_level);
    const auto height = mip_extent(target.desc.height, region.mip_level);
    if (region.x > width || region.y > height || region.width > width - region.x || region.height > height - region.y)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE, "The upload exceeds the Metal texture mip");
}

buffer_use staging_use(khaoz_gpu_handle id, const texture& target) {
    return {id, target.readback, {0, target.readback->logical_size}};
}

} // namespace

// The C ABI fixes the order of opaque handles and region sizes.
// NOLINTBEGIN(bugprone-easily-swappable-parameters)
khaoz_status khaoz::metal::legacy::texture_create(khaoz_gpu_handle owner, const khaoz_gpu_texture_desc* input,
                                                  khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal) {
    clear_if_present(id);
    return with_device(owner, refusal, [&](auto& device) {
        auto& result = output(id);
        auto value = std::make_shared<texture>(device.adapter(), descriptor(input));
        result = registry().add(owner, KHAOZ_GPU_KIND_TEXTURE, value);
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
    return with_device(owner, refusal, [&](auto& device) {
        const auto target = texture_for(owner, id);
        const auto& region = descriptor(input);
        require_texture_region(*target, region);
        const auto bytes = uint64_t{region.width} * target->format.texel_bytes;
        require_data(data, length);
        if (bytes * region.height > length)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_UPLOAD_DATA, "The Metal upload data is incomplete",
                   id);
        if (region.width == 0 || region.height == 0)
            return;

        const auto pitch = round_up(bytes, 256);
        const auto upload = allocate_shared(device.adapter(), pitch * region.height);
        const auto* source = static_cast<const std::byte*>(data);
        auto* contents = static_cast<std::byte*>(upload->contents());
        for (uint32_t y = 0; y < region.height; ++y)
            std::memcpy(contents + pitch * y, source + bytes * y, bytes);

        command_list setup;
        setup.work = device.open_recording(id);
        setup.work->tracks_segment = false;
        auto encoder = setup.work->open_blit();
        encoder->copyFromBuffer(upload.get(), 0, pitch, pitch * region.height,
                                MTL::Size{region.width, region.height, 1}, target->image.get(), 0, region.mip_level,
                                MTL::Origin{region.x, region.y, 0});
        encoder->endEncoding();
        setup.work->sealed = true;
        device.submit(setup, owner, {});
        device.route().require_live();
    });
}

khaoz_status khaoz::metal::legacy::commands_copy_texture(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                         khaoz_gpu_handle source_id, khaoz_gpu_handle target_id,
                                                         const khaoz_gpu_texture_copy_desc* region,
                                                         khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device) {
        auto list = list_for(owner, commands);
        auto& work = list->require_recording(commands);
        const auto source = texture_for(owner, source_id);
        const auto target = texture_for(owner, target_id);
        if (region == nullptr) {
            const auto& src = source->desc;
            const auto& dst = target->desc;
            if (src.width != dst.width || src.height != dst.height || src.mip_levels != dst.mip_levels ||
                src.array_layers != dst.array_layers || src.sample_count != dst.sample_count ||
                src.format != dst.format) {
                khaoz_gpu_refusal details{};
                details.reason = abi_u32(KHAOZ_GPU_REASON_RANGE);
                details.subject = target_id;
                details.expected_owner = source_id;
                throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details,
                                    "The Metal whole-texture copy requires matching shapes"};
            }
        }
        if (region != nullptr || !source->image || !target->readback || source->format.depth)
            refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "This Metal copy needs the transfer slice");
        const auto use = staging_use(target_id, *target);
        {
            const std::lock_guard lock(device.state());
            require_gpu_access(use);
        }
        work.uses.reserve(work.uses.size() + 1);
        auto encoder = work.open_blit();
        encoder->copyFromTexture(source->image.get(), 0, 0, MTL::Origin{0, 0, 0},
                                 MTL::Size{source->desc.width, source->desc.height, 1}, use.target->storage.get(), 0,
                                 target->row_pitch, use.window.length);
        encoder->endEncoding();
        work.uses.push_back(use);
    });
}

khaoz_status khaoz::metal::legacy::commands_generate_mipmaps(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                             khaoz_gpu_handle id, khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto&) {
        auto list = list_for(owner, commands);
        auto& work = list->require_recording(commands);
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
        auto encoder = work.open_blit();
        encoder->generateMipmaps(target->image.get());
        encoder->endEncoding();
    });
}

khaoz_status khaoz::metal::legacy::texture_try_map(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_handle fence,
                                                   uint32_t mode, khaoz_gpu_texture_mapping* output_map,
                                                   khaoz_gpu_refusal* refusal) {
    clear_if_present(output_map);
    return with_device(owner, refusal, [&](auto& device) {
        auto& result = output(output_map);
        const auto target = texture_for(owner, id);
        if (fence != 0 || mode != read_mode)
            refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "This Metal map needs the transfer slice",
                   id);
        if (!target->readback)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_STAGING, "Only staging textures can be mapped", id);
        auto use = staging_use(id, *target);
        auto& backing = *use.target;
        uint64_t generation{};
        {
            const std::lock_guard lock(device.state());
            registry().inspect(owner, id, KHAOZ_GPU_KIND_TEXTURE);
            require_map_closed(backing.map ? std::optional(backing.map->mode) : std::nullopt, {id, mode});
            generation = ++backing.map_generation;
            backing.map = mapping{mode, use.window};
        }
        try {
            static_cast<void>(device.drain(wait_budget(infinite_wait)));
            const std::lock_guard lock(device.state());
            registry().inspect(owner, id, KHAOZ_GPU_KIND_TEXTURE);
            if (!backing.map || backing.map_generation != generation)
                refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_NOT_MAPPED, "The Metal texture map was revoked",
                       id);
            result = {backing.contents, target->row_pitch, backing.logical_size};
        } catch (...) {
            const std::lock_guard lock(device.state());
            if (backing.map_generation == generation)
                backing.map.reset();
            throw;
        }
    });
}

khaoz_status khaoz::metal::legacy::texture_unmap(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                 khaoz_gpu_refusal* refusal) {
    return with_device(
        owner, refusal,
        [&](auto& device) {
            const auto target = texture_for(owner, id);
            if (!target->readback)
                refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_STAGING, "Only staging textures can be unmapped",
                       id);
            const std::lock_guard lock(device.state());
            registry().inspect(owner, id, KHAOZ_GPU_KIND_TEXTURE);
            if (!target->readback->map)
                refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_NOT_MAPPED, "The Metal texture is not mapped",
                       id);
            target->readback->map.reset();
        },
        false);
}
// NOLINTEND(bugprone-easily-swappable-parameters)
