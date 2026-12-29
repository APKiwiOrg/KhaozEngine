#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "worlddata/json/dotnet_number_text.hpp"
#include "worlddata/json/js_escape.hpp"
#include "worlddata/json/json_reader.hpp"
#include "worlddata/json/json_writer.hpp"

#include <array>
#include <bit>
#include <cfenv>
#include <charconv>
#include <cstddef>
#include <cstdint>
#include <fstream>
#include <iterator>
#include <ostream>
#include <string>
#include <string_view>
#include <system_error>
#include <utility>
#include <vector>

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
        REQUIRE((parse_number(scope, text, actual) == number_status::parsed));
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

std::array<std::string_view, 3> fixture_columns(std::string_view row) {
    const auto first = row.find('\t');
    REQUIRE(first != std::string_view::npos);
    const auto second = row.find('\t', first + 1);
    REQUIRE(second != std::string_view::npos);
    return {row.substr(0, first), row.substr(first + 1, second - first - 1), row.substr(second + 1)};
}

struct number_read_case {
    std::string_view token;
    std::string_view expected;
};

template <typename Float, typename Bits> void check_number_read(const khaoz::fp::FpScope& scope, number_read_case row) {
    const auto [token, expected] = row;
    Float actual{42};
    const auto status = parse_number(scope, token, actual);
    if (expected == "malformed" || expected == "partial") {
        const auto refusal = expected == "malformed" ? number_status::malformed : number_status::partial;
        CHECK((status == refusal));
        CHECK(actual == Float{42});
    } else {
        REQUIRE((status == number_status::parsed));
        CHECK(std::bit_cast<Bits>(actual) == parse_hex<Bits>(expected));
    }
}

using member_row = std::pair<std::string, std::string>;

std::pair<std::string, std::vector<member_row>> member_fixture(std::string_view group) {
    auto input = open_fixture("member-read.txt");
    std::string source;
    REQUIRE(std::getline(input, source).good());
    std::vector<member_row> expected;
    for (std::string row; std::getline(input, row);) {
        const auto [kind, name, value] = fixture_columns(row);
        if (kind == group)
            expected.emplace_back(decode_hex(name), value);
    }
    REQUIRE(input.eof());
    REQUIRE_FALSE(expected.empty());
    return {std::move(source), std::move(expected)};
}

void check_lookup_rows(std::string_view group, duplicate_policy duplicates, name_matching matching) {
    const auto [source, rows] = member_fixture(group);
    REQUIRE(reader::read(source, [&](const khaoz::fp::FpScope&, node root) {
        for (const auto& [name, expected] : rows) {
            CAPTURE(name);
            const auto result = root.find(name, duplicates, matching);
            if (expected == "duplicate" || expected == "missing") {
                const auto refusal = expected == "duplicate" ? lookup_status::duplicate : lookup_status::missing;
                CHECK((result.status == refusal));
                CHECK((result.value.kind() == value_kind::missing));
            } else {
                REQUIRE((result.status == lookup_status::found));
                CHECK(result.value.number_text() == expected);
            }
        }
    }));
}

void check_reader_modes() {
    struct syntax_case {
        std::string_view text;
        bool jsonc;
        bool strict;
    };
    constexpr syntax_case rows[] = {
        {"/* lead */{}", true, false},
        {"{}// tail\n", true, false},
        {R"({/* before name */"x":0})", true, false},
        {R"({"x"/* before colon */:0})", false, false},
        {R"({"x":/* after colon */0})", true, false},
        {R"({"x":0/* before comma */,"y":0})", true, false},
        {R"({"x":0,/* after comma */"y":0})", true, false},
        {R"({"x":0/* before close */})", true, false},
        {"[/* before element */0]", true, false},
        {"[0,/* between elements */1]", true, false},
        {R"({"x":0,})", true, false},
        {"[0,]", true, false},
        {R"({"x":"a,]/*text*/"})", true, true},
    };
    const auto ignore = [](const khaoz::fp::FpScope&, node) {};
    for (const auto& row : rows) {
        CAPTURE(row.text);
        CHECK(reader::read(row.text, ignore) == row.jsonc);
        CHECK(reader::read(row.text, ignore, {.strict = true}) == row.strict);
    }

    constexpr std::size_t depth_rows[] = {16, 17, 64, 65};
    for (const auto depth : depth_rows) {
        const auto nested = std::string(depth, '[') + "0" + std::string(depth, ']');
        CAPTURE(depth);
        CHECK(reader::read(nested, ignore) == (depth <= 64));
        CHECK(reader::read(nested, ignore, {.strict = true, .max_depth = 16}) == (depth <= 16));
        CHECK(reader::read(nested, ignore, {.strict = true, .max_depth = 64}) == (depth <= 64));
        CHECK(reader::read(nested, ignore, {.strict = true, .max_depth = 0}) == (depth <= 64));
    }
    CHECK_FALSE(reader::read("0", ignore, {.strict = true, .max_depth = 65}));
}

