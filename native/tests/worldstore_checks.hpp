#pragma once

#include "worldstore_test_document.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::test {

template <class T> bool all_zero(const T& record) {
    return std::ranges::all_of(std::as_bytes(std::span(&record, 1)),
                               [](std::byte value) { return value == std::byte{0}; });
}

/// The published generation of the document that a writer token names.
inline std::uint64_t head_generation(khaoz_worldstore_token writer) {
    RetainedLease lease;
    khaoz_worldstore_lease_info head{};
    REQUIRE(khaoz_worldstore_lease_current(writer, &head) == KHAOZ_OK);
    lease.token = head.lease;
    return head.generation;
}

} // namespace khaoz::test
