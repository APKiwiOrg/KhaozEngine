#pragma once

#include "counted_allocations.hpp"
#include "map_prepared_space_fixture.hpp"

#include <doctest/doctest.h>

#include <cstddef>
#include <ostream>
#include <string>

namespace map_space_tests {

/// What a caller can read from an answer, with whether it names missing memory and whether its status says so.
struct swept_answer {
    std::string text;
    bool out_of_memory;
    bool full_capacity;
};

template <typename Status> swept_answer swept(const map::refused_status<Status>& answer, const std::string& rest) {
    const auto& reason = answer.reason();
    return {std::to_string(static_cast<int>(answer.status())) + ";" +
                (reason ? refusal_row(*reason) : std::string("-")) + ";" + rest,
            answer.out_of_memory(), answer.status() == Status::capacity_exceeded};
}

struct required_allocation {
    bool operator()(khaoz::test::allocation_request) const noexcept { return false; }
};

/// Fails each allocation once, checks the refusal or permitted fallback, then retries on the same subject.
template <typename Make, typename Ask, typename Read, typename Optional = required_allocation>
void sweep_allocations(Make make, Ask ask, Read read, Optional optional = {}) {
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
        const auto request = counted::failed_request();
        counted::cancel_allocation_failure();
        REQUIRE(request != counted::allocation_request::none);
        const auto seen = read(interrupted);
        if (seen.out_of_memory) {
            ++refused;
            CHECK(seen.full_capacity);
        } else {
            CHECK(optional(request));
            CHECK(seen.text == expected.text);
        }
        const auto retry = read(ask(*subject));
        CHECK_FALSE(retry.out_of_memory);
        CHECK(retry.text == expected.text);
    }
    CHECK((allocations == 0 || refused != 0));
}

} // namespace map_space_tests
