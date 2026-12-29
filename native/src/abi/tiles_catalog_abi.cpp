#include "abi_guard.hpp"
#include "abi_version.hpp"
#include "common/fp_scope.hpp"
#include "tiles_outputs.hpp"
#include "worlddata/tiles/catalog_copy.hpp"
#include "worldstore_document.hpp"

#include <utility>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

template <class Operation>
khaoz_status update(khaoz_worldstore_token token, khaoz_tiles_publication_info* info, khaoz_tiles_refusal* refusal,
                    Operation operation) {
    if (!clear_outputs(info, refusal))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    std::shared_ptr<registered_document> owner;
    if (const auto status = acquire_document(token, owner); status != KHAOZ_OK)
        return status;
    refusal_detail error;
    const auto status = operation(catalog_request{owner->data, owner->lineage, *info, error, owner->catalog_active});
    if (status == KHAOZ_OK)
        owner->catalog_active = info->selection == KHAOZ_TILES_BUILDING;
    return input_result(status, error, *refusal);
}
} // namespace

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_tiles_begin_catalog(khaoz_worldstore_token token, uint32_t count,
                                                  khaoz_tiles_publication_info* info, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&] {
        return update(token, info, refusal,
                      [&](const catalog_request& request) { return begin_catalog(request, count); });
    });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_tiles_load_catalog_source(khaoz_worldstore_token token, uint32_t ordinal,
                                                        const khaoz_tiles_catalog_source* source,
                                                        khaoz_tiles_publication_info* info,
                                                        khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const bool valid = clear_source_outputs(source, info, refusal);
        std::shared_ptr<registered_document> owner;
        const auto acquired = acquire_document(token, owner);
        if (acquired != KHAOZ_OK)
            return valid ? acquired : KHAOZ_ERROR_INVALID_ARGUMENT;
        // Consume permission before any fallible work. Even an allocation failure must require a new begin.
        const bool active = std::exchange(owner->catalog_active, false);
        if (!valid)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        refusal_detail error;
        const auto status = append_catalog({owner->data, owner->lineage, *info, error, active}, scope, ordinal, source);
        if (status == KHAOZ_OK)
            owner->catalog_active = true;
        return input_result(status, error, *refusal);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_finish_catalog(khaoz_worldstore_token token, khaoz_tiles_publication_info* info,
                                                   khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&] { return update(token, info, refusal, finish_catalog); });
}

khaoz_status KHAOZ_CALL khaoz_tiles_copy_catalog(khaoz_worldstore_token token, const khaoz_tiles_read_context* context,
                                                 khaoz_tiles_catalog_buffers* buffers,
                                                 khaoz_tiles_catalog_counts* counts, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (!clear_copy_outputs(buffers, counts, refusal, context) || !sized_descriptor(context))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (context->abi_version != khaoz::current_abi_version())
            return KHAOZ_ERROR_UNSUPPORTED;
        std::shared_ptr<const version> snapshot;
        if (const auto status = acquire_leased_version(token, snapshot); status != KHAOZ_OK)
            return status;
        refusal_detail error;
        const auto status = copy_catalog(*snapshot, *context, *buffers, *counts, error);
        return input_result(status, error, *refusal);
    });
}
