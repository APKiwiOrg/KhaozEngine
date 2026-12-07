#pragma once

#include "khaoz/khaoz_worldstore.h"

#include <doctest/doctest.h>

namespace khaoz::test {

/// Owns one worldstore document so a fixture that fails after creation still destroys it.
class OwnedWorldDocument {
  public:
    OwnedWorldDocument() {
        const khaoz_worldstore_document_desc desc{sizeof(desc), KHAOZ_NATIVE_ABI_VERSION};
        REQUIRE(khaoz_worldstore_create_document(&desc, &token) == KHAOZ_OK);
    }

    ~OwnedWorldDocument() { khaoz_worldstore_destroy_document(token); }

    OwnedWorldDocument(const OwnedWorldDocument&) = delete;
    OwnedWorldDocument& operator=(const OwnedWorldDocument&) = delete;

    khaoz_worldstore_token token{};
};

} // namespace khaoz::test
