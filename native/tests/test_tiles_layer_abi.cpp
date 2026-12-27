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

/// The same layer through the block call, whose kinds of values are their element sizes.
created_layer create_block(std::uint32_t kind, std::uint32_t count, const void* values = nullptr) {
    int old = 0;
    created_layer made{KHAOZ_OK, 1, &old};
    made.status = test::with_hostile_fp(
        [&] { return khaoz_tiles_block_create(kind, count, values, nullptr, 0, &made.token, &made.data); });
    return made;
}

/// One marker named "gate".
created_layer create_marker() {
    khaoz_tiles_marker_slot row{};
    row.name = {0, 4};
    row.tags = {0, KHAOZ_TILES_NO_TEXT};
    const std::array<std::uint16_t, 4> name{'g', 'a', 't', 'e'};
    int old = 0;
    created_layer made{KHAOZ_OK, 1, &old};
    made.status = test::with_hostile_fp([&] {
        return khaoz_tiles_block_create(KHAOZ_TILES_BLOCK_MARKERS, 1, &row, name.data(), 4, &made.token, &made.data);
    });
    return made;
}

/// One object without texts.
created_layer create_object() {
    khaoz_tiles_object_slot row{};
    row.archetype = row.tags = {0, KHAOZ_TILES_NO_TEXT};
    int old = 0;
    created_layer made{KHAOZ_OK, 1, &old};
    made.status = khaoz_tiles_block_create(KHAOZ_TILES_BLOCK_OBJECTS, 1, &row, nullptr, 0, &made.token, &made.data);
    return made;
}

/// A region with one layer of heights, which a patch names by token.
test::region_draft with_heights(std::int16_t height) {
    auto body = test::empty_region(home);
    body.planes.front().heights.emplace(tiles_in_region, height);
    return body;
}

const layer<std::int16_t>& heights_of(const version& snapshot) {
    const auto* body = find_region(snapshot, home);
    REQUIRE(body != nullptr);
    return required_row(body->planes.front().heights);
}