void check_faulty_raw_text() {
    REQUIRE(
        reader::read("[\"a\\ud800\",\"plain\",{\"b\xff\":\"c\\udc00d\"}]", [](const khaoz::fp::FpScope&, node root) {
            // A caller checks the fault before it decodes: unescaped() takes no surrogate fault.
            CHECK((root.at(0).fault() == text_fault::surrogate));
            CHECK_THROWS_AS(static_cast<void>(root.at(0).string()), invalid_text);
            CHECK(root.at(0).faulty_raw_text() == R"(a\ud800)");
            CHECK(root.at(1).faulty_raw_text().empty());
            root.at(2).for_each_member_node([](node name, node value) {
                CHECK(name.faulty_raw_text() == "b\xff");
                CHECK(value.faulty_raw_text() == R"(c\udc00d)");
            });
        }));
}

void check_literal_text() {
    token_reader tokens("[1,true,false,null]");
    std::vector<std::string_view> texts;
    for (auto kind = tokens.read(); kind != token::end; kind = tokens.read()) {
        if (kind == token::boolean || kind == token::null)
            texts.push_back(tokens.text());
    }
    CHECK(texts == std::vector<std::string_view>{"true", "false", "null"});
}

void check_positions() {
    struct position_case {
        std::string_view text;
        std::size_t offset;
        bool strict = true;
    };
    // Each offset is where Utf8JsonReader reports the same fault.
    constexpr position_case rows[] = {
        {R"({"a":tru})", 8},
        {R"({"a":"\q"})", 7},
        {R"({"a":"\u12G4"})", 10},
        {R"(["\u12)", 6},
        {R"({"a":"abc)", 9},
        {R"({"a":1,})", 7},
        {R"({"a" 1})", 5},
        {R"({"a":01})", 6},
        {"{} {}", 3},
        {"{\n \"a\": x}", 8},
        {"[tr", 3},
        {"[[[[[[[[[[[[[[[[[1", 16},
        {"", 0},
        {"[1", 2},
        {"[1,", 2},
        {R"({"a":1,)", 6},
        {"[[1,", 3},
        {"[1, ", 4},
        {"[1,\n", 4},
        {R"({"a":)", 5},
        {R"({"a": )", 6},
        {"[", 1},
        {"{", 1},
        {"[1,", 2, false},
        {R"({"a":1,)", 6, false},
        {"[1,/*x*/", 8, false},
        {"[1/*x*/,", 7, false},
    };
    for (const auto& row : rows) {
        CAPTURE(row.text);
        token_reader tokens(row.text, {.strict = row.strict, .max_depth = 16});
        CHECK_THROWS_AS(while (tokens.read() != token::end){}, read_error);
        CHECK(tokens.position() == row.offset);
    }
}

