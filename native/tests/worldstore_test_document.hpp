#pragma once

#include "khaoz/khaoz_worldstore.h"

#include <doctest/doctest.h>

#include <utility>

namespace khaoz::test {

/// Owns one worldstore document so a fixture that fails after creation still destroys it.
class OwnedWorldDocument {
  public:
    OwnedWorldDocument() {
        const khaoz_worldstore_document_desc desc{sizeof(desc), khaoz_native_abi_version()};
        REQUIRE(khaoz_worldstore_create_document(&desc, &token) == KHAOZ_OK);
    }

    ~OwnedWorldDocument() { khaoz_worldstore_destroy_document(token); }

    OwnedWorldDocument(const OwnedWorldDocument&) = delete;
    OwnedWorldDocument& operator=(const OwnedWorldDocument&) = delete;

    khaoz_worldstore_token token{};
};

/// Releases a worldstore lease on scope exit unless the test released it explicitly.
class RetainedLease {
  public:
    RetainedLease() = default;

    ~RetainedLease() {
        if (token != 0)
            khaoz_worldstore_release_lease(token);
    }

    RetainedLease(const RetainedLease&) = delete;
    RetainedLease& operator=(const RetainedLease&) = delete;
    RetainedLease(RetainedLease&& other) noexcept : token(std::exchange(other.token, 0)) {}

    khaoz_status release() noexcept { return khaoz_worldstore_release_lease(std::exchange(token, 0)); }

    khaoz_worldstore_token token{};
};

} // namespace khaoz::test
