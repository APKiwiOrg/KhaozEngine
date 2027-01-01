#include "dispatch.hpp"
#include "gpu/legacy_vulkan.hpp"
#include "gpu/texture_sampling_extent.hpp"
#include "staging_texture_write.hpp"
#include "texture.hpp"

#include <limits>

namespace {

using namespace khaoz::gpu;
using namespace khaoz::vulkan;

auto texture_for(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
    return registry().get<texture>(owner, id, KHAOZ_GPU_KIND_TEXTURE);
}

const std::shared_ptr<buffer>& staging_for(const texture& value, khaoz_gpu_handle id) {
    if (value.staging == nullptr)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_STAGING, "The texture requires staging usage", id);
    return value.staging;
}

void require_texture_unmapped(const texture& value, khaoz_gpu_handle id) {
    if (value.staging != nullptr)
        require_unmapped(*value.staging, id);
}

void require_depth_copy_pair(const texture& source, const texture& target, khaoz_gpu_handle id) {
    if (!source.is_depth() && !target.is_depth())
        return;
    if (source.desc.format != target.desc.format ||
        (source.staging == nullptr && target.staging == nullptr && source.is_depth() != target.is_depth())) {
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE, "A depth copy requires a compatible depth plane",
               id);
    }
}

struct copy_side {
    const texture& value;
    texture_plane plane;
    khaoz_gpu_handle id;
};

// Staging planes come first, as the managed control's software layout refuses them before any image plane.
void require_copy_planes(const copy_side& source, const copy_side& target) {
    for (const bool staging : {true, false}) {
        for (const auto* side : {&source, &target}) {
            if ((side->value.staging != nullptr) == staging)
                side->value.require_plane(side->plane, side->id);
        }
    }
}

void require_copy_samples(const copy_side& source, const copy_side& target) {
    if ((source.value.staging == nullptr) != (target.value.staging == nullptr)) {
        const auto& image = target.value.staging == nullptr ? target : source;
        if (image.value.desc.sample_count != 1)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_MULTISAMPLED_TRANSFER_IMAGE,
                   "A buffer and image copy requires a single-sample image", image.id);
    } else if (source.value.staging == nullptr && source.value.desc.sample_count != target.value.desc.sample_count)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
               "Texture copies require matching sample counts", target.id);
}

void require_distinct_plane(const texture& source, texture_plane a, const texture& target, texture_plane b,
                            khaoz_gpu_handle id) {
    if (&source == &target && a.mip == b.mip && a.layer == b.layer)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_OVERLAP, "The copied texture regions overlap", id);
}

} // namespace

khaoz_status khaoz::vulkan::legacy::texture_create(khaoz_gpu_handle owner, const khaoz_gpu_texture_desc* desc,
                                                   khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device, auto& lock) {
        output(id) = 0;
        const auto& request = descriptor(desc);
        auto value = create_child_unlocked(device, lock, [&] { return std::make_shared<texture>(device, request); });
        const bool staging = value->staging != nullptr;
        *id = publish_child(device, lock, std::move(value), [&](const auto& child) {
            if (!staging)
                device.record_texture_setup(lock, [&](auto& setup) { setup.initialize(child); });
            return registry().add_memory(owner, KHAOZ_GPU_KIND_TEXTURE, child,
                                         gpu::texture_sampling_extent::from(child->desc).packed, staging);
        });
    });
}

khaoz_status khaoz::vulkan::legacy::texture_update(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                   const khaoz_gpu_texture_region* region, const void* data,
                                                   uint32_t length, khaoz_gpu_refusal* refusal) {
    return with_work(owner, refusal, [&](auto& device, auto& lock) {
        const auto& request = descriptor(region);
        auto target = texture_for(owner, id);
        const texture_plane plane{request.mip_level, request.array_layer};
        if (request.x > static_cast<uint32_t>(std::numeric_limits<int32_t>::max()) ||
            request.y > static_cast<uint32_t>(std::numeric_limits<int32_t>::max())) {
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE, "The texture upload offset is out of range",
                   id);
        }
        const VkOffset2D offset{static_cast<int32_t>(request.x), static_cast<int32_t>(request.y)};
        const VkExtent2D extent{request.width, request.height};
        target->require_region(plane, offset, extent, id);
        const uint64_t row_bytes = uint64_t{extent.width} * target->texel_bytes();
        if (row_bytes > length / extent.height)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_UPLOAD_DATA, "The texture upload span is too short",
                   id);
        if (target->staging == nullptr && target->desc.sample_count != 1)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_MULTISAMPLED_TRANSFER_IMAGE,
                   "Texture uploads require a single-sample image", id);
        require_data(data, length);
        require_texture_unmapped(*target, id);
        device.require_live();

        if (target->staging == nullptr) {
            try {
                device.record_texture_setup(lock, [&](auto& setup) {
                    registry().inspect(owner, id, KHAOZ_GPU_KIND_TEXTURE);
                    const auto image = std::move(target);
                    setup.upload_texture(image, plane, offset, extent, data,
                                         static_cast<uint32_t>(row_bytes * extent.height));
                });
            } catch (...) {
                if (target != nullptr)
                    device.release_child(lock, std::move(target));
                throw;
            }
            device.require_live();
            return;
        }

        if (target->staging->submission_pending)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_TEXTURE_BUSY,
                   "The texture still has queued GPU accesses", id);
        const auto layout = target->layout(plane);
        const auto width = static_cast<uint32_t>(row_bytes);
        const auto destination_offset =
            layout.offset + request.y * layout.row_pitch + request.x * target->texel_bytes();
        auto staging = target->staging;
        target.reset();
        write_staging_texture(device, lock, std::move(staging),
                              {owner, id, data, destination_offset, layout.row_pitch, width, extent.height});
    });
}

