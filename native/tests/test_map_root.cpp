#include "worlddata/map/root_block.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <optional>
#include <ostream>
#include <string>
#include <string_view>

using namespace khaoz::worlddata::map;

namespace {

std::string copied(std::string_view text, member_order order) {
    const khaoz::fp::FpScope document_fp;
    std::string output;
    form_writer writer(document_fp, output, order);
    writer.copy(json_value::document(text));
    return output;
}

std::string support_recipe(std::string_view value) {
    const khaoz::fp::FpScope document_fp;
    std::string output;
    form_writer writer(document_fp, output, member_order::written);
    read_support_recipe(json_value::document(value))->write(writer);
    return output;
}

std::optional<refusal> support_recipe_refusal(std::string_view value) {
    try {
        (void)read_support_recipe(json_value::document(value));
    } catch (const surface_detail::surface_refusal_error& error) {
        return error.detail;
    }
    return std::nullopt;
}

} // namespace

TEST_SUITE_BEGIN("map_root");

TEST_CASE("the normal form is compact and keeps the written order or sorts it") {
    constexpr std::string_view text = R"( { // a comment
        "b" : [ 1.50, { "y": null, "x": "a+<é" }, [], ], /* another */ "a": {} , } )";
    CHECK(copied(text, member_order::written) == R"({"b":[1.50,{"y":null,"x":"a\u002B\u003C\u00E9"},[]],"a":{}})");
    CHECK(copied(text, member_order::ordinal) == R"({"a":{},"b":[1.50,{"x":"a\u002B\u003C\u00E9","y":null},[]]})");
}

TEST_CASE("members sort by UTF-16 units") {
    // U+1F600 is a surrogate pair, so it sorts before U+E000 although its UTF-8 bytes sort after.
    CHECK(copied("{\"\xee\x80\x80\":1,\"\xf0\x9f\x98\x80\":2}", member_order::ordinal) ==
          R"({"\uD83D\uDE00":2,"\uE000":1})");
}

TEST_CASE("the support recipe block reads an enum as C# does") {
    constexpr std::pair<std::string_view, std::string_view> accepted[] = {
        {R"("authoredbindingsv2")", R"("AuthoredBindingsV2")"},
        {R"(2)", R"("AuthoredBindingsV2")"},
        {R"(-0)", R"(0)"},
        {R"(99)", R"(99)"},
        {"\"\xc2\xa0 +0002 \"", R"("AuthoredBindingsV2")"},
        {R"("LegacyXzCallbackV1 , AuthoredBindingsV2")", R"(3)"},
        {R"("AuthoredBindingsV2,")", R"("AuthoredBindingsV2")"},
    };
    for (const auto& [value, written] : accepted) {
        CAPTURE(value);
        CHECK(support_recipe(value) == written);
    }
    for (const std::string_view value : {R"(1.0)", R"(2147483648)", R"(true)", R"(null)", R"("")",
                                         R"(",AuthoredBindingsV2")", R"("1,2")", R"("\uD800")"}) {
        CAPTURE(value);
        const auto refused = support_recipe_refusal(value);
        if (!refused) {
            FAIL_CHECK("the value was accepted");
            continue;
        }
        CHECK(refused->reason == refusal_reason::schema_malformed);
        CHECK(refused->field_path().view() == "$.supportRecipe");
    }
}

TEST_SUITE_END();
