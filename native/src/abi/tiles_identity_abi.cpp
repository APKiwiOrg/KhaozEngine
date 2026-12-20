#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_outputs.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worlddata/tiles/tile_identity.hpp"

#include <cstring>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

bool overlaps_cases(output_range out, std::span<const khaoz_tiles_hash_case> cases) {
    return std::ranges::any_of(cases, [&](const auto& row) {
        return out.intersects(output_range(row.raw, row.count)) || out.intersects(output_range(row.lower, row.count));
    });
}
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_set_canonical(khaoz_worldstore_token token, const khaoz_tiles_canonical_desc* desc,
                                                  khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const bool sized = valid_span(desc, 1) && desc->byte_size == sizeof(*desc);
        const auto payload = sized ? output_range(desc->canonical.bytes, desc->canonical.count) : output_range(desc, 0);
        if (!clear_refusal(refusal, {output_range(desc), payload}) || !sized)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (desc->abi_version != KHAOZ_NATIVE_ABI_VERSION)
            return KHAOZ_ERROR_UNSUPPORTED;
        std::span<const uint8_t> bytes;
        if (auto status = byte_view(&desc->canonical, bytes); status != KHAOZ_OK)
            return status;
        std::shared_ptr<document> owner;
        if (auto status = acquire_document(token, owner); status != KHAOZ_OK)
            return status;
        std::shared_ptr<const version> producing;
        if (auto status = acquire_leased_version(desc->lease, producing); status != KHAOZ_OK)
            return status;
        refusal_detail error;
        auto status = set_canonical(*owner, scope, token, *producing, *desc, error);
        return input_result(status, error, *refusal);
    });
}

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
        if (context->abi_version != KHAOZ_NATIVE_ABI_VERSION)
            return KHAOZ_ERROR_UNSUPPORTED;
        for (const auto& row : cases)
            if (row.present > 1 || (!row.present && row.count != 0) || !valid_span(row.raw, row.count) ||
                !valid_span(row.lower, row.count))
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
