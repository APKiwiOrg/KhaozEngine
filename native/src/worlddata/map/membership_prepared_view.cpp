#include "membership_prepared_view.hpp"

#include "common/fp_scope.hpp"
#include "membership_byte_sizes.hpp"

#include "map_text.hpp"
#include "membership_point_kernel.hpp"
#include "space_geometry.hpp"

#include <algorithm>
#include <cstdint>
#include <new>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {

static_assert(!membership_byte_sizes::release_container_layout ||
              sizeof(membership_footprint) <= membership_byte_sizes::footprint);
static_assert(!membership_byte_sizes::release_container_layout ||
              sizeof(membership_prepared_portal) <= membership_byte_sizes::portal);
static_assert(!membership_byte_sizes::release_container_layout ||
              sizeof(membership_prepared_prism) <= membership_byte_sizes::prism);

static_assert(sizeof(membership_part) <= membership_byte_sizes::membership_part);
static_assert(sizeof(std::uint8_t) <= membership_byte_sizes::membership_flag);
static_assert(membership_point_cuts::bytes_per_space <= membership_byte_sizes::point_cut_space);

static_assert(sizeof(membership_patch_demand) <= membership_byte_sizes::patch_demand);
static_assert(!membership_byte_sizes::release_container_layout ||
              sizeof(membership_bound_demand) <= membership_byte_sizes::bound_demand);
static_assert(sizeof(membership_cell_demand) <= membership_byte_sizes::cell_demand);
static_assert(!membership_byte_sizes::release_container_layout ||
              sizeof(membership_ring_storage) <= membership_byte_sizes::ring);
static_assert(sizeof(exact_xz) <= membership_byte_sizes::exact_xz);
static_assert(sizeof(membership_polygon_edge) <= membership_byte_sizes::polygon_edge);
namespace {

using enum membership_prepare_status;
const membership_prepare_failure bad{invalid, {}};
const membership_prepare_failure capacity{capacity_exceeded, {}};
const membership_prepare_failure precision{not_representable, {}};

template <typename T>
bool reserve_items(std::vector<T>& into, std::size_t count, std::size_t stride, membership_prepare_limits& limits) {
    if (!reserve_membership_bytes(count, stride, limits.bytes, limits.byte_refusal))
        return false;
    into.reserve(count);
    return true;
}

std::optional<membership_room_failure> unresolved_rooms(const membership_space_index& spaces,
                                                        std::span<const topology_record* const> records,
                                                        membership_prepare_limits limits) {
    for (const auto* row : records) {
        const auto* footprint = row == nullptr ? nullptr : std::get_if<space_footprint>(&row->value);
        if (footprint != nullptr) {
            const auto index = spaces.find(footprint->space.id);
            if (index != no_space && std::get<space_record>(spaces[index].record->value).kind == space_kind::room)
                return membership_room_failure::footprint;
        }
    }
    if (limits.byte_refusal != nullptr && !reserve_membership_bytes(spaces.spaces().size(), membership_byte_sizes::rank,
                                                                    limits.bytes, limits.byte_refusal))
        return std::nullopt;
    std::vector<std::size_t> counts(spaces.spaces().size());
    for (const auto* row : records) {
        const auto* prism = row == nullptr ? nullptr : std::get_if<prism_domain>(&row->value);
        if (prism != nullptr)
            if (const auto space = spaces.find(prism->space.id); space != no_space)
                ++counts[space];
    }
    for (std::size_t i = 0; i < counts.size(); ++i) {
        const auto& record = std::get<space_record>(spaces[i].record->value);
        if (record.kind == space_kind::room && !record.alias_of && counts[i] != 1)
            return membership_room_failure::prism_count;
    }
    return membership_room_failure::none;
}

} // namespace

