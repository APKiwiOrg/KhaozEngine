#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/json/utf16_text.hpp"
#include "worlddata/tiles/collider_rows.hpp"
#include "worlddata/tiles/ground_snapshot.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <limits>
#include <span>
#include <vector>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

khaoz_tiles_vec3 vector_of(vec3 value) noexcept { return {value.x, value.y, value.z}; }

khaoz_status missing_height(const missing_collider_height& problem, khaoz_tiles_refusal& refusal) {
    const auto& [kind, archetype_id, object] = problem;
    refusal_detail error;
    error.reason = KHAOZ_TILES_REASON_COLLIDER_COLLISION_HEIGHT_MISSING;
    if (const auto key = ordinal_key(archetype_id)) {
        error.archetype_id.emplace();
        json::append_utf8(*error.archetype_id, *key);
    }
    error.object_id = object.id;
    error.tile_x = object.x;
    error.tile_z = object.z;
    error.tile_plane = object.plane;
    error.collision_kind = static_cast<std::int32_t>(kind);
    return input_result(KHAOZ_ERROR_INVALID_ARGUMENT, error, refusal);
}

// A larger count is not trusted, because rows that the list drops could ask for room that nobody has.
constexpr std::uint64_t most_counted_rows = std::uint64_t{1} << 22U;

khaoz_status fit_colliders(collider_list_size size, const khaoz_tiles_collider_buffers& buffers,
                           khaoz_tiles_collider_counts& counts) {
    return size_product<product_size>(
        {{size.rows, buffers.row_capacity, {counts.rows_written, counts.rows_required}},
         {size.points, buffers.point_capacity, {counts.points_written, counts.points_required}}});
}

khaoz_status give_colliders(const collider_list& found, bool counted, const khaoz_tiles_collider_buffers& buffers,
                            khaoz_tiles_collider_counts& counts) {
    collider_list_size size{found.rows.size(), 0};
    for (const auto& mesh : found.meshes)
        size.points += mesh.positions.size();
    if (!counted)
        if (const auto status = fit_colliders(size, buffers, counts); status != KHAOZ_OK)
            return status;
    if (size.rows > counts.rows_required || size.points > counts.points_required)
        return KHAOZ_ERROR_INTERNAL;

    std::uint32_t first = 0;
    for (std::size_t i = 0; i < found.rows.size(); ++i) {
        const auto& row = found.rows[i];
        auto& record = buffers.rows[i];
        record = {};
        record.kind = static_cast<std::uint8_t>(row.kind);
        record.region = {row.region.rx, row.region.rz};
        record.object_id = row.object_id;
        record.tile = {row.tile.x, row.tile.z, row.tile.plane};
        record.position = vector_of(row.centre);
        record.half_extents = vector_of(row.half_extents);
        std::ranges::copy(std::array{row.orientation.x, row.orientation.y, row.orientation.z, row.orientation.w},
                          std::begin(record.orientation));
        record.minimum = vector_of(row.bounds.min);
        record.maximum = vector_of(row.bounds.max);
        if (row.kind == static_collider_kind::ground) {
            const auto& mesh = found.meshes[row.mesh];
            const auto count = static_cast<std::uint32_t>(mesh.positions.size());
            record.mesh_first = first;
            record.mesh_count = count;
            std::ranges::transform(mesh.positions, buffers.positions + first, vector_of);
            std::ranges::copy(mesh.indices, buffers.indices + first);
            first += count;
        }
    }
    counts.rows_written = static_cast<std::uint32_t>(found.rows.size());
    counts.points_written = first;
    std::ranges::transform(found.hash, std::begin(counts.hash), std::to_integer<std::uint8_t>);
    return KHAOZ_OK;
}

