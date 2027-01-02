#include "map_window_oracle_fixture.hpp"

#include "map_open_folder.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_trace_environment.hpp"
#include "worlddata/map/root_surfaces.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <filesystem>
#include <sstream>
#include <variant>

namespace map_window_oracle {

std::string document_digest(std::string_view bytes) {
    khaoz::worlddata::sha256_stream digest;
    digest.append(std::as_bytes(std::span(bytes)));
    return hex_text(digest.digest());
}

namespace {

std::string mixed_asset(const asset_reference& reference) {
    constexpr std::array folders{"fixtures/map/window-oracle", "fixtures/map/maps/shore", "fixtures/map/maps/cave",
                                 "fixtures/map/maps/ledge",    "fixtures/map/maps/river", "fixtures/map/maps/rooms"};
    for (const auto* folder : folders) {
        const auto path = std::filesystem::path(folder) / reference.path;
        if (!std::filesystem::is_regular_file(path))
            continue;
        auto bytes = map_prefab_inventory_trace::file(path);
        if (document_digest(bytes) == reference.sha256)
            return bytes;
    }
    FAIL("Missing fixture asset " << reference.id);
    return {};
}

} // namespace

std::shared_ptr<const open_map> open_file(std::string_view path) {
    return map_trace::opened(open_map::from_file(path));
}

std::shared_ptr<const open_map> open_document(std::string_view document) {
    return map_trace::opened(open_map::from_memory(document));
}

std::shared_ptr<const scene_generation> capture_fixture(const open_map& map, std::string_view assets) {
    const auto lease = map.lease();
    const auto& root = *lease.picture().root;
    const auto graph = assets == "mixed"             ? map_prefab_inventory_trace::document_graph(root, mixed_asset)
                       : assets == "placement-union" ? map_prefab_inventory_trace::placement_union_graph(root)
                       : assets == "paint-gap"
                           ? map_prefab_inventory_trace::document_graph(
                                 root,
                                 [](const asset_reference& reference) {
                                     return map_prefab_inventory_trace::file(
                                         std::filesystem::path("fixtures/map/window-oracle") / reference.path);
                                 })
                           : map_prefab_inventory_trace::source(root, assets);
    const auto assets_result = verify_assets(graph);
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets_result));
    const auto captured =
        scene_generation::capture(map, std::get<std::shared_ptr<const verified_assets>>(assets_result));
    if (const auto* failure = std::get_if<scene_capture_failure>(&captured)) {
        std::ostringstream details;
        details << "Scene capture status=" << static_cast<unsigned>(failure->status);
        if (failure->detail)
            details << " reason=" << static_cast<unsigned>(failure->detail->reason)
                    << " field=" << failure->detail->field_path().view()
                    << " record=" << failure->detail->record_id().view()
                    << " owner=" << failure->detail->owner_id().view();
        FAIL(details.str());
    }
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(captured));
    return std::get<std::shared_ptr<const scene_generation>>(captured);
}

void save_sample(std::string_view name, std::string_view document) {
    if (const auto folder = map_trace::environment("KE_MAP_WINDOW_ORACLE_SAVE"))
        map_trace::write_bytes(std::filesystem::path(*folder) / name, document);
}

bool export_only() {
    const bool enabled = map_trace::environment("KE_MAP_WINDOW_ORACLE_EXPORT_ONLY") == "1";
    if (enabled)
        REQUIRE(map_trace::environment("KE_MAP_WINDOW_ORACLE_SAVE"));
    return enabled;
}

void check_nothing_refused(const comparison& answer) {
    CHECK_MESSAGE(answer.whole_problem.empty(),
                  "refused by both answers: " << answer.whole_problem << answer.description);
    if (!answer.visible_roofs.empty())
        MESSAGE("roof kept visible from beside the window: " << answer.visible_roofs);
}

void check_fully_equal(const comparison& answer) {
    CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
    check_nothing_refused(answer);
}

} // namespace map_window_oracle
