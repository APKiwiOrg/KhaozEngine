#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/ground_triangles.hpp"

#include <algorithm>
#include <array>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

struct cell_cut_result {
    cell_desc cell;
    std::array<ground_triangle, 4> triangles;
};

khaoz_tiles_cell_desc cell_record(const cell_desc& cell) noexcept {
    khaoz_tiles_cell_desc record{};
    record.underlay = cell.underlay;
    record.overlay = cell.overlay;
    record.settings = cell.settings;
    record.authored_shape = cell.authored_shape;
    record.raw_rotation = cell.raw_rotation;
    record.effective_cut = cell.effective_cut;
    record.split_sw_ne = cell.split_sw_ne ? 1 : 0;
    record.drawable = cell.drawable ? 1 : 0;
    record.triangle_count = cell.triangle_count;
    return record;
}

khaoz_tiles_lattice_triangle triangle_record(const ground_triangle& triangle) noexcept {
    const auto label = [](const ground_vertex& vertex) { return static_cast<std::uint8_t>(vertex.label); };
    return {label(triangle.a), label(triangle.b), label(triangle.c),
            static_cast<std::uint8_t>(triangle.overlay ? 1 : 0)};
}

template <class Reserved> bool all_clear(const Reserved& bytes) noexcept {
    return std::ranges::all_of(bytes, [](std::uint8_t byte) { return byte == 0; });
}
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_is_drawable(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                                khaoz_tiles_tile_coord tile, uint8_t* drawable,
                                                khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context)};
        if (!clear_product_records(inputs, {}, drawable, outcome, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            return is_drawable(product_view_of(*owner, product_need::world), {tile.x, tile.z, tile.plane}, failure);
        };
        const auto deliver = [&](bool draws) -> khaoz_status {
            *drawable = draws ? 1 : 0;
            return KHAOZ_OK;
        };
        return read_product({lease, context, product_need::world}, *outcome, *refusal, evaluate, deliver);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_describe_cell(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                                  const khaoz_tiles_cell_request* request, khaoz_tiles_cell_desc* cell,
                                                  const khaoz_tiles_triangle_buffers* buffers,
                                                  khaoz_tiles_triangle_counts* counts,
                                                  khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context), output_range(request), output_range(buffers)};
        const std::array destinations{
            valid_span(buffers, 1) ? output_range(buffers->triangles, buffers->triangle_capacity) : output_range()};
        if (!clear_product_records(inputs, destinations, cell, counts, outcome, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_descriptor(request); status != KHAOZ_OK)
            return status;
        if (request->include_no_draw > 1 || !all_clear(request->reserved) || buffers->reserved != 0)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            cell_cut_result cut{};
            cut.cell = describe_ground(scope, *owner, {request->tile.x, request->tile.z, request->tile.plane},
                                       request->include_no_draw != 0, cut.triangles, failure);
            return cut;
        };
        const auto deliver = [&](const cell_cut_result& cut) -> khaoz_status {
            std::array<khaoz_tiles_lattice_triangle, 4> rows{};
            std::ranges::transform(cut.triangles, rows.begin(), triangle_record);
            const auto status = copy_product(
                {product_array(std::span(rows).first(cut.cell.triangle_count), buffers->triangles,
                               buffers->triangle_capacity, {counts->triangles_written, counts->triangles_required})});
            if (status == KHAOZ_OK)
                *cell = cell_record(cut.cell);
            return status;
        };
        return read_product({lease, context, product_need::world}, *outcome, *refusal, evaluate, deliver);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_lattice_position(khaoz_worldstore_token lease,
                                                     const khaoz_tiles_read_context* context,
                                                     const khaoz_tiles_lattice_request* request,
                                                     khaoz_tiles_vec3* position, khaoz_tiles_product_outcome* outcome,
                                                     khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context), output_range(request)};
        if (!clear_product_records(inputs, {}, position, outcome, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_descriptor(request); status != KHAOZ_OK)
            return status;
        if (!all_clear(request->reserved))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto evaluate = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            const auto view = product_view_of(*owner, product_need::world);
            return locate_lattice_point(scope, view, {request->tile.x, request->tile.z, request->tile.plane},
                                        static_cast<lattice_point>(request->point),
                                        {request->origin_x, request->origin_z, view.geometry.tile_size}, failure);
        };
        const auto deliver = [&](const vec3& at) -> khaoz_status {
            *position = {at.x, at.y, at.z};
            return KHAOZ_OK;
        };
        return read_product({lease, context, product_need::world}, *outcome, *refusal, evaluate, deliver);
    });
}
