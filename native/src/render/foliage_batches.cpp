#include "foliage_batches.hpp"

#include "asset_checks.hpp"

#include <array>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstring>
#include <span>
#include <utility>

namespace khaoz::render {
namespace {

constexpr uint32_t instance_floats = KHAOZ_ASSETS_FOLIAGE_INSTANCE_BYTES / sizeof(float);
constexpr uint32_t patch_flags = KHAOZ_ASSETS_FOLIAGE_CASTS_SHADOWS | KHAOZ_ASSETS_FOLIAGE_CUSTOM_MOTION;

void require_finite(float value, khaoz_assets_field field) {
    require_field(std::isfinite(value), field, 0, std::bit_cast<uint32_t>(value));
}

void require_instances(const khaoz_assets_foliage_batch_desc& desc) {
    require_field(desc.instance_count != 0, KHAOZ_ASSETS_INSTANCE_COUNT, 1, desc.instance_count);
    require_stream(desc.instances, desc.instance_bytes,
                   uint64_t{desc.instance_count} * KHAOZ_ASSETS_FOLIAGE_INSTANCE_BYTES, KHAOZ_ASSETS_INSTANCES,
                   KHAOZ_ASSETS_INSTANCE_BYTES);
    const auto* bytes = static_cast<const std::byte*>(desc.instances);
    for (std::size_t index = 0; index < desc.instance_count; ++index) {
        std::array<float, instance_floats> values{};
        std::memcpy(values.data(), bytes + index * sizeof(values), sizeof(values));
        for (const float value : values)
            require_finite(value, KHAOZ_ASSETS_INSTANCES);
    }
}

void require_patch(const khaoz_assets_foliage_patch& patch, uint32_t instance_count) {
    require_field(patch.mesh_key != 0, KHAOZ_ASSETS_PATCH_MESH, 1, patch.mesh_key);
    require_field(patch.instance_count != 0, KHAOZ_ASSETS_PATCH_RANGE, 1, patch.instance_count);
    const auto end = uint64_t{patch.first_instance} + patch.instance_count;
    require_field(end <= instance_count, KHAOZ_ASSETS_PATCH_RANGE, instance_count, end);
    require_field((patch.flags & ~patch_flags) == 0, KHAOZ_ASSETS_PATCH_FLAGS, patch_flags, patch.flags);
    const std::array heights{patch.max_height, patch.lean_height, patch.shiver_height, patch.wind_scale_height};
    for (const std::span<const float> lanes :
         {std::span<const float>{patch.bounds_min}, std::span<const float>{patch.bounds_max},
          std::span<const float>{patch.root_min}, std::span<const float>{patch.root_max},
          std::span<const float>{heights}})
        for (const float value : lanes)
            require_finite(value, KHAOZ_ASSETS_PATCH_VALUE);
}

} // namespace

resource_token foliage_batch_store::create(const khaoz_assets_foliage_batch_desc& desc) {
    require_instances(desc);
    require_field(desc.patch_count != 0, KHAOZ_ASSETS_PATCH_COUNT, 1, desc.patch_count);
    require_stream(desc.patches, desc.patch_bytes, uint64_t{desc.patch_count} * sizeof(khaoz_assets_foliage_patch),
                   KHAOZ_ASSETS_PATCHES, KHAOZ_ASSETS_PATCH_BYTES);
    const std::span patches{desc.patches, desc.patch_count};
    uint64_t casting_end = 0;
    for (const auto& patch : patches) {
        require_patch(patch, desc.instance_count);
        if (!casts_shadow(patch))
            continue;
        require_field(patch.first_instance >= casting_end, KHAOZ_ASSETS_PATCH_RANGE, casting_end, patch.first_instance);
        casting_end = uint64_t{patch.first_instance} + patch.instance_count;
    }
    require_field(desc.caller_key != 0, KHAOZ_ASSETS_CALLER_KEY, 1, desc.caller_key);
    const auto token = next_asset_token(KHAOZ_ASSETS_FOLIAGE_BATCH);
    const auto [held, inserted] = keys_.try_emplace(desc.caller_key, token);
    if (!inserted)
        throw asset_failure{KHAOZ_ERROR_INVALID_ARGUMENT,
                            KHAOZ_ASSETS_REASON_DUPLICATE_KEY,
                            "The caller key already names a live foliage batch",
                            {0, desc.caller_key}};
    try {
        const auto bytes = byte_span(desc.instances, desc.instance_bytes);
        foliage_rest_pose rest{patches, bytes};
        auto instances = gpu_.create_buffer(desc.instance_bytes, gfx::buffer_usage::vertex);
        gpu_.upload_buffer(instances.borrow(), 0, bytes);
        batches_.emplace(token, entry{std::move(instances),
                                      {patches.begin(), patches.end()},
                                      std::move(rest),
                                      desc.caller_key,
                                      desc.instance_bytes});
    } catch (...) {
        keys_.erase(held);
        throw;
    }
    return token;
}

void foliage_batch_store::forget_key(const entry& batch, resource_token token) {
    const auto found = keys_.find(batch.caller_key);
    if (found != keys_.end() && found->second == token)
        keys_.erase(found);
}

void foliage_batch_store::unpublish(resource_token token) {
    forget_key(require_entry(batches_, token, KHAOZ_ASSETS_FOLIAGE_BATCH)->second, token);
}

void foliage_batch_store::release(resource_token token) {
    const auto found = require_live_entry(token, batches_);
    found->second.instances.reset();
    forget_key(found->second, token);
    batches_.erase(found);
}

foliage_batch_lookup foliage_batch_store::lookup() const noexcept {
    return {this, [](const void* store, uint64_t key) noexcept {
                return static_cast<const foliage_batch_store*>(store)->published(key);
            }};
}

foliage_batch_view foliage_batch_store::published(uint64_t caller_key) const noexcept {
    const auto found = keys_.find(caller_key);
    return found == keys_.end() ? foliage_batch_view{} : batch(found->second);
}

foliage_batch_view foliage_batch_store::batch(resource_token token) const noexcept {
    const auto found = batches_.find(token);
    if (found == batches_.end())
        return {};
    return {token, found->second.instances.borrow(), found->second.patches, &found->second.rest};
}

uint32_t foliage_batch_store::unclaimed_upload(resource_token token) const noexcept {
    const auto found = batches_.find(token);
    return found == batches_.end() || found->second.claimed ? 0 : found->second.instance_bytes;
}

void foliage_batch_store::set_claimed(resource_token token, bool claimed) noexcept {
    if (const auto found = batches_.find(token); found != batches_.end())
        found->second.claimed = claimed;
}

void foliage_batch_store::abandon() noexcept {
    for (auto& [_, batch] : batches_)
        batch.instances.abandon();
}

void foliage_batch_store::clear() noexcept {
    keys_.clear();
    batches_.clear();
}

} // namespace khaoz::render
