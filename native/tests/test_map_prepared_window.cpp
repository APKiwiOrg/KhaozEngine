#include "abi/worldstore_tokens.hpp"
#include "prepared_window_fixture.hpp"

#include <algorithm>
#include <atomic>
#include <bit>
#include <cmath>
#include <latch>
#include <optional>
#include <ostream>
#include <span>
#include <thread>

namespace {

using namespace khaoz::worlddata;

template <typename Row> bool same_bytes(std::span<const Row> shared, const std::vector<Row>& kept) {
    return std::ranges::equal(std::as_bytes(shared), std::as_bytes(std::span(kept)));
}

} // namespace

TEST_CASE("a share holds the rows of its chunk bit for bit and the numbers of its models" *
          doctest::test_suite("map_prepared_window")) {
    const planted_map source;
    const planted_window kept(source);
    const prepared_window_fixture window;
    CHECK(window.models == std::vector<std::string>{"ordinary-tree", "tree"});
    const auto& chunks = kept.plants.rows()->chunks;
    REQUIRE(window.chunk_count == chunks.size());
    std::size_t plants = 0;
    for (std::uint32_t at = 0; at < chunks.size(); ++at) {
        CAPTURE(at);
        std::optional<prepared_plant_chunk> share;
        REQUIRE(share_plant_chunk(window.token, at, share) == KHAOZ_OK);
        const auto& view = map::filled(share).view();
        const auto& columns = chunks[at]->columns;
        CHECK(same_bytes(view.transforms, columns.transforms));
        CHECK(same_bytes(view.ranks, columns.ranks));
        CHECK(same_bytes(view.model_indices, columns.model_indices));
        CHECK(std::ranges::equal(view.models, columns.models, {},
                                 [&](std::uint32_t model) { return window.models.at(model); }));
        for (std::size_t axis = 0; axis < 3 && !view.transforms.empty(); ++axis) {
            const auto lowest =
                std::ranges::min(view.transforms, {}, [axis](const auto& row) { return row.rows[3][axis]; });
            CHECK(static_cast<double>(view.anchor[axis]) == std::floor(static_cast<double>(lowest.rows[3][axis])));
        }
        CHECK(view.space == plant_space::world);
        CHECK(std::bit_cast<std::uintptr_t>(view.transforms.data()) % 16 == 0);
        plants += view.transforms.size();
    }
    CHECK(plants > 0);
}

TEST_CASE("a share keeps its chunk past the drop and the token and gives the bytes back once" *
          doctest::test_suite("map_prepared_window")) {
    const planted_map source;
    planted_window plants(source);
    prepared_window_fixture window(plants);
    const auto whole = plants.held();
    std::optional<prepared_plant_chunk> first;
    std::optional<prepared_plant_chunk> second;
    std::uint32_t planted = 0;
    do
        REQUIRE(share_plant_chunk(window.token, planted, first) == KHAOZ_OK);
    while (map::filled(first).view().transforms.empty() && ++planted < 64);
    REQUIRE(share_plant_chunk(window.token, planted, second) == KHAOZ_OK);
    CHECK(plants.held() == whole);
    const auto rank = map::filled(first).view().ranks.front();

    REQUIRE(window.owner()->drop(planted) == KHAOZ_OK);
    CHECK(plants.held() == whole);
    CHECK(window.owner()->drop(planted) == KHAOZ_ERROR_STALE_HANDLE);
    std::optional<prepared_plant_chunk> late;
    CHECK(share_plant_chunk(window.token, planted, late) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK_FALSE(late);
    first.reset();
    CHECK(plants.held() == whole);

    window.release();
    const auto alone = plants.held();
    CHECK(alone > 0);
    CHECK(alone < whole);
    CHECK(map::filled(second).view().ranks.front() == rank);
    second.reset();
    CHECK(plants.held() == 0);
}

TEST_CASE("a share says what is wrong with its token or its chunk" * doctest::test_suite("map_prepared_window")) {
    prepared_window_fixture window;
    REQUIRE(window.chunk_count > 0);
    std::optional<prepared_plant_chunk> share;
    REQUIRE(share_plant_chunk(window.token, window.chunk_count - 1, share) == KHAOZ_OK);
    // A refused call leaves nothing of an earlier share.
    CHECK(share_plant_chunk(window.token, window.chunk_count, share) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK_FALSE(share);
    CHECK(window.owner()->drop(window.chunk_count) == KHAOZ_ERROR_INVALID_ARGUMENT);
    const auto other = static_cast<std::uint64_t>(token_kind::map_lease) | (window.token & 0xffffffffU);
    CHECK(share_plant_chunk(other, 0, share) == KHAOZ_ERROR_WRONG_KIND);
    const auto released = window.token;
    window.release();
    CHECK(share_plant_chunk(released, 0, share) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK(share_plant_chunk(0, 0, share) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK(map::release_window(released) == KHAOZ_ERROR_STALE_HANDLE);
}

TEST_CASE("threads share and drop the chunks of a window while its token ends" *
          doctest::test_suite("map_prepared_window")) {
    constexpr std::uint32_t thread_count = 8;
    constexpr std::uint32_t passes = 4;
    const planted_map source;
    for (int round = 0; round < 20; ++round) {
        planted_window plants(source);
        prepared_window_fixture window(plants);
        std::latch shared(thread_count);
        std::atomic<std::uint32_t> wrong = 0;
        std::vector<std::jthread> threads;
        threads.reserve(thread_count);
        for (std::uint32_t n = 0; n < thread_count; ++n)
            threads.emplace_back([&, token = window.token, chunks = window.chunk_count, n] {
                for (std::uint32_t at = 0; at < passes * chunks; ++at) {
                    std::optional<prepared_plant_chunk> share;
                    const auto status = share_plant_chunk(token, at % chunks, share);
                    if (share.has_value() != (status == KHAOZ_OK) || (at < chunks && !share))
                        ++wrong;
                    if (share)
                        wrong += static_cast<std::uint32_t>(std::ranges::count_if(
                            share->view().ranks, [](float rank) { return !(rank >= 0 && rank < 1); }));
                    // From here on two threads drop the chunks, and the token ends.
                    if (at + 1 == chunks)
                        shared.arrive_and_wait();
                    std::shared_ptr<map::window_owner> owner;
                    if (n < 2 && at >= chunks && map::find_window(token, owner) == KHAOZ_OK)
                        static_cast<void>(owner->drop(at % chunks));
                }
            });
        shared.wait();
        window.release();
        threads.clear();
        CHECK(wrong == 0);
        CHECK(plants.held() == 0);
    }
}
