#pragma once

#include "counted_allocations.hpp"

#include <doctest/doctest.h>

#include <cstddef>
#include <string>

namespace map_space_tests {

/// What a caller can read from an answer, with whether it names missing memory and whether its status says so.
struct swept_answer {
    std::string text;
    bool out_of_memory;
    bool full_capacity;
};

/// Fails each allocation of a question in turn. The interrupted answer names the missing memory under a full capacity,
/// or it is the whole answer when only an optional buffer was refused. The next answer of the same subject is whole.
template <typename Make, typename Ask, typename Read> void sweep_allocations(Make make, Ask ask, Read read) {
    namespace counted = khaoz::test;
    const auto fresh = make();
    const auto begin = counted::scalar_allocations();
    const auto whole = ask(*fresh);
    const auto allocations = counted::scalar_allocations() - begin;
    const auto expected = read(whole);
    REQUIRE_FALSE(expected.out_of_memory);
    std::size_t refused = 0;
    for (std::size_t allowed = 0; allowed < allocations; ++allowed) {
        CAPTURE(allowed);
        const auto subject = make();
        counted::fail_allocation_after(allowed);
        const auto interrupted = ask(*subject);
        counted::cancel_allocation_failure();
        const auto seen = read(interrupted);
        if (seen.out_of_memory) {
            ++refused;
            CHECK(seen.full_capacity);
        } else {
            CHECK(seen.text == expected.text);
        }
        CHECK(read(ask(*subject)).text == expected.text);
    }
    CHECK((allocations == 0 || refused != 0));
}

} // namespace map_space_tests
