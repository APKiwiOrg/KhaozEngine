#pragma once

#include "khaoz/khaoz_tiles.h"
#include "khaoz/worlddata/tiles_read.hpp"
#include "tiles_region_draft.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worlddata/store/version.hpp"
#include "worlddata/tiles/catalog_rows.hpp"
#include "worlddata/tiles/manifest_rows.hpp"
#include "worlddata/tiles/region_rows.hpp"
#include "worlddata/tiles/tile_math.hpp"
#include "worldstore_test_document.hpp"

#include <algorithm>
#include <cstdint>
#include <memory>
#include <optional>
#include <string>
#include <type_traits>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::test {

namespace tiles = khaoz::worlddata::tiles;

/// Raw values for one publication. A header region is known but unloaded, and every other coordinate is absent.
struct product_input {
    tiles::manifest header;
    /// Published in this order.
    std::vector<region_draft> residents;
    /// Empty clears the selection while catalog_covered holds.
    std::optional<tiles::catalog_data> catalog;
    bool all_residents = true, header_covered = true, catalog_covered = true;
    /// Keeps the current binding instead of selecting the rows again.
    bool same_catalog = false;
};

/// One retained publication with the context its patch returned.
struct product_publication {
    RetainedLease lease;
    khaoz_tiles_read_context context{};
    std::shared_ptr<const khaoz::worlddata::version> snapshot;

    product_publication(const khaoz_worldstore_lease_info& prepared, const khaoz_tiles_publication_info& info)
        : context{static_cast<std::uint32_t>(sizeof(context)), KHAOZ_NATIVE_ABI_VERSION, info.lineage, info.binding} {
        lease.token = prepared.lease;
        REQUIRE(prepared.generation == info.generation);
        REQUIRE(khaoz::worlddata::acquire_leased_version(lease.token, snapshot) == KHAOZ_OK);
    }

    product_publication(khaoz_worldstore_token document, const khaoz_tiles_publication_info& info)
        : context{static_cast<std::uint32_t>(sizeof(context)), KHAOZ_NATIVE_ABI_VERSION, info.lineage, info.binding} {
        khaoz_worldstore_lease_info head{};
        REQUIRE(khaoz_worldstore_lease_current(document, &head) == KHAOZ_OK);
        lease.token = head.lease;
        REQUIRE(head.generation == info.generation);
        REQUIRE(khaoz::worlddata::acquire_leased_version(lease.token, snapshot) == KHAOZ_OK);
    }
};

/// Publishes inputs through khaoz_tiles_apply_patch and derives each load, unload and removal from the last one.
class product_document {
  public:
    [[nodiscard]] khaoz_worldstore_token token() const noexcept { return owner_.token; }

