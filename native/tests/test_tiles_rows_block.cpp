#include "worlddata/tiles/rows.hpp"

#include "khaoz/khaoz_tiles.h"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>
#include <memory>
#include <optional>
#include <ostream>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <vector>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata::tiles;
using namespace std::string_view_literals;

constexpr std::uint32_t no_text = KHAOZ_TILES_NO_TEXT;

template <class Slot> constexpr std::uint32_t kind_of_slot = KHAOZ_TILES_BLOCK_MARKERS;
template <> constexpr std::uint32_t kind_of_slot<khaoz_tiles_object_slot> = KHAOZ_TILES_BLOCK_OBJECTS;

khaoz_tiles_text_place& text_of(khaoz_tiles_object_slot& row) { return row.archetype; }
khaoz_tiles_text_place& text_of(khaoz_tiles_marker_slot& row) { return row.name; }

/// What one call of the create function sends, which a test can break.
template <class Slot> struct request {
    /// "oak", a run of one tag "ab", and one unit that nothing names.
    // Through a view, because a plain literal ends at its first zero unit.
    std::u16string texts{u"oak"
                         u"\x1\x0\x2\x0"
                         u"ab"
                         u"x"sv};
    std::array<Slot, 2> rows{};
    std::uint32_t kind = kind_of_slot<Slot>;
    std::uint32_t count = 2;
    std::uint32_t units = 10;
    bool has_rows = true, has_texts = true;

    request() {
        text_of(rows[0]) = {0, 3};
        rows[0].tags = {3, 6};
        // An empty text at the very end.
        text_of(rows[1]) = {10, 0};
        rows[1].tags = {0, no_text};
    }
};

khaoz_tiles_layer_counts usage() {
    khaoz_tiles_layer_counts counts{};
    REQUIRE(khaoz_tiles_block_usage(&counts) == KHAOZ_OK);
    return counts;
}

bool same_counts(const khaoz_tiles_layer_counts& lhs, const khaoz_tiles_layer_counts& rhs) {
    return lhs.buffers == rhs.buffers && lhs.bytes == rhs.bytes && lhs.holders == rhs.holders;
}

