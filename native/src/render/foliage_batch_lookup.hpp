#pragma once

#include "foliage_rest_pose.hpp"
#include "gfx/types.hpp"
#include "khaoz/khaoz_assets.h"

#include <span>

namespace khaoz::render {

struct foliage_anchor;

struct foliage_batch_view {
    khaoz_render_resource_token token{};
    gfx::buffer_handle instances;
    std::span<const khaoz_assets_foliage_patch> patches;
    const foliage_rest_pose* rest{};
    foliage_anchor* anchor{}; // Null for plants that stand in the world.
    uint64_t given{};         // When the batch took its key.
};

// Resolves a packet key to the live batch, or to no token when the key is stale.
struct foliage_batch_lookup {
    const void* context{};
    foliage_batch_view (*resolve)(const void*, uint64_t key) noexcept {};

    [[nodiscard]] foliage_batch_view operator()(uint64_t key) const noexcept {
        return resolve == nullptr ? foliage_batch_view{} : resolve(context, key);
    }
};

} // namespace khaoz::render