    [[nodiscard]] product_publication publish(const product_input& input) {
        std::vector<tiles::region_coord> residents, sources;
        for (const auto& row : tiles::required_row(input.header.regions))
            sources.push_back({tiles::required_row(row).rx, tiles::required_row(row).rz});
        std::vector<std::string> bodies;
        bodies.reserve(input.residents.size());
        std::vector<khaoz_tiles_patch_region> rows;
        struct change {
            khaoz_tiles_action body, source;
        };
        const auto add = [&](tiles::region_coord coord, change actions) {
            auto& row = rows.emplace_back();
            row.rx = coord.rx;
            row.rz = coord.rz;
            row.action = static_cast<std::uint8_t>(actions.body);
            row.source_action = static_cast<std::uint8_t>(actions.source);
        };
        for (const auto& body : input.residents) {
            const auto& encoded = bodies.emplace_back(tiles::encode_region_rows(store_region(body)));
            add(body.coord, {KHAOZ_TILES_UPSERT, holds(sources_, body.coord) ? KHAOZ_TILES_REMOVE : KHAOZ_TILES_KEEP});
            rows.back().rows = bytes(encoded);
            rows.back().row_bytes = static_cast<std::uint32_t>(encoded.size());
            rows.back().ordinal = static_cast<std::uint32_t>(residents.size());
            residents.push_back(body.coord);
        }
        if (input.all_residents) {
            for (const auto coord : residents_)
                if (!holds(residents, coord))
                    add(coord, {KHAOZ_TILES_REMOVE, holds(sources, coord) ? KHAOZ_TILES_UPSERT : KHAOZ_TILES_KEEP});
            for (const auto coord : sources_)
                if (!holds(sources, coord) && !holds(residents, coord))
                    add(coord, {KHAOZ_TILES_KEEP, KHAOZ_TILES_REMOVE});
        }

        khaoz_tiles_patch_desc desc{};
        desc.byte_size = static_cast<std::uint32_t>(sizeof(desc));
        desc.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        desc.lineage = last_.lineage;
        desc.expected_base = last_.generation;
        desc.prior_binding = last_.binding;
        desc.tag = KHAOZ_TILES_TRUSTED_LIVE;
        desc.regions = rows.data();
        desc.region_count = static_cast<std::uint32_t>(rows.size());
        desc.all_residents = desc.has_order_cause = input.all_residents ? 1 : 0;
        desc.order_cause = KHAOZ_WORLDSTORE_EDIT;
        const auto header = tiles::encode_manifest_rows(input.header);
        if (input.header_covered) {
            desc.header = bytes(header);
            desc.header_bytes = static_cast<std::uint32_t>(header.size());
        }
        const auto selected = input.catalog ? tiles::encode_catalog_rows(*input.catalog) : std::string{};
        desc.catalog_covered = input.catalog_covered ? 1 : 0;
        if (input.catalog_covered && !input.same_catalog) {
            desc.catalog_action = static_cast<std::uint8_t>(input.catalog ? KHAOZ_TILES_UPSERT : KHAOZ_TILES_REMOVE);
            desc.catalog = input.catalog ? bytes(selected) : nullptr;
            desc.catalog_bytes = static_cast<std::uint32_t>(selected.size());
        }

        khaoz_tiles_publication_info info{};
        khaoz_tiles_refusal refusal{};
        REQUIRE(khaoz_tiles_apply_patch(owner_.token, &desc, &info, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        last_ = info;
        if (!input.all_residents)
            for (const auto coord : residents_)
                if (!holds(residents, coord))
                    residents.push_back(coord);
        residents_ = std::move(residents);
        if (input.header_covered)
            sources_ = std::move(sources);
        return {owner_.token, info};
    }

  private:
    static const std::uint8_t* bytes(const std::string& text) {
        const void* data = text.data();
        return static_cast<const std::uint8_t*>(data);
    }

    static bool holds(const std::vector<tiles::region_coord>& keys, tiles::region_coord coord) {
        return std::ranges::find(keys, coord) != keys.end();
    }

    OwnedWorldDocument owner_;
    khaoz_tiles_publication_info last_{};
    std::vector<tiles::region_coord> residents_, sources_;
};

/// Puts a layer with changed values in place of one, because no layer changes itself. An absent one starts empty.
template <class T, class Change> void change_layer(std::optional<tiles::layer<T>>& layer, const Change& change) {
    std::vector<T> values;
    if (layer)
        values.assign(layer->begin(), layer->end());
    change(values);
    layer.emplace(values);
}

/// The same for one tile, in zeros for a whole region where there is no layer.
template <class T>
void set_tile(std::optional<tiles::layer<T>>& layer, std::size_t tile, std::type_identity_t<T> value) {
    if (!layer)
        layer.emplace(std::size_t{tiles::region_edge} * tiles::region_edge);
    change_layer(layer, [&](std::vector<T>& values) { values.at(tile) = value; });
}

/// Unallocated layers and empty lists, all of them covered.
[[nodiscard]] inline region_draft empty_region(tiles::region_coord coord, std::size_t planes = 1) {
    region_draft body;
    body.coord = coord;
    body.planes.resize(planes);
    return body;
}

[[nodiscard]] inline product_input empty_world(std::int32_t plane_count = 1) {
    product_input input;
    input.header.format_version = 1;
    input.header.plane_count = plane_count;
    return input;
}

/// An object with the id -9.
[[nodiscard]] inline tiles::region_object stored_object(tiles::manifest_text key, tiles::tile_coord tile,
                                                        std::int32_t rotation = 0) {
    tiles::region_object object;
    object.id = -9;
    object.archetype_id = std::move(key);
    object.x = tile.x;
    object.z = tile.z;
    object.plane = tile.plane;
    object.rotation = rotation;
    return object;
}

/// As many planes as the first region has.
[[nodiscard]] inline product_input catalog_world(std::vector<region_draft> residents,
                                                 std::vector<tiles::catalog_archetype> archetypes = {}) {
    auto input = empty_world(static_cast<std::int32_t>(residents.front().planes.size()));
    input.residents = std::move(residents);
    input.catalog.emplace().archetypes = std::move(archetypes);
    return input;
}

/// Soil on key 9, water on key 4 and a two by one archetype "oak" with a deck behind a null surface slot.
[[nodiscard]] inline tiles::catalog_data world_catalog() {
    tiles::catalog_data rows;
    auto& soil = rows.materials.emplace_back();
    soil.key = soil.id = 9;
    soil.name = std::string("soil");
    soil.source_name = std::string("fixture");
    auto& water = rows.materials.emplace_back(soil);
    water.key = water.id = 4;
    water.name = std::string("water");
    water.kind = tiles::material_kind::water;
    auto& oak = rows.archetypes.emplace_back();
    oak.key = std::string("oak");
    oak.id = std::string("oak");
    oak.source_name = std::string("fixture");
    oak.name = std::string("tree");
    oak.mesh_ref = std::string("tree.glb");
    oak.size_x = 2;
    oak.collision = tiles::collision_kind::solid;
    auto& decks = oak.walk_surfaces.emplace();
    decks.emplace_back();
    decks.emplace_back().emplace().height = 2.0F;
    return rows;
}

/// Two planes, residents (2,0), (-1,0) and (0,0) in that order, (0,1) known but unloaded, a catalog and one rule.
[[nodiscard]] inline product_input complete_world() {
    constexpr std::size_t tile_count = 4096;
    auto input = empty_world(2);
    input.header.regions.emplace().emplace_back(tiles::manifest_region{0, 1, std::string("AbC")});
    input.header.clearance_action = tiles::block_action::replace;
    auto& settings = input.header.clearance.emplace();
    settings.mesh_root = std::string("meshes");
    auto& rule = settings.rules.emplace().emplace_back().emplace();
    rule.name = std::string("trees");
    rule.subject_tags = tiles::manifest_text_rows{std::string("tree")};
    rule.obstacle_tags = tiles::manifest_text_rows{std::string("wall")};
    for (const std::int32_t rx : {2, -1, 0}) {
        auto& body = input.residents.emplace_back(empty_region({rx, 0}, 2));
        auto& ground = body.planes.front();
        ground.heights.emplace(tile_count, std::int16_t{25});
        set_tile(ground.heights, 65, -40);
        ground.underlay.emplace(tile_count, std::uint16_t{9});
        set_tile(ground.underlay, 65, 4);
        set_tile(ground.settings, 65, 1);
        auto& tree = body.objects.emplace_back();
        tree.id = 100 + rx;
        tree.archetype_id = std::string("oak");
        tree.x = rx * 64 + 3;
        tree.z = 4;
        tree.rotation = 5;
    }
    input.catalog = world_catalog();
    return input;
}

/// The step 7008 shape: one height, one settings byte too many and a present overlay shape with no elements.
[[nodiscard]] inline product_input short_layer_world() {
    auto input = empty_world();
    auto& plane = input.residents.emplace_back(empty_region({0, 0})).planes.front();
    plane.heights.emplace(1, std::int16_t{1});
    plane.settings.emplace(4097, std::uint8_t{0});
    plane.overlay_shape.emplace();
    return input;
}

/// A slot kept for indexing whose archetype no fixture catalog defines.
[[nodiscard]] inline tiles::region_object unresolved_object(std::int64_t id = 0) {
    tiles::region_object object;
    object.id = id;
    object.archetype_id = std::string("no such archetype");
    return object;
}

/// An admission refusal carries its reason alone.
inline void check_reason(const khaoz_tiles_refusal& refusal, khaoz_tiles_admission_reason reason) {
    CHECK(refusal.present == 1);
    CHECK(refusal.family == KHAOZ_TILES_FAMILY_ADMISSION);
    CHECK(refusal.has_reason == 1);
    CHECK(refusal.reason == reason);
    CHECK(refusal.scalar_presence == 0);
    CHECK(refusal.detail == 0);
}

} // namespace khaoz::test