void check_refused(std::uint32_t kind, std::uint32_t count, const void* rows, const std::uint16_t* texts,
                   std::uint32_t units) {
    const auto start = usage();
    khaoz_worldstore_token token = 1;
    int old = 0;
    void* data = &old;
    const auto status = khaoz_tiles_block_create(kind, count, rows, texts, units, &token, &data);
    CHECK(status == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK((token == 0 && data == nullptr));
    CHECK(same_counts(usage(), start));
    if (status == KHAOZ_OK)
        khaoz_tiles_block_release(token);
}

const std::uint16_t* as_abi(const std::u16string& texts) {
    const void* units = texts.data();
    return static_cast<const std::uint16_t*>(units);
}

template <class Slot> void check_refused(const request<Slot>& sent) {
    check_refused(sent.kind, sent.count, sent.has_rows ? sent.rows.data() : nullptr,
                  sent.has_texts ? as_abi(sent.texts) : nullptr, sent.units);
}

struct lie {
    std::string_view name;
    khaoz_tiles_text_place text{10, 0}, tags{0, no_text};
};

/// Each of them in the last row, so a check that stops early misses it.
constexpr std::array place_lies{
    lie{.name = "an offset past the texts", .text = {11, 0}},
    lie{.name = "a length past the texts", .text = {10, 1}},
    lie{.name = "a place whose end wraps", .text = {2, 0xFFFFFFFEU}},
    lie{.name = "a null text with an offset", .text = {1, no_text}},
    lie{.name = "null tags with an offset", .tags = {3, no_text}},
    lie{.name = "tags past the texts", .tags = {9, 2}},
    lie{.name = "a run without its count", .tags = {10, 0}},
    lie{.name = "half a count", .tags = {3, 1}},
    lie{.name = "a run that ends before its place", .tags = {3, 7}},
    lie{.name = "a tag that ends after its place", .tags = {3, 5}},
    lie{.name = "a tag less than the count", .tags = {3, 2}},
};

template <class Slot> void check_lies() {
    for (const auto& [name, text, tags] : place_lies) {
        CAPTURE(name);
        request<Slot> sent;
        text_of(sent.rows[1]) = text;
        sent.rows[1].tags = tags;
        check_refused(sent);
    }
    {
        CAPTURE("a tag longer than its run, by so much that the sum wraps");
        request<Slot> sent;
        sent.texts[5] = 0xFFFE;
        sent.texts[6] = 0xFFFF;
        check_refused(sent);
    }
    {
        // Without its own check the sum would pass the end before the next tag is read.
        CAPTURE("a tag longer than its run, with a tag behind it");
        request<Slot> sent;
        sent.texts[3] = 2;
        sent.texts[5] = 0xFFFE;
        sent.texts[6] = 0xFFFF;
        check_refused(sent);
    }
    {
        CAPTURE("more tags than any run holds");
        request<Slot> sent;
        sent.texts[3] = sent.texts[4] = 0xFFFF;
        check_refused(sent);
    }
}

template <class Slot> void check_impossible_requests() {
    // So many rows that their bytes, counted in 32 bits, are 24.
    constexpr auto wrapping = static_cast<std::uint32_t>((std::uint64_t{1} << 32U) / sizeof(Slot) + 1);
    const auto broken = [](auto change) {
        request<Slot> sent;
        change(sent);
        check_refused(sent);
    };
    broken([](auto& sent) { sent.count = 0; });
    broken([](auto& sent) { sent.has_rows = false; });
    broken([](auto& sent) { sent.has_texts = false; });
    broken([](auto& sent) { sent.count = wrapping; });
    broken([](auto& sent) { sent.units = 0x80000000U; });
    broken([](auto& sent) { sent.kind = 0; });
    broken([](auto& sent) { sent.kind = 5; });

    const request<Slot> sent;
    const sent_rows too_many{static_cast<khaoz_tiles_block_kind>(sent.kind), sent.rows.data(), wrapping, sent.texts};
    CHECK_THROWS_AS(static_cast<void>(native_block(too_many)), std::length_error);
}

template <class Slot> void check_taken_at_any_address() {
    const request<Slot> sent;
    alignas(16) std::array<std::byte, 1 + sizeof(sent.rows)> rows{};
    alignas(16) std::array<std::byte, 1 + 2 * 10> texts{};
    std::memcpy(rows.data() + 1, sent.rows.data(), sizeof(sent.rows));
    std::memcpy(texts.data() + 1, sent.texts.data(), 2 * sent.texts.size());

    khaoz_worldstore_token token{};
    void* data = nullptr;
    const void* odd = texts.data() + 1;
    REQUIRE(khaoz_tiles_block_create(sent.kind, sent.count, rows.data() + 1, static_cast<const std::uint16_t*>(odd),
                                     sent.units, &token, &data) == KHAOZ_OK);
    std::shared_ptr<const native_block> block;
    REQUIRE(acquire_block(token, block) == KHAOZ_OK);
    CHECK(khaoz_tiles_block_release(token) == KHAOZ_OK);
    const row_list<Slot> list(*block);
    REQUIRE(list.size() == 2);
    CHECK((data == block->data() && static_cast<const void*>(list.begin()) == data));
    auto first = sent.rows[0];
    CHECK(list.text(text_of(first)) == u"oak"sv);
    const auto tags = list.tags(first.tags);
    REQUIRE(tags.has_value());
    const auto found = tags.value_or(tag_run{});
    REQUIRE(found.size() == 1);
    CHECK(*found.begin() == u"ab"sv);
    CHECK(list.text(text_of(first = sent.rows[1])) == u""sv);
}

using tag_list = std::vector<std::optional<std::u16string_view>>;

tag_list tags_of(const std::optional<tag_run>& run) {
    REQUIRE(run.has_value());
    tag_list read;
    const auto found = run.value_or(tag_run{});
    for (const auto tag : found)
        read.push_back(tag);
    CHECK(read.size() == found.size());
    return read;
}

/// Half a surrogate pair, which no check may change.
constexpr char16_t half_pair[] = {0xD800, 0};

template <class Slot> void check_read_back() {
    const tag_list tags{u"tree"sv, std::nullopt, u""sv, std::u16string_view(half_pair, 1)};
    row_builder<Slot> builder;
    const auto add = [&](std::int32_t x, std::optional<std::u16string_view> name, std::optional<tag_list> list) {
        Slot row{};
        row.x = x;
        text_of(row) = builder.place(name);
        row.tags = list ? builder.place_tags(*list) : builder.place(std::nullopt);
        builder.add(row);
    };
    add(1, u"oak"sv, tags);
    add(2, std::nullopt, tag_list{});
    add(3, u""sv, std::nullopt);
    add(4, u"oak"sv, tags);
    const auto list = std::move(builder).finish();

    REQUIRE(list.size() == 4);
    auto rows = std::vector<Slot>(list.begin(), list.end());
    for (std::int32_t i = 0; i < 4; ++i)
        CHECK(list[static_cast<std::size_t>(i)].x == i + 1);
    CHECK(list.text(text_of(rows[0])) == u"oak"sv);
    CHECK(tags_of(list.tags(rows[0].tags)) == tags);
    CHECK_FALSE(list.text(text_of(rows[1])).has_value());
    CHECK(tags_of(list.tags(rows[1].tags)).empty());
    CHECK(list.text(text_of(rows[2])) == u""sv);
    CHECK_FALSE(list.tags(rows[2].tags).has_value());
    // Equal texts and equal lists are stored once.
    CHECK(text_of(rows[3]).offset == text_of(rows[0]).offset);
    CHECK(rows[3].tags.offset == rows[0].tags.offset);
}

object_rows one_object() {
    row_builder<khaoz_tiles_object_slot> builder;
    khaoz_tiles_object_slot row{};
    row.archetype = row.tags = builder.place(std::nullopt);
    builder.add(row);
    return std::move(builder).finish();
}

bool holds(const block_usage& start, std::size_t blocks, std::size_t holders) {
    return measure_blocks() == block_usage{start.blocks + blocks,
                                           start.bytes + blocks * sizeof(khaoz_tiles_object_slot),
                                           start.holders + holders};
}
} // namespace

