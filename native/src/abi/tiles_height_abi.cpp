#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_query_io.hpp"
#include "tiles_query_view.hpp"
#include "worlddata/tiles/ground_height.hpp"
#include "worlddata/tiles/walk_queries.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <memory>
#include <span>

namespace {
using khaoz::worlddata::version;
using namespace khaoz::worlddata::tiles;

template <auto Height>
void read_heights(const khaoz::fp::FpScope& scope, const product_view& view, std::int32_t plane,
                  std::span<const khaoz_tiles_height_point> points, std::span<khaoz_tiles_height_result> heights,
                  product_outcome& outcome) {
    for (std::size_t i = 0; i < points.size(); ++i) {
        const auto point = points[i];
        const auto answer = Height(scope, view, {point.world_x, point.world_z, plane}, outcome);
        if (outcome.failed())
            return;
        heights[i] = result_record(answer);
    }
}

void read_height_kind(const khaoz::fp::FpScope& scope, const product_view& view, khaoz_tiles_height_kind kind,
                      std::int32_t plane, std::span<const khaoz_tiles_height_point> source,
                      std::span<khaoz_tiles_height_result> destination, product_outcome& failure) {
    switch (kind) {
    case KHAOZ_TILES_HEIGHT_LATTICE:
        read_heights<bilinear_height>(scope, view, plane, source, destination, failure);
        break;
    case KHAOZ_TILES_HEIGHT_DRAWN:
        read_heights<drawn_height>(scope, view, plane, source, destination, failure);
        break;
    case KHAOZ_TILES_HEIGHT_WALK:
        read_heights<walk_height>(scope, view, plane, source, destination, failure);
        break;
    }
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_sample_bilinear(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, const khaoz_tiles_height_request* request,
    khaoz_tiles_height_result* result, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        return answer_query(scope, {lease, context, product_need::world}, request, result, outcome, refusal,
                            sample_bilinear);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_sample_ground(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                                  const khaoz_tiles_height_request* request,
                                                  khaoz_tiles_height_result* result,
                                                  khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        return answer_query(scope, {lease, context, product_need::world}, request, result, outcome, refusal,
                            sample_ground);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_read_heights(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                                 // NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Wire widths.
                                                 std::uint32_t kind, std::int32_t plane,
                                                 const khaoz_tiles_height_point* points, std::uint32_t count,
                                                 khaoz_tiles_height_result* heights,
                                                 khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context), output_range(points, count)};
        const std::array destinations{output_range(heights, count)};
        if (!clear_product_records(inputs, destinations, outcome, refusal) || kind > KHAOZ_TILES_HEIGHT_WALK)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto height_kind = static_cast<khaoz_tiles_height_kind>(kind);
        const auto need = height_kind == KHAOZ_TILES_HEIGHT_WALK ? product_need::catalog : product_need::world;
        const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            const auto view = product_view_of(*owner, need);
            read_height_kind(scope, view, height_kind, plane, {points, count}, {heights, count}, failure);
            return KHAOZ_OK;
        };
        return read_product({lease, context, need}, *outcome, *refusal, evaluate, std::identity{});
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_hold_query_view(khaoz_worldstore_token lease,
                                                    const khaoz_tiles_read_context* context, void** view,
                                                    khaoz_tiles_refusal* refusal) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (!clear_product_records(std::array{output_range(context)}, {}, view, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_descriptor(context); status != KHAOZ_OK)
            return status;
        const auto need = context->expected_binding == 0 ? product_need::world : product_need::catalog;
        std::shared_ptr<const version> owner;
        if (const auto status = acquire_product(lease, context, need, owner, *refusal); status != KHAOZ_OK || !owner)
            return status;
        const khaoz::fp::FpScope scope;
        *view = new held_tile_queries(scope, std::move(owner), need);
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_release_query_view(void* view) {
    delete static_cast<held_tile_queries*>(view);
    return KHAOZ_OK;
}

khaoz_status KHAOZ_CALL khaoz_tiles_query_corner_cm(const void* view, khaoz_tiles_tile_coord tile, std::int16_t* height,
                                                    khaoz_tiles_product_outcome* outcome) {
    return khaoz::abi::guard([&] {
        return answer_held_query(view, height, outcome, [&](const held_tile_queries& source, product_outcome& failure) {
            const tile_coord corner{tile.x, tile.z, tile.plane};
            const auto index = local_index(corner);
            if (static_cast<std::uint32_t>(corner.plane) < static_cast<std::uint32_t>(source.geometry().plane_count))
                if (const auto* values =
                        authored_lattice(source.resident(region_of(corner.x, corner.z)), corner.plane, index))
                    return values[index];
            const khaoz::fp::FpScope scope;
            return legacy_corner(scope, source.read(), corner, failure).height_cm;
        });
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_query_lattice_height(const void* view, std::int32_t plane,
                                                         khaoz_tiles_height_point point, float* height,
                                                         khaoz_tiles_product_outcome* outcome) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&] {
        return answer_held_query(view, height, outcome, [&](const held_tile_queries& source, product_outcome& failure) {
            const height_request question{point.world_x, point.world_z, plane};
            if (static_cast<std::uint32_t>(plane) < static_cast<std::uint32_t>(source.geometry().plane_count)) {
                const auto cell = cell_under(scope, source.geometry(), question);
                if (const auto value =
                        authored_bilinear(source.resident(region_of(cell.west, cell.south)), cell, plane))
                    return *value;
            }
            return bilinear_height(scope, source.read(), question, failure).metres;
        });
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_query_walk_height(const void* view, std::int32_t plane,
                                                      khaoz_tiles_height_point point, khaoz_tiles_height_result* height,
                                                      khaoz_tiles_product_outcome* outcome) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto* source = static_cast<const held_tile_queries*>(view);
        const std::array inputs{output_range(source)};
        if (!clear_product_records(inputs, {}, height, outcome) || !source->has_catalog())
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (source->surface_reach() < 0)
            return KHAOZ_OK;

        const khaoz::fp::FpScope scope;
        const height_request question{point.world_x, point.world_z, plane};
        const auto window = walk_window(scope, source->geometry(), question, source->surface_reach());
        if (!window)
            return KHAOZ_OK;
        const auto first = region_of(window->west, window->south), last = region_of(window->east, window->north);
        product_outcome failure;
        height_result result{};
        if (first == last) {
            if (const auto* region = source->resident(first); region && object_count(*region) != 0)
                result = walk_height_in_region(scope, source->read(), *region, *window, question, failure);
        } else {
            result = walk_height_in_window(scope, source->read(), *window, question, failure);
        }
        if (failure.failed())
            *outcome = outcome_record(failure);
        else
            *height = result_record(result);
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_query_heights(const void* view, std::int32_t plane,
                                                  const khaoz_tiles_height_point* points, std::uint32_t count,
                                                  khaoz_tiles_height_result* heights, std::uint32_t kind,
                                                  khaoz_tiles_product_outcome* outcome) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto* held = static_cast<const held_tile_queries*>(view);
        const std::array inputs{output_range(held), output_range(points, count)};
        const std::array destinations{output_range(heights, count)};
        if (!clear_product_records(inputs, destinations, outcome) || kind > KHAOZ_TILES_HEIGHT_WALK)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto source = held->read();
        if (kind == KHAOZ_TILES_HEIGHT_WALK && !source.catalog)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        product_outcome failure;
        read_height_kind(scope, source, static_cast<khaoz_tiles_height_kind>(kind), plane, {points, count},
                         {heights, count}, failure);
        if (failure.failed())
            *outcome = outcome_record(failure);
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_query_body_height(const void* view, std::int32_t plane,
                                                      khaoz_tiles_height_point point, std::uint8_t with_walk,
                                                      float* height, khaoz_tiles_product_outcome* outcome) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (const auto* source = static_cast<const held_tile_queries*>(view);
            source && with_walk != 0 && !source->has_catalog()) {
            static_cast<void>(clear_product_records(std::array{output_range(source)}, {}, height, outcome));
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        return answer_held_query(view, height, outcome, [&](const held_tile_queries& held, product_outcome& failure) {
            const auto reader = held.read();
            const height_request request{point.world_x, point.world_z, plane};
            auto ground = drawn_height(scope, reader, request, failure);
            if (failure.failed())
                return 0.F;
            if (!ground.found)
                ground = bilinear_height(scope, reader, request, failure);
            if (failure.failed() || with_walk == 0)
                return ground.metres;
            const auto window = walk_window(scope, held.geometry(), request, held.surface_reach());
            if (!window)
                return ground.metres;
            const auto step = walk_height_in_window(scope, reader, *window, request, failure);
            return step.found && step.metres > ground.metres ? step.metres : ground.metres;
        });
    });
}