membership_prepared_view::membership_prepared_view(const map_effective_view& view, membership_record_index records,
                                                   membership_space_index spaces, membership_cells cells) noexcept
    : source_(&view), records_(std::move(records)), spaces_(std::move(spaces)), cells_(std::move(cells)) {}

bool membership_prepared_prism::contains(const fp::FpScope& scope, exact_xz point) const noexcept {
    return std::ranges::any_of(pieces, [&](const auto& piece) { return piece.polygon.contains(scope, point); });
}

std::variant<membership_prepared_view, membership_prepare_failure>
membership_prepared_view::build(const map_effective_view& view, membership_prepare_limits limits,
                                bool scene_complete) try {
    const fp::FpScope scope;
    auto measured = membership_preparation::measure(view, limits, scene_complete);
    if (const auto* failure = std::get_if<membership_prepare_failure>(&measured))
        return *failure;
    auto& preparation = std::get<membership_preparation>(measured);
    if (const auto failure = preparation.preflight(scope))
        return *failure;
    if (const auto failure = preparation.plan())
        return *failure;
    return std::move(preparation).finish(scope);
} catch (const std::bad_alloc&) {
    return membership_prepare_failure{capacity_exceeded, space_refusal{refusal_reason::out_of_memory}};
} catch (const std::length_error&) {
    return capacity;
}

membership_preparation::membership_preparation(const map_effective_view& view, membership_record_index records,
                                               membership_space_index spaces, membership_inventory inventory,
                                               membership_prepare_limits limits)
    : source_(&view), records_(std::move(records)), spaces_(std::move(spaces)), inventory_(std::move(inventory)),
      limits_(limits) {}

std::variant<membership_preparation, membership_prepare_failure>
membership_preparation::measure(const map_effective_view& view, membership_prepare_limits limits, bool scene_complete,
                                measurement mode) {
    if (!scene_complete || !view.witness.complete || view.status != space_acquire_status::complete)
        return bad;
    auto record_result = membership_record_index::build(view, limits.bytes);
    if (const auto* failure = std::get_if<membership_prepare_failure>(&record_result))
        return *failure;
    auto record_index = std::get<membership_record_index>(std::move(record_result));
    auto indexed_view = record_index.bind(view);
    membership_space_index spaces(indexed_view, record_index.witness_order());
    auto measured = measure_membership(indexed_view, record_index.witness_order(), spaces, limits);
    if (const auto* failure = std::get_if<membership_prepare_failure>(&measured))
        return *failure;
    auto& inventory = std::get<membership_inventory>(measured);
    if (mode == measurement::membership && !inventory.query_refusal) {
        namespace charge = membership_byte_sizes;
        constexpr auto part_bytes = 2 * charge::membership_part + charge::rank + charge::membership_flag;
        const auto walked = view.has_effective_context || inventory.prisms != 0 ? charge::rank : 0;
        const auto cuts = inventory.prisms != 0 && inventory.parts > max_direct_cut_parts ? charge::point_cut_space : 0;
        const auto spans =
            std::ranges::any_of(view.surfaces, [](const auto& surface) { return surface.indoor.has_value(); })
                ? charge::rank
                : 0;
        if (!reserve_membership_bytes(inventory.prisms, charge::membership_flag, limits.bytes) ||
            !reserve_membership_bytes(inventory.parts, part_bytes, limits.bytes) ||
            (walked + cuts + spans != 0 &&
             !reserve_membership_bytes(spaces.spaces().size(), walked + cuts + spans, limits.bytes)))
            return capacity;
    }
    return membership_preparation(view, std::move(record_index), std::move(spaces), std::move(inventory), limits);
}

std::optional<membership_prepare_failure> membership_preparation::preflight(const fp::FpScope& scope) const {
    if (inventory_.preflight_faces > limits_.faces) {
        const membership_count_refusal refusal{"MaxPreparedFaces",
                                               static_cast<std::int64_t>(inventory_.preflight_faces),
                                               static_cast<std::int64_t>(limits_.faces)};
        return membership_prepare_failure{capacity_exceeded, refusal.finding()};
    }
    return preflight_membership(scope, records_.bind(*source_), records(), spaces_, inventory_);
}

