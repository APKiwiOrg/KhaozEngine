#include "texture_mapping.hpp"
#include "api.hpp"
#include "legacy.hpp"

namespace khaoz::metal {
using namespace gpu;
namespace {

constexpr auto read_mode = abi_u32(KHAOZ_GPU_MAP_READ);
constexpr auto write_mode = abi_u32(KHAOZ_GPU_MAP_WRITE);
constexpr auto read_write_mode = abi_u32(KHAOZ_GPU_MAP_READ_WRITE);

class staging_write_lease {
  public:
    staging_write_lease(std::mutex& state, const buffer_use& use) : state_(state), use_(use) {
        use_.target->texture_writes.push_back(&use_.window);
    }
    ~staging_write_lease() {
        const std::lock_guard lock(state_);
        std::erase(use_.target->texture_writes, &use_.window);
    }
    staging_write_lease(const staging_write_lease&) = delete;
    staging_write_lease& operator=(const staging_write_lease&) = delete;

  private:
    std::mutex& state_;
    const buffer_use& use_;
};

void clear_map(buffer& backing, khaoz_gpu_handle id) {
    backing.map.reset();
    registry().clear_map_if_live(id);
}

[[noreturn]] void refuse_texture_busy(const buffer_use& use, uint64_t sequence) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_TEXTURE_BUSY);
    details.subject = use.id;
    details.binding = static_cast<uint32_t>(use.window.offset);
    details.invalid_value = static_cast<uint32_t>(use.window.length);
    details.limit = sequence;
    throw refusal_error{KHAOZ_ERROR_FAULTED, details, "The Metal frame is using the staging texture"};
}

khaoz_gpu_texture_mapping map_texture(device& adapter, staging_target target, uint32_t mode,
                                      const std::shared_ptr<fence>& completion) {
    const auto layout = target.image.layout({0, 0});
    auto& backing = *target.image.readback;
    const buffer_use use{target.id, target.image.readback, {0, backing.logical_size}};
    uint64_t generation{};
    std::shared_ptr<submission> last_use;
    {
        const std::lock_guard lock(adapter.state());
        const auto metadata = registry().inspect(target.owner, use.id, KHAOZ_GPU_KIND_TEXTURE);
        require_map_closed(metadata.map_mode(), {use.id, mode});
        if (!backing.texture_writes.empty())
            require_map_closed(write_mode, {use.id, mode});

        const auto through = adapter.completed_value();
        // Metal memory stays mapped after a loss, so a map gives its address and waits for nothing.
        const bool lost = adapter.route().lost();
        if (mode != read_mode && !lost) {
            if (const auto prefix = adapter.protected_prefix(use))
                refuse_texture_busy(use, prefix->value);
        }
        last_use = adapter.conflicting_work(use);
        if (completion && !lost && (completion->target == 0 || completion->target > through || last_use))
            return {};

        generation = ++backing.map_generation;
        backing.map = mapping{mode, use.window};
        registry().set_map(use.id, mode);
    }

    try {
        if (!completion) {
            end_on_loss(target.owner, nullptr, [&] {
                if (mode == write_mode) {
                    adapter.flush_texture_setup();
                    adapter.wait_for(last_use);
                } else {
                    static_cast<void>(adapter.drain(wait_budget(infinite_wait)));
                }
            });
        }
        const std::lock_guard lock(adapter.state());
        registry().inspect(target.owner, use.id, KHAOZ_GPU_KIND_TEXTURE);
        if (!backing.map || backing.map_generation != generation)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_NOT_MAPPED, "The Metal texture map was revoked",
                   use.id);
        return {backing.contents, static_cast<uint32_t>(layout.row_pitch), static_cast<uint32_t>(layout.size)};
    } catch (...) {
        const std::lock_guard lock(adapter.state());
        if (backing.map && backing.map_generation == generation)
            clear_map(backing, use.id);
        throw;
    }
}

} // namespace

void write_staging_texture(device& adapter, staging_target target, const khaoz_gpu_texture_region& region,
                           const void* data, uint64_t row_bytes) {
    const auto layout = target.image.layout({region.mip_level, region.array_layer});
    const auto offset =
        layout.offset + region.y * layout.row_pitch + uint64_t{region.x} * target.image.staging_texel_bytes();
    const buffer_use use{target.id, target.image.readback, {offset, row_bytes, layout.row_pitch, region.height}};
    const auto reserve = [&] {
        const std::lock_guard lock(adapter.state());
        registry().inspect(target.owner, target.id, KHAOZ_GPU_KIND_TEXTURE);
        require_gpu_access(use);
        adapter.completed_value();
        if (const auto busy = adapter.conflicting_write(use))
            refuse_texture_busy(use, busy->value);
        return staging_write_lease(adapter.state(), use);
    };
    const auto reserved = reserve();
    const auto* source = static_cast<const std::byte*>(data);
    auto* destination = use.target->contents + offset;
    for (uint32_t row = 0; row < region.height; ++row)
        std::memcpy(destination + row * layout.row_pitch, source + row * row_bytes, row_bytes);
}

// The C ABI fixes the order of opaque handles and the mapping mode.
// NOLINTBEGIN(bugprone-easily-swappable-parameters)
khaoz_status legacy::texture_try_map(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_handle fence_id,
                                     uint32_t mode, khaoz_gpu_texture_mapping* output_map, khaoz_gpu_refusal* refusal) {
    clear_if_present(output_map);
    return with_device(owner, refusal, [&](auto& adapter) {
        auto& result = output(output_map);
        const auto metadata = registry().inspect(owner, id, KHAOZ_GPU_KIND_TEXTURE);
        if (!metadata.has(handle_flag::staging))
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_STAGING, "Only staging textures can be mapped", id);
        if (mode > read_write_mode || (fence_id != 0 && mode != read_mode))
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "Invalid Metal texture map mode",
                   id);
        const auto completion = fence_id == 0 ? nullptr : fence_for(owner, fence_id);
        require_map_closed(metadata.map_mode(), {id, mode});
        if (completion && completion->target == 0 && !adapter.route().lost())
            return;

        const auto target = texture_for(owner, id);
        result = map_texture(adapter, {owner, id, *target}, mode, completion);
        report_loss(owner, refusal);
    });
}

khaoz_status legacy::texture_unmap(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& adapter) {
        const auto target = texture_for(owner, id);
        if (!target->readback)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_STAGING, "Only staging textures can be unmapped", id);
        const std::lock_guard lock(adapter.state());
        registry().inspect(owner, id, KHAOZ_GPU_KIND_TEXTURE);
        if (!target->readback->map)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_NOT_MAPPED, "The Metal texture is not mapped", id);
        clear_map(*target->readback, id);
    });
}
// NOLINTEND(bugprone-easily-swappable-parameters)

} // namespace khaoz::metal
