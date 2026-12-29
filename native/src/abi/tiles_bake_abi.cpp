#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_handles.hpp"
#include "tiles_map_io.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/collision_bake.hpp"
#include "worlddata/tiles/collision_map.hpp"
#include "worlddata/tiles/collision_rebake.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <cstring>
#include <memory>
#include <type_traits>
#include <vector>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

collision_handle_table<const collision_result> collision_results;

khaoz_status check_request(const khaoz_tiles_collision_request* request) noexcept {
    if (const auto status = check_descriptor(request); status != KHAOZ_OK)
        return status;
    if (request->mode == KHAOZ_TILES_COLLISION_INCREMENTAL)
        return std::ranges::all_of(request->reserved, [](auto byte) { return byte == 0; })
                   ? check_descriptor(&request->prior_context)
                   : KHAOZ_ERROR_INVALID_ARGUMENT;
    khaoz_tiles_collision_request full{};
    full.byte_size = request->byte_size;
    full.abi_version = request->abi_version;
    static_assert(std::has_unique_object_representations_v<khaoz_tiles_collision_request>);
    return std::memcmp(request, &full, sizeof(full)) == 0 ? KHAOZ_OK : KHAOZ_ERROR_INVALID_ARGUMENT;
}

/// Whether 32-bit counts can describe the result. A plane count below one bakes nothing and ends in an outcome.
bool countable(const version& world) {
    const auto view = product_view_of(world, product_need::world);
    return view.geometry.plane_count < 1 || copy_sizes(view.order.size(), view.geometry.plane_count).has_value();
}

khaoz_tiles_region_coord key_record(region_coord key) noexcept { return {key.rx, key.rz}; }

std::vector<khaoz_tiles_collision_region> region_records(const std::vector<collision_region>& regions) {
    std::vector<khaoz_tiles_collision_region> records(regions.size());
    std::ranges::transform(regions, records.begin(), [](const collision_region& row) {
        return khaoz_tiles_collision_region{key_record(row.region), static_cast<std::uint32_t>(row.flag_offset),
                                            static_cast<std::uint32_t>(row.flag_count)};
    });
    return records;
}

std::vector<khaoz_tiles_collision_operation> operation_records(const std::vector<collision_operation>& operations) {
    std::vector<khaoz_tiles_collision_operation> records(operations.size());
    std::ranges::transform(operations, records.begin(), [](const collision_operation& row) {
        return khaoz_tiles_collision_operation{key_record(row.region), static_cast<std::uint8_t>(row.action), {}};
    });
    return records;
}

class baked_shares {
  public:
    explicit baked_shares(std::span<khaoz_tiles_map_baked_region> reply) : reply_(reply) {}
    baked_shares(const baked_shares&) = delete;
    baked_shares& operator=(const baked_shares&) = delete;

    ~baked_shares() {
        for (auto& row : reply_.first(written_)) {
            khaoz_tiles_block_release(row.flags.block);
            row = {};
        }
    }

    [[nodiscard]] khaoz_status deliver(std::span<const live_map_change> blocks) {
        for (const auto& [region, flags] : blocks) {
            auto& row = reply_[written_];
            row = {key_record(region), {}};
            const auto status = export_block_share(flags->share(), flags->kind(), flags->count(), 0, row.flags);
            if (status != KHAOZ_OK)
                return status;
            ++written_;
        }
        written_ = 0;
        return KHAOZ_OK;
    }

