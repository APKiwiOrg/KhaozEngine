#include "map_window_oracle_maps.hpp"

#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/patch_storage.hpp"
#include "worlddata/map/root_surfaces.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstdint>
#include <numeric>
#include <optional>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace map_window_oracle {
namespace {

using namespace khaoz::worlddata::map;
using khaoz::worlddata::digest256;

struct map_rows {
    std::ostringstream surfaces;
    std::ostringstream patches;
    std::ostringstream placements;
    std::vector<map_border> borders;
    bool first_surface = true;
    bool first_patch = true;
    unsigned numeric_ids = 0;
};

struct floor_spec {
    std::string_view id;
    std::int32_t numerator;
    std::int32_t denominator;
    std::int32_t height;
};

constexpr std::array<std::int32_t, 4> cell_footprint{0, 1, 64, 65};
constexpr space_record exterior{space_kind::exterior, {}, {}, {}, {}, {}, {}};

class floor_rows {
  public:
    floor_rows(map_rows& map, floor_spec floor) : map_(map), floor_(floor) {}

    void patch(patch_key_view key, std::span<const topology_record> records = {}, std::int32_t x = 0,
               std::int32_t z = 0, std::int32_t side = 2) {
        const auto length = static_cast<std::size_t>(side);
        const auto total = length * length;
        const std::vector<std::int32_t> heights((length + 1) * (length + 1), floor_.height);
        const std::vector<surface_cell> cells(total, {1, 0, 0, 0, 0, 0});
        std::vector<std::uint64_t> presence((total + 63) / 64, ~std::uint64_t{0});
        if (total % 64 != 0)
            presence.back() = (std::uint64_t{1} << (total % 64)) - 1;
        const auto payload =
            patch_storage::retain_view({key, {x, z, side, side}, heights, cells, presence, {}, {}, records});
        const auto digest = surface_patch_digest(payload);
        REQUIRE(std::holds_alternative<digest256>(digest));
        digests_.push_back({key, std::get<digest256>(digest)});
        const auto encoded = encode_surface_patch(payload);
        REQUIRE(std::holds_alternative<std::string>(encoded));
        if (!std::exchange(map_.first_patch, false))
            map_.patches << ',';
        map_.patches << std::get<std::string>(encoded);
    }

    void border(patch_key_view key) {
        const auto cell = static_cast<float>(floor_.numerator) / static_cast<float>(floor_.denominator);
        map_.borders.push_back(
            {static_cast<float>(key.slot_x * 64) * cell, static_cast<float>(key.slot_z * 64) * cell, cell});
    }

    void finish() {
        const khaoz::fp::FpScope fp;
        root_surface surface{};
        surface.id = floor_.id;
        surface.frame = root_frame{{floor_.numerator, floor_.denominator}, {1, 100}, 0, 0};
        const auto digest = surface_digest(surface, patch_list_text(std::move(digests_), fp), fp);
        REQUIRE(digest);
        if (!std::exchange(map_.first_surface, false))
            map_.surfaces << ',';
        map_.surfaces
            << "{\"id\":\"" << floor_.id << R"(","frame":{"cellUnitMetres":{"numerator":)" << floor_.numerator
            << ",\"denominator\":" << floor_.denominator
            << R"(},"heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"PositiveZ","datum":"WorldY0"},)"
            << R"("role":"SupportFloor","presencePolicy":"Native","semanticSha256":")" << digest.value_or("") << "\"}";
    }

  private:
    map_rows& map_;
    floor_spec floor_;
    std::vector<patch_digest> digests_;
};

topology_record footprint(std::string_view id, record_ref outdoor, patch_key_view patch) {
    return {id, space_footprint{outdoor,
                                patch,
                                cell_footprint,
                                {bound_kind::support_floor, patch.surface_id, {}},
                                {bound_kind::open_top, {}, {}}}};
}

