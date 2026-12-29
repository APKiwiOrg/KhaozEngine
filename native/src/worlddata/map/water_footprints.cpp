#include "water_footprints.hpp"

#include "map_text.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <limits>
#include <map>
#include <optional>
#include <set>
#include <tuple>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr std::array full_roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};

bool holds_everything(const map_effective_view& view) {
    return view.status == space_acquire_status::complete && view.witness.complete && !view.scope.min_y &&
           !view.scope.max_y && std::ranges::all_of(full_roles, [&](surface_role role) {
               return std::ranges::find(view.scope.roles, role) != view.scope.roles.end();
           });
}

bool scope_contains(const membership_rect& outer, const membership_rect& window) {
    return outer.contains(window.minimum) && outer.contains(window.maximum);
}

auto key(record_ref reference) {
    return std::tuple(reference.id, reference.anchor.surface_id, reference.anchor.slot_z, reference.anchor.slot_x);
}

using record_key = decltype(key(record_ref{}));

std::optional<record_key> key(const std::optional<record_ref>& value) {
    return value ? std::optional(key(*value)) : std::nullopt;
}

auto key(const bound_ref& bound) { return std::tuple(bound.kind, bound.surface_id, key(bound.opening)); }

auto key(const ground_frame& frame) {
    return std::tuple(frame.lattice.cell_unit_metres.numerator, frame.lattice.cell_unit_metres.denominator,
                      frame.lattice.height_unit_metres.numerator, frame.lattice.height_unit_metres.denominator,
                      frame.lattice.rows, frame.datum);
}

auto key(const ground_frame& frame, const space_footprint& footprint) {
    return std::tuple(key(frame), key(footprint.lower), key(footprint.upper));
}

using footprint_key = decltype(key(ground_frame{}, space_footprint{}));

struct footprint_group {
    ground_frame frame;
    std::vector<const space_footprint*> rows;
};

std::optional<std::string_view> find_owner(const map_effective_view& view, record_ref reference) {
    std::set<std::string_view, ordinal_less> seen;
    for (;;) {
        const auto match = view.record(reference);
        if (match.record == nullptr)
            return std::nullopt;
        const auto* space = std::get_if<space_record>(&match.record->value);
        if (space == nullptr)
            return std::nullopt;
        if (const auto& alias = space->alias_of; alias) {
            if (!seen.insert(match.record->id).second)
                return std::nullopt;
            reference = *alias;
        } else {
            return match.record->id;
        }
    }
}

} // namespace

water_footprints::water_footprints(map_effective_view view) : view_(view) {
    for (const auto& reference : view_.records) {
        const auto read = view_.record(reference.reference);
        if (read.record != nullptr)
            if (const auto* footprint = std::get_if<space_footprint>(&read.record->value); footprint != nullptr)
                rows_.push_back(
                    {read.record->id, footprint, view_.surface(footprint->lattice.surface_id), rows_.size()});
    }
    for (const auto& row : rows_)
        ids_.try_emplace(row.footprint, row.id);
    std::ranges::sort(rows_, [](const row& a, const row& b) {
        const auto by_id = ordinal_compare(a.id, b.id);
        return by_id == 0 ? a.rank < b.rank : by_id < 0;
    });
}

lattice_result<water_footprint_result> water_footprints::of(std::string_view space, const membership_rect& window,
                                                            water_work_meter& meter) const {
    water_footprint_result result{};
    const auto allowed_spaces = view_.scope.space_ids;
    if (holds_everything(view_) &&
        (!allowed_spaces || std::ranges::find(*allowed_spaces, space) != allowed_spaces->end())) {
        membership_rect scope{};
        if (const auto status = scope_rectangle(view_.scope, scope); status != exact_status::ok)
            return status;
        result.complete = scope_contains(scope, window);
    }
    std::map<record_key, std::optional<std::string_view>> owners;
    std::map<footprint_key, std::size_t> by_key;
    std::vector<footprint_group> groups;

    for (const auto& row : rows_) {
        if (row.lattice == nullptr) {
            result.complete = false;
            continue;
        }
        const auto& footprint = *row.footprint;
        const auto& frame = row.lattice->ground.frame;
        const auto extent = water_patch_extent(frame, footprint.lattice);
        if (const auto* limits = std::get_if<exact_status>(&extent))
            return *limits;
        if (!std::get<membership_rect>(extent).touches(window))
            continue;
        if (space != footprint.space.id) {
            auto [owner, inserted] = owners.try_emplace(key(footprint.space), std::nullopt);
            if (inserted)
                owner->second = find_owner(view_, footprint.space);
            if (!owner->second) {
                result.complete = false;
                continue;
            }
            if (*owner->second != space)
                continue;
        }
        meter.charge_footprint_cells(static_cast<std::int32_t>(footprint.slot_cells.size()));
        result.patches.push_back(footprint.lattice);
        const auto [at, inserted] = by_key.try_emplace(key(frame, footprint), groups.size());
        if (inserted)
            groups.push_back({frame, {}});
        groups[at->second].rows.push_back(&footprint);
    }
    std::ranges::sort(result.patches, [](auto left, auto right) { return key_compare(left, right) < 0; });
    const auto duplicate = std::ranges::unique(result.patches);
    result.patches.erase(duplicate.begin(), duplicate.end());

    for (const auto& group : groups) {
        auto merged = merge_water_footprint_rows(group.frame, group.rows);
        if (const auto* failure = std::get_if<exact_status>(&merged))
            return *failure;
        auto& rectangles = std::get<std::vector<water_footprint_rect>>(merged);
        for (auto& rectangle : rectangles) {
            rectangle.footprint_id = ids_.at(rectangle.first);
            result.rectangles.push_back(std::move(rectangle));
        }
    }
    return result;
}

lattice_result<bool> water_footprints::proves_absent(patch_key_view key) const {
    if (!holds_everything(view_) || view_.scope.space_ids)
        return false;
    const auto* surface = view_.surface(key.surface_id);
    if (surface == nullptr)
        return view_.lists_every_surface;
    const auto extent = water_patch_extent(surface->ground.frame, key);
    if (const auto* failure = std::get_if<exact_status>(&extent))
        return *failure;
    membership_rect scope{};
    if (const auto status = scope_rectangle(view_.scope, scope); status != exact_status::ok)
        return status;
    return scope_contains(scope, std::get<membership_rect>(extent));
}

} // namespace khaoz::worlddata::map
