#include "worlddata/map/member_name.hpp"
#include "worlddata/map/patch_limits.hpp"

#include <doctest/doctest.h>

#include <array>
#include <fstream>
#include <memory>
#include <ostream>
#include <string>
#include <type_traits>
#include <utility>
#include <vector>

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

    TEST_CASE("refusal copies own all set fields independently") {
        static_assert(sizeof(refusal) <= 32);
        static_assert(std::is_nothrow_copy_constructible_v<refusal>);
        static_assert(std::is_nothrow_copy_assignable_v<refusal>);
        static_assert(std::is_nothrow_move_constructible_v<refusal>);
        static_assert(std::is_nothrow_move_assignable_v<refusal>);
        auto error = refusal(refusal_reason::schema_value_required).field_path("$.id");
        const auto path = error.field_path().view();
        CHECK_FALSE(error.has(refusal_field::index));
        CHECK(error.index() == 0);
#define KHAOZ_MAP_FIELD(type, name) error.name(error.name());
#include "worlddata/map/refusal_fields.inc"
#undef KHAOZ_MAP_FIELD
        auto copy = error;
        copy.field_path("$.name").index(7);
        auto moved = std::move(copy);
#define KHAOZ_MAP_FIELD(type, name) CHECK(moved.has(refusal_field::name));
#include "worlddata/map/refusal_fields.inc"
#undef KHAOZ_MAP_FIELD
        CHECK(path == "$.id");
        CHECK(error.index() == 0);
        CHECK(moved.field_path().view() == "$.name");
        CHECK(moved.index() == 7);
    }

    TEST_CASE("a refusal keeps whole names in their order and up to two versions") {
        const std::string longest(refusal_text::capacity + 40, 'n');
        auto names = std::make_shared<const std::vector<std::string>>(std::vector<std::string>{"b", longest, "a"});
        const auto error =
            refusal(refusal_reason::asset_dependency_cycle).resource_ids(names).supported_versions({1, 2});
        names.reset();
        auto copy = error;
        copy.index(3);
        CHECK_FALSE(error.has(refusal_field::index));
        REQUIRE(copy.resource_ids() != nullptr);
        CHECK(*copy.resource_ids() == std::vector<std::string>{"b", longest, "a"});
        CHECK(copy.space_ids() == nullptr);
        REQUIRE(copy.supported_versions().size() == 2);
        CHECK(copy.supported_versions()[1] == 2);
        CHECK(refusal_versions(7).size() == 1);
    }

    TEST_CASE("member name comparisons consume only the prefix needed to decide order") {
        const std::string long_name = "Abc" + std::string(65'536, 'z');
        CHECK_FALSE(member_name_before("aD", long_name));
        CHECK_FALSE(same_member_name("aD", long_name));
        CHECK(member_name_bytes_compared_for_tests("aD", long_name) == 4);
        CHECK(member_name_bytes_compared_for_tests("\xc3\x89", "\xc3\xa9" + long_name) == 4);
        CHECK(same_member_name("\xc3\x89", "\xc3\xa9"));
        CHECK(member_name_before("\xc3\x89", "\xc3\xa9" + long_name));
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
