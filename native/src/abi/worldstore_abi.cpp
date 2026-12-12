#include "abi_guard.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/store/document_registry.hpp"

#include <limits>
#include <unordered_map>

namespace {

using namespace khaoz::worlddata;

enum class token_kind : uint64_t {
    document = 0x5700008000000000ULL,
    lease = 0x5700009000000000ULL,
};

template <class T, token_kind Kind> class token_table {
  public:
    khaoz_status insert(std::shared_ptr<T> value, khaoz_worldstore_token& token) {
        std::scoped_lock lock(mutex_);
        if (next_ > max_identity)
            return KHAOZ_ERROR_UNSUPPORTED;
        const auto candidate = static_cast<uint64_t>(Kind) | next_;
        live_.emplace(candidate, std::move(value));
        ++next_;
        token = candidate;
        return KHAOZ_OK;
    }

    khaoz_status acquire(khaoz_worldstore_token token, std::shared_ptr<T>& value) {
        if (const auto status = check(token); status != KHAOZ_OK)
            return status;
        std::shared_ptr<T> acquired;
        {
            std::scoped_lock lock(mutex_);
            const auto found = live_.find(token);
            if (found == live_.end())
                return KHAOZ_ERROR_STALE_HANDLE;
            acquired = found->second;
        }
        value = std::move(acquired);
        return KHAOZ_OK;
    }

    khaoz_status erase(khaoz_worldstore_token token) {
        if (const auto status = check(token); status != KHAOZ_OK)
            return status;
        typename decltype(live_)::node_type retired;
        {
            std::scoped_lock lock(mutex_);
            retired = live_.extract(token);
        }
        return retired.empty() ? KHAOZ_ERROR_STALE_HANDLE : KHAOZ_OK;
    }

  private:
    static khaoz_status check(khaoz_worldstore_token token) noexcept {
        if (token == 0)
            return KHAOZ_ERROR_STALE_HANDLE;
        return (token & ~max_identity) == static_cast<uint64_t>(Kind) ? KHAOZ_OK : KHAOZ_ERROR_WRONG_KIND;
    }

    // The low 36 bits hold the identity. The tag keeps bits 36 to 39 distinct from physics token kinds.
    static constexpr uint64_t max_identity = (uint64_t{1} << 36u) - 1u;
    std::mutex mutex_;
    std::unordered_map<khaoz_worldstore_token, std::shared_ptr<T>> live_;
    uint64_t next_ = 1;
};

struct leased_version {
    khaoz_worldstore_token owner;
    version_lease snapshot;
};

auto& documents() {
    static token_table<document, token_kind::document> table;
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

khaoz_status khaoz::worlddata::acquire_document(khaoz_worldstore_token token, std::shared_ptr<document>& value) {
    return documents().acquire(token, value);
}

khaoz_status khaoz::worlddata::acquire_leased_version(khaoz_worldstore_token token,
                                                      std::shared_ptr<const version>& value) {
    std::shared_ptr<const leased_version> lease;
    if (const auto status = leases().acquire(token, lease); status != KHAOZ_OK)
        return status;
    value = std::shared_ptr<const version>(lease, lease->snapshot.get());
    return KHAOZ_OK;
}

khaoz_status KHAOZ_CALL khaoz_worldstore_create_document(const khaoz_worldstore_document_desc* desc,
                                                         khaoz_worldstore_token* token) {
    if (!token)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *token = 0;
    if (!desc || desc->byte_size != sizeof(*desc))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (desc->abi_version != KHAOZ_NATIVE_ABI_VERSION)
        return KHAOZ_ERROR_UNSUPPORTED;
    return khaoz::abi::guard([&] { return documents().insert(std::make_shared<document>(), *token); });
}

khaoz_status KHAOZ_CALL khaoz_worldstore_destroy_document(khaoz_worldstore_token token) {
    return khaoz::abi::guard([&] { return documents().erase(token); });
}

khaoz_status KHAOZ_CALL khaoz_worldstore_lease_current(khaoz_worldstore_token token,
                                                       khaoz_worldstore_lease_info* info) {
    if (!info)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *info = {};
    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<document> owner;
        if (const auto status = acquire_document(token, owner); status != KHAOZ_OK)
            return status;
        auto snapshot = owner->lease_current();
        const auto generation = snapshot->generation();
        const auto status =
            leases().insert(std::make_shared<const leased_version>(token, std::move(snapshot)), info->lease);
        if (status == KHAOZ_OK)
            info->generation = generation;
        return status;
    });
}

khaoz_status KHAOZ_CALL khaoz_worldstore_release_lease(khaoz_worldstore_token lease) {
    return khaoz::abi::guard([&] { return leases().erase(lease); });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_worldstore_read_changes(khaoz_worldstore_token from_lease,
                                                      khaoz_worldstore_token to_lease, khaoz_worldstore_change* dst,
                                                      uint32_t cap, khaoz_worldstore_change_counts* counts) {
    if (!counts)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *counts = {};
    if (cap && !dst)
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<const leased_version> from;
        if (const auto status = leases().acquire(from_lease, from); status != KHAOZ_OK)
            return status;
        std::shared_ptr<const leased_version> to;
        if (const auto status = leases().acquire(to_lease, to); status != KHAOZ_OK)
            return status;
        if (from->owner != to->owner)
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
