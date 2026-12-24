#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/walk_rows.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <memory>
#include <span>
#include <vector>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

khaoz_tiles_walk_row row_record(const walk_descriptor& surface) noexcept {
    khaoz_tiles_walk_row record{};
    record.object_id = surface.object_id;
    record.region = {surface.source.region.rx, surface.source.region.rz};
    record.plane = surface.source.plane;
    record.object_slot = surface.source.object_slot;
    record.surface_slot = surface.source.surface_slot;
    record.archetype_key.offset_bytes = surface.archetype_key.offset_bytes;
    record.archetype_key.length_bytes = surface.archetype_key.length_bytes;
    record.archetype_key.present = surface.archetype_key.present ? 1 : 0;
    record.anchor_tile = {surface.anchor_tile.x, surface.anchor_tile.z, surface.anchor_tile.plane};
    record.rotated_size_x = surface.rotated_size_x;
    record.rotated_size_z = surface.rotated_size_z;
    record.mesh_min_x = surface.mesh_min_x;
    record.mesh_max_x = surface.mesh_max_x;
    record.mesh_min_z = surface.mesh_min_z;
    record.mesh_max_z = surface.mesh_max_z;
    record.anchor_local_x = surface.anchor_local_x;
    record.anchor_local_z = surface.anchor_local_z;
    record.legacy_world_x = surface.legacy_world_x;
    record.legacy_world_z = surface.legacy_world_z;
    record.anchor_y = surface.anchor_y;
    record.local_height = surface.local_height;
    record.top_y = surface.top_y;
    record.cos_yaw = surface.cos_yaw;
    record.sin_yaw = surface.sin_yaw;
    record.roof = surface.roof ? 1 : 0;
    record.valid = surface.valid ? 1 : 0;
    return record;
}
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_read_walk_rows(khaoz_worldstore_token lease,
                                                   const khaoz_tiles_read_context* context,
                                                   khaoz_tiles_region_coord region, int32_t plane,
                                                   const khaoz_tiles_walk_buffers* buffers,
                                                   khaoz_tiles_walk_counts* counts,
                                                   khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context), output_range(buffers)};
        std::array<output_range, 2> destinations;
        if (inputs.back().valid)
            destinations = {output_range(buffers->rows, buffers->row_capacity),
                            output_range(buffers->text, buffers->text_capacity)};
        if (!clear_product_records(inputs, destinations, counts, outcome, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto measure = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            walk_sizes sizes;
            count_walk_rows(scope, *owner, {region.rx, region.rz}, plane, sizes, failure);
            return sizes;
        };
        const auto fit = [&](const walk_sizes& sizes) {
            return size_product(
                {product_size{sizes.surfaces, buffers->row_capacity, {counts->rows_written, counts->rows_required}},
                 product_size{
                     sizes.text_bytes, buffers->text_capacity, {counts->text_written, counts->text_required}}});
        };
        const auto build = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
            return build_walk_rows(scope, *owner, {region.rx, region.rz}, plane, failure);
        };
        const auto deliver = [&](const walk_product& product) {
            std::vector<khaoz_tiles_walk_row> rows(product.surfaces.size());
            std::ranges::transform(product.surfaces, rows.begin(), row_record);
            return copy_product(
                {{rows, buffers->rows, buffers->row_capacity, {counts->rows_written, counts->rows_required}},
                 {product.text_utf16le,
                  buffers->text,
                  buffers->text_capacity,
                  {counts->text_written, counts->text_required}}});
        };
        return read_measured_product({lease, context, product_need::catalog}, *outcome, *refusal, measure, fit, build,
                                     deliver);
    });
}
