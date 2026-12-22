#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/collision_map.hpp"
#include "worldstore_document.hpp"

#include <array>
#include <optional>
#include <stdexcept>
#include <vector>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

bool overlaps_patch(output_range output, const khaoz_tiles_map_patch* patch) noexcept {
    if (output.intersects(output_range(patch)))
        return true;
    if (!sized_descriptor(patch))
        return false;
    const output_range regions(patch->regions, patch->region_count);
    if (output.intersects(regions) || output.intersects(output_range(patch->order, patch->order_count)))
        return true;
    return regions.valid && std::ranges::any_of(std::span(patch->regions, patch->region_count), [&](const auto& row) {
               return output.intersects(output_range(row.flags, row.flag_count));
           });
}

/// Returns nothing for an unknown action, a nonzero reserved byte or a bad flag span.
std::optional<map_region_change> read_change(const khaoz_tiles_map_region& row) {
    if (std::ranges::any_of(row.reserved, [](auto byte) { return byte != 0; }))
        return std::nullopt;
    map_region_change change{{row.key.rx, row.key.rz}, std::nullopt};
    if (row.action == KHAOZ_TILES_REMOVE)
        return row.flags || row.flag_count != 0 ? std::nullopt : std::optional(change);
    if (row.action != KHAOZ_TILES_UPSERT || !valid_span(row.flags, row.flag_count))
        return std::nullopt;
    change.flags.emplace(row.flags, row.flag_count);
    return change;
}

khaoz_status publish_map(registered_document& owner, const khaoz_tiles_map_patch& input,
                         khaoz_tiles_publication_info& info, khaoz_tiles_refusal& refusal) {
    if (input.reserved != 0 || !valid_span(input.regions, input.region_count) ||
        !valid_span(input.order, input.order_count))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    std::vector<map_region_change> regions;
    regions.reserve(input.region_count);
    for (const auto& row : std::span(input.regions, input.region_count)) {
        const auto change = read_change(row);
        if (!change)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        regions.push_back(*change);
    }
    std::vector<region_coord> order;
    order.reserve(input.order_count);
    for (const auto& key : std::span(input.order, input.order_count))
        order.push_back({key.rx, key.rz});

    refusal_detail error;
    const auto status =
        apply_map_patch(owner.data, owner.lineage,
                        {input.lineage, input.expected_base, input.plane_count, regions, order}, info, error);
    return error.admission_reason ? input_result(KHAOZ_ERROR_INVALID_ARGUMENT, error, refusal) : status;
}

struct map_rows {
    std::vector<khaoz_tiles_region_coord> keys;
    std::vector<std::uint16_t> flags;
};

map_rows flatten(const collision_map_view& map) {
    map_rows rows;
    rows.keys.reserve(map.order.size());
    rows.flags.reserve(map.order.size() * static_cast<std::size_t>(map.plane_count) * plane_tiles);
    for (const auto region : map.order) {
        const auto* flags = map.flags(region);
        if (!flags)
            throw std::logic_error("A map lists a region it does not store");
        rows.keys.push_back({region.rx, region.rz});
        rows.flags.insert(rows.flags.end(), flags->begin(), flags->end());
    }
    return rows;
}
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_patch_collision_map(khaoz_worldstore_token token,
                                                        const khaoz_tiles_map_patch* patch,
                                                        khaoz_tiles_publication_info* info,
                                                        khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (!clear_disjoint_outputs(info, refusal, [&](output_range output) { return overlaps_patch(output, patch); }))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_descriptor(patch); status != KHAOZ_OK)
            return status;
        std::shared_ptr<registered_document> owner;
        if (const auto status = acquire_document(token, owner); status != KHAOZ_OK)
            return status;
        return publish_map(*owner, *patch, *info, *refusal);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_read_map(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                             const khaoz_tiles_map_buffers* buffers, khaoz_tiles_map_counts* counts,
                                             khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context), output_range(buffers)};
        std::array<output_range, 2> destinations;
        if (inputs.back().valid)
            destinations = {output_range(buffers->keys, buffers->key_capacity),
                            output_range(buffers->flags, buffers->flag_capacity)};
        if (!clear_product_records(inputs, destinations, counts, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_descriptor(context); status != KHAOZ_OK)
            return status;
        std::shared_ptr<const version> snapshot;
        if (const auto status = acquire_leased_version(lease, snapshot); status != KHAOZ_OK)
            return status;
        refusal_detail error;
        error.admission_reason = admit_map(*snapshot, *context).reason;
        if (error.admission_reason)
            return input_result(KHAOZ_ERROR_INVALID_ARGUMENT, error, *refusal);
        const auto map = map_view(*snapshot);
        const auto sizes = copy_sizes(map.order.size(), map.plane_count);
        if (!sizes)
            return KHAOZ_ERROR_UNSUPPORTED;
        if (buffers->key_capacity < sizes->keys || buffers->flag_capacity < sizes->flags) {
            counts->plane_count = map.plane_count;
            counts->keys_required = sizes->keys;
            counts->flags_required = sizes->flags;
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        }
        const auto rows = flatten(map);
        counts->plane_count = map.plane_count;
        return copy_product(
            {{rows.keys, buffers->keys, buffers->key_capacity, {counts->keys_written, counts->keys_required}},
             {rows.flags, buffers->flags, buffers->flag_capacity, {counts->flags_written, counts->flags_required}}});
    });
}
