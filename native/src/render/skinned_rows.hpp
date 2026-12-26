#pragma once

#include "khaoz/khaoz_render.h"
#include "mesh_bounds.hpp"
#include "skin_deform.hpp"

#include <cstddef>
#include <optional>
#include <span>

namespace khaoz::render {

struct skinned_mesh_facts {
    uint32_t bone_count;
    float alpha_cutoff;
    mesh_shadow_bounds bounds;
    const rest_pose* rest{};
};

// Resolves a packet key to its mesh, or to nothing when the key is stale.
struct skinned_mesh_lookup {
    const void* context{};
    std::optional<skinned_mesh_facts> (*resolve)(const void*, uint64_t key) noexcept {};

    [[nodiscard]] std::optional<skinned_mesh_facts> operator()(uint64_t key) const noexcept {
        return resolve == nullptr ? std::nullopt : resolve(context, key);
    }
};

struct skinned_row_failure {
    khaoz_render_reason reason;
    uint32_t row;
    uint64_t expected;
    uint64_t actual;
};

[[nodiscard]] std::size_t skinned_row_count(std::span<const std::byte> rows) noexcept;
[[nodiscard]] khaoz_render_skinned_instance skinned_row(std::span<const std::byte> rows, std::size_t index) noexcept;
// Finds the first row whose bones do not fit its mesh or the palette, or whose skin no longer fits the buffer of its
// arm.
[[nodiscard]] std::optional<skinned_row_failure> check_skinned_rows(std::span<const std::byte> rows,
                                                                    std::size_t palette_bones,
                                                                    skinned_mesh_lookup meshes, bool on_cpu) noexcept;

} // namespace khaoz::render