void grid(map_rows& map, std::uint32_t seed) {
    constexpr std::array numerators{1, 4, 1, 1};
    constexpr std::array denominators{1, 1, 2, 200000000};
    const std::int64_t width = 3 + seed % 3;
    const auto scale = seed % numerators.size();
    floor_rows ground(map, {"floor", numerators[scale], denominators[scale], 25});
    floor_rows loft(map, {"loft", 1, 2, 400});
    floor_rows far(map, {"far", 1, 1, 175});
    const patch_key_view anchor{"floor", width - 2, width - 2};
    for (std::int64_t z = 0; z < width; ++z)
        for (std::int64_t x = 0; x < width; ++x) {
            if (seed % 2 == 0 && x == 1 && z != 0)
                continue;
            const patch_key_view key{"floor", x - 1, z - 1};
            const std::string id = "footprint-" + std::to_string(x) + '-' + std::to_string(z);
            std::vector<topology_record> records;
            if (key == anchor)
                records.push_back({"outdoor", exterior});
            records.push_back(footprint(id, {"outdoor", anchor}, key));
            ground.patch(key, records);
        }
    ground.border({"floor", -1, -1});
    loft.patch({"loft", 0, 0});
    loft.border({"loft", 0, 0});
    far.patch({"far", 120, 0});
    far.border({"far", 120, 0});
    ground.finish();
    loft.finish();
    far.finish();
}

std::array<chain_vertex, 2> chain_vertices(patch_key_view support, std::optional<std::int32_t> height = {}) {
    const auto x = 64 * support.slot_x;
    const auto z = 64 * support.slot_z;
    return {{{{support.surface_id, {x, z, 1}}, height}, {{support.surface_id, {x + 2, z, 1}}, height}}};
}

void wall(map_rows& map, std::uint32_t seed) {
    const auto unit = (seed / static_cast<std::uint32_t>(map_kind::count)) % 2 == 0 ? 1 : 2;
    const auto far_slot = 10 + seed % 31;
    const patch_key_view near_key{"floor", 0, 0};
    const patch_key_view far_key{"far", far_slot, 0};
    floor_rows near(map, {"floor", 1, 1, 20});
    floor_rows far(map, {"far", 1, unit, 100});
    const auto bottom = chain_vertices(far_key, 100);
    const auto top = chain_vertices(far_key, 200 + static_cast<std::int32_t>(seed % 70));
    const std::array<topology_record, 4> records{{
        {"outdoor", exterior},
        {"lower", boundary_chain{chain_kind::authored, {}, bottom}},
        {"upper", boundary_chain{chain_kind::authored, {}, top}},
        {"wall", wall_strip{{"lower", far_key}, {"upper", far_key}, strip_facing::two_sided, 1}},
    }};
    const std::array near_records{footprint("footprint", {"outdoor", far_key}, near_key)};
    near.patch(near_key, near_records);
    near.patch({"floor", -1, 0});
    far.patch(far_key, records);
    far.border(far_key);
    near.finish();
    far.finish();
}

void far_chain(map_rows& map, std::uint32_t seed) {
    const auto far_slot = 8 + seed % 37;
    const patch_key_view far_key{"floor", far_slot, 0};
    const patch_key_view ledge{"ledge", far_slot, 0};
    floor_rows floor(map, {"floor", 1, 1, 50});
    floor_rows shelf(map, {"ledge", 1, 1, 425});
    floor_rows other(map, {"other", 1, 2, 100});
    const auto vertices = chain_vertices(ledge);
    const std::array<topology_record, 1> records{
        {{"ledge-edge", boundary_chain{chain_kind::surface_edge, ledge, vertices}}}};
    floor.patch({"floor", 0, 0});
    floor.patch(far_key, records);
    floor.border(far_key);
    shelf.patch(ledge);
    other.patch({"other", -1, 0});
    floor.finish();
    shelf.finish();
    other.finish();
}

void seat(map_rows& map, std::uint32_t seed) {
    const auto seat_slot = static_cast<std::int64_t>(seed % 10);
    const patch_key_view ledge{"ledge", 8 + seed % 41, 0};
    const auto vertices = chain_vertices(ledge);
    const std::array<topology_record, 1> records{
        {{"ledge-edge", boundary_chain{chain_kind::surface_edge, ledge, vertices}}}};
    floor_rows perch(map, {"perch", 1, 1, 80 + static_cast<std::int32_t>(seed % 75)});
    floor_rows shelf(map, {"ledge", 1, 1, 425});
    perch.patch({"perch", seat_slot, 0}, {}, 62, 0);
    perch.patch({"perch", seat_slot + 1, 0}, records, 2, 0);
    shelf.patch(ledge);
    perch.finish();
    shelf.finish();
    const auto x = static_cast<double>(seat_slot * 64) + 63.5;
    map.borders.push_back({static_cast<float>(x), .5F, 1});
    map.placements
        << R"({"id":"tree","kind":"tree","x":)" << x
        << R"(,"z":0.5,"yaw":0,"scale":1,"tags":[],"supportBinding":{"kind":"Surface","surfaceId":"perch"},"numericId":"1","assetId":"tree"})";
    map.numeric_ids = 1;
}

