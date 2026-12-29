#include "worlddata/common/siphash.hpp"
#include "worlddata/tiles/manifest_text.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <ostream>
#include <string_view>
#include <utility>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

constexpr siphash_key reference_key{0x0706050403020100ULL, 0x0f0e0d0c0b0a0908ULL};

TEST_CASE("SipHash-1-3 matches reference tags across complete and partial words" *
          doctest::test_suite("tiles_text_hash")) {
    // Tags from Rust's SipHasher13 known-answer tests for messages of sequential bytes.
    constexpr std::array tags{
        std::pair{0U, 0xabac0158050fc4dcULL},  std::pair{1U, 0xc9f49bf37d57ca93ULL},
        std::pair{2U, 0x82cb9b024dc7d44dULL},  std::pair{7U, 0xd3927d989bb11140ULL},
        std::pair{8U, 0x369095118d299a8eULL},  std::pair{9U, 0x25a48eb36c063de4ULL},
        std::pair{15U, 0xd320d86d2a519956ULL}, std::pair{16U, 0xcc4fdd1a7d908b66ULL},
    };
    for (const auto& [count, expected] : tags) {
        CAPTURE(count);
        siphash13 hash(reference_key);
        for (unsigned byte = 0; byte < count; ++byte)
            hash.append_byte(static_cast<std::uint8_t>(byte));
        CHECK(hash.finish() == expected);
    }
}

TEST_CASE("Ordinal text lookups agree across encodings and use their table key" *
          doctest::test_suite("tiles_text_hash")) {
    const ordinal_hash first(reference_key), second(siphash_key{17, 42});
    constexpr std::u16string_view units = u"forest \U0001f332 door";
    constexpr utf8_key utf8{"forest \xf0\x9f\x8c\xb2 door"};
    CHECK(first(utf8) == first(units));
    CHECK(second(utf8) == second(units));

    const auto ordered_slots = [](const ordinal_hash& hash) {
        std::array<std::u16string_view, 4> names{u"oak", u"fir", u"birch", u"ash"};
        std::ranges::stable_sort(names, std::ranges::less{}, [&](std::u16string_view name) { return hash(name) % 31; });
        return names;
    };
    CHECK(ordered_slots(first) != ordered_slots(second));
}
} // namespace
