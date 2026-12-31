#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "worlddata/nav/column_total.hpp"
#include "worlddata/nav/exclusions.hpp"
#include "worlddata/nav/footprint_geometry.hpp"
#include "worlddata/nav/ground_handles.hpp"
#include "worlddata/nav/map_admission.hpp"
#include "worlddata/nav/search.hpp"

#include <array>
#include <limits>

namespace {
using namespace khaoz::worlddata::nav;

template <std::size_t Size> bool disjoint(const std::array<output_range, Size>& ranges) noexcept {
    for (std::size_t i = 0; i < ranges.size(); ++i) {
        if (!ranges[i].valid)
            return false;
        for (std::size_t j = 0; j < i; ++j)
            if (ranges[i].intersects(ranges[j]))
                return false;
    }
    return true;
}

struct column_rect {
    int x, z, width, height;
};

template <class Columns, class Visitor> void visit_columns(const Columns& columns, column_rect rect, Visitor visit) {
    for (int row = rect.z; row < rect.z + rect.height && !columns.waits(); ++row)
        for (int col = rect.x; col < rect.x + rect.width && !columns.waits(); ++col)
            visit(columns.at(col, row));
}

/// The rectangle counted from the first column, when it lies among so many of them.
std::optional<column_rect> among(column_rect rect, direction first, direction size) noexcept {
    const auto x = int64_t{rect.x} - first.x;
    const auto z = int64_t{rect.z} - first.z;
    if (x < 0 || z < 0 || x > size.x - rect.width || z > size.z - rect.height)
        return std::nullopt;
    return column_rect{static_cast<int>(x), static_cast<int>(z), rect.width, rect.height};
}

} // namespace

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The C entry point preserves the public ABI signature.
khaoz_status KHAOZ_CALL khaoz_nav_map_exclude(khaoz_worldstore_token token, uint32_t areas,
                                              khaoz_worldstore_token* output) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (!valid_span(output, 1))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        *output = 0;
        std::shared_ptr<const view> held;
        if (const auto status = acquire_view(token, held); status != KHAOZ_OK)
            return status;
        const auto mask = held->areas | areas;
        if (mask && !held->owner->columns.present())
            return KHAOZ_ERROR_UNSUPPORTED;
        held->owner->exclusions->prepare(*held->owner, mask);
        return store_view(std::make_shared<view>(view{held->owner, mask}), *output);
    });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The C entry point preserves the public ABI signature.
khaoz_status KHAOZ_CALL khaoz_nav_check_segments(khaoz_worldstore_token token, uint32_t rule,
                                                 const khaoz_nav_segment* segments, uint32_t count, uint8_t* allowed) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (rule > KHAOZ_NAV_SEGMENT_WALK ||
            !disjoint(std::array{output_range(segments, count), output_range(allowed, count)}))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        return on_ground(token, std::nullopt, [&](const auto& ground) -> khaoz_status {
            if (!ground.footprints())
                return KHAOZ_ERROR_UNSUPPORTED;
            for (uint32_t i = 0; i < count; ++i) {
                ground.ask_again();
                segment_request request(ground, segments[i], rule == KHAOZ_NAV_SEGMENT_WALK);
                request.advance();
                allowed[i] = verdict(ground, request.accepted());
            }
            return KHAOZ_OK;
        });
    });
}

namespace {

template <class Ground> khaoz_status lacks(const Ground& ground, khaoz_nav_block_need* missing) noexcept {
    if constexpr (!Ground::whole_map)
        if (missing) {
            *missing = need(ground);
            return KHAOZ_OK;
        }
    return KHAOZ_ERROR_UNSUPPORTED;
}

template <class Ground> bool accepts_missing_output(const Ground& /*ground*/, khaoz_nav_block_need* missing) noexcept {
    return !Ground::whole_map || !missing;
}

khaoz_status list_cells(khaoz_worldstore_token token, khaoz_nav_vector anchor, float extent, khaoz_nav_cell* cells,
                        uint32_t capacity, uint32_t* needed, khaoz_nav_block_need* missing) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (!finite(anchor) || !(std::isfinite(extent) && extent >= 0.0F) ||
            !disjoint(std::array{output_range(cells, capacity), output_range(needed),
                                 output_range(missing, missing ? 1 : 0)}))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        *needed = 0;
        if (missing)
            *missing = {};
        return on_ground(token, std::nullopt, [&](const auto& ground) -> khaoz_status {
            if (!accepts_missing_output(ground, missing))
                return KHAOZ_ERROR_WRONG_KIND;
            uint64_t count = 0;
            visit_goal_cells(ground, anchor, extent, [&](const auto&) { ++count; });
            if (ground.waits())
                return lacks(ground, missing);
            if (count > std::numeric_limits<uint32_t>::max())
                return KHAOZ_ERROR_UNSUPPORTED;
            *needed = static_cast<uint32_t>(count);
            if (count > capacity)
                return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
            visit_goal_cells(ground, anchor, extent, [&](auto cell) { *cells++ = cell; });
            return KHAOZ_OK;
        });
    });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The C entry point preserves the public ABI signature.
