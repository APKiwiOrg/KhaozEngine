#include "surface_finding.hpp"

#include "answer_errors.hpp"

#include <algorithm>
#include <cstddef>

namespace khaoz::worlddata::map {

void free_slots::subtract(surface_slot_rect cut) {
    for (auto i = ranges_.size(); i-- > 0;) {
        const auto range = ranges_[i];
        if (!range.overlaps(cut))
            continue;
        ranges_.erase(ranges_.begin() + static_cast<std::ptrdiff_t>(i));
        const auto x0 = std::max(range.min_x, cut.min_x);
        const auto x1 = std::min(range.max_x, cut.max_x);
        const auto z0 = std::max(range.min_z, cut.min_z);
        const auto z1 = std::min(range.max_z, cut.max_z);
        add({range.min_x, range.min_z, x0, range.max_z});
        add({x1, range.min_z, range.max_x, range.max_z});
        add({x0, range.min_z, x1, z0});
        add({x0, z1, x1, range.max_z});
    }
}

void free_slots::add(surface_slot_rect piece) {
    if (!piece.valid())
        return;
    require(budget_.before_range());
    ranges_.push_back(piece);
}

wanted_patches::wanted_patches(const space_scope& scope) : min_y_(scope.min_y), max_y_(scope.max_y) {
    if (!scope.space_ids)
        return;
    // GCC 14 takes the end of a set for uninitialized when a range fills it inside of an optional.
    auto& spaces = spaces_.emplace();
    for (const auto id : *scope.space_ids)
        spaces.emplace(id);
}

bool wanted_patches::operator()(const surface_index_entry& entry, const map_surface& surface,
                                bool in_asked_room) const {
    const auto& frame = surface.ground.frame;
    const auto metres = [&](std::int32_t units) {
        exact_value height;
        exact_value result;
        require(exact_value::make(units, 1, height));
        require(frame_metres(frame, height, result));
        return result;
    };
    const auto exact = [](float value) {
        exact_value result;
        require(exact_value::from_single(value, result));
        return result;
    };
    const auto low = metres(entry.min_height_units);
    const auto high = metres(entry.max_height_units);
    if (min_y_ && high < exact(*min_y_))
        return false;
    if (max_y_ && low > exact(*max_y_))
        return false;
    if (!spaces_ || in_asked_room ||
        std::ranges::any_of(entry.space_ids, [&](std::string_view id) { return room(id); }))
        return true;
    const auto& span = surface.row->indoor_span;
    return span && span->parent_space && span->parent_space->id && room(*span->parent_space->id);
}

} // namespace khaoz::worlddata::map