std::optional<membership_prepare_failure>
membership_preparation::preflight_geometry(const fp::FpScope& scope, membership_prepare_limits workspace) const {
    return preflight_membership_geometry(scope, records_.bind(*source_), records(), spaces_, inventory_, workspace);
}

void membership_preparation::admit_scene_bytes(std::size_t bytes, membership_byte_refusal& refusal) noexcept {
    limits_.bytes = bytes;
    limits_.byte_refusal = &refusal;
}

std::optional<membership_prepare_failure> membership_preparation::plan(membership_demand_counts* counts) {
    if (inventory_.query_refusal)
        return std::nullopt;
    auto planned =
        plan_membership_demands(records_.bind(*source_), records(), limits_.bytes, counts, limits_.byte_refusal);
    if (const auto* failure = std::get_if<membership_prepare_failure>(&planned))
        return *failure;
    demands_ = std::get<membership_demands>(std::move(planned));
    if (limits_.byte_refusal != nullptr)
        limits_.bytes -= demands_.retained_bytes();
    return std::nullopt;
}

std::variant<membership_prepared_view, membership_prepare_failure>
membership_preparation::finish(const fp::FpScope& scope, membership_face_allowance* faces,
                               membership_geometry_counts* counts, std::size_t* remaining_bytes) && {
    if (inventory_.query_refusal) {
        const auto rooms = unresolved_rooms(spaces_, records(), limits_);
        if (!rooms)
            return capacity;
        membership_prepared_view result(*source_, std::move(records_), std::move(spaces_), {});
        result.query_limited_ = true;
        result.parts_or_prism_count_ = inventory_.prisms;
        result.prism_vertices_ = inventory_.prism_vertices;
        result.room_failure_ = *rooms;
        if (remaining_bytes != nullptr)
            *remaining_bytes = limits_.bytes;
        return result;
    }

    auto indexed_view = records_.bind(*source_);
    if (limits_.byte_refusal == nullptr && faces != nullptr && demands_.extra_faces != 0)
        if (const auto failure = faces->reserve(demands_.extra_faces))
            return *failure;
    auto built_cells = membership_cells::build(scope, indexed_view, inventory_, demands_, limits_, faces, counts);
    if (const auto* failure = std::get_if<membership_prepare_failure>(&built_cells))
        return *failure;
    membership_prepared_view result(*source_, std::move(records_), std::move(spaces_),
                                    std::get<membership_cells>(std::move(built_cells)));
    indexed_view = result.indexed_view();
    const auto witness_order = result.records_.witness_order();
    auto available = result.cells_.remaining();
    available.byte_refusal = limits_.byte_refusal;
    const auto ordered_bytes = witness_order.size() * membership_byte_sizes::rank;
    if (available.byte_refusal != nullptr &&
        !reserve_membership_bytes(ordered_bytes, 1, available.bytes, available.byte_refusal))
        return capacity;
    std::vector<const topology_record*> ordered(witness_order.begin(), witness_order.end());
    std::ranges::sort(ordered, ordinal_less{}, &topology_record::id);
    std::ranges::sort(demands_.bounds, ordinal_less{}, [](const auto& row) { return row.footprint->id; });

    auto openings =
        prepare_openings(scope, indexed_view, ordered, inventory_, demands_, result.cells_, available, faces, counts);
    if (const auto* failure = std::get_if<membership_prepare_failure>(&openings))
        return *failure;
    result.openings_ = std::get<std::vector<membership_opening>>(std::move(openings));
    const auto portals = static_cast<std::size_t>(std::ranges::count_if(
        ordered, [](const topology_record* record) { return std::holds_alternative<cave_portal>(record->value); }));
    if (!reserve_items(result.footprints_, inventory_.footprints, membership_byte_sizes::footprint, available) ||
        !reserve_items(result.portals_, portals, membership_byte_sizes::portal, available) ||
        !reserve_items(result.prisms_, inventory_.prisms, membership_byte_sizes::prism, available))
        return capacity;
    {
        membership_ceiling_marks marks;
        marks.validated = inventory_.patches;
        for (const auto& footprint : demands_.bounds) {
            auto built = prepare_footprint(scope, indexed_view, footprint, result.cells_, result.openings_, marks,
                                           available.bytes, available.byte_refusal, counts);
            if (const auto* failure = std::get_if<membership_prepare_failure>(&built))
                return *failure;
            result.footprints_.push_back(std::get<membership_footprint>(std::move(built)));
        }
        available.bytes += marks.stamps.size() * membership_byte_sizes::rank;
    }
    if (portals != 0) {
        constexpr auto node_bytes = membership_byte_sizes::band_entry + membership_byte_sizes::tree_links;
        if (available.byte_refusal != nullptr &&
            !reserve_membership_bytes(1, node_bytes, available.bytes, available.byte_refusal))
            return capacity;
        membership_portal_bands bands;
        for (const auto* row : ordered)
            if (std::holds_alternative<cave_portal>(row->value)) {
                auto built = prepare_portal(scope, indexed_view, *row, demands_.prisms, bands, inventory_,
                                            result.cells_, available.bytes, available.byte_refusal, counts);
                if (const auto* failure = std::get_if<membership_prepare_failure>(&built))
                    return *failure;
                result.portals_.push_back(std::get<membership_prepared_portal>(std::move(built)));
            }
        if (available.byte_refusal != nullptr)
            available.bytes += (bands.size() + 1) * node_bytes;
    }
    for (const auto* row : ordered) {
        const auto* prism = std::get_if<prism_domain>(&row->value);
        if (prism == nullptr)
            continue;
        const auto space = result.spaces_.find(prism->space.id), parent = result.spaces_.find(prism->parent.id);
        membership_prepared_prism built{row, space, result.spaces_[space].owner, result.spaces_[parent].owner, {},
                                        {},  {}};
        const auto* witness = indexed_view.record_witness(row->id);
        const auto pose = witness == nullptr ? std::nullopt : pose_for(witness->pose);
        const auto heights = placed_prism_heights(scope, *prism, pose_ptr(pose));
        const auto* interval = prepared_geometry_value(heights);
        if (interval == nullptr)
            return precision;
        built.lower = interval->first;
        built.upper = interval->second;
        auto rings = prepare_prism_rings(scope, prism->footprint, available.bytes, false, pose_ptr(pose),
                                         available.byte_refusal);
        if (const auto* failure = std::get_if<membership_prepare_failure>(&rings))
            return *failure;
        built.pieces = std::get<std::vector<membership_ring_storage>>(std::move(rings));
        for (const auto& ring : built.pieces) {
            available.bytes -= membership_byte_sizes::ring + ring.vertices.size() * membership_byte_sizes::exact_xz +
                               ring.edges.size() * membership_byte_sizes::polygon_edge + ring.coefficients.size();
            if (counts != nullptr)
                counts->polygon_corners += ring.vertices.size();
        }
        if (counts != nullptr)
            counts->polygons += built.pieces.size();
        result.prisms_.push_back(std::move(built));
    }
    result.parts_or_prism_count_ = inventory_.parts;
    result.prism_vertices_ = inventory_.prism_vertices;
    const auto rooms = unresolved_rooms(result.spaces_, witness_order, available);
    if (!rooms)
        return capacity;
    result.room_failure_ = *rooms;
    if (remaining_bytes != nullptr)
        *remaining_bytes = available.bytes + (available.byte_refusal == nullptr ? 0 : ordered_bytes);
    return result;
}

} // namespace khaoz::worlddata::map
