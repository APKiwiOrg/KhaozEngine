#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_outputs.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worlddata/tiles/catalog_copy.hpp"

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

template <class Operation>
khaoz_status update(khaoz_worldstore_token token, khaoz_tiles_publication_info* info, khaoz_tiles_refusal* refusal,
                    Operation operation) {
    if (!clear_outputs(info, refusal))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    std::shared_ptr<document> owner;
    if (const auto status = acquire_document(token, owner); status != KHAOZ_OK)
        return status;
    refusal_detail error;
    const auto status = operation(catalog_request{*owner, token, *info, error});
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
        const bool valid = clear_outputs(info, refusal, {output_range(source)});
        std::shared_ptr<document> owner;
        const auto acquired = acquire_document(token, owner);
        if (acquired != KHAOZ_OK)
            return valid ? acquired : KHAOZ_ERROR_INVALID_ARGUMENT;
        if (!valid) {
            abort_catalog(*owner, token);
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        refusal_detail error;
        khaoz_status status{};
        try {
            status = append_catalog({*owner, token, *info, error}, scope, ordinal, source);
        } catch (...) {
            abort_catalog(*owner, token);
            throw;
        }
        if (status != KHAOZ_OK)
            abort_catalog(*owner, token);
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
        if (!clear_outputs(counts, refusal, {output_range(context), output_range(buffers)}) ||
            !valid_span(context, 1) || context->byte_size != sizeof(*context) || !valid_span(buffers, 1))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (context->abi_version != KHAOZ_NATIVE_ABI_VERSION)
            return KHAOZ_ERROR_UNSUPPORTED;
        const auto valid = [&](const uint8_t* ptr, uint32_t capacity) {
            const output_range range(ptr, capacity);
            return valid_span(ptr, capacity) && !range.intersects(output_range(context)) &&
                   !range.intersects(output_range(buffers)) && !range.intersects(output_range(counts)) &&
                   !range.intersects(output_range(refusal));
        };
        if (!valid(buffers->materials, buffers->material_capacity) ||
            !valid(buffers->archetypes, buffers->archetype_capacity) ||
            output_range(buffers->materials, buffers->material_capacity)
                .intersects(output_range(buffers->archetypes, buffers->archetype_capacity)))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        std::shared_ptr<const version> snapshot;
        if (const auto status = acquire_leased_version(token, snapshot); status != KHAOZ_OK)
            return status;
        refusal_detail error;
        const auto status = copy_catalog(*snapshot, *context, *buffers, *counts, error);
        return input_result(status, error, *refusal);
    });
}