  private:
    std::span<khaoz_tiles_map_baked_region> reply_;
    std::size_t written_ = 0;
};
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_bake_collision(khaoz_worldstore_token lease,
                                                   const khaoz_tiles_read_context* context,
                                                   const khaoz_tiles_collision_request* request,
                                                   khaoz_worldstore_token* result, khaoz_tiles_product_outcome* outcome,
                                                   khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context), output_range(request)};
        if (!clear_product_records(inputs, {}, result, outcome, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_request(request); status != KHAOZ_OK)
            return status;
        std::shared_ptr<const version> owner, prior;
        if (const auto status = acquire_product(lease, context, product_need::catalog, owner, *refusal);
            status != KHAOZ_OK || !owner)
            return status;
        const bool incremental = request->mode == KHAOZ_TILES_COLLISION_INCREMENTAL;
        if (incremental) {
            const auto status = acquire_map(request->prior_map, &request->prior_context, prior, *refusal);
            if (status != KHAOZ_OK || !prior)
                return status;
        }
        const tile_rect dirty{request->dirty.x, request->dirty.z, request->dirty.width, request->dirty.height};
        if (!(incremental ? can_rebake(*owner, map_view(*prior), dirty) : countable(*owner)))
            return KHAOZ_ERROR_UNSUPPORTED;
        const auto evaluate = [&](const std::shared_ptr<const version>& world, product_outcome& failure) {
            return std::make_shared<const collision_result>(
                incremental ? rebake_collision(scope, *world, map_view(*prior), dirty, request->plane, failure)
                            : bake_collision(scope, *world, failure));
        };
        const auto deliver = [&](const std::shared_ptr<const collision_result>& baked) {
            return collision_results.insert(baked, *result);
        };
        return deliver_product(owner, *outcome, evaluate, deliver);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_read_collision(khaoz_worldstore_token result,
                                                   const khaoz_tiles_collision_buffers* buffers,
                                                   khaoz_tiles_collision_counts* counts, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(buffers)};
        std::array<output_range, 3> destinations;
        if (inputs.front().valid)
            destinations = {output_range(buffers->regions, buffers->region_capacity),
                            output_range(buffers->flags, buffers->flag_capacity),
                            output_range(buffers->operations, buffers->operation_capacity)};
        if (!clear_product_records(inputs, destinations, counts, refusal) || buffers->reserved != 0)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        std::shared_ptr<const collision_result> baked;
        if (const auto status = collision_results.acquire(result, baked); status != KHAOZ_OK)
            return status;
        const auto regions = region_records(baked->regions);
        const auto operations = operation_records(baked->operations);
        counts->plane_count = baked->plane_count;
        return copy_product(
            {{regions, buffers->regions, buffers->region_capacity, {counts->regions_written, counts->regions_required}},
             {baked->flags, buffers->flags, buffers->flag_capacity, {counts->flags_written, counts->flags_required}},
             {operations,
              buffers->operations,
              buffers->operation_capacity,
              {counts->operations_written, counts->operations_required}}});
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_release_collision(khaoz_worldstore_token result) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&] { return collision_results.erase(result); });
}

khaoz_status KHAOZ_CALL khaoz_tiles_map_bake(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                             const uint64_t* ground_rows, uint32_t row_count,
                                             khaoz_tiles_map_baked_region* regions, uint32_t region_capacity,
                                             khaoz_tiles_map_bake_counts* counts, khaoz_tiles_product_outcome* outcome,
                                             khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context), output_range(ground_rows, row_count)};
        const std::array destinations{output_range(regions, region_capacity)};
        if (!clear_product_records(inputs, destinations, counts, outcome, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        std::shared_ptr<const version> owner;
        if (const auto status = acquire_product(lease, context, product_need::catalog, owner, *refusal);
            status != KHAOZ_OK || !owner)
            return status;
        const auto view = product_view_of(*owner, product_need::catalog);
        const auto planes = view.geometry.plane_count;
        if (planes > 0 && !copy_sizes(view.order.size(), planes))
            return KHAOZ_ERROR_UNSUPPORTED;
        if (row_count != 0 &&
            (planes < 1 || std::uint64_t{static_cast<uint32_t>(planes)} * region_edge * view.order.size() != row_count))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        *counts = {planes, block_count(view.order.size())};
        if (planes > 0 && region_capacity < counts->regions)
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        return deliver_product(
            owner, *outcome,
            [&](const auto&, product_outcome& failure) {
                return bake_map_blocks(view, {ground_rows, row_count}, failure);
            },
            [&](std::span<const live_map_change> blocks) {
                baked_shares shares({regions, region_capacity});
                return shares.deliver(blocks);
            });
    });
}