void far_strip(map_rows& map, std::uint32_t seed) {
    const auto slot = 8 + seed % 37;
    const patch_key_view far_key{"far", slot, 0};
    const patch_key_view near_key{"floor", 0, 0};
    const patch_key_view low{"ledge", slot, 0};
    const patch_key_view high{"upper", slot, 0};
    floor_rows floor(map, {"floor", 1, 1, 15});
    floor_rows far(map, {"far", 1, 1, 50});
    floor_rows ledge(map, {"ledge", 1, 1, 50});
    floor_rows upper(map, {"upper", 1, 1, 375});
    const auto bottom = chain_vertices(low);
    const auto top = chain_vertices(high);
    const std::array<topology_record, 2> near_records{{
        footprint("footprint", {"outdoor", far_key}, near_key),
        {"low", boundary_chain{chain_kind::surface_edge, low, bottom}},
    }};
    const std::array<topology_record, 2> far_records{{
        {"outdoor", exterior},
        {"wall", wall_strip{{"low", near_key}, {"high", high}, strip_facing::two_sided, 1}},
    }};
    const std::array<topology_record, 1> high_records{{{"high", boundary_chain{chain_kind::surface_edge, high, top}}}};
    floor.patch(near_key, near_records);
    far.patch(far_key, far_records);
    ledge.patch(low);
    upper.patch(high, high_records);
    far.border(far_key);
    floor.finish();
    far.finish();
    ledge.finish();
    upper.finish();
}

void far_ring(map_rows& map, std::uint32_t seed) {
    const auto slot = 40 + seed % 39;
    const auto cell = seed % 16 == 6 ? 1 : 200000000;
    const patch_key_view far_key{"far", cell == 1 ? slot : static_cast<std::int64_t>(cell) * slot / 8, 0};
    const patch_key_view near_key{"floor", 0, 0};
    floor_rows floor(map, {"floor", 1, 1, 15});
    floor_rows far(map, {"far", 1, cell, 50});
    const auto x = static_cast<std::int64_t>(4 + seed % 8);
    const record_ref parent{"outdoor", far_key};
    const std::array<water_rect, 1> area{{{x, 0, x + 3, 2}}};
    const std::array<topology_record, 3> far_records{{
        {"outdoor", exterior},
        {"room", space_record{space_kind::room, parent, {}, {}, {}, {}, {}}},
        {"ring",
         prism_domain{
             {"room", far_key}, parent, "", "storey", {{{1, 1}, {1, 100}, row_direction::positive_z}, area, {}}, 1, 4}},
    }};
    const std::array near_records{footprint("footprint", parent, near_key)};
    floor.patch(near_key, near_records);
    far.patch(far_key, far_records);
    floor.finish();
    far.finish();
    map.borders.push_back({static_cast<float>(x), 0, 1});
}

void filled(map_rows& map, std::uint32_t seed) {
    const auto first = static_cast<std::int64_t>(seed % 5);
    const patch_key_view anchor{"floor", first, 0};
    const patch_key_view ledge{"ledge", first + 2, 0};
    std::array<std::int32_t, 4096> slots{};
    std::iota(slots.begin(), slots.end(), 0);
    floor_rows floor(map, {"floor", 1, 1, 100});
    floor_rows shelf(map, {"ledge", 1, 1, 425});
    const auto vertices = chain_vertices(ledge);
    for (std::int64_t z = 0; z < 3; ++z)
        for (std::int64_t column = 0; column < 3; ++column) {
            const patch_key_view key{"floor", first + column, z};
            std::vector<topology_record> records;
            const auto id = "footprint" + std::to_string(column) + '-' + std::to_string(z);
            if (key == anchor)
                records.push_back({"outdoor", exterior});
            records.push_back({id, space_footprint{{"outdoor", anchor},
                                                   key,
                                                   slots,
                                                   {bound_kind::support_floor, "floor", {}},
                                                   {bound_kind::open_top, {}, {}}}});
            if (column == 2 && z == 0)
                records.push_back({"rim-line", boundary_chain{chain_kind::surface_edge, ledge, vertices}});
            floor.patch(key, records, 0, 0, 64);
        }
    shelf.patch(ledge);
    floor.finish();
    shelf.finish();
    floor.border({"floor", first + 2, 0});
}

