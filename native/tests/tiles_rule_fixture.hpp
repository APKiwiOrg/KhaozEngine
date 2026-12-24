#pragma once

#include "tiles_product_fixture.hpp"

#include <optional>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::test {

using tag_list = std::vector<tiles::nullable_manifest_text>;

inline tiles::manifest_text utf8(std::string_view value) { return std::string(value); }

/// Its key is its id.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Keeps the id before the mesh, as in the catalog.
inline tiles::catalog_archetype archetype_with(std::string_view id, std::string_view mesh, tag_list tags) {
    tiles::catalog_archetype row;
    row.key = utf8(id);
    row.id = utf8(id);
    row.source_name = utf8("plan");
    row.mesh_ref = utf8(mesh);
    row.tags = std::move(tags);
    return row;
}

inline tiles::clearance_rule rule_between(std::string_view name, tag_list subjects, tag_list obstacles) {
    return {utf8(name), std::move(subjects), std::move(obstacles), 0.0F};
}

inline tiles::region_object object_named(std::string_view key) { return stored_object(utf8(key), {1, 1, 0}); }

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Keeps the id before the plane, as in a listed object.
inline tiles::region_object object_on(std::string_view key, std::int64_t id, std::int32_t plane = 0) {
    auto object = object_named(key);
    object.id = id;
    object.plane = plane;
    return object;
}

inline tiles::region_block listing(tiles::region_coord coord,
                                   std::vector<std::optional<tiles::region_object>> objects) {
    auto body = empty_region(coord);
    body.objects = std::move(objects);
    return body;
}

inline product_input ruled(std::vector<tiles::region_block> residents, std::vector<tiles::catalog_archetype> archetypes,
                           std::vector<std::optional<tiles::clearance_rule>> rules,
                           tiles::nullable_manifest_text waiver = {}) {
    auto input = catalog_world(std::move(residents), std::move(archetypes));
    input.header.clearance_action = tiles::block_action::replace;
    auto& settings = input.header.clearance.emplace();
    settings.mesh_root = utf8("meshes");
    settings.waiver_tag = std::move(waiver);
    settings.rules = std::move(rules);
    return input;
}

} // namespace khaoz::test
