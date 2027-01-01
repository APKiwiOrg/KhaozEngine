#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "worlddata/nav/column_total.hpp"
#include "worlddata/nav/drop_read.hpp"
#include "worlddata/nav/ground_handles.hpp"
#include "worlddata/nav/map_admission.hpp"

#include <array>

namespace {
using namespace khaoz::worlddata::nav;

bool writable(const khaoz_nav_drop_rows& rows) noexcept {
    const output_range own(&rows);
    const output_range starts(rows.starts, rows.start_capacity);
    const output_range surfaces(rows.surfaces, rows.surface_capacity);
    return starts.valid && surfaces.valid && !starts.intersects(own) && !surfaces.intersects(own) &&
           !starts.intersects(surfaces);
}

/// A rank that no stand has becomes a layer that none has.
node node_of(khaoz_nav_stand stand) noexcept {
    return {stand.rank < KHAOZ_NAV_NO_RANK ? static_cast<int32_t>(stand.rank) : -1, stand.x, stand.z};
}

void clear_answer(khaoz_nav_drop_rows& rows) noexcept {
    rows.verdict = {};
    rows.kind = KHAOZ_NAV_DROP_NONE;
    rows.from_feet = rows.to_feet = {};
    rows.trial = {};
    rows.from_ground = rows.to_ground = {};
    rows.starts_needed = rows.surfaces_needed = 0;
}

khaoz_status read_drop(const world_ground& ground, khaoz_nav_drop_rows& rows) {
    const drop_read read(ground, rows.close_missing != 0);
    const std::array ends{node_of(rows.from), node_of(rows.to)};
    const auto found = read.find(ends[0], ends[1]);
    column_total surfaces;
    uint32_t columns = 0;
    if (found)
        for (const auto end : ends)
            read.for_footprint(end, [&](const world_columns::column& column) {
                surfaces.add(column.size());
                ++columns;
            });
    rows.verdict = world_verdict(ground, found.has_value());
    if (!found || rows.verdict.verdict != KHAOZ_NAV_VERDICT_YES)
        return KHAOZ_OK;
    const auto needed = surfaces.count();
    if (!needed)
        return KHAOZ_ERROR_UNSUPPORTED;
    rows.kind = found->slope ? KHAOZ_NAV_DROP_SLOPE : KHAOZ_NAV_DROP_EDGE;
    rows.from_feet = found->from;
    rows.to_feet = found->to;
    rows.trial = found->trial;
    rows.from_ground = read.box(ends[0]);
    rows.to_ground = read.box(ends[1]);
    rows.starts_needed = columns + 1;
    rows.surfaces_needed = *needed;
    if (!rows.starts && !rows.surfaces)
        return KHAOZ_OK;
    if (rows.start_capacity < rows.starts_needed || rows.surface_capacity < rows.surfaces_needed)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    uint32_t written = 0;
    auto* start = rows.starts;
    *start++ = 0;
    for (const auto end : ends)
        read.for_footprint(end, [&](const world_columns::column& column) {
            for (std::size_t i = 0; i < column.size(); ++i)
                rows.surfaces[written++] = column.surface(i);
            *start++ = written;
        });
    return KHAOZ_OK;
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_nav_world_read_drop(khaoz_worldstore_token view, khaoz_nav_drop_rows* rows) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (const auto status = khaoz::worlddata::tiles::check_descriptor(rows); status != KHAOZ_OK)
            return status;
        if (!writable(*rows) || rows->close_missing > 1)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        clear_answer(*rows);
        world_view held;
        if (const auto status = acquire_world(view, held); status != KHAOZ_OK)
            return status;
        return read_drop(world_ground(held), *rows);
    });
}
