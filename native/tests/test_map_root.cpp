#include "map_root_grammar.hpp"
#include "map_root_trace.hpp"
#include "map_trace_environment.hpp"
#include "worlddata/common/sha256.hpp"
#include "worlddata/map/map_root.hpp"
#include "worlddata/map/root_block.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <chrono>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <initializer_list>
#include <iterator>
#include <map>
#include <memory>
#include <optional>
#include <ostream>
#include <set>
#include <span>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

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
    read_support_recipe(json_value::document(value), "$.SupportRecipe")->write(writer);
    return output;
}

std::optional<refusal> support_recipe_refusal(std::string_view value) {
    try {
        (void)read_support_recipe(json_value::document(value), "$.SupportRecipe");
    } catch (const refusal_error& error) {
        return error.detail;
    }
    return std::nullopt;
}

void replace_all(std::string& text, std::string_view from, std::string_view to) {
    for (auto at = text.find(from); at != std::string::npos; at = text.find(from, at + to.size()))
        text.replace(at, from.size(), to);
}

// The same placeholders as the managed MapRootTests.
std::string expanded(std::string text) {
    if (text == "@EMPTY@")
        return {};
    replace_all(text, "@HEAD@",
                R"("formatVersion":9,"id":"m","bounds":{"minX":0,"minZ":0,"maxX":64,"maxZ":64},"terrain":{})");
    replace_all(text, "@H@", std::string(64, 'a'));
    replace_all(text, "@NL@", "\n");
    replace_all(text, "@LONG@", std::string(1'100'000, 'x'));
    replace_all(text, "@ANGLES@", std::string(180'000, '<'));
    replace_all(text, "@BADUTF8@", "\xc0\xaf");
    replace_all(text, "@BOM@", "\xef\xbb\xbf");
    constexpr std::string_view wide = "@UTF16@";
    if (!text.starts_with(wide))
        return text;
    std::string bytes = "\xff\xfe";
    for (const char value : std::string_view(text).substr(wide.size())) {
        bytes.push_back(value);
        bytes.push_back('\0');
    }
    return bytes;
}

std::vector<std::string> lines_of(const char* fixture) {
    std::ifstream file(std::filesystem::path("fixtures/map") / fixture, std::ios::binary);
    REQUIRE(file.is_open());
    std::vector<std::string> lines;
    for (std::string line; std::getline(file, line);) {
        if (line.ends_with('\r'))
            line.pop_back();
        lines.push_back(std::move(line));
    }
    return lines;
}

struct trace_group {
    int count = 0;
    int accepted = 0;
    std::set<std::string> answers;
    khaoz::worlddata::sha256_stream hash;
};

class trace_differences {
  public:
    trace_differences() {
        const auto expected = map_trace::environment("KE_MAP_ROOT_FULL_TRACE");
        const auto differences = map_trace::environment("KE_MAP_ROOT_DIFFERENCES");
        if (!expected || !differences)
            return;
        expected_.open(*expected, std::ios::binary);
        differences_.open(*differences, std::ios::binary);
        REQUIRE(expected_.is_open());
        REQUIRE(differences_.is_open());
    }

    void compare(const std::string& group, std::string_view row, const map_root_trace::grammar_case& input) {
        if (!expected_.is_open())
            return;
        REQUIRE(static_cast<bool>(std::getline(expected_, expected_row_)));
        if (expected_row_ == row)
            return;

        ++counts_[group];
        differences_ << group << '\t' << expected_row_ << '\t' << row.substr(row.find('\t') + 1) << '\t';
        constexpr std::string_view hex = "0123456789abcdef";
        for (const auto byte : input.bytes) {
            const auto value = static_cast<unsigned char>(byte);
            differences_.put(hex[value >> 4U]);
            differences_.put(hex[value & 15U]);
        }
        differences_.put('\n');
    }

    void finish() {
        if (!expected_.is_open())
            return;
        REQUIRE_FALSE(static_cast<bool>(std::getline(expected_, expected_row_)));
        for (const auto& [group, count] : counts_)
            MESSAGE(group, ": ", count, " differing rows");
    }

  private:
    std::ifstream expected_;
    std::ofstream differences_;
    std::string expected_row_;
    std::map<std::string, std::size_t> counts_;
};

std::string joined(const std::vector<std::string>& lines) {
    std::string text;
    for (const auto& line : lines)
        text.append(line).push_back('\n');
    return text;
}

// The counts of the managed MapRootTests.
constexpr std::uint32_t valid_documents = 18'000;
constexpr std::uint32_t valid_roots = valid_documents + 5'000;
constexpr std::uint32_t damaged_documents_end = valid_roots + 182'000;
constexpr std::uint32_t generated_roots = damaged_documents_end + 20'000;

struct generated_run {
    std::vector<std::string> groups;
    std::vector<std::string> rows;
};

generated_run read_generated(std::span<const std::uint32_t> indexes) {
    constexpr std::uint32_t row_step = 499;
    constexpr std::size_t answers_kept = 1'000;

    map_root_trace::grammar grammar(lines_of("root-grammar.txt"));
    std::map<std::string, trace_group> groups;
    generated_run run;
    trace_differences differences;
    for (const auto index : indexes) {
        const bool damaged = index >= valid_roots;
        const bool manifest = damaged ? index >= damaged_documents_end : index >= valid_documents;
        const std::string_view form = manifest ? "manifest" : "document";
        const auto made = grammar.make(index, form, damaged);
        const auto answer = map_root_trace::answer(made.bytes, manifest ? root_form::manifest : root_form::document);
        std::string name(form);
        name.append(1, '/').append(made.group);
        auto& group = groups[name];
        ++group.count;
        if (answer.starts_with('D'))
            ++group.accepted;
        if (group.answers.size() < answers_kept)
            group.answers.insert(answer);
        const auto seed = std::to_string(index);
        std::string row = seed;
        row.append(1, '\t').append(answer).push_back('\n');
        group.hash.append(std::as_bytes(std::span(row)));
        differences.compare(name, std::string_view(row).substr(0, row.size() - 1), made);
        if (index % row_step == 0)
            run.rows.emplace_back(seed).append(1, '\t').append(name).append(1, '\t').append(answer);
    }
    differences.finish();

    for (const auto& [name, group] : groups) {
        std::string digest;
        constexpr std::string_view hex = "0123456789abcdef";
        for (const auto byte : group.hash.digest()) {
            digest.push_back(hex[std::to_integer<unsigned>(byte) >> 4U]);
            digest.push_back(hex[std::to_integer<unsigned>(byte) & 15U]);
        }
        run.groups.emplace_back(name)
            .append(1, '\t')
            .append(std::to_string(group.count))
            .append(1, '\t')
            .append(std::to_string(group.accepted))
            .append(1, '\t')
            .append(std::to_string(group.answers.size()))
            .append(1, '\t')
            .append(digest);
    }
    return run;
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
    // MSVC refuses a surrogate escape in a macro argument (C3850), so the expected text stands outside CHECK.
    constexpr std::string_view sorted = R"({"\uD83D\uDE00":2,"\uE000":1})";
    CHECK(copied("{\"\xee\x80\x80\":1,\"\xf0\x9f\x98\x80\":2}", member_order::ordinal) == sorted);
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
    for (const std::string_view value :
         {R"(1.0)", R"(2147483648)", R"(true)", R"(null)", R"("")", R"(",AuthoredBindingsV2")", R"("1,2")"}) {
        CAPTURE(value);
        const auto refused = support_recipe_refusal(value);
        if (!refused) {
            FAIL_CHECK("the value was accepted");
            continue;
        }
        CHECK(refused->reason == refusal_reason::schema_malformed);
        CHECK(refused->field_path().view() == "$.SupportRecipe");
    }
    constexpr auto text =
        R"({"formatVersion":9,"id":"m","bounds":{"minX":0,"minZ":0,"maxX":64,"maxZ":64},"terrain":{},"SupportRecipe":2})";
    const auto root = read_map_root(text);
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(root));
    CHECK(std::get<std::shared_ptr<const map_root>>(root)->support_recipe() == 2);
}

TEST_CASE("every hand-written root has C#'s answer" * doctest::test_suite("map_root_seeds")) {
    const auto cases = lines_of("root-cases.tsv");
    const auto answers = lines_of("root-answers.tsv");
    REQUIRE_FALSE(answers.empty());
    REQUIRE(cases.size() == answers.size() + 1);
    for (std::size_t i = 0; i < answers.size(); ++i) {
        const auto& line = cases[i + 1];
        const auto name_end = line.find('\t');
        const auto form_end = line.find('\t', name_end + 1);
        const auto name = std::string_view(line).substr(0, name_end);
        const auto form = line.substr(name_end + 1, form_end - name_end - 1);
        CAPTURE(name);
        // A game that registers a feature of its own names the engine's four too.
        constexpr std::array<std::string_view, 5> custom{"lake", "flatten", "ridge", "rim", "custom"};
        const auto types =
            form == "custom" ? std::span<const std::string_view>(custom) : std::span<const std::string_view>();
        const auto read_as = form == "manifest" ? root_form::manifest : root_form::document;
        std::string row(name);
        row.append(1, '\t').append(map_root_trace::answer(expanded(line.substr(form_end + 1)), read_as, types));
        CHECK(row == answers[i]);
    }
}

TEST_CASE("the roots of the public maps answer as C# does" * doctest::test_suite("map_root_seeds")) {
    const auto answers = lines_of("root-public.tsv");
    std::size_t row = 0;
    for (const std::string_view map : {"cave", "river", "rooms", "shore", "stacked", "yard"}) {
        for (const auto form : {root_form::document, root_form::manifest}) {
            const bool manifest = form == root_form::manifest;
            const auto path =
                std::filesystem::path("fixtures/map/maps") / map / (manifest ? "tiled/map.json" : "whole.json");
            std::ifstream file(path, std::ios::binary);
            REQUIRE(file.is_open());
            const std::string bytes{std::istreambuf_iterator<char>(file), std::istreambuf_iterator<char>()};
            const auto answer = map_root_trace::answer(bytes, form);
            CHECK(answer.starts_with('D'));
            std::string line(map);
            line.append(manifest ? "\tmanifest\t" : "\tdocument\t").append(answer);
            REQUIRE(row < answers.size());
            CHECK(line == answers[row++]);
        }
    }
    CHECK(row == answers.size());
}

TEST_CASE("generated roots answer as C# does" * doctest::test_suite("map_root_seeds")) {
    std::vector<std::uint32_t> seeds;
    for (const auto& line : lines_of("root-seeds.tsv"))
        seeds.push_back(static_cast<std::uint32_t>(std::stoul(line)));
    const auto run = read_generated(seeds);

    const auto expected_rows = lines_of("root-rows.tsv");
    CHECK(run.rows.size() == expected_rows.size());
    for (std::size_t i = 0; i < std::min(run.rows.size(), expected_rows.size()); ++i)
        CHECK(run.rows[i] == expected_rows[i]);
    CHECK(joined(run.groups) == joined(lines_of("root-seed-groups.tsv")));
}

TEST_CASE("a tile that stands twice is named with the folder of its manifest") {
    constexpr std::string_view text =
        R"({"formatVersion":9,"id":"m","terrain":{},"tiles":[{"x":1,"z":2,"hash":"a"},{"x":1,"z":2,"hash":"b"}]})";
    const auto named = read_map_root(text, {root_form::manifest, {}, "/maps/one"});
    const auto* const refused = std::get_if<refusal>(&named);
    REQUIRE(refused != nullptr);
    CHECK(refused->reason == refusal_reason::identity_duplicate);
    CHECK(refused->source_name().view() == "/maps/one");
    const auto unnamed = read_map_root(text, {root_form::manifest, {}, {}});
    REQUIRE(std::holds_alternative<refusal>(unnamed));
    CHECK_FALSE(std::get<refusal>(unnamed).has(refusal_field::source_name));
}

TEST_CASE("a root above the size limit is refused before it is read") {
    // The bytes are never written, so nothing but the size can refuse them.
    constexpr auto size = max_map_root_bytes + 1;
    const auto bytes = std::make_unique_for_overwrite<char[]>(size);
    const auto result = read_map_root({bytes.get(), size});
    const auto* const refused = std::get_if<refusal>(&result);
    REQUIRE(refused != nullptr);
    CHECK(refused->reason == refusal_reason::work_capacity_exceeded);
    CHECK(refused->budget().view() == "MaxRootBytes");
    CHECK(refused->actual_byte_count() == static_cast<std::int64_t>(size));
    CHECK(refused->limit() == static_cast<std::int64_t>(max_map_root_bytes));
}

TEST_CASE("the objects and lists of a root are counted before its members are looked at") {
    // The name that stands twice is refused as soon as the count is not.
    std::string text = R"({"a":0,"A":"{[","rows":[)";
    const auto rows = max_map_root_containers - 2;
    text.reserve(text.size() + 3 * rows + 8);
    for (std::size_t i = 0; i < rows; ++i)
        text += "[],";
    const auto reason_of = [](std::string_view file) {
        const auto result = read_map_root(file);
        REQUIRE(std::holds_alternative<refusal>(result));
        return std::get<refusal>(result);
    };
    CHECK(reason_of(text + "0]}").reason == refusal_reason::schema_member_duplicate);
    const auto refused = reason_of(text + "{}]}");
    CHECK(refused.reason == refusal_reason::work_capacity_exceeded);
    CHECK(refused.budget().view() == "MaxRootContainers");
    CHECK(refused.actual_count() == static_cast<std::int64_t>(max_map_root_containers + 1));
    CHECK(refused.limit() == static_cast<std::int64_t>(max_map_root_containers));
}

TEST_CASE("a root keeps the digest of each embedded patch, however many surfaces name it") {
    const std::string unit = R"({"numerator":1,"denominator":1})";
    const auto surface = [&](std::string_view id) {
        std::string text = R"({"id":")";
        text.append(id).append(R"(","frame":{"cellUnitMetres":)").append(unit);
        text.append(R"(,"heightUnitMetres":)")
            .append(unit)
            .append(R"(,"rowDirection":"PositiveZ","datum":"WorldY0"},)");
        return text.append(R"("role":"SupportFloor","presencePolicy":"Native","semanticSha256":"x"})");
    };
    const auto patch = [](std::string_view id, int slot) {
        std::string text = R"({"key":{"surfaceId":")";
        text.append(id).append(R"(","slotX":")").append(std::to_string(slot)).append(R"(","slotZ":"0"},)");
        text.append(R"("cellMinX":0,"cellMinZ":0,"width":1,"depth":1,"heights":"AAAAAAAAAAAAAAAAAAAAAA==",)");
        text.append(R"("cells":"AAAAAAAAAAA=","presence":"AQAAAAAAAAA=","cornerDependencies":[],)");
        return text.append(R"("edgeSubdivisions":[],"records":[]})");
    };
    const auto digest_of = [&](std::initializer_list<std::string_view> ids) {
        std::string text = R"({"formatVersion":9,"id":"m","terrain":{},"surfaces":[)";
        for (const auto id : ids)
            text.append(surface(id)).append(",");
        text.append(R"(],"surfacePatches":[)").append(patch("a", 1)).append(",");
        text.append(patch("b", 0)).append(",").append(patch("a", 0)).append("]}");
        const auto result = read_map_root(text);
        REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(result));
        const auto& root = *std::get<std::shared_ptr<const map_root>>(result);
        REQUIRE(root.patch_digests().size() == 3);
        for (std::size_t i = 0; i < 3; ++i) {
            const auto expected = surface_patch_digest(root.patches()[i]);
            REQUIRE(std::holds_alternative<khaoz::worlddata::digest256>(root.patch_digests()[i]));
            CHECK(std::get<khaoz::worlddata::digest256>(root.patch_digests()[i]) ==
                  std::get<khaoz::worlddata::digest256>(expected));
        }
        REQUIRE(std::holds_alternative<std::string>(root.native_digest()));
        return std::get<std::string>(root.native_digest());
    };
    // Rows of one id share the list of its patches, so a row between them must not take it along.
    CHECK(digest_of({"a", "b", "a"}) == digest_of({"a", "a", "b"}));
    CHECK(digest_of({"a", "b"}) != digest_of({"a", "c"}));
}

