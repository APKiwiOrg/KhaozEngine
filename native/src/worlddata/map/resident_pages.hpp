#pragma once

#include "open_map.hpp"
#include "resident_records.hpp"

#include <cstddef>
#include <cstdint>
#include <memory>
#include <span>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

/// The pages that a one-file map would have in a folder, with the patches of the root in their cells.
struct resident_pages {
    surface_storage_index index;
    /// In the order of the directory of the index.
    std::vector<std::shared_ptr<const directory_content>> directories;
};

/// MapSurfaceTiledStore.BuildResidentIndex, made once for each generation. Null for a tiled map.
[[nodiscard]] std::variant<std::shared_ptr<const resident_pages>, refusal>
resident_pages_of(const map_picture& picture) noexcept;

/// Visits the rooms that a record is or belongs to.
template <typename Visit> void each_space(const topology_record& record, const Visit& visit) {
    if (std::holds_alternative<space_record>(record.value)) {
        visit(record.id);
    } else if (const auto* prism = std::get_if<prism_domain>(&record.value)) {
        visit(prism->space.id);
        visit(prism->parent.id);
    } else if (const auto* footprint = std::get_if<space_footprint>(&record.value)) {
        visit(footprint->space.id);
    } else if (const auto* portal = std::get_if<cave_portal>(&record.value)) {
        visit(portal->from_space.id);
        visit(portal->to_space.id);
    } else if (const auto* link = std::get_if<vertical_link>(&record.value)) {
        visit(link->upper_space.id);
        visit(link->lower_space.id);
    }
}

/// Everything that an index says about a patch out of the patch alone. Throws not_exact.
[[nodiscard]] surface_index_entry index_entry_of(const surface_patch_view& patch);
/// The same with the rooms of the patch and with the records of other patches that touch it, given by their places.
[[nodiscard]] surface_index_entry index_entry_of(const resident_records& records, std::size_t place,
                                                 std::span<const std::uint32_t> touching);

} // namespace khaoz::worlddata::map
