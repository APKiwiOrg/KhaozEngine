#include "counted_allocations.hpp"
#include "fp_test_environment.hpp"
#include "khaoz/khaoz_tiles.h"
#include "khaoz/khaoz_worldstore.h"
#include "tiles_patch_fixture.hpp"
#include "worlddata/tiles/admission.hpp"
#include "worlddata/tiles/layer.hpp"
#include "worlddata/tiles/shared_planes.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <functional>
#include <limits>
#include <memory>
#include <optional>
#include <ostream>
#include <span>
#include <string_view>
#include <vector>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;

constexpr std::size_t tiles_in_region = 4096;
constexpr region_coord home{0, 0};
constexpr khaoz_worldstore_token layer_kind = 0x570000e000000000ULL;

khaoz_tiles_layer_counts usage() {
    khaoz_tiles_layer_counts counts{};
    REQUIRE(khaoz_tiles_layer_usage(&counts) == KHAOZ_OK);
    return counts;
}

/// The usage with so many more buffers of one holder each, or fewer of them.
khaoz_tiles_layer_counts with(khaoz_tiles_layer_counts counts, std::uint64_t buffers, std::uint64_t bytes) {
    return {counts.buffers + buffers, counts.bytes + bytes, counts.holders + buffers};
}

struct created_layer {
    khaoz_status status;
    khaoz_worldstore_token token;
    void* data;
};

created_layer create(std::uint32_t element_size, std::uint32_t count, const void* values = nullptr) {
    int old = 0;
    created_layer made{KHAOZ_OK, 1, &old};
    made.status = test::with_hostile_fp(
        [&] { return khaoz_tiles_layer_create(element_size, count, values, &made.token, &made.data); });
    return made;
}

/// A region with one layer of heights, which a patch names by token.
region_block with_heights(std::int16_t height) {
    auto body = test::empty_region(home);
    body.planes.front().heights.emplace(tiles_in_region, height);
    return body;
}

const layer<std::int16_t>& heights_of(const version& snapshot) {
    const auto* body = find_region(snapshot, home);
    REQUIRE(body != nullptr);
    return required_row(body->planes.front().heights);
}

template <class T> void check_created_values() {
    for (const std::uint32_t count : {0U, 1U, 5U, 4096U, 4097U}) {
        CAPTURE(count);
        const auto start = usage();
        std::vector<T> source(count);
        for (std::uint32_t i = 0; i < count; ++i)
            source[i] = static_cast<T>(7 * i + 1);
        const auto wanted = source;

        const auto zeroed = create(sizeof(T), count);
        REQUIRE(zeroed.status == KHAOZ_OK);
        const auto copied = create(sizeof(T), count, source.data());
        REQUIRE(copied.status == KHAOZ_OK);
        std::ranges::fill(source, T{});
        CHECK((zeroed.token != 0 && copied.token != 0 && zeroed.token != copied.token));
        REQUIRE((zeroed.data != nullptr && copied.data != nullptr && zeroed.data != copied.data));
        CHECK(std::ranges::equal(std::span(static_cast<const T*>(zeroed.data), count), source));
        CHECK(std::ranges::equal(std::span(static_cast<const T*>(copied.data), count), wanted));
        CHECK(test::same_bytes(usage(), with(start, 2, std::uint64_t{2} * count * sizeof(T))));

        CHECK(khaoz_tiles_layer_release(zeroed.token) == KHAOZ_OK);
        CHECK(khaoz_tiles_layer_release(copied.token) == KHAOZ_OK);
        CHECK(test::same_bytes(usage(), start));
    }
}

std::uint64_t layers_at_exit = 0;

void check_layers_at_exit() {
    khaoz_tiles_layer_counts counts{};
    if (khaoz_tiles_layer_usage(&counts) == KHAOZ_OK && counts.buffers == layers_at_exit)
        return;
    std::fputs("The exit of the process has taken a layer\n", stderr);
    std::_Exit(EXIT_FAILURE);
}

bool watch_exit() noexcept { return std::atexit(check_layers_at_exit) == 0; }

/// Registered before the library makes any table, so it runs after the exit has destroyed what it destroys.
const bool exit_is_checked = watch_exit();

