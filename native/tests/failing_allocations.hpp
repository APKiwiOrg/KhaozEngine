#pragma once

#include "counted_allocations.hpp"

#include <cstddef>

#include <doctest/doctest.h>

namespace khaoz::test {

/// Makes each allocation of the call fail in turn. The call answers true when it reported that memory ran out.
template <class Prepare, class Call> void fail_each_allocation(Prepare prepare, Call call) {
    constexpr std::size_t most_allocations = 20'000;
    for (std::size_t allowed = 0;; ++allowed) {
        REQUIRE(allowed < most_allocations);
        CAPTURE(allowed);
        prepare();
        fail_allocation_after(allowed);
        const bool reported = call();
        const bool failed = !allocation_failure_pending();
        cancel_allocation_failure();
        REQUIRE(reported == failed);
        if (!failed)
            return;
    }
}

} // namespace khaoz::test
