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

namespace khaoz::worlddata::map {
namespace {

membership_rect box_of(const cell_polygon& points) noexcept {
    membership_rect bounds{points.front(), points.front()};
    for (const auto point : points) {
        bounds.minimum.x = std::min(bounds.minimum.x, point.x);
        bounds.minimum.z = std::min(bounds.minimum.z, point.z);
        bounds.maximum.x = std::max(bounds.maximum.x, point.x);
        bounds.maximum.z = std::max(bounds.maximum.z, point.z);
    }
    return bounds;
}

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
        for (const auto cell : row.slot_cells) {
            if (near && !footprint_range_contains(*near, cell))
                continue;
            require(metadata_.before_metadata());
            const auto polygon = lattice_value(
                surface_cell_polygon(fp_, surface.ground.frame, pose ? &*pose : nullptr, row.lattice, cell));
            const auto rectangle = box_of(polygon);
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
            if (!surface.pose || surface.ground.role != static_cast<std::uint8_t>(surface_role::support_floor))
                continue;
            require(metadata_.before_metadata());
            collect(surface, window_, true);
        }
    }

    std::vector<patch_key_view> take() {
        auto pending = inventory_.take();
        std::ranges::sort(pending, surface_detail::key_less{});
        return pending;
    }

  private:
    void collect(const effective_surface& surface, const membership_rect& rectangle, bool known_coverage) {
        const auto pose = surface.pose ? std::optional(pose_of(*surface.pose)) : std::nullopt;
        const auto cells = lattice_value(surface_cell_range(fp_, surface.ground.frame, pose ? &*pose : nullptr,
                                                            rectangle.minimum, rectangle.maximum));
        constexpr auto low = std::numeric_limits<std::int64_t>::min();
        if (cells.max_x == low || cells.max_z == low)
            require(exact_status::overflow);
        const auto slots = slots_of({cells.min_x, cells.min_z, cells.max_x, cells.max_z});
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
