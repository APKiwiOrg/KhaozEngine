#pragma once

#include "counted_allocations.hpp"

#include <cstddef>

#include <doctest/doctest.h>

namespace khaoz::test {

/// Makes each allocation of the call fail in turn. The call answers true when it reported that memory ran out.
/// The first ones can stay out when another test makes them fail.
template <class Prepare, class Call> void fail_each_allocation(Prepare prepare, Call call, std::size_t first = 0) {
    constexpr std::size_t allocation_limit = 20'000;
    for (std::size_t allowed = first;; ++allowed) {
        REQUIRE(allowed < first + allocation_limit);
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
