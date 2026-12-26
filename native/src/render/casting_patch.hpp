#pragma once

#include "asset_store.hpp"
#include "khaoz/khaoz_render.h"

namespace khaoz::render {

// A casting row of the packet whose batch and mesh are live in this record.
struct casting_patch {
    khaoz_render_foliage_draw row;
    foliage_batch_view batch;
    mesh_view mesh;

    [[nodiscard]] const khaoz_assets_foliage_patch& patch() const noexcept { return batch.patches[row.patch]; }
};

} // namespace khaoz::render
