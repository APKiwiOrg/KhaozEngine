#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_outputs.hpp"
#include "worlddata/tiles/handover.hpp"
#include "worldstore_document.hpp"

#include <array>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

template <class Visit> void visit_input(const khaoz_tiles_handover* desc, const Visit& visit) noexcept {
    visit(output_range(desc));
    if (check_descriptor(desc) != KHAOZ_OK)
        return;
    visit(output_range(desc->header));
    if (valid_span(desc->header, 1)) {
        const auto& head = *desc->header;
        visit(output_range(head.id.units, head.id.count));
        visit(output_range(head.display_name.units, head.display_name.count));
        visit(output_range(head.catalog_paths, head.catalog_path_count));
        if (valid_span(head.catalog_paths, head.catalog_path_count))
            for (const auto& path : std::span(head.catalog_paths, head.catalog_path_count))
                visit(output_range(path.units, path.count));
    }
    for (const auto* part : {desc->foliage, desc->clearance, desc->index, desc->catalogs}) {
        visit(output_range(part));
        if (check_descriptor(part) == KHAOZ_OK)
            visit(output_range(part->bytes, part->count));
    }
    visit(output_range(desc->regions, desc->region_count));
    if (valid_span(desc->regions, desc->region_count))
        for (const auto& row : std::span(desc->regions, desc->region_count)) {
            visit(output_range(row.planes, row.plane_count));
            visit(output_range(row.hash.units, row.hash.count));
        }
}

bool clear_handover_outputs(const khaoz_tiles_handover* desc, khaoz_tiles_publication_info* info,
                            khaoz_worldstore_lease_info* lease, khaoz_tiles_refusal* refusal) noexcept {
    const std::array outputs{output_range(info), output_range(lease), output_range(refusal)};
    std::array writable{outputs[0].valid, outputs[1].valid, outputs[2].valid};
    for (std::size_t i = 0; i < outputs.size(); ++i)
        for (std::size_t j = i + 1; j < outputs.size(); ++j)
            if (outputs[i].intersects(outputs[j]))
                writable[i] = writable[j] = false;
    visit_input(desc, [&](output_range input) {
        for (std::size_t i = 0; i < outputs.size(); ++i)
            writable[i] = writable[i] && !outputs[i].intersects(input);
    });
    if (writable[0])
        *info = {};
    if (writable[1])
        *lease = {};
    if (writable[2])
        *refusal = {};
    return writable[0] && writable[1] && writable[2];
}

khaoz_status refuse_publish(khaoz_tiles_refusal& refusal, khaoz_tiles_admission_reason reason) noexcept {
    refusal.present = refusal.has_reason = 1;
    refusal.family = KHAOZ_TILES_FAMILY_ADMISSION;
    refusal.reason = reason;
    return KHAOZ_OK;
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_prepare_version(khaoz_worldstore_token document_token,
                                                    const khaoz_tiles_handover* handover,
                                                    khaoz_tiles_publication_info* info,
                                                    khaoz_worldstore_lease_info* lease, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    if (!clear_handover_outputs(handover, info, lease, refusal))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (const auto status = check_descriptor(handover); status != KHAOZ_OK)
        return status;
    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<registered_document> owner;
        if (const auto status = acquire_document(document_token, owner); status != KHAOZ_OK)
            return status;
        refusal_detail error;
        const auto status = prepare_world(owner->data, owner->lineage, *handover, *info, *lease, error);
        return input_result(status, error, *refusal);
    });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes the document token before the lease.
khaoz_status KHAOZ_CALL khaoz_tiles_publish_version(khaoz_worldstore_token document_token, khaoz_worldstore_token lease,
                                                    khaoz_tiles_refusal* refusal) {
    if (!clear_output(refusal, {}))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<registered_document> owner;
        if (const auto status = acquire_document(document_token, owner); status != KHAOZ_OK)
            return status;
        std::shared_ptr<const version> snapshot;
        std::uint64_t lineage;
        if (const auto status = acquire_leased_version(lease, snapshot, lineage); status != KHAOZ_OK)
            return status;
        if (lineage != owner->lineage)
            return refuse_publish(*refusal, KHAOZ_TILES_WRONG_LINEAGE);
        if (uses_legacy_admission(*snapshot))
            return refuse_publish(*refusal, KHAOZ_TILES_WRONG_FAMILY);
        if (!owner->data.publish(*snapshot))
            return refuse_publish(*refusal, KHAOZ_TILES_STALE_BASE);
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_abandon_versions(khaoz_worldstore_token document_token,
                                                     khaoz_tiles_publication_info* shown) {
    if (!clear_output(shown, {}))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<registered_document> owner;
        if (const auto status = acquire_document(document_token, owner); status != KHAOZ_OK)
            return status;
        owner->data.abandon();
        const auto snapshot = owner->data.lease_current();
        if (snapshot->generation() != 0)
            *shown = publication_of(*snapshot, owner->lineage);
        return KHAOZ_OK;
    });
}
