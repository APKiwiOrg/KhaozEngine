#include "worlddata/common/sha256.hpp"
#include "worlddata/map/flat_array_digest.hpp"
#include "worlddata/map/root_surfaces.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <ostream>
#include <span>
#include <string>
#include <string_view>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::map;

constexpr std::size_t block_bytes = 4096;

/// The whole text of the array beside its digest.
struct both_forms {
    flat_array_digest digest;
    std::string text = "[";

    void next(std::string_view value) { text.append(text.size() == 1 ? "\n  " : ",\n  ").append(value); }

    void word(const std::string& value) {
        digest.quoted(value);
        next('"' + value + '"');
    }

    void number(std::int64_t value) {
        digest.integer(value);
        next(std::to_string(value));
    }

    void single(float value) {
        digest.bits(value);
        next(std::to_string(std::bit_cast<std::int32_t>(value)));
    }

    void check() {
        text.append("\n]");
        CHECK(digest.finish() == hex_text(sha256(std::as_bytes(std::span(text)))));
    }
};

void add_edges(both_forms& forms) {
    using single = std::numeric_limits<float>;
    using whole = std::numeric_limits<std::int64_t>;
    for (const auto value : {-0.0F, 0.0F, single::denorm_min(), -single::denorm_min(), single::min(), single::max(),
                             single::lowest(), 1.0F, -1.0F})
        forms.single(value);
    for (const auto value : std::array<std::int64_t, 8>{whole::min(), whole::max(), 0, -1, 9, 10, -99, 100})
        forms.number(value);
}

} // namespace

TEST_CASE("a flat array hashes the same bytes wherever a block ends" * doctest::test_suite("map_flat_array_digest")) {
    // Every byte after the long word, separators included, comes to lie on the border once.
    for (std::size_t length = block_bytes - 260; length <= block_bytes + 8; ++length) {
        CAPTURE(length);
        both_forms forms;
        forms.word(std::string(length, 'a'));
        forms.word("b");
        add_edges(forms);
        forms.check();
    }
    both_forms blocks;
    for (std::int64_t value = 1; blocks.text.size() < 5 * block_bytes; value = (value * -3 + 1) % 1'000'000'007)
        blocks.number(value);
    add_edges(blocks);
    blocks.check();

    flat_array_digest escaped, spelled;
    escaped.quoted("a\"b");
    escaped.literal("false");
    spelled.literal("\"a\\u0022b\"");
    spelled.literal("false");
    CHECK(escaped.finish() == spelled.finish());
}