template <class T> void check_created_values(bool block) {
    CAPTURE(block);
    for (const std::uint32_t count : {0U, 1U, 5U, 4096U, 4097U}) {
        CAPTURE(count);
        const auto start = usage();
        std::vector<T> source(count);
        for (std::uint32_t i = 0; i < count; ++i)
            source[i] = static_cast<T>(7 * i + 1);
        const auto wanted = source;

        const auto make = block ? create_block : create;
        const auto zeroed = make(sizeof(T), count, nullptr);
        REQUIRE(zeroed.status == KHAOZ_OK);
        const auto copied = make(sizeof(T), count, source.data());
        REQUIRE(copied.status == KHAOZ_OK);
        std::ranges::fill(source, T{});
        CHECK((zeroed.token != 0 && copied.token != 0 && zeroed.token != copied.token));
        REQUIRE((zeroed.data != nullptr && copied.data != nullptr && zeroed.data != copied.data));
        CHECK(std::ranges::equal(std::span(static_cast<const T*>(zeroed.data), count), source));
        CHECK(std::ranges::equal(std::span(static_cast<const T*>(copied.data), count), wanted));
        CHECK(test::same_bytes(usage(), with(start, 2, std::uint64_t{2} * count * sizeof(T))));

        // The release call of the other kind works as well.
        const auto release = block ? khaoz_tiles_layer_release : khaoz_tiles_block_release;
        CHECK(release(zeroed.token) == KHAOZ_OK);
        CHECK(release(copied.token) == KHAOZ_OK);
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
        for (const bool block : {false, true}) {
            check_created_values<std::int16_t>(block);
            check_created_values<std::uint8_t>(block);
        }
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
        for (const bool block : {false, true})
            for (const auto& call : calls) {
                // The block call knows these two numbers as kinds of rows.
                if (block && (call.element_size == 3 || call.element_size == 4))
                    continue;
                CAPTURE(block);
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
                const auto status =
                    block ? khaoz_tiles_block_create(call.element_size, call.count, values, nullptr, 0, token, data)
                          : khaoz_tiles_layer_create(call.element_size, call.count, values, token, data);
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

    // A row block writes no output that lies on what it reads.
    TEST_CASE("ARowBlockRefusesOutputsOnItsSources") {
        const auto start = usage();
        // A marker row in the first 28 bytes and its two units behind it.
        alignas(8) std::array<std::byte, 48> storage{};
        khaoz_tiles_marker_slot row{};
        row.name = {0, 2};
        row.tags = {0, KHAOZ_TILES_NO_TEXT};
        std::memcpy(storage.data(), &row, sizeof(row));
        const auto before = storage;
        const void* rows = storage.data();
        const void* units = storage.data() + 32;
        const auto send = [&](std::size_t token_at, std::size_t data_at) {
            void* token = storage.data() + token_at;
            void* data = storage.data() + data_at;
            return khaoz_tiles_block_create(KHAOZ_TILES_BLOCK_MARKERS, 1, rows,
                                            static_cast<const std::uint16_t*>(units), 2,
                                            static_cast<khaoz_worldstore_token*>(token), static_cast<void**>(data));
        };
        khaoz_worldstore_token token = 0;
        void* data = nullptr;
        REQUIRE(khaoz_tiles_block_create(KHAOZ_TILES_BLOCK_MARKERS, 1, rows, static_cast<const std::uint16_t*>(units),
                                         2, &token, &data) == KHAOZ_OK);
        CHECK(khaoz_tiles_block_release(token) == KHAOZ_OK);
        // An output on the rows or on the units is left as it was. The other one, beside them, is cleared.
        for (const std::size_t on_source : {std::size_t{0}, std::size_t{32}}) {
            CAPTURE(on_source);
            auto wanted = before;
            std::memset(wanted.data() + 40, 0, 8);
            storage = before;
            CHECK(send(on_source, 40) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK((storage == wanted));
            storage = before;
            CHECK(send(40, on_source) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK((storage == wanted));
        }
        CHECK(test::same_bytes(usage(), start));
    }

    TEST_CASE("ACreateWithoutMemoryLeavesZeroOutputsAndNoBuffer") {
        const auto start = usage();
        const std::vector<std::int16_t> values(tiles_in_region, std::int16_t{25});
        const auto by_layer = [&](khaoz_worldstore_token* token, void** data) {
            return khaoz_tiles_layer_create(2, tiles_in_region, values.data(), token, data);
        };
        const auto by_block = [&](khaoz_worldstore_token* token, void** data) {
            return khaoz_tiles_block_create(KHAOZ_TILES_BLOCK_SHORTS, tiles_in_region, values.data(), nullptr, 0, token,
                                            data);
        };
        const auto of_rows = [](khaoz_worldstore_token* token, void** data) {
            khaoz_tiles_marker_slot row{};
            row.name = row.tags = {0, KHAOZ_TILES_NO_TEXT};
            return khaoz_tiles_block_create(KHAOZ_TILES_BLOCK_MARKERS, 1, &row, nullptr, 0, token, data);
        };
        const std::vector<std::function<khaoz_status(khaoz_worldstore_token*, void**)>> creators{by_layer, by_block,
                                                                                                 of_rows};
        for (std::size_t creator = 0; creator < creators.size(); ++creator) {
            CAPTURE(creator);
            std::size_t failures = 0;
            for (;; ++failures) {
                CAPTURE(failures);
                khaoz_worldstore_token token = 1;
                void* data = &failures;
                test::fail_allocation_after(failures);
                const auto status = creators[creator](&token, &data);
                if (test::allocation_failure_pending()) {
                    REQUIRE(status == KHAOZ_OK);
                    CHECK(khaoz_tiles_block_release(token) == KHAOZ_OK);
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
            CHECK(creators[creator](&token, &data) == KHAOZ_ERROR_OUT_OF_MEMORY);
            CHECK(test::same_bytes(usage(), start));
        }
    }

    TEST_CASE("ATokenIsReleasedOnce") {
        const test::OwnedWorldDocument document;
        const auto start = usage();
        const auto kept = create(1, 8), made = create(2, 8), marker = create_marker();
        REQUIRE((kept.status == KHAOZ_OK && made.status == KHAOZ_OK && marker.status == KHAOZ_OK));
        CHECK(test::with_hostile_fp([&] { return khaoz_tiles_layer_release(made.token); }) == KHAOZ_OK);
        CHECK(test::with_hostile_fp([&] { return khaoz_tiles_block_release(marker.token); }) == KHAOZ_OK);
        const auto left = usage();
        CHECK(test::same_bytes(left, with(start, 1, 8)));
        for (const auto release : {khaoz_tiles_layer_release, khaoz_tiles_block_release}) {
            CHECK(release(made.token) == KHAOZ_ERROR_STALE_HANDLE);
            CHECK(release(marker.token) == KHAOZ_ERROR_STALE_HANDLE);
            CHECK(release(0) == KHAOZ_ERROR_STALE_HANDLE);
            CHECK(release(layer_kind | 0xfffffffffULL) == KHAOZ_ERROR_STALE_HANDLE);
            CHECK(release(document.token) == KHAOZ_ERROR_WRONG_KIND);
        }
        CHECK(khaoz_worldstore_destroy_document(kept.token) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(test::same_bytes(usage(), left));
        CHECK(khaoz_tiles_layer_release(kept.token) == KHAOZ_OK);
        CHECK(test::same_bytes(usage(), start));
    }

    TEST_CASE("TheUsageCountsEveryKindOfBlock") {
        const auto start = usage();
        const auto bytes = create_block(KHAOZ_TILES_BLOCK_BYTES, 8), shorts = create_block(KHAOZ_TILES_BLOCK_SHORTS, 8);
        const auto object = create_object(), marker = create_marker();
        REQUIRE((bytes.status == KHAOZ_OK && shorts.status == KHAOZ_OK && object.status == KHAOZ_OK &&
                 marker.status == KHAOZ_OK));
        const auto wanted = with(start, 4,
                                 8 + 16 + sizeof(khaoz_tiles_object_slot) + sizeof(khaoz_tiles_marker_slot) +
                                     4 * sizeof(std::uint16_t));
        CHECK(test::same_bytes(usage(), wanted));
        khaoz_tiles_layer_counts counts{};
        CHECK(test::with_hostile_fp([&] { return khaoz_tiles_block_usage(&counts); }) == KHAOZ_OK);
        CHECK(test::same_bytes(counts, wanted));
        for (const auto& made : {bytes, shorts, object, marker})
            CHECK(khaoz_tiles_block_release(made.token) == KHAOZ_OK);
        CHECK(test::same_bytes(usage(), start));
    }

    TEST_CASE("AReleaseLeavesTheBufferToWhoeverHasFoundIt") {
        const auto start = usage();
        test::owned_layer made(std::span<const std::int16_t>(std::array<std::int16_t, 3>{1, 2, 3}));
        std::shared_ptr<const native_block> found;
        REQUIRE(acquire_block(made.token, found) == KHAOZ_OK);
        const auto token = made.token;
        CHECK(made.release() == KHAOZ_OK);
        CHECK(test::same_bytes(usage(), with(start, 1, 6)));
        const layer<std::int16_t> values(*found);
        CHECK(std::ranges::equal(values, std::array<std::int16_t, 3>{1, 2, 3}));
        std::shared_ptr<const native_block> absent;
        CHECK(acquire_block(token, absent) == KHAOZ_ERROR_STALE_HANDLE);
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
            CHECK(same_region_rows(*find_region(*snapshot, home), test::store_region(body)));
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
        CHECK(khaoz_tiles_block_usage(nullptr) == KHAOZ_ERROR_INVALID_ARGUMENT);
        khaoz_tiles_layer_counts counts{};
        CHECK(test::with_hostile_fp([&] { return khaoz_tiles_layer_usage(&counts); }) == KHAOZ_OK);
    }
}