void check_wide_object() {
    constexpr std::size_t members = 1'000'000;
    std::string object = "{";
    object.reserve(members * 6 + 1);
    for (std::size_t index = 0; index < members; ++index)
        object += "\"a\":0,";
    object.back() = '}';
    std::size_t visited = 0;
    REQUIRE(reader::read(object,
                         [&](const khaoz::fp::FpScope&, node root) {
                             CHECK(root.size() == members);
                             root.for_each_member([&](std::string_view, node) { ++visited; });
                         },
                         {.strict = true, .max_depth = 16}));
    CHECK(visited == members);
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

    TEST_CASE("NumberRangeAndRefusalsMatchSystemTextJson") {
        const khaoz::fp::FpScope scope;
        auto input = open_fixture("number-read.txt");
        std::size_t count = 0;
        for (std::string row; std::getline(input, row); ++count) {
            const auto [token, single, wide] = fixture_columns(row);
            CAPTURE(row);
            check_number_read<float, std::uint32_t>(scope, {.token = token, .expected = single});
            check_number_read<double, std::uint64_t>(scope, {.token = token, .expected = wide});
        }
        REQUIRE(input.eof());
        REQUIRE(count > 0);
    }

    TEST_CASE("MemberTraversalPreservesOrderAndDuplicates") {
        const auto [document, expected] = member_fixture("ordered");
        std::vector<member_row> actual;
        REQUIRE(reader::read(document, [&](const khaoz::fp::FpScope&, node root) {
            root.for_each_member(
                [&](std::string_view name, node value) { actual.emplace_back(name, value.number_text()); });
        }));
        REQUIRE(actual.size() == expected.size());
        for (std::size_t index = 0; index < expected.size(); ++index) {
            CAPTURE(index);
            CHECK(actual[index].first == expected[index].first);
            CHECK(actual[index].second == expected[index].second);
        }
    }

    TEST_CASE("MemberLookupReturnsTheLastDuplicate") {
        check_lookup_rows("last", duplicate_policy::last_wins, name_matching::exact);
    }

    TEST_CASE("MemberLookupRefusesDuplicates") {
        check_lookup_rows("unique", duplicate_policy::refuse, name_matching::exact);
    }

    TEST_CASE("MemberLookupMatchesExactNames") {
        check_lookup_rows("exact", duplicate_policy::last_wins, name_matching::exact);
    }

    TEST_CASE("MemberLookupMatchesDotNetOrdinalIgnoreCaseForAsciiKeys") {
        check_lookup_rows("ignore-case", duplicate_policy::last_wins, name_matching::ordinal_ignore_case_ascii);
        check_lookup_rows("ignore-case-unique", duplicate_policy::refuse, name_matching::ordinal_ignore_case_ascii);
    }

    TEST_CASE("EscapingMatchesFixtures") {
        auto input = open_fixture("strings.txt");
        std::size_t count = 0;
        for (std::string row; std::getline(input, row); ++count) {
            const auto [label, bytes, expected] = fixture_columns(row);
            CAPTURE(count);
            CAPTURE(label);
            CAPTURE(bytes);
            std::string actual = "\"";
            append_escaped(actual, decode_hex(bytes));
            actual.push_back('"');
            REQUIRE(actual == expected);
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
        const auto counted = writer::write({}, [](writer& output) {
            output.begin_array();
            CHECK(output.bytes_written() == 1);
            output.value("ab");
            CHECK(output.bytes_written() == 5);
            output.end_array();
        });
        CHECK(counted.size() == 6);
    }

    TEST_CASE("StreamingWriterCountsBytesAlreadyEmitted") {
        const std::string large(16'384, 'a');
        std::string received;
        std::size_t written = 0;
        writer::write_to(
            {},
            [&](writer& output) {
                output.begin_array();
                output.value(large);
                CHECK(output.bytes_written() == large.size() + 3);
                output.value(large);
                REQUIRE_FALSE(received.empty());
                CHECK(output.bytes_written() == large.size() * 2 + 6);
                output.value("end");
                output.end_array();
                written = output.bytes_written();
            },
            [&](std::string_view chunk) { received.append(chunk); });
        CHECK(written == received.size());
        std::string expected = "[\"";
        expected.append(large).append("\",\"").append(large).append("\",\"end\"]");
        CHECK(received == expected);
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
            REQUIRE((parse_number(scope, row.text, single) == number_status::parsed));
            REQUIRE((parse_number(scope, row.text, wide) == number_status::parsed));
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
            const auto items = root.find("items", duplicate_policy::last_wins, name_matching::exact).value;
            REQUIRE(items.size() == 6);
            CHECK((items.at(0).kind() == value_kind::number));
            CHECK(items.at(0).number_text() == "-0");
            CHECK(items.at(1).number_text() == "12.3000e+04");
            CHECK(items.at(2).number_text() == "1E+4000");
            CHECK(items.at(3).boolean().value_or(false));
            CHECK((items.at(4).kind() == value_kind::null));
            CHECK(items.at(5).string() == std::string_view("a\0b", 3));
            CHECK((items.at(6).kind() == value_kind::missing));
            CHECK((root.find("missing", duplicate_policy::last_wins, name_matching::exact).status ==
                   lookup_status::missing));
        }));
        CHECK_FALSE(
            reader::read("[1, 02]", [](const khaoz::fp::FpScope&, node) { FAIL("Invalid JSON reached the visitor"); }));
        constexpr auto deferred = R"(["______","\ud800","\\ud800",{"\udc00":1},{"key":"\udfff"},-0.25])";
        REQUIRE(reader::read(deferred, [](const khaoz::fp::FpScope&, node root) {
            CHECK(root.at(0).string() == "______");
            CHECK_THROWS_AS(static_cast<void>(root.at(1).string()), invalid_text);
            CHECK(root.at(2).string() == R"(\ud800)");
            CHECK_THROWS_AS(
                static_cast<void>(root.at(3).find("______", duplicate_policy::refuse, name_matching::exact)),
                invalid_text);
            const auto item = root.at(4).find("key", duplicate_policy::refuse, name_matching::exact);
            REQUIRE(item.status == lookup_status::found);
            CHECK_THROWS_AS(static_cast<void>(item.value.string()), invalid_text);
            CHECK(root.at(5).number_text() == "-0.25");
        }));
        check_faulty_raw_text();
        check_literal_text();
        check_positions();
        check_reader_modes();
        check_wide_object();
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
            CHECK((parse_number(scope, root.at(0).number_text(), ordinary) == number_status::parsed));
            CHECK((parse_number(scope, root.at(1).number_text(), tiny) == number_status::parsed));
            CHECK((parse_number(scope, root.at(2).number_text(), wide) == number_status::parsed));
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
