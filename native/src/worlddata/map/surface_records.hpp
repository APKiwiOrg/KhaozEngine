#pragma once

#include "lattice_address.hpp"
#include "refusal.hpp"

#include <array>
#include <optional>
#include <span>
#include <variant>

namespace khaoz::worlddata::map {

struct lattice_vertex {
    std::string_view surface_id;
    lattice_address address;
};

struct surface_edge_ref {
    patch_key_view patch;
    lattice_vertex from;
    lattice_vertex to;
};

struct record_ref {
    std::string_view id;
    patch_key_view anchor;
};

struct vertex_pair {
    lattice_vertex first;
    lattice_vertex second;
};

struct surface_seam {
    surface_edge_ref first;
    surface_edge_ref second;
    std::span<const vertex_pair> pairs;
};

enum class chain_kind : std::uint8_t { surface_edge, authored };

struct chain_vertex {
    lattice_vertex vertex;
    std::optional<std::int32_t> height_units;
};

struct boundary_chain {
    chain_kind kind;
    std::optional<patch_key_view> source_patch;
    std::span<const chain_vertex> vertices;
};

enum class strip_facing : std::uint8_t { front, back, two_sided };

struct wall_strip {
    record_ref lower_chain;
    record_ref upper_chain;
    strip_facing facing;
    std::uint16_t material_id;
};

struct cave_portal {
    record_ref from_space;
    record_ref to_space;
    std::span<const lattice_vertex> interval;
    record_ref band_bottom;
    std::optional<record_ref> band_top;
};

struct horizontal_opening {
    patch_key_view patch;
    std::span<const std::int32_t> slot_cells;
};

struct vertical_link {
    record_ref upper_space;
    record_ref lower_space;
    std::span<const record_ref> openings;
    std::span<const record_ref> portals;
    std::span<const record_ref> geometry_owners;
};

/// The records that give a link its place, because it has none of its own.
[[nodiscard]] inline std::array<std::span<const record_ref>, 3> carriers_of(const vertical_link& link) noexcept {
    return {link.geometry_owners, link.openings, link.portals};
}

enum class space_kind : std::uint8_t { cave, exterior, room };
enum class boundary_side : std::uint8_t { front, back };

struct boundary_ref {
    record_ref record;
    boundary_side side;
};

struct space_record {
    space_kind kind;
    std::optional<record_ref> parent;
    std::optional<record_ref> alias_of;
    std::span<const std::string_view> domain_tags;
    std::span<const boundary_ref> walls;
    std::span<const boundary_ref> portals;
    std::span<const record_ref> links;
};

enum class bound_kind : std::uint8_t { support_floor, ceiling, horizontal_opening, open_top, legacy_exterior_v1 };

struct bound_ref {
    bound_kind kind;
    std::optional<std::string_view> surface_id;
    std::optional<record_ref> opening;
};

struct space_footprint {
    record_ref space;
    patch_key_view lattice;
    std::span<const std::int32_t> slot_cells;
    bound_ref lower;
    bound_ref upper;
};

struct lattice_unit {
    std::int32_t numerator;
    std::int32_t denominator;
};

enum class row_direction : std::uint8_t { positive_z, negative_z };

struct lattice_frame {
    lattice_unit cell_unit_metres;
    lattice_unit height_unit_metres;
    row_direction rows;
};

struct water_rect {
    std::int64_t min_x;
    std::int64_t min_z;
    std::int64_t max_x;
    std::int64_t max_z;
};

using water_ring = std::span<const lattice_address>;

struct water_domain {
    lattice_frame frame;
    std::span<const water_rect> rects;
    std::span<const water_ring> rings;
};

struct prism_domain {
    record_ref space;
    record_ref parent;
    std::optional<std::string_view> instance_id;
    std::optional<std::string_view> storey_id;
    water_domain footprint;
    float lower_y;
    float upper_y;
};

using record_payload = std::variant<surface_seam, boundary_chain, wall_strip, cave_portal, horizontal_opening,
                                    vertical_link, space_record, prism_domain, space_footprint>;

struct topology_record {
    std::string_view id;
    record_payload value;
};

/// Visits the records that give a wall or a link its place, because neither has one of its own.
template <typename Visit> void visit_carriers(const topology_record& record, const Visit& visit) {
    if (const auto* wall = std::get_if<wall_strip>(&record.value)) {
        visit(wall->lower_chain);
        visit(wall->upper_chain);
    } else if (const auto* link = std::get_if<vertical_link>(&record.value)) {
        for (const auto carriers : carriers_of(*link))
            for (const auto& carrier : carriers)
                visit(carrier);
    }
}

/// Visits the floor of each point and each cell of a shape.
template <typename Visit> void visit_shape_floors(const topology_record& record, const Visit& visit) {
    if (const auto* chain = std::get_if<boundary_chain>(&record.value)) {
        for (const auto& row : chain->vertices)
            visit(row.vertex.surface_id);
    } else if (const auto* seam = std::get_if<surface_seam>(&record.value)) {
        for (const auto* side : {&seam->first, &seam->second}) {
            visit(side->from.surface_id);
            visit(side->to.surface_id);
        }
    } else if (const auto* portal = std::get_if<cave_portal>(&record.value)) {
        for (const auto& vertex : portal->interval)
            visit(vertex.surface_id);
    } else if (const auto* footprint = std::get_if<space_footprint>(&record.value)) {
        visit(footprint->lattice.surface_id);
    } else if (const auto* opening = std::get_if<horizontal_opening>(&record.value)) {
        visit(opening->patch.surface_id);
    }
}

/// True when a record that is stored in the patch covers cells of that patch alone.
[[nodiscard]] inline bool covers_cells_of(patch_key_view patch, const topology_record& record) noexcept {
    if (const auto* footprint = std::get_if<space_footprint>(&record.value))
        return footprint->lattice == patch;
    const auto* opening = std::get_if<horizontal_opening>(&record.value);
    return opening && opening->patch == patch;
}

} // namespace khaoz::worlddata::map
