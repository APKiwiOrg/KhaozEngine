#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_product_io.hpp"
#include "tiles_query_view.hpp"
#include "worlddata/tiles/corner_rectangle.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <memory>
#include <span>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

khaoz_tiles_region_coord key_record(region_coord key) noexcept { return {key.rx, key.rz}; }

khaoz_tiles_corner_sample sample_record(const corner_sample& sample) noexcept {
    khaoz_tiles_corner_sample record{};
    record.height_cm = sample.height_cm;
    record.source_cm = sample.source_cm;
    record.height_metres = sample.height_metres;
    record.owner = key_record(sample.owner);
    record.source_plane = sample.source_plane;
    record.has_owner = sample.has_owner ? 1 : 0;
    record.authored = sample.authored ? 1 : 0;
    return record;
}

khaoz_tiles_corner_result corner_record(const corner_result& corner) noexcept {
    khaoz_tiles_corner_result record{};
    record.legacy = sample_record(corner.legacy);
    record.strict = sample_record(corner.strict);
    std::ranges::transform(corner.inspected, record.inspected, key_record);
    record.blocking_owner = key_record(corner.blocking_owner);
    record.inspected_count = corner.inspected_count;
    record.availability = static_cast<std::uint8_t>(corner.availability);
    return record;
}

void copy_corners(const khaoz::fp::FpScope& scope, const product_view& view, std::int32_t plane,
                  const khaoz_tiles_tile_rect& rectangle, std::span<std::int16_t> heights, product_outcome& failure) {
    read_corner_rectangle(scope, view, {rectangle.x, rectangle.z, plane}, static_cast<std::size_t>(rectangle.width),
                          heights, failure);
}
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_read_corner(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                                khaoz_tiles_tile_coord tile, uint8_t mode,
                                                khaoz_tiles_corner_result* result, khaoz_tiles_product_outcome* outcome,
                                                khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context)};
        if (!clear_product_records(inputs, {}, result, outcome, refusal) || mode > KHAOZ_TILES_CORNER_STRICT)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            return read_corner(scope, *owner, {tile.x, tile.z, tile.plane}, static_cast<corner_mode>(mode), failure);
        };
        const auto deliver = [&](const corner_result& corner) -> khaoz_status {
            *result = corner_record(corner);
            return KHAOZ_OK;
        };
        return read_product({lease, context, product_need::world}, *outcome, *refusal, evaluate, deliver);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_read_corners(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                                 std::int32_t plane, const khaoz_tiles_tile_rect* rectangle,
                                                 std::int16_t* heights, std::uint32_t capacity,
                                                 khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context), output_range(rectangle)};
        const std::array destinations{output_range(heights, capacity)};
        if (!clear_product_records(inputs, destinations, outcome, refusal) || rectangle->width < 0 ||
            rectangle->height < 0)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto width = static_cast<std::size_t>(rectangle->width);
        const auto rows = static_cast<std::size_t>(rectangle->height);
        if (std::uint64_t{width} * rows > capacity)
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            copy_corners(scope, product_view_of(*owner, product_need::world), plane, *rectangle,
                         {heights, width * rows}, failure);
            return KHAOZ_OK;
        };
        return read_product({lease, context, product_need::world}, *outcome, *refusal, evaluate, std::identity{});
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_query_corner(const void* view, khaoz_tiles_tile_coord tile, std::uint8_t mode,
                                                 khaoz_tiles_corner_result* result,
                                                 khaoz_tiles_product_outcome* outcome) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto* held = static_cast<const held_tile_queries*>(view);
        const std::array inputs{output_range(held)};
        if (!clear_product_records(inputs, {}, result, outcome) || mode > KHAOZ_TILES_CORNER_STRICT)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        product_outcome failure;
        const auto reader = held->read();
        const tile_coord corner{tile.x, tile.z, tile.plane};
        corner_result answer{};
        if (mode == KHAOZ_TILES_CORNER_STRICT)
            answer = strict_corner(scope, reader, corner, failure);
        else
            answer.legacy = legacy_corner(scope, reader, corner, failure);
        if (failure.failed())
            *outcome = outcome_record(failure);
        else
            *result = corner_record(answer);
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_query_corners(const void* view, std::int32_t plane,
                                                  const khaoz_tiles_tile_rect* rectangle, std::int16_t* heights,
                                                  std::uint32_t capacity, khaoz_tiles_product_outcome* outcome) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto* held = static_cast<const held_tile_queries*>(view);
        const std::array inputs{output_range(held), output_range(rectangle)};
        const std::array destinations{output_range(heights, capacity)};
        if (!clear_product_records(inputs, destinations, outcome) || rectangle->width < 0 || rectangle->height < 0)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto count =
            std::uint64_t{static_cast<std::uint32_t>(rectangle->width)} * static_cast<std::uint32_t>(rectangle->height);
        if (count > capacity)
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        product_outcome failure;
        copy_corners(scope, held->read(), plane, *rectangle, {heights, static_cast<std::size_t>(count)}, failure);
        if (failure.failed())
            *outcome = outcome_record(failure);
        return KHAOZ_OK;
    });
}
