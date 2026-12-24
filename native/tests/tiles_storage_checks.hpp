#pragma once

#include "khaoz/khaoz_worldstore.h"
#include "tiles_product_fixture.hpp"
#include "worldstore_checks.hpp"

#include <array>
#include <cstddef>
#include <initializer_list>
#include <string_view>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::test {

/// Every call with one missing or misaligned argument, one record on a shared place, or two records on one place. The
/// inputs go missing last, because an export that takes them without a check may crash there.
template <class Call> std::vector<Call> refused_calls(std::initializer_list<std::size_t> shared) {
    std::vector<Call> calls;
    for (std::size_t i = 0; i < Call{}.records.size(); ++i) {
        const auto moved = [&](std::size_t place) {
            auto& call = calls.emplace_back();
            call.records.at(i) = place;
            call.clears.at(i) = false;
        };
        for (const auto place : shared)
            moved(place);
        moved(absent);
        if (Call::sizes.at(i) > 1)
            moved(Call{}.records.at(i) + 2);
        for (std::size_t other = 0; other < i; ++other) {
            moved(Call{}.records.at(other));
            calls.back().clears.at(other) = false;
        }
    }
    calls.emplace_back().context_place = absent;
    if constexpr (requires { Call{}.input_place; })
        calls.emplace_back().input_place = absent;
    return calls;
}

/// Runs a call over one arena. A refused one clears the records that share no bytes and changes nothing else.
template <class Call, class Fill>
void check_storage(const product_publication& world, const Call& tried, khaoz_status status, Fill fill) {
    CAPTURE(tried.name);
    CAPTURE(tried.records[0]);
    CAPTURE(tried.records[1]);
    CAPTURE(tried.records[2]);
    arena storage(Call::bytes);
    storage.put(Call::context, world.context);
    fill(storage, false);
    auto wanted = storage;
    for (std::size_t i = 0; i < tried.records.size(); ++i)
        if (tried.clears.at(i))
            wanted.clear(tried.records.at(i), Call::sizes.at(i));
    CHECK(tried.call(world.lease.token, storage) == status);
    if (status == KHAOZ_OK)
        fill(wanted, true);
    CHECK((storage.bytes() == wanted.bytes()));
}

/// Where the records of one call lie in an arena, and which of them it still has to clear when it refuses.
template <std::size_t Records> struct call_places {
    std::string_view name;
    std::array<std::size_t, Records> records;
    std::array<bool, Records> clears;
};

template <std::size_t Records>
[[nodiscard]] arena cleared(const arena& storage, const call_places<Records>& tried,
                            const std::array<std::size_t, Records>& sizes) {
    auto wanted = storage;
    for (std::size_t i = 0; i < Records; ++i)
        if (tried.clears.at(i))
            wanted.clear(tried.records.at(i), sizes.at(i));
    return wanted;
}

} // namespace khaoz::test