khaoz_status read_columns(khaoz_worldstore_token token, column_rect requested, uint32_t* starts,
                          khaoz_nav_surface* surfaces, uint32_t capacity, uint32_t* needed,
                          khaoz_nav_block_need* missing) {
    const auto [x, z, width, height] = requested;
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (width <= 0 || height <= 0)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto count = static_cast<std::size_t>(width) * static_cast<std::size_t>(height);
        const bool sizing = !starts && !surfaces && capacity == 0;
        if (!disjoint(std::array{output_range(starts, sizing ? 0 : count + 1), output_range(surfaces, capacity),
                                 output_range(needed), output_range(missing, missing ? 1 : 0)}))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        *needed = 0;
        if (missing)
            *missing = {};
        return on_ground(token, std::nullopt, [&](const auto& ground) -> khaoz_status {
            if (!accepts_missing_output(ground, missing))
                return KHAOZ_ERROR_WRONG_KIND;
            if (!ground.footprints())
                return KHAOZ_ERROR_UNSUPPORTED;
            const auto& columns = ground.columns();
            const auto rect = among({x, z, width, height}, ground.axes({}).first, columns.size());
            if (!rect)
                return KHAOZ_ERROR_INVALID_ARGUMENT;
            column_total surfaces_found;
            visit_columns(columns, *rect, [&](auto column) { surfaces_found.add(column.size()); });
            const auto size = surfaces_found.count();
            if (ground.waits())
                return lacks(ground, missing);
            if (!size)
                return KHAOZ_ERROR_UNSUPPORTED;
            *needed = *size;
            if (*size > capacity)
                return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
            if (sizing)
                return KHAOZ_OK;
            uint32_t written = 0;
            *starts++ = 0;
            visit_columns(columns, *rect, [&](auto column) {
                for (std::size_t i = 0; i < column.size(); ++i)
                    surfaces[written++] = column.surface(i);
                *starts++ = written;
            });
            return KHAOZ_OK;
        });
    });
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_nav_list_cells(khaoz_worldstore_token token, khaoz_nav_vector anchor, float extent,
                                             khaoz_nav_cell* cells, uint32_t capacity, uint32_t* needed) {
    return list_cells(token, anchor, extent, cells, capacity, needed, nullptr);
}

khaoz_status KHAOZ_CALL khaoz_nav_world_list_cells(khaoz_worldstore_token view, khaoz_nav_vector anchor, float extent,
                                                   khaoz_nav_cell* cells, uint32_t capacity, uint32_t* needed,
                                                   khaoz_nav_block_need* missing) {
    return missing ? list_cells(view, anchor, extent, cells, capacity, needed, missing) : KHAOZ_ERROR_INVALID_ARGUMENT;
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The C entry point preserves the public ABI signature.
khaoz_status KHAOZ_CALL khaoz_nav_read_columns(khaoz_worldstore_token token, int32_t x, int32_t z, int32_t width,
                                               int32_t height, uint32_t* starts, khaoz_nav_surface* surfaces,
                                               uint32_t capacity, uint32_t* needed) {
    return read_columns(token, {x, z, width, height}, starts, surfaces, capacity, needed, nullptr);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): X, Z, width and height follow the existing column query.
khaoz_status KHAOZ_CALL khaoz_nav_world_read_columns(khaoz_worldstore_token view, int32_t x, int32_t z, int32_t width,
                                                     int32_t height, uint32_t* starts, khaoz_nav_surface* surfaces,
                                                     uint32_t capacity, uint32_t* needed,
                                                     khaoz_nav_block_need* missing) {
    return missing ? read_columns(view, {x, z, width, height}, starts, surfaces, capacity, needed, missing)
                   : KHAOZ_ERROR_INVALID_ARGUMENT;
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The arguments follow the map segment call.
khaoz_status KHAOZ_CALL khaoz_nav_world_check_segments(khaoz_worldstore_token view, uint32_t rule,
                                                       const khaoz_nav_segment* segments, uint32_t count,
                                                       khaoz_nav_world_verdict* allowed) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (rule > KHAOZ_NAV_SEGMENT_WALK ||
            !disjoint(std::array{output_range(segments, count), output_range(allowed, count)}))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        world_view held;
        if (const auto status = acquire_world(view, held); status != KHAOZ_OK)
            return status;
        const world_ground ground(held);
        for (uint32_t i = 0; i < count; ++i) {
            ground.ask_again();
            segment_request request(ground, segments[i], rule == KHAOZ_NAV_SEGMENT_WALK);
            request.advance();
            allowed[i] = world_verdict(ground, request.accepted());
        }
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_nav_world_find_starts(khaoz_worldstore_token view, const khaoz_nav_vector* feet,
                                                    uint32_t count, khaoz_nav_cell* cells,
                                                    khaoz_nav_world_verdict* admitted) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (!disjoint(std::array{output_range(feet, count), output_range(cells, count), output_range(admitted, count)}))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        world_view held;
        if (const auto status = acquire_world(view, held); status != KHAOZ_OK)
            return status;
        const world_ground ground(held);
        for (uint32_t i = 0; i < count; ++i) {
            ground.ask_again();
            const auto start = world_search::start_cell(ground, feet[i], 0.0F);
            cells[i] = start ? khaoz_nav_cell{start->layer, start->x, start->z, ground.feet(*start)}
                             : khaoz_nav_cell{-1, -1, -1, {}};
            admitted[i] = world_verdict(ground, admits(ground, feet[i]));
        }
        return KHAOZ_OK;
    });
}
