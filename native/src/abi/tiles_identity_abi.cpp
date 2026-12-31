#include "abi_guard.hpp"
#include "abi_version.hpp"
#include "common/fp_scope.hpp"
#include "tiles_outputs.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/tile_identity.hpp"
#include "worldstore_document.hpp"

#include <algorithm>
#include <cstring>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

bool overlaps_cases(output_range out, std::span<const khaoz_tiles_hash_case> cases) {
    return std::ranges::any_of(cases, [&](const auto& row) {
        return out.intersects(output_range(row.raw, row.count)) || out.intersects(output_range(row.lower, row.count));
    });
}

bool valid_case(const khaoz_tiles_hash_case& row) {
    return row.present <= 1 && (row.present || row.count == 0) && valid_span(row.raw, row.count) &&
           valid_span(row.lower, row.count);
}
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_read_identity(khaoz_worldstore_token token, const khaoz_tiles_read_context* context,
                                                  uint32_t kind, const khaoz_tiles_hash_case* unloaded, uint32_t count,
                                                  khaoz_tiles_digest256* digest, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const bool valid = valid_span(unloaded, count);
        auto cases = valid ? std::span(unloaded, count) : std::span<const khaoz_tiles_hash_case>{};
        const auto overlap = [&](output_range out) {
            return out.intersects(output_range(context)) || out.intersects(output_range(unloaded, count)) ||
                   overlaps_cases(out, cases);
        };
        if (!clear_disjoint_outputs(digest, refusal, overlap) || !valid || !valid_span(context, 1) ||
            context->byte_size != sizeof(*context) || kind < KHAOZ_TILES_IDENTITY_WORLD ||
            kind > KHAOZ_TILES_IDENTITY_COMBINED || (kind == KHAOZ_TILES_IDENTITY_CATALOGS && count != 0))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (context->abi_version != khaoz::current_abi_version())
            return KHAOZ_ERROR_UNSUPPORTED;
        if (!std::ranges::all_of(cases, valid_case))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        std::shared_ptr<const version> snapshot;
        if (auto status = acquire_leased_version(token, snapshot); status != KHAOZ_OK)
            return status;
        hash_cases checked;
        refusal_detail error;
        auto status = identity_inputs(*snapshot, *context, kind, cases, checked, error);
        if (status != KHAOZ_OK)
            return input_result(status, error, *refusal);
        auto result = kind == KHAOZ_TILES_IDENTITY_WORLD      ? world_identity(scope, *snapshot, checked)
                      : kind == KHAOZ_TILES_IDENTITY_CATALOGS ? catalog_identity(scope, *snapshot)
                                                              : combined_identity(scope, *snapshot, checked);
        std::memcpy(digest->bytes, result.data(), result.size());
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_hash_manifest_regions(khaoz_worldstore_token lease,
                                                          const khaoz_tiles_read_context* context, float tile_size,
                                                          int32_t plane_count, float plane_height,
                                                          const khaoz_tiles_hash_case* regions, uint32_t count,
                                                          khaoz_tiles_digest256* digest, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const bool valid = valid_span(regions, count);
        const auto cases = valid ? std::span(regions, count) : std::span<const khaoz_tiles_hash_case>{};
        const auto overlap = [&](output_range out) {
            return out.intersects(output_range(context)) || out.intersects(output_range(regions, count)) ||
                   overlaps_cases(out, cases);
        };
        if (!clear_disjoint_outputs(digest, refusal, overlap) || !valid || !std::ranges::all_of(cases, valid_case) ||
            (lease == 0) != (context == nullptr))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        std::shared_ptr<const version> snapshot;
        if (lease != 0) {
            if (const auto status = acquire_product(lease, context, product_need::world, snapshot, *refusal);
                status != KHAOZ_OK || !snapshot)
                return status;
        }
        hash_cases hashes;
        refusal_detail error;
        if (const auto status = manifest_hash_inputs(cases, hashes, error); status != KHAOZ_OK)
            return input_result(status, error, *refusal);
        const auto result = manifest_identity(scope, snapshot.get(), {tile_size, plane_count, plane_height}, hashes);
        std::memcpy(digest->bytes, result.data(), result.size());
        return KHAOZ_OK;
    });
}
