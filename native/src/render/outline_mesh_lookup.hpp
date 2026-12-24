#pragma once

#include "skinned_rows.hpp"

namespace khaoz::render {

// Tells an outline which of its parts still have a mesh. A part without one draws nothing.
struct outline_mesh_lookup {
    const void* context{};
    std::optional<float> (*resolve_cutoff)(const void*, uint64_t mesh_key){};
    skinned_mesh_lookup skins{};

    [[nodiscard]] std::optional<float> rigid_cutoff(uint64_t mesh_key) const {
        return resolve_cutoff == nullptr ? std::nullopt : resolve_cutoff(context, mesh_key);
    }
};

} // namespace khaoz::render
