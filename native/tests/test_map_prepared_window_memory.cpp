#include "counted_allocations.hpp"
#include "prepared_window_fixture.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <ostream>
#include <utility>

TEST_CASE("a share keeps nothing of its window but its chunk" *
          doctest::test_suite("map_prepared_window_allocations")) {
    namespace counted = khaoz::test;
    const planted_map source;
    // The ledger itself, without the names of what the window selected.
    constexpr std::ptrdiff_t ledger_bytes = 1024;
    // The first run fills what the process keeps.
    for (int run = 0; run < 2; ++run) {
        const auto before = counted::live_bytes();
        std::optional<khaoz::worlddata::prepared_plant_chunk> share;
        std::uint64_t held = 0;
        {
            planted_window plants(source);
            prepared_window_fixture window(plants);
            for (std::uint32_t at = 0; at < window.chunk_count; ++at)
                if (!share || share->view().transforms.empty())
                    REQUIRE(khaoz::worlddata::share_plant_chunk(window.token, at, share) == KHAOZ_OK);
            window.release();
            held = plants.held();
        }
        CHECK(held > 0);
        if (run == 0)
            continue;
        CHECK(counted::live_bytes() - before <= static_cast<std::ptrdiff_t>(held) + ledger_bytes);
        share.reset();
        CHECK(counted::live_bytes() == before);
    }
}

TEST_CASE("a window that runs out of memory while it gets its token or a share hands out nothing" *
          doctest::test_suite("map_prepared_window_allocations")) {
    namespace counted = khaoz::test;
    const planted_map source;
    std::size_t refusals = 0;
    for (std::size_t allowed = 0;; ++allowed) {
        CAPTURE(allowed);
        REQUIRE(allowed < 1'000);
        planted_window window(source);
        auto rows = window.plants.take();
        std::uint64_t token = 0;
        std::optional<khaoz::worlddata::prepared_plant_chunk> share;
        counted::fail_allocation_after(allowed);
        auto status = khaoz::worlddata::map::publish_window(std::move(rows), token);
        const bool published = status == KHAOZ_OK;
        if (published)
            status = khaoz::worlddata::share_plant_chunk(token, 0, share);
        const bool failed = !counted::allocation_failure_pending();
        counted::cancel_allocation_failure();
        CHECK(published == (token != 0));
        CHECK(share.has_value() == (status == KHAOZ_OK));
        if (status != KHAOZ_OK) {
            CHECK(status == KHAOZ_ERROR_OUT_OF_MEMORY);
            ++refusals;
        }
        share.reset();
        if (published)
            CHECK(khaoz::worlddata::map::release_window(token) == KHAOZ_OK);
        CHECK(window.held() == 0);
        if (!failed)
            break;
    }
    CHECK(refusals > 0);
}
