#include "map_test_folder.hpp"
#include "map_tile_cases.hpp"
#include "map_tile_wide_cases.hpp"
#include "map_trace_environment.hpp"
#include "worlddata/map/authored_identity.hpp"
#include "worlddata/map/content_digest.hpp"
#include "worlddata/map/map_tile_storage.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/world_hash.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <bit>
#include <cstdint>
#include <fstream>
#include <memory>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;
using khaoz::worlddata::sha256_stream;
namespace fs = std::filesystem;

constexpr std::string_view closure = "613dde2af4e2fe48145df70e26ea6bb1137d350c328490e694d98c2c3a3217af";
constexpr authored_options options{"headless", 3, "options", 2};
std::string test_name() { return "t_0_0." + std::string(64, 'a') + ".json"; }

template <typename T> const std::string& digest(const T& result) {
    REQUIRE(std::holds_alternative<std::string>(result));
    return std::get<std::string>(result);
}

std::string refusal_row(const refusal& error) {
    std::string line = "E|" + std::to_string(static_cast<unsigned>(error.reason));
    const auto number = [&](refusal_field key, auto value) {
        line += '|';
        if (error.has(key))
            line += std::to_string(value);
    };
    const auto text = [&](refusal_field key, const refusal_text& value) {
        line += '|';
        if (error.has(key)) {
            std::string raw(value.view());
            std::ranges::replace(raw, '\\', '/');
            line += '+';
            constexpr std::string_view digits = "0123456789abcdef";
            for (const auto character : raw) {
                const auto byte = static_cast<unsigned char>(character);
                line += digits[byte >> 4U];
                line += digits[byte & 15U];
            }
        }
    };
    text(refusal_field::field_path, error.field_path());
    number(refusal_field::index, error.index());
    text(refusal_field::subject_kind, error.subject_kind());
    text(refusal_field::entity_id, error.entity_id());
    text(refusal_field::placement_id, error.placement_id());
    number(refusal_field::tile_x, error.tile_x());
    number(refusal_field::tile_z, error.tile_z());
    number(refusal_field::sculpt_tile_x, error.sculpt_tile_x());
    number(refusal_field::sculpt_tile_z, error.sculpt_tile_z());
    number(refusal_field::position_x, std::bit_cast<std::uint64_t>(error.position_x()));
    number(refusal_field::position_z, std::bit_cast<std::uint64_t>(error.position_z()));
    number(refusal_field::actual_number, std::bit_cast<std::uint64_t>(error.actual_number()));
    number(refusal_field::minimum_number, std::bit_cast<std::uint64_t>(error.minimum_number()));
    number(refusal_field::actual_integer, error.actual_integer());
    number(refusal_field::minimum_integer, error.minimum_integer());
    number(refusal_field::maximum_integer, error.maximum_integer());
    text(refusal_field::actual_text, error.actual_text());
    text(refusal_field::source_name, error.source_name());
    text(refusal_field::path, error.path());
    return line;
}

std::shared_ptr<const map_root> accept_root(std::string_view json, root_form form) {
    auto result = read_map_root(json, {form, {}});
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(result));
    return std::get<std::shared_ptr<const map_root>>(result);
}

std::string member_answer(std::string_view input) {
    const std::string path = "trace/tiles/s_0_0/" + test_name();
    const auto parsed = parse_map_tile(input, {}, "trace", path);
    if (const auto* error = std::get_if<refusal>(&parsed))
        return refusal_row(*error);
    const auto& tile = std::get<map_tile_content>(parsed);
    const auto validation = validate_map_tile(tile, {17, 0.5F}, "trace", test_name());
    if (const auto* error = std::get_if<refusal>(&validation))
        return refusal_row(*error);
    const auto& findings = std::get<map_tile_findings>(validation);
    if (!findings.empty()) {
        auto line = refusal_row(findings.front());
        for (std::size_t i = 0; i < findings.size(); ++i)
            line.append(";").append(refusal_row(findings[i]));
        return line;
    }
    const auto tile_hash = hash_map_tile(tile.lists);
    if (const auto* error = std::get_if<refusal>(&tile_hash))
        return refusal_row(*error);
    map_content_digest accumulator;
    if (const auto error = accumulator.add(tile.lists))
        return refusal_row(*error);
    const auto& hash = digest(tile_hash);
    const auto content = digest(accumulator.finish());
    const auto index =
        accept_root(map_tile_cases::globals(17) +
                        R"(,"schemeVersion":1,"sculptCellSize":0.5,"tiles":[{"x":0,"z":0,"hash":")" + hash + "\"}]}",
                    root_form::manifest);
    const auto world = digest(hash_map_world(*index, root_form::manifest));
    const auto identity =
        digest(project_authored_identity(digest(index->native_digest()), content, {}, closure, options));
    return "D|" + map_tile_cases::snapshot(tile.lists) + "|" + hash + "|" + content + "|" + world + "|" + identity;
}

