#include "foliage_batches.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstring>
#include <utility>

namespace khaoz::render {
namespace {

constexpr uint32_t patch_flags = KHAOZ_ASSETS_FOLIAGE_CASTS_SHADOWS | KHAOZ_ASSETS_FOLIAGE_CUSTOM_MOTION;

void require_finite(float value, khaoz_assets_field field) {
    require_field(std::isfinite(value), field, 0, std::bit_cast<uint32_t>(value));
}

void require_placement(const khaoz_assets_foliage_batch_desc& desc) {
    constexpr uint32_t known = KHAOZ_ASSETS_FOLIAGE_ANCHORED;
    require_field((desc.flags & ~known) == 0, KHAOZ_ASSETS_FLAGS, known, desc.flags);
    require_field(desc.reserved == 0, KHAOZ_ASSETS_RESERVED, 0, desc.reserved);
    if ((desc.flags & KHAOZ_ASSETS_FOLIAGE_ANCHORED) == 0)
        for (const auto axis : desc.anchor)
            require_field(axis == 0, KHAOZ_ASSETS_ANCHOR, 0, static_cast<uint64_t>(axis));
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

void require_batch(const khaoz_assets_foliage_batch_desc& desc, stream_source source) {
    require_field(desc.instance_count != 0, KHAOZ_ASSETS_INSTANCE_COUNT, 1, desc.instance_count);
    require_stream(desc.instances, desc.instance_bytes,
                   uint64_t{desc.instance_count} * KHAOZ_ASSETS_FOLIAGE_INSTANCE_BYTES, KHAOZ_ASSETS_INSTANCES,
                   KHAOZ_ASSETS_INSTANCE_BYTES, source);
    require_placement(desc);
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
}

foliage_plants plants_of(const khaoz_assets_foliage_batch_desc& desc) {
    const std::span patches{desc.patches, desc.patch_count};
    return {{patches.begin(), patches.end()}, foliage_rest_pose{patches}, nullptr};
}

} // namespace

void foliage_plants::add(uint64_t offset, std::span<const std::byte> instances) {
    for (std::size_t lane = 0; lane < instances.size(); lane += sizeof(float)) {
        float value{};
        std::memcpy(&value, &instances[lane], sizeof(value));
        require_finite(value, KHAOZ_ASSETS_INSTANCES);
    }
    rest.add(patches, offset, instances);
}

void foliage_plants::abandon() noexcept {
    if (anchor == nullptr)
        return;
    anchor->set.abandon();
    anchor->block.abandon();
}

std::unique_ptr<foliage_anchor> foliage_batch_store::make_anchor(const khaoz_assets_foliage_batch_desc& desc) {
    if ((desc.flags & KHAOZ_ASSETS_FOLIAGE_ANCHORED) == 0)
        return nullptr;
    // The reflection of every program names both stages for a binding.
    if (anchor_layout_.borrow().id() == 0)
        anchor_layout_ = gpu_.create_layout(std::array{gfx::layout_element{
            gfx::resource_kind::uniform_buffer, gfx::shader_stage::vertex | gfx::shader_stage::fragment}});
    auto result = std::make_unique<foliage_anchor>();
    auto& anchor = *result;
    std::ranges::copy(desc.anchor, anchor.position.begin());
    anchor.block = gpu_.create_buffer(sizeof(foliage_anchor_block), gfx::buffer_usage::uniform);
    anchor.set =
        gpu_.create_set(anchor_layout_.borrow(),
                        std::array{gfx::resource_binding{anchor.block.borrow().id(), 0,
                                                         static_cast<uint32_t>(sizeof(foliage_anchor_block))}});
    return result;
}

foliage_plants foliage_batch_store::begin(const khaoz_assets_foliage_batch_desc& desc) {
    require_batch(desc, stream_source::staged);
    auto plants = plants_of(desc);
    plants.anchor = make_anchor(desc);
    return plants;
}

resource_token foliage_batch_store::create(const khaoz_assets_foliage_batch_desc& desc) {
    // The device comes last, or its refusal would hide a mistake of the caller.
    require_batch(desc, stream_source::descriptor);
    require_field(desc.caller_key != 0, KHAOZ_ASSETS_CALLER_KEY, 1, desc.caller_key);
    require_free(desc.caller_key);
    auto plants = plants_of(desc);
    const auto bytes = byte_span(desc.instances, desc.instance_bytes);
    plants.add(0, bytes);
    plants.anchor = make_anchor(desc);
    const auto token = next_asset_token(KHAOZ_ASSETS_FOLIAGE_BATCH);
    auto instances = gpu_.create_buffer(desc.instance_bytes, gfx::buffer_usage::vertex);
    gpu_.upload_buffer(instances.borrow(), 0, bytes);
    publish(token, {.caller_key = desc.caller_key, .instance_bytes = desc.instance_bytes, .counted = false}, instances,
            plants);
    return token;
}

void foliage_batch_store::publish(resource_token token, const publication& batch, buffer_owner& instances,
                                  foliage_plants& plants) {
    require_free(batch.caller_key);
    const auto held = keys_.try_emplace(batch.caller_key, key_name{token, take_asset_generation()}).first;
    try {
        batches_.try_emplace(token);
    } catch (...) {
        keys_.erase(held);
        throw;
    }
    batches_.at(token) =
        entry{std::move(instances), std::move(plants), batch.caller_key, batch.instance_bytes, batch.counted};
}

void foliage_batch_store::require_free(uint64_t caller_key) const {
    if (keys_.contains(caller_key))
        throw asset_failure{KHAOZ_ERROR_INVALID_ARGUMENT,
                            KHAOZ_ASSETS_REASON_DUPLICATE_KEY,
                            "The caller key already names a live foliage batch",
                            {0, caller_key}};
}

void foliage_batch_store::forget_key(const entry& batch, resource_token token) {
    const auto found = keys_.find(batch.caller_key);
    if (found != keys_.end() && found->second.token == token)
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
    if (found == keys_.end())
        return {};
    auto named = batch(found->second.token);
    named.given = found->second.given;
    return named;
}

foliage_batch_view foliage_batch_store::batch(resource_token token) const noexcept {
    const auto found = batches_.find(token);
    if (found == batches_.end())
        return {};
    const auto& plants = found->second.plants;
    return {token, found->second.instances.borrow(), plants.patches, &plants.rest, plants.anchor.get(), 0};
}

uint32_t foliage_batch_store::instance_bytes(resource_token token) const {
    return require_entry(batches_, token, KHAOZ_ASSETS_FOLIAGE_BATCH)->second.instance_bytes;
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
    for (auto& [_, batch] : batches_) {
        batch.instances.abandon();
        batch.plants.abandon();
    }
    anchor_layout_.abandon();
}

void foliage_batch_store::clear() noexcept {
    keys_.clear();
    batches_.clear();
}

} // namespace khaoz::render