/// One call of the create function over an arena, where its outputs can lie on its values or on each other.
struct create_call {
    std::string_view name;
    std::uint32_t element_size = 2, count = 8;
    std::size_t token = 0, data = 8, values = 16;
    bool clears_token = true, clears_data = true;
    khaoz_status status = KHAOZ_ERROR_INVALID_ARGUMENT;
};
} // namespace

TEST_SUITE("tiles_layer_abi") {
    TEST_CASE("ALayerIsMadeOfZerosOrOfACopy") {
        check_created_values<std::int16_t>();
        check_created_values<std::uint8_t>();
    }

    TEST_CASE("ARefusedCreateClearsItsDisjointOutputsAndLeavesNoBuffer") {
        const std::vector<create_call> calls{
            {.name = "the control", .status = KHAOZ_OK},
            {.name = "the control without values", .values = test::absent, .status = KHAOZ_OK},
            {.name = "no element size", .element_size = 0},
            {.name = "three bytes", .element_size = 3},
            {.name = "four bytes", .element_size = 4},
            {.name = "more bytes than a row counts", .count = 0x80000000U, .values = test::absent},
            {.name = "no token", .token = test::absent, .clears_token = false},
            {.name = "no data", .data = test::absent, .clears_data = false},
            {.name = "neither output",
             .token = test::absent,
             .data = test::absent,
             .clears_token = false,
             .clears_data = false},
            {.name = "a misaligned token", .token = 40 + 4, .clears_token = false},
            {.name = "misaligned data", .data = 40 + 4, .clears_data = false},
            {.name = "both outputs in one place", .data = 0, .clears_token = false, .clears_data = false},
            {.name = "the token on the first value", .token = 16, .clears_token = false},
            {.name = "the token on the last value", .token = 24, .clears_token = false},
            {.name = "the data on the last value", .data = 24, .clears_data = false},
            {.name = "the token on the last of the values of three bytes",
             .element_size = 3,
             .token = 32,
             .clears_token = false},
        };
        const auto start = usage();
        for (const auto& call : calls) {
            CAPTURE(call.name);
            test::arena storage(56);
            auto wanted = storage;
            if (call.clears_token)
                wanted.clear(call.token, 8);
            if (call.clears_data)
                wanted.clear(call.data, 8);
            auto* token = test::place_in<khaoz_worldstore_token>(storage, call.token);
            auto* data = test::place_in<void*>(storage, call.data);
            const auto* values = test::place_in<std::byte>(storage, call.values);
            const auto status = khaoz_tiles_layer_create(call.element_size, call.count, values, token, data);
            CHECK(status == call.status);
            if (call.status == KHAOZ_OK) {
                REQUIRE(khaoz_tiles_layer_release(*token) == KHAOZ_OK);
                storage.clear(call.token, 8);
                storage.clear(call.data, 8);
            }
            CHECK((storage.bytes() == wanted.bytes()));
            CHECK(test::same_bytes(usage(), start));
        }
    }

    TEST_CASE("ACreateWithoutMemoryLeavesZeroOutputsAndNoBuffer") {
        const auto start = usage();
        const std::vector<std::int16_t> values(tiles_in_region, std::int16_t{25});
        std::size_t failures = 0;
        for (;; ++failures) {
            CAPTURE(failures);
            khaoz_worldstore_token token = 1;
            void* data = &failures;
            test::fail_allocation_after(failures);
            const auto status = khaoz_tiles_layer_create(2, tiles_in_region, values.data(), &token, &data);
            if (test::allocation_failure_pending()) {
                REQUIRE(status == KHAOZ_OK);
                CHECK(khaoz_tiles_layer_release(token) == KHAOZ_OK);
                break;
            }
            REQUIRE(status == KHAOZ_ERROR_OUT_OF_MEMORY);
            CHECK((token == 0 && data == nullptr));
            CHECK(test::same_bytes(usage(), start));
        }
        CHECK(failures > 1);
        // No allocation met the last failure, so another one has to.
        test::fail_allocation_after(0);
        khaoz_worldstore_token token{};
        void* data = nullptr;
        CHECK(khaoz_tiles_layer_create(1, 1, nullptr, &token, &data) == KHAOZ_ERROR_OUT_OF_MEMORY);
        CHECK(test::same_bytes(usage(), start));
    }

    TEST_CASE("ATokenIsReleasedOnce") {
        const test::OwnedWorldDocument document;
        const auto start = usage();
        const auto kept = create(1, 8), made = create(2, 8);
        REQUIRE((kept.status == KHAOZ_OK && made.status == KHAOZ_OK));
        CHECK(test::with_hostile_fp([&] { return khaoz_tiles_layer_release(made.token); }) == KHAOZ_OK);
        const auto left = usage();
        CHECK(test::same_bytes(left, with(start, 1, 8)));
        CHECK(khaoz_tiles_layer_release(made.token) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(khaoz_tiles_layer_release(0) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(khaoz_tiles_layer_release(layer_kind | 0xfffffffffULL) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(khaoz_tiles_layer_release(document.token) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(khaoz_worldstore_destroy_document(kept.token) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(test::same_bytes(usage(), left));
        CHECK(khaoz_tiles_layer_release(kept.token) == KHAOZ_OK);
        CHECK(test::same_bytes(usage(), start));
    }

    TEST_CASE("AReleaseLeavesTheBufferToWhoeverHasFoundIt") {
        const auto start = usage();
        test::owned_layer made(std::span<const std::int16_t>(std::array<std::int16_t, 3>{1, 2, 3}));
        std::shared_ptr<const layer_buffer> found;
        REQUIRE(acquire_layer(made.token, found) == KHAOZ_OK);
        const auto token = made.token;
        CHECK(made.release() == KHAOZ_OK);
        CHECK(test::same_bytes(usage(), with(start, 1, 6)));
        const layer<std::int16_t> values(*found);
        CHECK(std::ranges::equal(values, std::array<std::int16_t, 3>{1, 2, 3}));
        std::shared_ptr<const layer_buffer> absent;
        CHECK(acquire_layer(token, absent) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK_FALSE(absent);
    }

    TEST_CASE("AVersionHasWhatWasWrittenBeforeItsPatch") {
        const auto start = usage();
        {
            test::patched_world world(KHAOZ_TILES_SHARED_LIVE);
            auto body = with_heights(0);
            world.add(test::resident(body));
            auto& written = world.shared.front().layers.front();
            const std::span heights(static_cast<std::int16_t*>(written.data), tiles_in_region);
            heights[7] = -40;
            const auto snapshot = world.publish();
            CHECK(heights_of(*snapshot).data() == static_cast<const std::int16_t*>(written.data));
            test::set_tile(body.planes.front().heights, 7, -40);
            CHECK(same_region_rows(*find_region(*snapshot, home), body));
        }
        CHECK(test::same_bytes(usage(), start));
    }

    TEST_CASE("AVersionOutlivesTheTokensAndTheDocument") {
        const auto start = usage();
        std::shared_ptr<const version> snapshot;
        {
            test::patched_world world(KHAOZ_TILES_SHARED_LIVE);
            world.add(test::resident(with_heights(25)));
            snapshot = world.publish();
            CHECK(usage().holders == start.holders + 2);
            CHECK(world.shared.front().layers.front().release() == KHAOZ_OK);
            CHECK(test::same_bytes(usage(), with(start, 1, tiles_in_region * 2)));
        }
        CHECK(std::ranges::count(heights_of(*snapshot), 25) == static_cast<std::ptrdiff_t>(tiles_in_region));
        CHECK(test::same_bytes(usage(), with(start, 1, tiles_in_region * 2)));
        snapshot.reset();
        CHECK(test::same_bytes(usage(), start));
    }

    TEST_CASE("ALayerOutlivesTheExitHandlers") {
        REQUIRE(exit_is_checked);
        REQUIRE(create(2, 4).status == KHAOZ_OK);
        ++layers_at_exit;
    }

    TEST_CASE("TheUsageNeedsAPlace") {
        CHECK(khaoz_tiles_layer_usage(nullptr) == KHAOZ_ERROR_INVALID_ARGUMENT);
        khaoz_tiles_layer_counts counts{};
        CHECK(test::with_hostile_fp([&] { return khaoz_tiles_layer_usage(&counts); }) == KHAOZ_OK);
    }
}