khaoz_status give_ground(const ground_snapshot& found, const khaoz_tiles_ground_snapshot_buffers& buffers,
                         khaoz_tiles_ground_snapshot_counts& counts) {
    if (found.cells.size() > counts.cells_required || found.triangles.size() > counts.triangles_required)
        return KHAOZ_ERROR_INTERNAL;

    for (std::size_t i = 0; i < found.cells.size(); ++i) {
        const auto& cell = found.cells[i];
        buffers.cells[i] = {cell.x, cell.z, static_cast<std::uint32_t>(cell.first), cell.count};
    }
    std::ranges::transform(found.triangles, buffers.triangles, [](const movement_triangle& row) {
        return khaoz_tiles_ground_snapshot_triangle{
            row.a, row.b, row.c, 0, vector_of(row.first), vector_of(row.second), vector_of(row.third)};
    });
    counts.cells_written = static_cast<std::uint32_t>(found.cells.size());
    counts.triangles_written = static_cast<std::uint32_t>(found.triangles.size());
    counts.minimum_y = found.min_y;
    counts.maximum_y = found.max_y;
    std::ranges::transform(found.fingerprint, std::begin(counts.fingerprint), std::to_integer<std::uint8_t>);
    std::ranges::transform(found.content_id, std::begin(counts.content_id), std::to_integer<std::uint8_t>);
    return KHAOZ_OK;
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_read_colliders(khaoz_worldstore_token lease,
                                                   const khaoz_tiles_read_context* context,
                                                   const khaoz_tiles_collider_options* options,
                                                   const khaoz_tiles_collider_buffers* buffers,
                                                   khaoz_tiles_collider_counts* counts,
                                                   khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context), output_range(options), output_range(buffers)};
        std::array<output_range, 3> destinations;
        if (inputs.back().valid)
            destinations = {output_range(buffers->rows, buffers->row_capacity),
                            output_range(buffers->positions, buffers->point_capacity),
                            output_range(buffers->indices, buffers->point_capacity)};
        if (!clear_product_records(inputs, destinations, counts, outcome, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto positive = [](float size) { return std::isfinite(size) && size > 0.0F; };
        if (!positive(options->wall_thickness) || !positive(options->deck_thickness))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        bool counted = true;
        return read_measured_product(
            {lease, context, product_need::catalog}, *outcome, *refusal,
            [](const auto& owner, auto&) { return count_colliders(*owner); },
            [&](collider_list_size size) {
                counted = size.rows <= most_counted_rows;
                return counted ? fit_colliders(size, *buffers, *counts) : khaoz_status{KHAOZ_OK};
            },
            [&](const auto& owner, auto& failure) {
                return build_colliders(scope, *owner,
                                       {options->wall_thickness, options->blocked_height, options->deck_thickness},
                                       failure);
            },
            [&](const auto& found) {
                return found.missing_height ? missing_height(*found.missing_height, *refusal)
                                            : give_colliders(found, counted, *buffers, *counts);
            });
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_read_ground_snapshot(
    khaoz_worldstore_token lease, const khaoz_tiles_read_context* context, std::uint8_t content_id,
    const khaoz_tiles_ground_snapshot_buffers* buffers, khaoz_tiles_ground_snapshot_counts* counts,
    khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context), output_range(buffers)};
        std::array<output_range, 2> destinations;
        if (inputs.back().valid)
            destinations = {output_range(buffers->cells, buffers->cell_capacity),
                            output_range(buffers->triangles, buffers->triangle_capacity)};
        if (!clear_product_records(inputs, destinations, counts, outcome, refusal) || content_id > 1)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        return read_measured_product(
            {lease, context, product_need::world}, *outcome, *refusal,
            [](const auto& owner, auto&) { return count_ground_snapshot(*owner); },
            [&](ground_snapshot_size size) {
                return size_product<product_size>(
                    {{size.cells, buffers->cell_capacity, {counts->cells_written, counts->cells_required}},
                     {size.triangles,
                      buffers->triangle_capacity,
                      {counts->triangles_written, counts->triangles_required}}});
            },
            [&](const auto& owner, auto& failure) { return capture_ground(scope, *owner, content_id != 0, failure); },
            [&](const auto& found) { return give_ground(found, *buffers, *counts); });
    });
}
