#include "native_bound_slots.hpp"

#include "answer_errors.hpp"
#include "bound_slot_inventory.hpp"
#include "int128.hpp"
#include "refusal_error.hpp"
#include "surface_ranges.hpp"

#include <algorithm>
#include <limits>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

template <typename T> T value_of(lattice_result<T> result) {
    if (const auto* error = std::get_if<refusal>(&result))
        reject(*error);
    if (const auto* exact = std::get_if<exact_status>(&result))
        require(*exact);
    return std::get<T>(std::move(result));
}

void collect_bound(const bound_ref& bound, std::string_view path, std::string_view id,
                   const std::array<exact_xz, 2>& corners, const bound_surface_lookup& surface,
                   bound_slot_inventory& inventory) {
    if (bound.kind != bound_kind::support_floor && bound.kind != bound_kind::ceiling &&
        bound.kind != bound_kind::legacy_exterior_v1)
        return;
    if (!bound.surface_id || blank(*bound.surface_id)) {
        refusal detail(reason::schema_value_required);
        detail.record_id(id).field_path(path);
        if (bound.surface_id)
            detail.surface_id(*bound.surface_id);
        reject(detail);
    }
    const auto& target = surface(*bound.surface_id).ground;
    const auto cells = value_of(cell_range(target.frame, corners.front(), corners.back()));
    inventory.add({target.id, slots_of({cells.min_x, cells.min_z, cells.max_x, cells.max_z})});
}

bool representable_slot(std::int64_t slot, exact_value unit) noexcept {
    const auto extent = product(magnitude(slot) + 1U, static_cast<std::uint64_t>(slot_cells_per_side) *
                                                          static_cast<std::uint64_t>(unit.numerator()));
    return extent <= uint128::from(static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max()));
}

int128 round_in_cells(exact_value coordinate, exact_value unit, bool up) noexcept {
    const auto numerator = signed_product(coordinate.numerator(), unit.denominator());
    const auto denominator =
        product(static_cast<std::uint64_t>(coordinate.denominator()), static_cast<std::uint64_t>(unit.numerator()));
    const auto quotient = divide(numerator.absolute(), denominator);
    const bool round_away = static_cast<bool>(quotient.remainder) && up != numerator.negative();
    const auto rounded = int128{quotient.quotient} + int128{round_away ? 1 : 0};
    return numerator.negative() ? -rounded : rounded;
}

struct axis_extent {
    exact_value minimum;
    exact_value maximum;
};

std::pair<std::int64_t, std::int64_t> near_axis(axis_extent range, exact_value unit, std::int64_t slot,
                                                bool reversed) noexcept {
    auto first = round_in_cells(range.minimum, unit, true) - int128{1};
    auto last = round_in_cells(range.maximum, unit, false);
    if (reversed) {
        const auto flipped_first = -last - int128{1};
        last = -first - int128{1};
        first = flipped_first;
    }
    const auto origin = signed_product(slot, slot_cells_per_side);
    return {low_int64(std::clamp(first - origin, int128{0}, int128{slot_cells_per_side})),
            low_int64(std::clamp(last - origin, int128{-1}, int128{slot_cells_per_side - 1}))};
}

std::optional<lattice_rect> near_cells_impl(const ground_frame& frame, patch_key_view lattice,
                                            const membership_rect& window) noexcept {
    exact_value unit{};
    const auto ratio = frame.lattice.cell_unit_metres;
    if (check_frame(frame) || blank(lattice.surface_id) ||
        exact_value::make(ratio.numerator, ratio.denominator, unit) != exact_status::ok ||
        !representable_slot(lattice.slot_x, unit) || !representable_slot(lattice.slot_z, unit))
        return std::nullopt;

    const auto [min_x, max_x] = near_axis({window.minimum.x, window.maximum.x}, unit, lattice.slot_x, false);
    const auto [min_z, max_z] = near_axis({window.minimum.z, window.maximum.z}, unit, lattice.slot_z,
                                          frame.lattice.rows == row_direction::negative_z);
    return lattice_rect{min_x, min_z, max_x + 1, max_z + 1};
}

bool includes_cell_impl(lattice_rect near, std::int32_t index) noexcept {
    const auto x = index % slot_cells_per_side;
    const auto z = index / slot_cells_per_side;
    return x >= near.min_x && x < near.max_x && z >= near.min_z && z < near.max_z;
}

bool overlaps(const membership_rect& window, const std::array<exact_xz, 2>& corners) noexcept {
    return window.minimum.x < corners.back().x && window.maximum.x > corners.front().x &&
           window.minimum.z < corners.back().z && window.maximum.z > corners.front().z;
}

} // namespace

std::optional<lattice_rect> near_footprint_cells(const ground_frame& frame, patch_key_view lattice,
                                                 const membership_rect& window) noexcept {
    return near_cells_impl(frame, lattice, window);
}

bool footprint_range_contains(lattice_rect near, std::int32_t cell) noexcept { return includes_cell_impl(near, cell); }

std::vector<patch_key_view> collect_native_bound_slots(const space_scope& scope, const acquisition_facts& facts,
                                                       const acquisition_keys& reserved,
                                                       const bound_surface_lookup& surface) {
    membership_rect window{};
    require(scope_rectangle(scope, window));
    if (facts.footprints().empty())
        return {};
    bound_slot_inventory inventory(reserved, scope.limits.candidate_patches);
    for (const auto& [id, footprint] : facts.footprints()) {
        const auto& lattice = surface(footprint->lattice.surface_id).ground;
        const auto near = near_footprint_cells(lattice.frame, footprint->lattice, window);
        if (near && (near->min_x >= near->max_x || near->min_z >= near->max_z))
            continue;
        for (const auto cell : footprint->slot_cells) {
            if (near && !footprint_range_contains(*near, cell))
                continue;
            const auto corners = value_of(cell_rect(lattice.frame, footprint->lattice, cell));
            if (!overlaps(window, corners))
                continue;
            collect_bound(footprint->lower, "Lower.SurfaceId", id, corners, surface, inventory);
            collect_bound(footprint->upper, "Upper.SurfaceId", id, corners, surface, inventory);
        }
    }
    return inventory.take();
}

} // namespace khaoz::worlddata::map