generated_map paint(std::uint32_t seed) {
    auto document = map_prefab_inventory_trace::file("fixtures/map/window-oracle/paint-gap.json");
    const auto owner = document.find("\"id\": \"east\"");
    REQUIRE(owner != std::string::npos);
    const auto position = document.find("258.25", owner);
    REQUIRE(position != std::string::npos);
    const auto x = 258.125 + static_cast<double>((seed / static_cast<std::uint32_t>(map_kind::count)) % 5) * .0625;
    document.replace(position, std::string_view("258.25").size(), std::to_string(x));
    return {std::move(document), {{static_cast<float>(x), -2.125F, 1}}, map_kind::paint, "paint-gap"};
}

std::string shore_assets() {
    const auto bytes = map_prefab_inventory_trace::file("fixtures/map/maps/shore/whole.json");
    const auto root = json_value::document(bytes);
    const auto assets = member_named(root, "nativeAssets");
    if (!assets) {
        FAIL("The shared shore fixture has no asset roots");
        return {};
    }
    std::ostringstream text;
    assets->for_each_element([&](std::size_t index, const json_value& row) {
        if (index)
            text << ',';
        const auto member = [&](std::string_view name) { return map_prefab_inventory_trace::member_text(row, name); };
        text << R"({"id":")" << member("id") << R"(","path":")" << member("path") << R"(","sha256":")"
             << member("sha256") << R"(","payloadVersion":1})";
    });
    return text.str();
}

} // namespace

std::string_view kind_name(map_kind kind) noexcept {
    switch (kind) {
    case map_kind::grid:
        return "grid";
    case map_kind::far_wall:
        return "far-wall";
    case map_kind::far_chain:
        return "far-chain";
    case map_kind::seat:
        return "seat";
    case map_kind::paint:
        return "paint";
    case map_kind::far_strip:
        return "far-strip";
    case map_kind::far_ring:
        return "far-ring";
    case map_kind::filled:
        return "filled";
    case map_kind::count:
        break;
    }
    return {};
}

generated_map make_map(std::uint32_t seed) {
    map_rows map;
    const auto kind = static_cast<map_kind>(seed % static_cast<std::uint32_t>(map_kind::count));
    switch (kind) {
    case map_kind::grid:
        grid(map, seed / static_cast<std::uint32_t>(map_kind::count));
        break;
    case map_kind::far_wall:
        wall(map, seed);
        break;
    case map_kind::far_chain:
        far_chain(map, seed);
        break;
    case map_kind::seat:
        seat(map, seed);
        break;
    case map_kind::paint:
        return paint(seed);
    case map_kind::far_strip:
        far_strip(map, seed);
        break;
    case map_kind::far_ring:
        far_ring(map, seed);
        break;
    case map_kind::filled:
        filled(map, seed);
        break;
    case map_kind::count:
        FAIL("Invalid window map kind");
    }
    std::ostringstream document;
    document
        << R"({"formatVersion":9,"id":"oracle","displayName":"","bounds":{"minX":-16384,"minZ":-16384,"maxX":16384,"maxZ":16384},)"
        << R"("tileSize":512,"terrain":{"seed":1,"waterLevel":0,"biomeBlend":24,"gentleFrequency":0.02,)"
        << R"("gentleAmplitude":1.5,"detailFrequency":0.03,"detailOctaves":4,"biomes":[],"features":[]},)"
        << R"("scatterLayers":[],"companionLayers":[],"exclusions":[],"scatterOverrides":[],"placements":[)"
        << map.placements.str()
        << R"(],"spawns":[],"playerSpawns":[],"regions":[],"supportRecipe":"AuthoredBindingsV2",)"
        << (kind == map_kind::far_ring
                ? R"("buildingIntent":{"payloadVersion":1,"roofLinks":[],"roofGroups":[],"lights":[],"markers":[],"storeys":[{"payloadVersion":1,"id":"storey","name":"Storey","instanceId":null}]},)"
                : "")
        << "\"surfaces\":[" << map.surfaces.str() << "],\"surfacePatches\":[" << map.patches.str() << "],"
        << "\"nativeAssets\":[" << (map.numeric_ids == 0 ? std::string{} : shore_assets())
        << "],\"numericIdHighWaterMark\":\"" << map.numeric_ids
        << R"(","resolverIdentity":{"payloadVersion":1,"resolverVersion":2}})";
    return {document.str(), std::move(map.borders), kind, map.numeric_ids == 0 ? "" : "shore"};
}

} // namespace map_window_oracle
