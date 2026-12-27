#include "region_strays.hpp"

namespace khaoz::worlddata::tiles {
namespace {

/// An edit of the ground shares the objects of its region, so it cannot move one out of the region.
bool shares_objects(const version& base, const stray_region_change& change) {
    const auto* old = find_region(base, change.coord);
    return old && change.body && old->objects.is_same(change.body->objects);
}

} // namespace

std::optional<stray_change> stage_strays(const version& base, std::span<const stray_region_change> changes) {
    bool held = false, lost = false;
    auto cause = change_cause::residency;
    for (const auto& change : changes) {
        if (shares_objects(base, change))
            continue;
        const auto* old = find_region(base, change.coord);
        const bool before = old && holds_stray(*old);
        const bool after = change.body && holds_stray(*change.body);
        if (before != after && change.cause == change_cause::edit)
            cause = change_cause::edit;
        held = held || after;
        lost = lost || (before && !after);
    }
    if (held && !base.find(tile_key(strays_kind)))
        return stray_change{true, cause};
    // The base already has the right answer unless one of its strays went away.
    if (!held && lost) {
        std::set<block_key> replaced;
        for (const auto& change : changes)
            if (!shares_objects(base, change))
                replaced.insert(tile_key(region_kind, change.coord));
        if (!stores_stray(base, replaced) && base.find(tile_key(strays_kind)))
            return stray_change{false, cause};
    }
    return std::nullopt;
}

} // namespace khaoz::worlddata::tiles
