#pragma once

#include "map_root.hpp"
#include "prefab_records.hpp"
#include "water_block.hpp"

#include <memory>
#include <optional>
#include <span>

namespace khaoz::worlddata::map {

struct map_tile_lists;
struct map_tile_placement;

struct effective_authored_patch {
    const surface_patch* patch;
    std::optional<digest256> digest;
};

struct effective_authored_geometry {
    std::optional<std::span<const root_surface>> surfaces;
    std::optional<std::span<const effective_authored_patch>> patches;
};

/// An absent list borrows the root list. An empty list selects no rows.
struct effective_authored_rows {
    std::optional<std::span<const prefab_placement>> placements;
    std::optional<std::span<const prefab_instance>> instances;
    std::optional<std::span<const prefab_attachment_transfer>> attachments;
    std::optional<std::span<const standalone_transform>> transforms;
    std::optional<std::span<const prefab_reference>> roofs;
    std::shared_ptr<const void> backing;
    effective_authored_geometry geometry;
    std::optional<std::span<const prefab_binding_transfer>> transfers;
    std::optional<std::span<const prefab_roof_link>> roof_links;
    std::optional<std::span<const prefab_roof_group>> roof_groups;
    std::optional<std::span<const prefab_light>> lights;
    std::optional<std::span<const prefab_marker>> markers;
    std::optional<std::span<const prefab_storey>> storeys;
    std::optional<std::span<const water_medium>> water_media;
    std::optional<std::span<const water_body>> water_bodies;
};

/// Retains the authored overrides and fills the defaults that the root already exposes as typed spans.
[[nodiscard]] effective_authored_rows effective_root_defaults(const map_root& root,
                                                              effective_authored_rows input) noexcept;

/// Converts a tile placement while borrowing its text from the retained tile.
[[nodiscard]] prefab_placement effective_placement(const map_tile_lists& lists, const map_tile_placement& item);

} // namespace khaoz::worlddata::map
