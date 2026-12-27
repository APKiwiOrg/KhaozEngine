#include "worlddata/map/patch_limits.hpp"

#include <doctest/doctest.h>

#include <array>
#include <fstream>
#include <ostream>
#include <string>

using namespace khaoz::worlddata::map;

namespace {

struct managed_reason {
    std::string_view name;
    refusal_reason reason;
};

constexpr managed_reason reasons[] = {
#define KHAOZ_MAP_REFUSAL(managed, name, number) {#managed, refusal_reason::name},
#include "worlddata/map/refusal_reasons.inc"
#undef KHAOZ_MAP_REFUSAL
};

void check_line(std::ifstream& file, std::string_view expected) {
    std::string row;
    REQUIRE(static_cast<bool>(std::getline(file, row)));
    if (row.ends_with('\r'))
        row.pop_back();
    CHECK(row == expected);
}

} // namespace

TEST_SUITE("map_refusals") {

    TEST_CASE("refusal names and numbers match the managed fixture") {
        std::ifstream file("fixtures/map/refusals.tsv", std::ios::binary);
        REQUIRE(file.is_open());
        check_line(file, "name\tnumber");
        for (const auto& entry : reasons)
            check_line(file, std::string(entry.name) + '\t' + std::to_string(static_cast<unsigned>(entry.reason)));
        CHECK(file.peek() == std::char_traits<char>::eof());
    }

    TEST_CASE("refusal identifiers own bounded UTF-8 and preserve presence") {
        std::string text(refusal_text::capacity - 1, 'a');
        text.append("\xc2\xa2");
        const auto error = refusal(refusal_reason::surface_patch_key_mismatch)
                               .patch(patch_key_view{text, 0, -1})
                               .actual_text("")
                               .index(0);
        text.clear();

        REQUIRE(error.has(refusal_field::patch));
        CHECK(error.patch().surface_id.view() == std::string(refusal_text::capacity - 1, 'a'));
        CHECK(error.patch().surface_id.truncated());
        CHECK(error.patch().slot_x == 0);
        CHECK(error.patch().slot_z == -1);
        CHECK_FALSE(error.has(refusal_field::expected_patch));
        CHECK(error.has(refusal_field::actual_text));
        CHECK(error.actual_text().view().empty());
        CHECK_FALSE(error.actual_text().truncated());
        CHECK(error.has(refusal_field::index));
        CHECK(error.index() == 0);
    }

    TEST_CASE("encoded patch size limit includes the boundary byte") {
        constexpr auto limit = 1'048'576;
        CHECK_FALSE(check_patch_encoded_size(limit).has_value());
        if (const auto error = check_patch_encoded_size(limit + 1)) {
            CHECK(error->reason == refusal_reason::work_capacity_exceeded);
            CHECK(error->has(refusal_field::actual_byte_count));
            CHECK(error->actual_byte_count() == limit + 1);
            CHECK(error->budget().view() == "SurfacePatchEncodedBytes");
            CHECK(error->limit() == limit);
        } else {
            FAIL("Oversized patch was accepted");
        }
    }
}
