#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "worlddata/nav/exclusions.hpp"
#include "worlddata/nav/footprint_geometry.hpp"
#include "worlddata/nav/goal_cells.hpp"
#include "worlddata/nav/map_admission.hpp"
#include "worlddata/nav/map_handles.hpp"
#include "worlddata/nav/segment.hpp"

#include <algorithm>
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

template <class Visitor> void visit_columns(const capture& capture, column_rect rect, Visitor visit) {
    for (int row = rect.z; row < rect.z + rect.height; ++row)
        for (int col = rect.x; col < rect.x + rect.width; ++col)
            visit(capture.column(col, row));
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
        std::shared_ptr<const view> held;
        if (const auto status = acquire_view(token, held); status != KHAOZ_OK)
            return status;
        if (!held->owner->columns.present())
            return KHAOZ_ERROR_UNSUPPORTED;
        for (uint32_t i = 0; i < count; ++i) {
            segment_request request(*held, segments[i], rule == KHAOZ_NAV_SEGMENT_WALK);
            request.advance();
            allowed[i] = static_cast<uint8_t>(request.accepted());
        }
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_nav_list_cells(khaoz_worldstore_token token, khaoz_nav_vector anchor, float extent,
                                             khaoz_nav_cell* cells, uint32_t capacity, uint32_t* needed) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (!finite(anchor) || !(std::isfinite(extent) && extent >= 0.0F) ||
            !disjoint(std::array{output_range(cells, capacity), output_range(needed)}))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        *needed = 0;
        std::shared_ptr<const view> held;
        if (const auto status = acquire_view(token, held); status != KHAOZ_OK)
            return status;
        uint64_t count = 0;
        visit_goal_cells(*held, anchor, extent, [&](const auto&) { ++count; });
        if (count > std::numeric_limits<uint32_t>::max())
            return KHAOZ_ERROR_UNSUPPORTED;
        *needed = static_cast<uint32_t>(count);
        if (count > capacity)
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        visit_goal_cells(*held, anchor, extent, [&](auto cell) { *cells++ = cell; });
        return KHAOZ_OK;
    });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The C entry point preserves the public ABI signature.
khaoz_status KHAOZ_CALL khaoz_nav_read_columns(khaoz_worldstore_token token, int32_t x, int32_t z, int32_t width,
                                               int32_t height, uint32_t* starts, khaoz_nav_surface* surfaces,
                                               uint32_t capacity, uint32_t* needed) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (x < 0 || z < 0 || width <= 0 || height <= 0)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto count = static_cast<std::size_t>(width) * static_cast<std::size_t>(height);
        const bool sizing = !starts && !surfaces && capacity == 0;
        if (!disjoint(std::array{output_range(starts, sizing ? 0 : count + 1), output_range(surfaces, capacity),
                                 output_range(needed)}))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        *needed = 0;
        std::shared_ptr<const view> held;
        if (const auto status = acquire_view(token, held); status != KHAOZ_OK)
            return status;
        const auto& capture = held->owner->columns;
        if (!capture.present())
            return KHAOZ_ERROR_UNSUPPORTED;
        if (x > capture.width - width || z > capture.height - height)
            return KHAOZ_ERROR_INVALID_ARGUMENT;

        uint32_t size = 0;
        visit_columns(capture, {x, z, width, height},
                      [&](auto column) { size += static_cast<uint32_t>(column.size()); });
        *needed = size;
        if (size > capacity)
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        if (sizing)
            return KHAOZ_OK;
        uint32_t written = 0;
        *starts++ = 0;
        visit_columns(capture, {x, z, width, height}, [&](auto column) {
            if (!column.empty())
                std::ranges::copy(column, surfaces + written);
            written += static_cast<uint32_t>(column.size());
            *starts++ = written;
        });
        return KHAOZ_OK;
    });
}
