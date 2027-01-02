#pragma once

#include <algorithm>
#include <doctest/doctest.h>
#include <iostream>
#include <string_view>
#include <vector>

namespace nav_test {

/// How many ticks bodies went on beside a waypoint of their level before a yes let them take it. The marks are measured
/// ones, for the next change of the rule to be compared with.
struct level_lateness {
    std::size_t taken{}, staying{};
    std::vector<std::size_t> ticks; ///< Of each waypoint that was not taken on the first one.

    static constexpr std::size_t most_middle = 3, long_wait = 5, most_long_of_thousand = 20;

    void take(std::size_t waited) {
        ++taken;
        if (waited > 0)
            ticks.push_back(waited);
    }
    void add(const level_lateness& more) {
        taken += more.taken;
        staying += more.staying;
        ticks.insert(ticks.end(), more.ticks.begin(), more.ticks.end());
    }

    void check(std::string_view name) {
        std::ranges::sort(ticks);
        const auto middle = ticks.empty() ? 0 : ticks[ticks.size() / 2];
        const auto after = static_cast<std::size_t>(ticks.end() - std::ranges::upper_bound(ticks, long_wait));
        std::cout << "LATE " << name << " taken " << taken << " late " << ticks.size() << " middle " << middle
                  << " most " << (ticks.empty() ? 0 : ticks.back()) << " later than " << long_wait << " ticks " << after
                  << " staying " << staying << '\n';
        CHECK(taken > 0);
        CHECK(middle <= most_middle);
        CHECK(after * 1000 <= most_long_of_thousand * taken);
        CHECK(staying == 0);
    }
};

} // namespace nav_test