TEST_SUITE("tiles_rows_block") {
    TEST_CASE("EveryLieOfARowIsRefused") {
        check_lies<khaoz_tiles_object_slot>();
        check_lies<khaoz_tiles_marker_slot>();
    }

    TEST_CASE("ARequestThatNoBlockHasIsRefused") {
        check_impossible_requests<khaoz_tiles_object_slot>();
        check_impossible_requests<khaoz_tiles_marker_slot>();
        const std::uint16_t unit = 0;
        const std::int16_t value = 0;
        check_refused(KHAOZ_TILES_BLOCK_SHORTS, 1, &value, &unit, 0);
        check_refused(KHAOZ_TILES_BLOCK_SHORTS, 1, &value, nullptr, 1);

        // A range that would run past the last address is refused before a byte of it is read.
        const void* past = std::bit_cast<const void*>(std::numeric_limits<std::uintptr_t>::max() - 7);
        const request<khaoz_tiles_marker_slot> sent;
        check_refused(KHAOZ_TILES_BLOCK_SHORTS, 8, past, nullptr, 0);
        check_refused(sent.kind, sent.count, past, as_abi(sent.texts), sent.units);
        check_refused(sent.kind, sent.count, sent.rows.data(), static_cast<const std::uint16_t*>(past), sent.units);
    }

    // The control of every lie, at addresses that no row and no unit is aligned to.
    TEST_CASE("RowsAtAnyAddressAreTaken") {
        check_taken_at_any_address<khaoz_tiles_object_slot>();
        check_taken_at_any_address<khaoz_tiles_marker_slot>();
    }

    TEST_CASE("ABuildersBlockReadsBack") {
        check_read_back<khaoz_tiles_object_slot>();
        check_read_back<khaoz_tiles_marker_slot>();
    }

    TEST_CASE("TwoTextsWithOneHashStayTwo") {
        constexpr auto first = u"costarring"sv, second = u"liquid"sv;
        // Another hash needs another pair, or this case no longer meets two equal ones.
        REQUIRE(text_hash(first) == text_hash(second));
        row_builder<khaoz_tiles_marker_slot> builder;
        khaoz_tiles_marker_slot row{};
        row.tags = builder.place(std::nullopt);
        for (const auto name : {first, second}) {
            row.name = builder.place(name);
            builder.add(row);
        }
        const auto list = std::move(builder).finish();
        REQUIRE(list.size() == 2);
        CHECK(list.text(list[0].name) == first);
        CHECK(list.text(list[1].name) == second);
    }

    TEST_CASE("ACopyHoldsTheSameBlock") {
        const auto start = measure_blocks();
        {
            object_rows none;
            CHECK(std::move(row_builder<khaoz_tiles_object_slot>()).finish().is_same(none));
            CHECK((none.empty() && none.begin() == none.end()));
            const auto list = one_object();
            CHECK(holds(start, 1, 1));
            object_rows copy = list;
            object_rows assigned;
            assigned = list;
            CHECK(holds(start, 1, 3));
            CHECK((copy.is_same(list) && assigned.is_same(list) && copy.begin() == list.begin()));
            CHECK_FALSE(list.is_same(one_object()));
            assigned = none;
            CHECK(holds(start, 1, 2));
            copy = none;
            CHECK(holds(start, 1, 1));
            copy = list;
            CHECK((assigned.empty() && assigned.is_same(none) && !assigned.is_same(list)));
        }
        CHECK((measure_blocks() == start));

        const native_block values(KHAOZ_TILES_BLOCK_BYTES, 4U);
        khaoz_tiles_marker_slot marker{};
        marker.name = marker.tags = {0, no_text};
        const native_block markers(sent_rows{KHAOZ_TILES_BLOCK_MARKERS, &marker, 1, {}});
        CHECK_THROWS_AS(static_cast<void>(object_rows(values)), std::invalid_argument);
        CHECK_THROWS_AS(static_cast<void>(object_rows(markers)), std::invalid_argument);
        CHECK_THROWS_AS(static_cast<void>(marker_rows(values)), std::invalid_argument);
    }
}