std::string wide_answer(unsigned count, bool duplicate, const std::string& source) {
    const auto world = map_tile_cases::wide(count, duplicate);
    std::string manifest = map_tile_cases::globals(world.size) + R"(,"schemeVersion":1,"sculptCellSize":0.5,"tiles":[)";
    std::string line;
    auto by_coord = world.tiles;
    std::ranges::sort(by_coord, {}, &map_tile_cases::wide_tile::coord);
    for (const auto& tile : by_coord) {
        const auto json = map_tile_cases::tile_text(tile);
        const auto parsed = parse_map_tile(json, tile.coord, "wide", "tile");
        REQUIRE(std::holds_alternative<map_tile_content>(parsed));
        const auto& lists = std::get<map_tile_content>(parsed).lists;
        const auto hash = digest(hash_map_tile(lists));
        if (!line.empty())
            manifest += ',';
        manifest += "{\"x\":" + std::to_string(tile.coord.x) + ",\"z\":" + std::to_string(tile.coord.z) +
                    ",\"hash\":\"" + hash + "\"}";
        const auto path = std::get<fs::path>(map_tile_path(source, tile.coord, hash));
        fs::create_directories(path.parent_path());
        {
            std::ofstream file(path, std::ios::binary);
            REQUIRE(static_cast<bool>(file << json));
        }
        const auto checked = read_map_tile(source, tile.coord, hash, {static_cast<float>(world.size), 0.5F},
                                           map_tile_read_mode::checked_with_hash);
        REQUIRE(std::holds_alternative<map_tile_content>(checked));
        line.append("|").append(hash).append(":").append(
            map_tile_cases::snapshot(std::get<map_tile_content>(checked).lists));
    }
    auto whole = accept_root(map_tile_cases::whole(world), root_form::document);
    auto index = accept_root(manifest.append("]}"), root_form::manifest);
    const auto world_hash = digest(hash_map_world(*index, root_form::manifest));
    CHECK(world_hash == digest(hash_map_world(*whole, root_form::document)));
    line.append("|").append(world_hash);
    const auto content = hash_pinned_map_content(*index, source);
    if (duplicate) {
        REQUIRE(std::holds_alternative<map_tile_failure>(content));
        const auto& error = std::get<map_tile_failure>(content).first;
        REQUIRE(error.reason == refusal_reason::identity_duplicate);
        return line + "|E|" + std::string(error.entity_id().view());
    }
    const auto whole_lists = read_map_document_lists(*whole);
    REQUIRE(std::holds_alternative<map_tile_lists>(whole_lists));
    line.append("|").append(map_tile_cases::snapshot(std::get<map_tile_lists>(whole_lists)));
    CHECK(digest(content) == digest(hash_map_document_content(*whole)));
    const auto identity = digest(hash_map_document_identity(*whole, closure, options));
    CHECK(identity == digest(hash_pinned_map_identity(*index, source, {}, closure, options)));
    return line + "|" + digest(content) + "|" + identity;
}

std::string answer_hash(std::string_view answer) {
    sha256_stream hash;
    hash.append(std::as_bytes(std::span(answer)));
    return hex_text(hash.digest());
}

} // namespace

TEST_SUITE_BEGIN("map_tiles");

TEST_CASE("wide maps and member edits match managed records findings and digests" *
          doctest::test_suite("map_tile_seeds")) {
    std::ifstream fixture("fixtures/map/map-tile-wide.tsv");
    std::ifstream edits("fixtures/map/map-tile-member-edits.tsv");
    REQUIRE(fixture.is_open());
    REQUIRE(edits.is_open());
    const auto path = map_trace::environment("KE_MAP_TILE_TRACE");
    std::ofstream dump;
    if (path)
        dump.open(fs::path(*path) / "wide.native");
    const auto check = [&](const std::string& label, const std::string& answer) {
        CAPTURE(label);
        if (dump.is_open())
            dump << label << '\t' << answer << '\n';
        std::string expected;
        REQUIRE(static_cast<bool>(std::getline(fixture, expected)));
        if (expected.ends_with('\r'))
            expected.pop_back();
        CHECK(expected == label + "\t" + answer_hash(answer));
    };

    map_trace::scratch_folder directory;
    const auto utf8 = directory.path.u8string();
    const std::string source(utf8.begin(), utf8.end());
    for (unsigned count = 1; count <= 12; ++count)
        check("world-" + std::to_string(count), wide_answer(count, false, source));
    check("duplicate-world", wide_answer(2, true, source));

    for (std::string row; std::getline(edits, row);) {
        if (row.ends_with('\r'))
            row.pop_back();
        const auto first = row.find('\t');
        const auto last = row.find('\t', first + 1);
        REQUIRE(last != std::string::npos);
        const auto from = std::string_view(row).substr(first + 1, last - first - 1);
        const auto to = std::string_view(row).substr(last + 1);
        for (std::uint32_t seed : {3U, 23U, 107U}) {
            auto input = map_tile_cases::rich_tile(seed);
            const auto at = input.find(from);
            REQUIRE(at != std::string::npos);
            input.replace(at, from.size(), to == "-" ? std::string_view{} : to);
            check(row.substr(0, first) + "-" + std::to_string(seed), member_answer(input));
        }
    }
    CHECK(fixture.peek() == std::char_traits<char>::eof());
}

TEST_SUITE_END();