// The ABI checks the fixed-width handles against their kinds and owner.
// NOLINTBEGIN(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::commands_copy_texture(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                          khaoz_gpu_handle source_id, khaoz_gpu_handle target_id,
                                                          const khaoz_gpu_texture_copy_desc* region,
                                                          khaoz_gpu_refusal* refusal) {
    // NOLINTEND(bugprone-easily-swappable-parameters)
    return with_commands({owner, commands}, refusal, [&](auto& device, auto& lock) {
        auto work = require_live_recording({owner, commands});
        auto source = texture_for(owner, source_id);
        auto target = texture_for(owner, target_id);
        const auto* request = region == nullptr ? nullptr : &descriptor(region);
        const auto a = request == nullptr ? texture_plane{} : texture_plane{request->source_mip, request->source_layer};
        const auto b = request == nullptr ? texture_plane{} : texture_plane{request->target_mip, request->target_layer};
        const copy_side from_side{*source, a, source_id};
        const copy_side to_side{*target, b, target_id};
        if (request != nullptr)
            require_copy_planes(from_side, to_side);
        require_copy_samples(from_side, to_side);
        require_texture_unmapped(*source, source_id);
        require_texture_unmapped(*target, target_id);
        require_depth_copy_pair(*source, *target, target_id);

        if (request != nullptr) {
            if (source->texel_bytes() != target->texel_bytes()) {
                refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE,
                       "Texture subresource copies require compatible texel sizes", target_id);
            }
            const VkExtent2D extent{request->width, request->height};
            source->require_region(a, {}, extent, source_id);
            target->require_region(b, {}, extent, target_id);
            require_distinct_plane(*source, a, *target, b, source_id);
            device.while_unlocked(lock, [&] {
                const auto active = std::move(work);
                const auto from = std::move(source);
                const auto to = std::move(target);
                active->retain_texture(from);
                active->retain_texture(to);
                active->copy_texture(*from, a, *to, b, extent);
            });
            return;
        }

        if (source->desc.format != target->desc.format || source->desc.width != target->desc.width ||
            source->desc.height != target->desc.height || source->desc.mip_levels != target->desc.mip_levels ||
            source->layers != target->layers) {
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE, "Whole-texture copies require matching shapes",
                   target_id);
        }
        require_distinct_plane(*source, {}, *target, {}, source_id);
        device.while_unlocked(lock, [&] {
            const auto active = std::move(work);
            const auto from = std::move(source);
            const auto to = std::move(target);
            active->retain_texture(from);
            active->retain_texture(to);
            for (uint32_t layer = 0; layer < from->layers; ++layer) {
                for (uint32_t mip = 0; mip < from->desc.mip_levels; ++mip) {
                    const texture_plane plane{mip, layer};
                    active->copy_texture(*from, plane, *to, plane, from->extent(mip));
                }
            }
        });
    });
}

// The ABI fixes the handle and map mode widths, and validates both.
// NOLINTBEGIN(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::texture_try_map(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                    khaoz_gpu_handle fence_id, uint32_t mode,
                                                    khaoz_gpu_texture_mapping* mapping, khaoz_gpu_refusal* refusal) {
    // NOLINTEND(bugprone-easily-swappable-parameters)
    return with_owner(owner, refusal, [&] {
        output(mapping) = {};
        auto device = fence_id == 0 ? device_for(owner) : nullptr;
        std::optional<deliver_validation_on_exit> delivery;
        if (device != nullptr)
            delivery.emplace(*device, true);
        require_map_mode(mode);
        require_unfaulted(owner);
        const auto resource = registry().inspect(owner, id, KHAOZ_GPU_KIND_TEXTURE);
        if (fence_id != 0) {
            registry().inspect(owner, fence_id, KHAOZ_GPU_KIND_FENCE);
            if (mode != abi_u32(KHAOZ_GPU_MAP_READ))
                refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                       "A fenced texture map is read-only", id);
        }
        if (!resource.has(handle_flag::staging))
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_STAGING, "The texture requires staging usage", id);
        require_map_closed(resource.map_mode(), {id, mode});

        if (device == nullptr)
            device = device_for(owner);
        std::unique_lock queue(device->submission_gate, std::defer_lock);
        if (fence_id == 0) {
            queue.lock();
            device->require_queue_available();
        }
        auto lock = device->lock_texture_map();
        device->require_live();
        auto target = texture_for(owner, id);
        require_map_closed(target->staging->mapping_mode(), {id, mode});
        const auto layout = target->layout({});

        if (fence_id != 0) {
            const auto completion = fence_for(owner, fence_id);
            const auto through = device->poll();
            if (completion->completion == 0 || completion->completion > through ||
                target->staging->submission_pending || target->staging->last_use > through) {
                return;
            }
            translate_device_loss(*device, [&] { mapping->data = target->staging->map(mode); });
            registry().set_map(id, mode);
        } else {
            auto staging = target->staging;
            target.reset();
            mapping->data = device->map_staging({queue, lock}, std::move(staging), {id, KHAOZ_GPU_KIND_TEXTURE, mode});
        }
        mapping->row_pitch = layout.row_pitch;
        mapping->size_bytes = layout.size;
    });
}

khaoz_status khaoz::vulkan::legacy::texture_unmap(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                  khaoz_gpu_refusal* refusal) {
    return with_work(owner, refusal, [&](auto&, auto&) {
        const auto target = texture_for(owner, id);
        const auto& staging = staging_for(*target, id);
        if (!staging->has_mapping())
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_NOT_MAPPED, "The texture is not mapped", id);
        registry().set_map(id, std::nullopt);
        staging->unmap();
    });
}
