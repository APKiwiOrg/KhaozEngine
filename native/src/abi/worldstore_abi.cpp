#include "abi_guard.hpp"
#include "abi_version.hpp"
#include "common/fp_scope.hpp"
#include "tiles_outputs.hpp"
#include "worldstore_document.hpp"
#include "worldstore_tokens.hpp"

#include <limits>
#include <utility>

namespace {

using namespace khaoz::worlddata;

struct leased_version {
    uint64_t lineage;
    version_lease snapshot;
};

auto& documents() {
    static token_table<registered_document, token_kind::document> table;
    return table;
}

auto& leases() {
    static token_table<const leased_version, token_kind::lease> table;
    return table;
}

static_assert(static_cast<uint8_t>(change_kind::added) == KHAOZ_WORLDSTORE_ADDED);
static_assert(static_cast<uint8_t>(change_kind::changed) == KHAOZ_WORLDSTORE_CHANGED);
static_assert(static_cast<uint8_t>(change_kind::removed) == KHAOZ_WORLDSTORE_REMOVED);
static_assert(static_cast<uint8_t>(change_cause::edit) == KHAOZ_WORLDSTORE_EDIT);
static_assert(static_cast<uint8_t>(change_cause::residency) == KHAOZ_WORLDSTORE_RESIDENCY);

} // namespace

khaoz_status khaoz::worlddata::acquire_document(khaoz_worldstore_token token,
                                                std::shared_ptr<registered_document>& value) {
    return documents().acquire(token, value);
}

khaoz_status khaoz::worlddata::acquire_document(khaoz_worldstore_token token, std::shared_ptr<document>& value) {
    std::shared_ptr<registered_document> owner;
    if (const auto status = acquire_document(token, owner); status != KHAOZ_OK)
        return status;
    value = std::shared_ptr<document>(owner, &owner->data);
    return KHAOZ_OK;
}

khaoz_status khaoz::worlddata::acquire_leased_version(khaoz_worldstore_token token,
                                                      std::shared_ptr<const version>& value) {
    std::uint64_t lineage;
    return acquire_leased_version(token, value, lineage);
}

khaoz_status khaoz::worlddata::acquire_leased_version(khaoz_worldstore_token token,
                                                      std::shared_ptr<const version>& value, std::uint64_t& lineage) {
    std::shared_ptr<const leased_version> lease;
    if (const auto status = leases().acquire(token, lease); status != KHAOZ_OK)
        return status;
    lineage = lease->lineage;
    value = std::shared_ptr<const version>(lease, lease->snapshot.get());
    return KHAOZ_OK;
}

khaoz_status khaoz::worlddata::prepare_leased_version(document& owner, std::uint64_t lineage,
                                                      khaoz_worldstore_lease_info& info) {
    // Takes the place in the table first, so no allocation can fail once prepare has changed the head.
    auto pending = std::make_shared<leased_version>(lineage, version_lease{});
    if (const auto status = leases().insert(pending, info.lease); status != KHAOZ_OK)
        return status;
    try {
        pending->snapshot = owner.prepare();
    } catch (...) {
        static_cast<void>(leases().erase(std::exchange(info.lease, 0)));
        throw;
    }
    info.generation = pending->snapshot->generation();
    return KHAOZ_OK;
}

khaoz_status KHAOZ_CALL khaoz_worldstore_create_document(const khaoz_worldstore_document_desc* desc,
                                                         khaoz_worldstore_token* token) {
    const khaoz::fp::FpScope fp;
    if (!tiles::clear_output(token, {tiles::output_range(desc)}) || !tiles::sized_descriptor(desc))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (desc->abi_version != khaoz::current_abi_version())
        return KHAOZ_ERROR_UNSUPPORTED;
    static document_lineages lineages;
    return khaoz::abi::guard([&] { return lineages.create(documents(), *token); });
}

khaoz_status KHAOZ_CALL khaoz_worldstore_destroy_document(khaoz_worldstore_token token) {
    const khaoz::fp::FpScope fp;
    return khaoz::abi::guard([&] { return documents().erase(token); });
}

khaoz_status KHAOZ_CALL khaoz_worldstore_lease_current(khaoz_worldstore_token token,
                                                       khaoz_worldstore_lease_info* info) {
    const khaoz::fp::FpScope fp;
    if (!tiles::clear_output(info, {}))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<registered_document> owner;
        if (const auto status = acquire_document(token, owner); status != KHAOZ_OK)
            return status;
        auto snapshot = owner->data.lease_current();
        const auto generation = snapshot->generation();
        const auto status =
            leases().insert(std::make_shared<const leased_version>(owner->lineage, std::move(snapshot)), info->lease);
        if (status == KHAOZ_OK)
            info->generation = generation;
        return status;
    });
}

khaoz_status KHAOZ_CALL khaoz_worldstore_release_lease(khaoz_worldstore_token lease) {
    const khaoz::fp::FpScope fp;
    return khaoz::abi::guard([&] { return leases().erase(lease); });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_worldstore_read_changes(khaoz_worldstore_token from_lease,
                                                      khaoz_worldstore_token to_lease, khaoz_worldstore_change* dst,
                                                      uint32_t cap, khaoz_worldstore_change_counts* counts) {
    const khaoz::fp::FpScope fp;
    const tiles::output_range destination(dst, cap);
    if (!tiles::clear_output(counts, {destination}) || !destination.valid)
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<const leased_version> from;
        if (const auto status = leases().acquire(from_lease, from); status != KHAOZ_OK)
            return status;
        std::shared_ptr<const leased_version> to;
        if (const auto status = leases().acquire(to_lease, to); status != KHAOZ_OK)
            return status;
        if (from->lineage != to->lineage)
            return KHAOZ_ERROR_WRONG_OWNER;

        const auto changes = diff(*from->snapshot, *to->snapshot);
        if (changes.size() > std::numeric_limits<uint32_t>::max())
            return KHAOZ_ERROR_UNSUPPORTED;
        counts->required = static_cast<uint32_t>(changes.size());
        if (cap < counts->required)
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        for (const auto& change : changes) {
            const auto& key = change.key;
            dst[counts->written++] = {{key.area, key.kind, key.x, key.z, key.index},
                                      change.generation,
                                      static_cast<uint8_t>(change.kind),
                                      static_cast<uint8_t>(change.cause),
                                      {}};
        }
        return KHAOZ_OK;
    });
}
