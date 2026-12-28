#include "membership_prepared_view.hpp"
#include "common/fp_scope.hpp"

#include "map_text.hpp"
#include "membership_point_kernel.hpp"
#include "space_geometry.hpp"

#include <algorithm>
#include <new>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using enum membership_prepare_status;
const membership_prepare_failure bad{invalid, {}};
const membership_prepare_failure capacity{capacity_exceeded, {}};
const membership_prepare_failure precision{not_representable, {}};

template <typename T> bool reserve_items(std::vector<T>& into, std::size_t count, std::size_t& bytes) {
    if (count > bytes / sizeof(T))
        return false;
    bytes -= count * sizeof(T);
    into.reserve(count);
    return true;
}

membership_room_failure unresolved_rooms(const membership_space_index& spaces,
                                         std::span<const membership_footprint> footprints,
                                         std::span<const membership_prepared_prism> prisms) {
    for (const auto& footprint : footprints) {
        const auto& record = std::get<space_footprint>(footprint.record->value);
        const auto index = spaces.find(record.space.id);
        if (index != no_space && std::get<space_record>(spaces[index].record->value).kind == space_kind::room)
            return membership_room_failure::footprint;
    }
    std::vector<std::size_t> counts(spaces.spaces().size());
    for (const auto& prism : prisms)
        ++counts[prism.space];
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
    return capacity;
} catch (const std::length_error&) {
    return capacity;
}

membership_preparation::membership_preparation(const map_effective_view& view, membership_record_index records,
                                               membership_space_index spaces, membership_inventory inventory,
                                               membership_prepare_limits limits)
    : source_(&view), records_(std::move(records)), spaces_(std::move(spaces)), inventory_(std::move(inventory)),
      limits_(limits) {}

std::variant<membership_preparation, membership_prepare_failure>
membership_preparation::measure(const map_effective_view& view, membership_prepare_limits limits, bool scene_complete) {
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
    if (inventory.prisms > limits.bytes ||
        inventory.parts > (limits.bytes - inventory.prisms) / membership_point_work::bytes_per_part())
        return capacity;
    limits.bytes -= inventory.prisms + inventory.parts * membership_point_work::bytes_per_part();
    return membership_preparation(view, std::move(record_index), std::move(spaces), std::move(inventory), limits);
}

std::optional<membership_prepare_failure> membership_preparation::preflight(const fp::FpScope& scope) const {
    return preflight_membership(scope, records_.bind(*source_), records(), spaces_, inventory_);
}

std::optional<membership_prepare_failure> membership_preparation::plan(membership_demand_counts* counts) {
    auto planned = plan_membership_demands(records_.bind(*source_), records(), limits_.bytes, counts);
    if (const auto* failure = std::get_if<membership_prepare_failure>(&planned))
        return *failure;
    demands_ = std::get<membership_demands>(std::move(planned));
    return std::nullopt;
}

std::variant<membership_prepared_view, membership_prepare_failure>
membership_preparation::finish(const fp::FpScope& scope, membership_face_allowance* faces) && {
    auto indexed_view = records_.bind(*source_);
    if (faces != nullptr && demands_.extra_faces != 0)
        if (const auto failure = faces->reserve(demands_.extra_faces))
            return *failure;
    auto built_cells = membership_cells::build(scope, indexed_view, inventory_, demands_, limits_, faces);
    if (const auto* failure = std::get_if<membership_prepare_failure>(&built_cells))
        return *failure;
    membership_prepared_view result(*source_, std::move(records_), std::move(spaces_),
                                    std::get<membership_cells>(std::move(built_cells)));
    indexed_view = result.indexed_view();
    const auto witness_order = result.records_.witness_order();
    std::vector<const topology_record*> ordered(witness_order.begin(), witness_order.end());
    std::ranges::sort(ordered, ordinal_less{}, &topology_record::id);
    std::ranges::sort(demands_.bounds, ordinal_less{}, [](const auto& row) { return row.footprint->id; });

    auto available = result.cells_.remaining();
    auto openings =
        prepare_openings(scope, indexed_view, ordered, inventory_, demands_, result.cells_, available, faces);
    if (const auto* failure = std::get_if<membership_prepare_failure>(&openings))
        return *failure;
    result.openings_ = std::get<std::vector<membership_opening>>(std::move(openings));
    const auto portals = static_cast<std::size_t>(std::ranges::count_if(
        ordered, [](const topology_record* record) { return std::holds_alternative<cave_portal>(record->value); }));
    if (!reserve_items(result.footprints_, inventory_.footprints, available.bytes) ||
        !reserve_items(result.portals_, portals, available.bytes) ||
        !reserve_items(result.prisms_, inventory_.prisms, available.bytes))
        return capacity;
    for (const auto& footprint : demands_.bounds) {
        auto built =
            prepare_footprint(scope, indexed_view, footprint, result.cells_, result.openings_, available.bytes);
        if (const auto* failure = std::get_if<membership_prepare_failure>(&built))
            return *failure;
        result.footprints_.push_back(std::get<membership_footprint>(std::move(built)));
    }
    for (const auto* row : ordered)
        if (std::holds_alternative<cave_portal>(row->value)) {
            auto built = prepare_portal(scope, indexed_view, *row, ordered, inventory_, result.cells_, available.bytes);
            if (const auto* failure = std::get_if<membership_prepare_failure>(&built))
                return *failure;
            result.portals_.push_back(std::get<membership_prepared_portal>(std::move(built)));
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
        const auto* interval = std::get_if<prism_height_pair>(&heights);
        if (interval == nullptr)
            return precision;
        built.lower = interval->first;
        built.upper = interval->second;
        auto rings = prepare_prism_rings(scope, prism->footprint, available.bytes, false, pose_ptr(pose));
        if (const auto* failure = std::get_if<membership_prepare_failure>(&rings))
            return *failure;
        built.pieces = std::get<std::vector<membership_ring_storage>>(std::move(rings));
        for (const auto& ring : built.pieces)
            available.bytes -= sizeof(membership_ring_storage) + ring.vertices.size() * sizeof(exact_xz) +
                               ring.edges.size() * sizeof(membership_polygon_edge) + ring.coefficients.size();
        result.prisms_.push_back(std::move(built));
    }
    result.parts_ = inventory_.parts;
    result.prism_vertices_ = inventory_.prism_vertices;
    result.room_failure_ = unresolved_rooms(result.spaces_, result.footprints_, result.prisms_);
    return result;
}

} // namespace khaoz::worlddata::map
