#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "worlddata/json/dotnet_number_text.hpp"
#include "worlddata/json/js_escape.hpp"
#include "worlddata/json/json_reader.hpp"
#include "worlddata/json/json_writer.hpp"

#include <bit>
#include <cfenv>
#include <charconv>
#include <cstddef>
#include <cstdint>
#include <fstream>
#include <iterator>
#include <string>
#include <string_view>
#include <system_error>

#include <doctest/doctest.h>

namespace {

using namespace khaoz::worlddata::json;

template <typename Float>
concept can_parse_without_scope = requires(std::string_view text, Float& value) { parse_number(text, value); };

template <typename Float>
concept can_append_without_scope = requires(std::string& text, Float value) { append_number(text, value); };

static_assert(!can_parse_without_scope<float> && !can_parse_without_scope<double>);
static_assert(!can_append_without_scope<float> && !can_append_without_scope<double>);

constexpr std::string_view fixture_dir = "fixtures/json/";

std::ifstream open_fixture(std::string_view file) {
    std::ifstream stream(std::string(fixture_dir) + std::string(file), std::ios::binary);
    REQUIRE(stream.is_open());
    return stream;
}

template <typename Bits> Bits parse_hex(std::string_view text) {
    Bits bits{};
    const auto [end, error] = std::from_chars(text.data(), text.data() + text.size(), bits, 16);
    REQUIRE((error == std::errc{}));
    REQUIRE(end == text.data() + text.size());
    return bits;
}

template <typename Bits, typename Check> void check_number_rows(std::string_view file, Check check) {
    auto input = open_fixture(file);
    std::size_t count = 0;
    for (std::string row; std::getline(input, row); ++count) {
        const auto separator = row.find('\t');
        REQUIRE(separator != std::string::npos);
        const std::string_view text(row);
        CAPTURE(file);
        CAPTURE(count);
        CAPTURE(text);
        check(parse_hex<Bits>(text.substr(0, separator)), text.substr(separator + 1));
    }
    REQUIRE(input.eof());
    REQUIRE(count >= 20'000);
}

template <typename Float, typename Bits>
void check_number_text(const khaoz::fp::FpScope& scope, std::string_view file) {
    check_number_rows<Bits>(file, [&scope](Bits bits, std::string_view text) {
        std::string actual;
        append_number(scope, actual, std::bit_cast<Float>(bits));
        REQUIRE(actual == text);
    });
}

template <typename Float, typename Bits>
void check_number_parse(const khaoz::fp::FpScope& scope, std::string_view file) {
    check_number_rows<Bits>(file, [&scope](Bits bits, std::string_view text) {
        Float actual{};
        REQUIRE(parse_number(scope, text, actual));
        REQUIRE(std::bit_cast<Bits>(actual) == bits);
    });
}

std::string decode_hex(std::string_view text) {
    REQUIRE(text.size() % 2 == 0);
    std::string decoded;
    for (std::size_t offset = 0; offset < text.size(); offset += 2) {
        decoded.push_back(std::bit_cast<char>(parse_hex<std::uint8_t>(text.substr(offset, 2))));
    }
    return decoded;
}

void write_sample(writer& json) {
    json.begin_object();
    json.name("label<");
    json.value("tile + \xF0\x9F\x9A\x80");
    json.name("tiles");
    json.begin_array();
    json.begin_object();
    json.name("tileX");
    json.value(std::int32_t{-2});
    json.name("tileZ");
    json.value(std::uint32_t{3});
    json.name("deltas");
    json.begin_array();
    json.value(-0.0F);
    json.value(0.1F);
    json.value(1E+17);
    json.end_array();
    json.name("active");
    json.value(true);
    json.name("optional");
    json.value(nullptr);
    json.end_object();
    json.begin_object();
    json.end_object();
    json.end_array();
    json.name("empty");
    json.begin_array();
    json.end_array();
    json.end_object();
}

} // namespace

TEST_SUITE("worlddata_json") {

    TEST_CASE("NumberTextMatchesFixtures") {
        const khaoz::fp::FpScope scope;
        check_number_text<float, std::uint32_t>(scope, "numbers-float.txt");
        check_number_text<double, std::uint64_t>(scope, "numbers-double.txt");
    }

    TEST_CASE("NumberParseMatchesFixtures") {
        const khaoz::fp::FpScope scope;
        check_number_parse<float, std::uint32_t>(scope, "numbers-float.txt");
        check_number_parse<double, std::uint64_t>(scope, "numbers-double.txt");
    }

    TEST_CASE("EscapingMatchesFixtures") {
        auto input = open_fixture("strings.txt");
        std::size_t count = 0;
        for (std::string row; std::getline(input, row); ++count) {
            const auto first = row.find('\t');
            REQUIRE(first != std::string::npos);
            const auto second = row.find('\t', first + 1);
            REQUIRE(second != std::string::npos);
            const std::string_view text(row);
            CAPTURE(count);
            CAPTURE(text.substr(0, first));
            std::string actual = "\"";
            append_escaped(actual, decode_hex(text.substr(first + 1, second - first - 1)));
            actual.push_back('"');
            REQUIRE(actual == text.substr(second + 1));
        }
        REQUIRE(input.eof());
        REQUIRE(count > 0);
    }

    TEST_CASE("IndentedWriterMatchesCanonicalSample") {
        for (const bool indented : {false, true}) {
            auto input = open_fixture(indented ? "canonical-indented.json" : "canonical-compact.json");
            const std::string expected(std::istreambuf_iterator<char>{input}, std::istreambuf_iterator<char>{});
            REQUIRE_FALSE(expected.empty());
            const auto actual = writer::write({.indented = indented, .newline = line_ending::lf}, write_sample);
            CAPTURE(indented);
            REQUIRE(actual == expected);
        }
    }

    TEST_CASE("FloatParseNeverDoubleRounds") {
        const khaoz::fp::FpScope scope;
        struct midpoint_row {
            std::string_view text;
            std::uint32_t direct;
            std::uint32_t through_double;
        };
        constexpr midpoint_row cases[]{
            {"1.000000059604644775390625001", 0x3F800001U, 0x3F800000U},
            {"1.000000178813934326171874999", 0x3F800001U, 0x3F800002U},
            {"-1.000000059604644775390625001", 0xBF800001U, 0xBF800000U},
        };
        for (const auto& row : cases) {
            CAPTURE(row.text);
            float single{};
            double wide{};
            REQUIRE(parse_number(scope, row.text, single));
            REQUIRE(parse_number(scope, row.text, wide));
            CHECK(std::bit_cast<std::uint32_t>(single) == row.direct);
            CHECK(std::bit_cast<std::uint32_t>(static_cast<float>(wide)) == row.through_double);
        }
    }

    TEST_CASE("ReaderPreservesJsoncTokens") {
        constexpr std::string_view source = R"({
            "items": [-0, 12.3000e+04, 1E+4000, /* note */ true, null, "a\u0000b",],
        })";
        REQUIRE(reader::read(source, [](const khaoz::fp::FpScope&, node root) {
            CHECK((root.kind() == value_kind::object));
            const auto items = root.find("items");
            REQUIRE(items.size() == 6);
            CHECK((items.at(0).kind() == value_kind::number));
            CHECK(items.at(0).number_text() == "-0");
            CHECK(items.at(1).number_text() == "12.3000e+04");
            CHECK(items.at(2).number_text() == "1E+4000");
            CHECK(items.at(3).boolean().value_or(false));
            CHECK((items.at(4).kind() == value_kind::null));
            CHECK(items.at(5).string() == std::string_view("a\0b", 3));
            CHECK((items.at(6).kind() == value_kind::missing));
            CHECK((root.find("missing").kind() == value_kind::missing));
        }));
        CHECK_FALSE(
            reader::read("[1, 02]", [](const khaoz::fp::FpScope&, node) { FAIL("Invalid JSON reached the visitor"); }));
    }

    TEST_CASE("JsonDocumentsRestoreTheCallerFloatingPointEnvironment") {
        const khaoz::test::RestoreFpEnvironment restore;
        khaoz::test::set_upward_with_flush();
        const auto caller = khaoz::test::observe_fp();
        REQUIRE(caller.rounding == FE_UPWARD);
        if constexpr (khaoz::test::can_set_flush_mode) {
            REQUIRE(caller.subnormal_input == 0U);
            REQUIRE(caller.subnormal_output == 0U);
        }
        const int caller_exceptions = khaoz::test::seed_fp_exceptions();
        REQUIRE(caller_exceptions == FE_INVALID);

        const auto check_caller = [&] {
            CHECK(std::fetestexcept(FE_ALL_EXCEPT) == caller_exceptions);
            const auto after = khaoz::test::observe_fp();
            CHECK(after.rounding == caller.rounding);
            CHECK(after.midpoint == caller.midpoint);
            CHECK(after.subnormal_input == caller.subnormal_input);
            CHECK(after.subnormal_output == caller.subnormal_output);
        };

        float ordinary{};
        float tiny{};
        double wide{};
        constexpr std::string_view source = "[0.1,1E-45,5E-324]";
        REQUIRE(reader::read(source, [&](const khaoz::fp::FpScope& scope, node root) {
            CHECK(std::fetestexcept(FE_ALL_EXCEPT) == 0);
            khaoz::test::check_solver_fp(khaoz::test::observe_fp());
            CHECK(parse_number(scope, root.at(0).number_text(), ordinary));
            CHECK(parse_number(scope, root.at(1).number_text(), tiny));
            CHECK(parse_number(scope, root.at(2).number_text(), wide));
        }));
        CHECK(std::bit_cast<std::uint32_t>(ordinary) == 0x3DCCCCCDU);
        CHECK(std::bit_cast<std::uint32_t>(tiny) == 1U);
        CHECK(std::bit_cast<std::uint64_t>(wide) == 1U);
        check_caller();

        REQUIRE(khaoz::test::seed_fp_exceptions() == caller_exceptions);
        const auto written = writer::write({}, [&](writer& output) {
            CHECK(std::fetestexcept(FE_ALL_EXCEPT) == 0);
            khaoz::test::check_solver_fp(khaoz::test::observe_fp());
            output.begin_array();
            output.value(ordinary);
            output.value(tiny);
            output.value(wide);
            output.end_array();
        });
        CHECK(written == source);
        check_caller();
    }
}
