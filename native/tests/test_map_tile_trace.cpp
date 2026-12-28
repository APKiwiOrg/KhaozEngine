#include "map_required.hpp"
#include "map_tile_cases.hpp"
#include "map_trace_environment.hpp"
#include "worlddata/map/authored_identity.hpp"
#include "worlddata/map/content_digest.hpp"
#include "worlddata/map/map_tile_validation.hpp"
#include "worlddata/map/map_tile_write.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/world_hash.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <cstdint>
#include <filesystem>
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
using map_trace::required;

constexpr std::string_view closure = "613dde2af4e2fe48145df70e26ea6bb1137d350c328490e694d98c2c3a3217af";
constexpr authored_options options{"headless", 3, "options", 2};
constexpr std::string_view manifest_start =
    R"({"formatVersion":9,"id":"trace","tileSize":17,"bounds":{"minX":-100,"minZ":-100,"maxX":100,"maxZ":100},"playableBounds":{"minX":-100,"minZ":-100,"maxX":100,"maxZ":100},"resolverIdentity":{"payloadVersion":1,"resolverVersion":2},"supportRecipe":"AuthoredBindingsV2","numericIdHighWaterMark":"9223372036854775807","schemeVersion":1,"sculptCellSize":0.5,"tiles":[)";

std::string manifest(std::string_view hash, bool occupied) {
    std::string text(manifest_start);
    if (occupied)
        text.append(R"({"x":0,"z":0,"hash":")").append(hash).append("\"}");
    return text.append("]}");
}

std::string error_row(const refusal& error) {
    std::string row =
        "E|" + std::to_string(static_cast<unsigned>(error.reason)) + "|" + std::string(error.field_path().view());
    if (error.has(refusal_field::index))
        row.append("|").append(std::to_string(error.index()));
    return row;
}

template <typename Rows> void authored_rows(form_writer& out, const map_tile_lists& lists, const Rows& rows) {
    out.array([&] {
        for (const auto& row : rows)
            write_map_tile_row(out, lists, row);
    });
}

std::string snapshot_rows(const map_tile_lists& lists) {
    const khaoz::fp::FpScope scope;
    std::string buffer;
    sha256_stream hash;
    form_writer out(scope, buffer, member_order::written, hash);
    out.object({{"placements",
                 [&] {
                     out.array([&] {
                         for (const auto& row : *lists.placements)
                             write_map_tile_row(out, lists, *row);
                     });
                 }},
                {"spawns",
                 [&] {
                     out.array([&] {
                         for (const auto& row : *lists.spawns)
                             write_map_tile_row(out, lists, *row);
                     });
                 }},
                {"playerSpawns",
                 [&] {
                     out.array([&] {
                         for (const auto& row : *lists.player_spawns)
                             write_map_tile_row(out, lists, *row);
                     });
                 }},
                {"sculpt", [&] { authored_rows(out, lists, lists.sculpt); }}});
    out.flush();
    return hex_text(hash.digest());
}

std::string accepted(const map_tile_lists& lists, const map_root* document) {
    const auto hash_result = hash_map_tile(lists);
    if (const auto* error = std::get_if<refusal>(&hash_result))
        return error_row(*error);
    const auto& hash = std::get<std::string>(hash_result);
    map_content_digest accumulator;
    if (auto error = accumulator.add(lists))
        return error_row(*error);
    const auto content = std::get<std::string>(accumulator.finish());
    std::shared_ptr<const map_root> index;
    if (document == nullptr) {
        const bool occupied = !required(lists.placements).empty() || !required(lists.spawns).empty() ||
                              !required(lists.player_spawns).empty() || !lists.sculpt.empty();
        const auto rooted = read_map_root(manifest(hash, occupied), {.form = root_form::manifest, .feature_types = {}});
        index = std::get<std::shared_ptr<const map_root>>(rooted);
    }
    const auto world =
        index ? hash_map_world(*index, root_form::manifest) : hash_map_world(*document, root_form::document);
    const auto identity = index ? std::get<std::string>(project_authored_identity(
                                      std::get<std::string>(index->native_digest()), content, {}, closure, options))
                                : std::get<std::string>(hash_map_document_identity(*document, closure, options));
    return "D|" + snapshot_rows(lists) + "|" + hash + "|" + content + "|" + std::get<std::string>(world) + "|" +
           identity;
}

std::string answer(std::string_view text, bool document) {
    if (document) {
        auto read = read_map_root(text);
        if (const auto* error = std::get_if<refusal>(&read))
            return error_row(*error);
        const auto& root = *std::get<std::shared_ptr<const map_root>>(read);
        const auto lists = read_map_document_lists(root);
        if (const auto* error = std::get_if<refusal>(&lists))
            return error_row(*error);
        return accepted(std::get<map_tile_lists>(lists), &root);
    }
    const auto parsed = parse_map_tile(text, {0, 0}, "trace", "trace/tile");
    if (const auto* error = std::get_if<refusal>(&parsed))
        return error_row(*error);
    const auto& tile = std::get<map_tile_content>(parsed);
    const auto checked = validate_map_tile(tile, {17, 0.5F}, "trace", "tile");
    if (const auto* error = std::get_if<refusal>(&checked))
        return error_row(*error);
    const auto& findings = std::get<map_tile_findings>(checked);
    if (!findings.empty()) {
        auto row = error_row(findings.front());
        for (std::size_t i = 0; i < findings.size(); ++i)
            row.append("|").append(error_row(findings[i]));
        return row;
    }
    return accepted(tile.lists, nullptr);
}

} // namespace

std::string map_tile_cases::snapshot(const map_tile_lists& lists) { return snapshot_rows(lists); }

TEST_SUITE_BEGIN("map_tiles");

TEST_CASE("seeded tile and whole-map records digests and damaged members match the managed reader" *
          doctest::test_suite("map_tile_seeds")) {
    std::ifstream fixture("fixtures/map/map-tile-trace.tsv");
    REQUIRE(fixture.is_open());
    for (bool document : {true, false}) {
        for (const std::string_view group : {"valid", "member", "byte"}) {
            const auto count = group == "member" ? 2000U : 1000U;
            sha256_stream hash;
            std::string rows;
            std::uint32_t accepted_count = 0;
            const auto name = std::string(document ? "document-" : "tile-").append(group);
            std::ofstream dump;
            if (const auto directory = map_trace::environment("KE_MAP_TILE_TRACE"))
                dump.open(std::filesystem::path(*directory) / (name + ".native"));
            for (std::uint32_t index = 0; index < count; ++index) {
                const auto actual = answer(map_tile_cases::input(document, group, index), document);
                accepted_count += actual.starts_with("D|");
                const auto line = std::to_string(index) + "\t" + actual + "\n";
                hash.append(std::as_bytes(std::span(line)));
                if (dump.is_open())
                    dump << line;
            }
            if (group == "valid")
                CHECK(accepted_count == count);
            REQUIRE(static_cast<bool>(std::getline(fixture, rows)));
            if (rows.ends_with('\r'))
                rows.pop_back();
            CAPTURE(name);
            CHECK(rows == name + "\t" + std::to_string(count) + "\t" + std::to_string(accepted_count) + "\t" +
                              hex_text(hash.digest()));
        }
    }
    CHECK(fixture.peek() == std::char_traits<char>::eof());
}

TEST_SUITE_END();
