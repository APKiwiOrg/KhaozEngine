#include "map_page_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/generation_identity.hpp"

#include <doctest/doctest.h>

#include <string>
#include <string_view>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;
using namespace map_trace;
using namespace map_session;

std::string shown(const pinned_authored_identity_result& result) {
    if (const auto* identity = std::get_if<std::string>(&result))
        return *identity;
    const auto* failure = std::get_if<map_tile_failure>(&result);
    REQUIRE(failure != nullptr);
    const auto& error = failure->first;
    const auto given = [&](refusal_field field, const std::string& text) {
        return error.has(field) ? text : std::string("-");
    };
    const auto text = [](const refusal_text& value) { return std::string(value.view()); };
    return map_page_trace::failure(error)
        .append("|")
        .append(given(refusal_field::patch_status, std::to_string(error.patch_status())))
        .append("|")
        .append(given(refusal_field::tile_x, std::to_string(error.tile_x()) + "," + std::to_string(error.tile_z())))
        .append("|")
        .append(given(refusal_field::digest_kind, text(error.digest_kind())))
        .append("|")
        .append(given(refusal_field::entity_id, text(error.entity_id())));
}

} // namespace

TEST_SUITE_BEGIN("map_identity_seeds");

TEST_CASE("the whole identity of a generation is C#'s, and the first damaged file is named as C# names it") {
    authored_options options;
    options.builder_id = "public-map-scenes";
    options.builder_version = 1;
    options.options_hash = "map-scenes/1";
    options.resolver_version = 2;
    scratch_folder work;
    std::string current;
    folder_files files;
    for (const auto& line : lines_of("fixtures/map/generation-identities.tsv")) {
        const auto fields = split(line, '\t');
        REQUIRE(fields.size() == 4);
        CAPTURE(fields[0]);
        CAPTURE(fields[1]);
        constexpr std::string_view one_file = "-file";
        if (fields[0].ends_with(one_file)) {
            const auto name = fields[0].substr(0, fields[0].size() - one_file.size());
            const auto map = opened(open_map::from_file(text_of(fs::path("fixtures/map/maps") / name / "whole.json")));
            CHECK(shown(hash_generation_identity(map->lease(), fields[2], options)) == fields[3]);
            continue;
        }
        const auto folder = work.path / fields[0];
        if (fields[0] != current) {
            current = fields[0];
            files = files_of_map(current);
            restore(folder, files);
        }
        const bool damaged = fields[1] != "-";
        if (damaged)
            damage(folder, fields[1]);
        const auto map = opened(open_map::from_folder(text_of(folder)));
        CHECK(shown(hash_generation_identity(map->lease(), fields[2], options)) == fields[3]);
        if (damaged)
            restore(folder, files);
    }
}

TEST_SUITE_END();
