#pragma once

#include <cstdint>
#include <optional>

namespace khaoz::render {

// Tells an outline which of its parts still have a mesh. A part without one draws nothing.
struct outline_mesh_lookup {
    const void* context{};
    std::optional<float> (*resolve_cutoff)(const void*, uint64_t mesh_key){};
    bool (*holds_skin)(const void*, uint64_t mesh_key) noexcept {};

    [[nodiscard]] std::optional<float> rigid_cutoff(uint64_t mesh_key) const {
        return resolve_cutoff == nullptr ? std::nullopt : resolve_cutoff(context, mesh_key);
    }
    [[nodiscard]] bool skin_lives(uint64_t mesh_key) const noexcept {
        return holds_skin != nullptr && holds_skin(context, mesh_key);
    }
};

} // namespace khaoz::render
