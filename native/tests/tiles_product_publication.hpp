#pragma once

#include "khaoz/khaoz_tiles.h"
#include "khaoz/worlddata/tiles_read.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worlddata/store/version.hpp"
#include "worldstore_test_document.hpp"

#include <cstdint>
#include <memory>

#include <doctest/doctest.h>

namespace khaoz::test {

/// One retained publication with the context its writer returned.
struct product_publication {
    RetainedLease lease;
    khaoz_tiles_read_context context{};
    std::shared_ptr<const khaoz::worlddata::version> snapshot;

    product_publication(const khaoz_worldstore_lease_info& prepared, const khaoz_tiles_publication_info& info)
        : context{static_cast<std::uint32_t>(sizeof(context)), khaoz_native_abi_version(), info.lineage, info.binding} {
        lease.token = prepared.lease;
        REQUIRE(prepared.generation == info.generation);
        REQUIRE(khaoz::worlddata::acquire_leased_version(lease.token, snapshot) == KHAOZ_OK);
    }

    product_publication(khaoz_worldstore_token document, const khaoz_tiles_publication_info& info)
        : context{static_cast<std::uint32_t>(sizeof(context)), khaoz_native_abi_version(), info.lineage, info.binding} {
        khaoz_worldstore_lease_info head{};
        REQUIRE(khaoz_worldstore_lease_current(document, &head) == KHAOZ_OK);
        lease.token = head.lease;
        REQUIRE(head.generation == info.generation);
        REQUIRE(khaoz::worlddata::acquire_leased_version(lease.token, snapshot) == KHAOZ_OK);
    }
};

/// An admission refusal carries its reason alone.
inline void check_reason(const khaoz_tiles_refusal& refusal, khaoz_tiles_admission_reason reason) {
    CHECK(refusal.present == 1);
    CHECK(refusal.family == KHAOZ_TILES_FAMILY_ADMISSION);
    CHECK(refusal.has_reason == 1);
    CHECK(refusal.reason == reason);
    CHECK(refusal.scalar_presence == 0);
    CHECK(refusal.detail == 0);
}

} // namespace khaoz::test