TEST_SUITE_END();

// Not in the default run: --test-suite=map_root_diagnostic --no-skip.
TEST_CASE("every generated root answers as C# does" * doctest::test_suite("map_root_diagnostic") * doctest::skip()) {
    // C#'s check of the whole document refused these manifests, which the reader does not make.
    std::set<std::uint32_t> skips;
    for (const auto& line : lines_of("root-skips.tsv"))
        skips.insert(static_cast<std::uint32_t>(std::stoul(line)));
    std::vector<std::uint32_t> all;
    for (std::uint32_t index = 0; index < generated_roots; ++index)
        if (!skips.contains(index))
            all.push_back(index);
    CHECK(joined(read_generated(all).groups) == joined(lines_of("root-groups.tsv")));
}

TEST_CASE("a manifest at its byte limit reads" * doctest::test_suite("map_root_diagnostic") * doctest::skip()) {
    constexpr std::size_t wanted = max_map_root_bytes - 256;
    std::string text = R"({"formatVersion":9,"id":"m","terrain":{},"tiles":[)";
    text.reserve(max_map_root_bytes);
    const std::string digest(64, 'a');
    std::size_t tiles = 0;
    for (; text.size() < wanted; ++tiles)
        text.append(R"({"x":)")
            .append(std::to_string(tiles % 4096))
            .append(R"(,"z":)")
            .append(std::to_string(tiles / 4096))
            .append(R"(,"hash":")")
            .append(digest)
            .append(R"("},)");
    text.append("]}");

    const auto start = std::chrono::steady_clock::now();
    const auto result = read_map_root(text, {root_form::manifest, {}});
    const std::chrono::duration<double> spent = std::chrono::steady_clock::now() - start;
    const auto* const root = std::get_if<std::shared_ptr<const map_root>>(&result);
    REQUIRE(root != nullptr);
    CHECK((*root)->tiles().size() == tiles);
    MESSAGE(text.size(), " bytes, ", tiles, " tiles, ", spent.count(), " s");
}
