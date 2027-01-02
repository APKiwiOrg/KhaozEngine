#include "effective_bound_slots.hpp"
#include "lattice_answer.hpp"

#include "answer_errors.hpp"
#include "bound_slot_inventory.hpp"
#include "effective_source_geometry.hpp"
#include "refusal_error.hpp"
#include "surface_ranges.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <limits>
#include <utility>

namespace khaoz::worlddata::map {

membership_rect effective_cells_extent(const fp::FpScope& scope, const ground_frame& frame, const resource_pose* pose,
                                       patch_key_view lattice, std::span<const std::int32_t> cells) {
    membership_rect bounds{};
    bool first = true;
    for (const auto cell : cells)
        for (const auto point : lattice_value(surface_cell_polygon(scope, frame, pose, lattice, cell))) {
            if (std::exchange(first, false))
                bounds = {point, point};
            bounds.minimum.x = std::min(bounds.minimum.x, point.x);
            bounds.minimum.z = std::min(bounds.minimum.z, point.z);
            bounds.maximum.x = std::max(bounds.maximum.x, point.x);
            bounds.maximum.z = std::max(bounds.maximum.z, point.z);
        }
    return bounds;
}

std::array<std::int32_t, 4> corner_cells(std::span<const std::int32_t> cells) noexcept {
    constexpr auto side = static_cast<std::int32_t>(slot_cells_per_side);
    std::int32_t west = side, east = 0, first = side, last = 0;
    for (const auto cell : cells) {
        west = std::min(west, cell % side);
        east = std::max(east, cell % side);
        first = std::min(first, cell / side);
        last = std::max(last, cell / side);
    }
    return {first * side + west, first * side + east, last * side + west, last * side + east};
}

surface_slot_rect effective_slots_around(const fp::FpScope& scope, const effective_surface& surface,
                                         const membership_rect& rectangle) {
    const auto pose = surface.pose ? std::optional(pose_of(*surface.pose)) : std::nullopt;
    const auto cells = lattice_value(
        surface_cell_range(scope, surface.ground.frame, pose ? &*pose : nullptr, rectangle.minimum, rectangle.maximum));
    constexpr auto low = std::numeric_limits<std::int64_t>::min();
    if (cells.max_x == low || cells.max_z == low)
        require(exact_status::overflow);
    return slots_of({cells.min_x, cells.min_z, cells.max_x, cells.max_z});
}

namespace {

class effective_slots {
  public:
    effective_slots(const fp::FpScope& fp, const space_scope& scope, const acquisition_facts& facts,
                    const acquisition_keys& reserved, const bound_surface_lookup& surface, surface_page_budget& checks)
        : fp_(fp), source_(surface), facts_(facts), limit_(scope.limits.candidate_patches), metadata_(checks),
          inventory_(reserved, limit_, slot_excess::first_slot) {
        require(scope_rectangle(scope, window_));
    }

    void footprint(const space_footprint& row) {
        const auto& surface = source_(row.lattice.surface_id);
        const auto pose = surface.pose ? std::optional(pose_of(*surface.pose)) : std::nullopt;
        const auto near = !pose ? near_footprint_cells(surface.ground.frame, row.lattice, window_) : std::nullopt;
        for (const auto& cell : row.slot_cells) {
            if (near && !footprint_range_contains(*near, cell))
                continue;
            require(metadata_.before_metadata());
            const auto rectangle =
                effective_cells_extent(fp_, surface.ground.frame, pose ? &*pose : nullptr, row.lattice, {&cell, 1});
            if (!window_.touches(rectangle))
                continue;
            if (row.lower.surface_id)
                collect(source_(*row.lower.surface_id), rectangle, false);
            if (row.upper.surface_id)
                collect(source_(*row.upper.surface_id), rectangle, false);
        }
    }

    void floors() {
        for (const auto& [id, captured] : facts_.captured_surfaces()) {
            const auto& surface = captured.row;
            if (!captured.searched || !surface.pose ||
                surface.ground.role != static_cast<std::uint8_t>(surface_role::support_floor))
                continue;
            require(metadata_.before_metadata());
            collect(surface, window_, true);
        }
    }

    std::vector<patch_key_view> take() {
        auto pending = inventory_.take();
        std::ranges::sort(pending, surface_detail::key_less{});
        // Check the candidate ceiling before dropping slots the index proved empty.
        const acquisition_keys requested(pending.begin(), pending.end());
        const auto empty = facts_.empty_reservations(requested);
        std::erase_if(pending, [&](patch_key_view key) { return empty.contains(key); });
        return pending;
    }

  private:
    void collect(const effective_surface& surface, const membership_rect& rectangle, bool known_coverage) {
        const auto slots = effective_slots_around(fp_, surface, rectangle);
        const auto gross = bound_slot_area(slots);
        if (gross > static_cast<std::uint64_t>(limit_))
            reject(refusal(refusal_reason::work_capacity_exceeded)
                       .budget("MaxCandidatePatches")
                       .actual_count(static_cast<std::int64_t>(gross))
                       .limit(limit_));
        const auto id = surface.ground.id;
        if (!known_coverage) {
            inventory_.add({id, slots});
            return;
        }
        acquisition_keys requested;
        for (auto z = slots.min_z; z < slots.max_z; ++z)
            for (auto x = slots.min_x; x < slots.max_x; ++x)
                requested.insert(requested.end(), {id, x, z});
        const auto empty = facts_.empty_reservations(requested);
        for (const auto key : requested)
            if (!empty.contains(key))
                inventory_.add({id, {key.slot_x, key.slot_z, key.slot_x + 1, key.slot_z + 1}});
    }

    const fp::FpScope& fp_;
    const bound_surface_lookup& source_;
    const acquisition_facts& facts_;
    std::int32_t limit_;
    surface_page_budget& metadata_;
    bound_slot_inventory inventory_;
    membership_rect window_{};
};

} // namespace

std::vector<patch_key_view> collect_effective_bound_slots(const space_scope& scope, const acquisition_facts& facts,
                                                          const acquisition_keys& reserved,
                                                          const bound_surface_lookup& surface,
                                                          surface_page_budget& checks) {
    const fp::FpScope fp;
    effective_slots slots(fp, scope, facts, reserved, surface, checks);
    for (const auto& [key, read] : facts.acquired_reads())
        if (read.patch)
            for (const auto& record : read.patch->data().records)
                if (const auto* footprint = std::get_if<space_footprint>(&record.value);
                    footprint && facts.has_record({record.id, key}))
                    slots.footprint(*footprint);
    slots.floors();
    return slots.take();
}

} // namespace khaoz::worlddata::map
