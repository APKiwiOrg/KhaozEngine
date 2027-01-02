#pragma once

#include "folder_pieces.hpp"
#include "held_piece.hpp"
#include "open_map.hpp"
#include "resource_transforms.hpp"
#include "scene_source.hpp"

#include <cstdint>
#include <memory>
#include <span>
#include <string>
#include <vector>

namespace khaoz::worlddata::map {

/// A patch of a square in the types of format 9.
struct folder_patch {
    folder_patch(square_place square, surface_patch content, std::string name)
        : home(square), patch(std::move(content)), id(std::move(name)) {}

    square_place home;
    surface_patch patch;
    std::string id;
    /// The length of its row, which is also that of its file in format 9.
    std::uint64_t source_bytes = 0;
    /// The row that a scene has for it, with its digest. The box of paint without a transform lies at its own lattice,
    /// also when the floor that it paints stands elsewhere.
    scene_resource resource;
    bool paint_without_transform = false;

    [[nodiscard]] patch_key_view key() const noexcept { return patch.data().key; }
};

/// The ground of one square, and the floors and transforms that stand in it.
struct square_ground {
    square_place place;
    std::vector<std::unique_ptr<const root_surface>> floor_rows;
    std::vector<map_surface> floors;
    std::unique_ptr<const root_block> transforms;
    std::unique_ptr<const root_block> storeys;
    /// In the order of their keys.
    std::vector<std::unique_ptr<const folder_patch>> patches;
    std::uint64_t bytes = 0;
    share_cost source_cost;

    [[nodiscard]] std::uint64_t retained_bytes() const noexcept { return bytes; }
};

[[nodiscard]] const standalone_transform* transform_in(const square_ground& ground, scene_dependency_key key) noexcept;

[[nodiscard]] square_ground decode_square_ground(square_place place, const things_piece* things,
                                                 const ground_piece* source, const row_form& form,
                                                 std::span<const map_surface> settings_floors, folder_budget& budget);

} // namespace khaoz::worlddata::map
