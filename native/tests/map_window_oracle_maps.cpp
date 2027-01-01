#include "map_window_oracle_maps.hpp"

#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/patch_storage.hpp"
#include "worlddata/map/root_surfaces.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <iomanip>
#include <limits>
#include <numbers>
#include <optional>
#include <ostream>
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
    std::ostringstream poses;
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
    surface_role role = surface_role::support_floor;
    row_direction rows = row_direction::positive_z;
};

constexpr std::array<std::int32_t, 4> cell_footprint{0, 1, 64, 65};
constexpr space_record exterior{space_kind::exterior, {}, {}, {}, {}, {}, {}};

class floor_rows {
  public:
    floor_rows(map_rows& map, floor_spec floor) : map_(map), floor_(floor) {}

    void patch(patch_key_view key, std::span<const topology_record> records = {}, std::int32_t x = 0,
               std::int32_t z = 0, std::int32_t side = 2, bool opening_at_start = false) {
        const auto length = static_cast<std::size_t>(side);
        const auto total = length * length;
        const std::vector<std::int32_t> heights((length + 1) * (length + 1), floor_.height);
        const std::vector<surface_cell> cells(total, {1, 0, 0, 0, 0, 0});
        std::vector<std::uint64_t> presence((total + 63) / 64, ~std::uint64_t{0});
        if (total % 64 != 0)
            presence.back() = (std::uint64_t{1} << (total % 64)) - 1;
        if (opening_at_start)
            presence.front() &= ~std::uint64_t{1};
        append_patch(key, {x, z, side, side}, heights, cells, presence, records);
    }

    void band_patch(patch_key_view key, std::span<const surface_cell> cells, std::span<const std::uint64_t> presence) {
        constexpr auto side = static_cast<std::int32_t>(slot_cells_per_side);
        const std::vector<std::int32_t> heights(static_cast<std::size_t>((side + 1) * (side + 1)), floor_.height);
        append_patch(key, {0, 0, side, side}, heights, cells, presence, {});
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
        surface.role = static_cast<std::int64_t>(floor_.role);
        surface.frame =
            root_frame{{floor_.numerator, floor_.denominator}, {1, 100}, static_cast<std::int64_t>(floor_.rows), 0};
        const auto digest = surface_digest(surface, patch_list_text(std::move(digests_), fp), fp);
        REQUIRE(digest);
        if (!std::exchange(map_.first_surface, false))
            map_.surfaces << ',';
        map_.surfaces << "{\"id\":\"" << floor_.id << R"(","frame":{"cellUnitMetres":{"numerator":)" << floor_.numerator
                      << ",\"denominator\":" << floor_.denominator
                      << R"(},"heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":")"
                      << (floor_.rows == row_direction::negative_z ? "NegativeZ" : "PositiveZ")
                      << R"(","datum":"WorldY0"},)"
                      << R"("role":")" << (floor_.role == surface_role::ceiling ? "Ceiling" : "SupportFloor")
                      << R"(","presencePolicy":"Native","semanticSha256":")" << digest.value_or("") << "\"}";
    }

  private:
    void append_patch(patch_key_view key, patch_rectangle rectangle, std::span<const std::int32_t> heights,
                      std::span<const surface_cell> cells, std::span<const std::uint64_t> presence,
                      std::span<const topology_record> records) {
        const auto payload = patch_storage::retain_view({key, rectangle, heights, cells, presence, {}, {}, records});
        const auto digest = surface_patch_digest(payload);
        if (const auto* error = std::get_if<refusal>(&digest))
            FAIL("Generated patch refused " << key.surface_id << '/' << key.slot_x << '/' << key.slot_z
                                            << " field=" << error->field_path().view()
                                            << " reason=" << static_cast<unsigned>(error->reason));
        REQUIRE(std::holds_alternative<digest256>(digest));
        digests_.push_back({key, std::get<digest256>(digest)});
        const auto encoded = encode_surface_patch(payload);
        REQUIRE(std::holds_alternative<std::string>(encoded));
        if (!std::exchange(map_.first_patch, false))
            map_.patches << ',';
        map_.patches << std::get<std::string>(encoded);
    }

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

void seat(map_rows& map, std::uint32_t seed, float_xz offset = {}) {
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
    const auto x = static_cast<double>(seat_slot * 64) + 63.5 + offset.x;
    const auto z = .5F + offset.z;
    map.borders.push_back({static_cast<float>(x), z, 1});
    map.placements
        << R"({"id":"tree","kind":"tree","x":)" << x << R"(,"z":)" << z
        << R"(,"yaw":0,"scale":1,"tags":[],"supportBinding":{"kind":"Surface","surfaceId":"perch"},"numericId":"1","assetId":"tree"})";
    map.numeric_ids = 1;
}

void far_boundaries(map_rows& map, std::uint32_t seed, map_kind kind) {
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
    const record_ref outdoor{"outdoor", far_key};
    std::vector<topology_record> near_records{
        footprint("footprint", outdoor, near_key),
        {"low", boundary_chain{chain_kind::surface_edge, low, bottom}},
    };
    std::vector<topology_record> far_records{{"outdoor", exterior}};
    std::vector<topology_record> high_records;
    const std::array<lattice_vertex, 2> interval{bottom[0].vertex, bottom[1].vertex};
    const std::array portal_refs{record_ref{"portal", near_key}};
    const std::array open_refs{record_ref{"opening", high}};
    const std::array<std::int32_t, 1> open_cells{0};
    const std::array link_refs{record_ref{"link", far_key}};
    const std::array front{boundary_ref{portal_refs.front(), boundary_side::front}};
    const std::array back{boundary_ref{portal_refs.front(), boundary_side::back}};
    if (kind == map_kind::portal_link) {
        const record_ref side{"side", near_key};
        far_records.front().value = space_record{space_kind::exterior, {}, {}, {}, {}, front, {}};
        near_records.push_back({"side", space_record{space_kind::exterior, {}, {}, {}, {}, back, {}}});
        near_records.push_back({"alias", space_record{space_kind::exterior, {}, side, {}, {}, {}, {}}});
        near_records.push_back({"portal", cave_portal{outdoor, side, interval, {"low", near_key}, {}}});
        far_records.push_back({"link", vertical_link{{"arrive", high}, {"leave", high}, open_refs, portal_refs, {}}});
        high_records.push_back({"arrive", space_record{space_kind::exterior, {}, {}, {}, {}, {}, link_refs}});
        high_records.push_back({"leave", space_record{space_kind::exterior, {}, {}, {}, {}, {}, link_refs}});
        high_records.push_back({"opening", horizontal_opening{high, open_cells}});
    } else {
        far_records.push_back({"wall", wall_strip{{"low", near_key}, {"high", high}, strip_facing::two_sided, 1}});
        high_records.push_back({"high", boundary_chain{chain_kind::surface_edge, high, top}});
    }
    floor.patch(near_key, near_records);
    far.patch(far_key, far_records);
    ledge.patch(low);
    upper.patch(high, high_records, 0, 0, 2, kind == map_kind::portal_link);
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
    floor_rows other(map, {"ring-floor", 1, 1, 100, surface_role::support_floor, row_direction::negative_z});
    const patch_key_view other_key{"ring-floor", slot + 1, 0};
    const auto x = static_cast<std::int64_t>(4 + seed % 8);
    const record_ref parent{"ring-yard", far_key};
    const record_ref outer{"ring-outer", other_key};
    const std::array<water_rect, 1> area{{{x, 0, x + 3, 2}}};
    const std::array<topology_record, 4> far_records{{
        {"outdoor", exterior},
        {"ring-yard", space_record{space_kind::exterior, outer, {}, {}, {}, {}, {}}},
        {"room", space_record{space_kind::room, parent, {}, {}, {}, {}, {}}},
        {"ring",
         prism_domain{
             {"room", far_key}, parent, "", "storey", {{{1, 1}, {1, 100}, row_direction::negative_z}, area, {}}, 1, 4}},
    }};
    const std::array near_records{footprint("footprint", {"outdoor", far_key}, near_key)};
    const std::array<topology_record, 1> other_records{{{"ring-outer", exterior}}};
    floor.patch(near_key, near_records);
    far.patch(far_key, far_records);
    other.patch(other_key, other_records);
    const patch_key_view grounded{"ring-floor", 0, 0};
    const std::array grounded_cell{static_cast<std::int32_t>(x)};
    const std::array grounded_records{
        topology_record{"ring-floor-cell", space_footprint{parent,
                                                           grounded,
                                                           grounded_cell,
                                                           {bound_kind::support_floor, grounded.surface_id, {}},
                                                           {bound_kind::open_top, {}, {}}}}};
    other.patch(grounded, grounded_records, static_cast<std::int32_t>(x), 0, 1);
    floor.finish();
    far.finish();
    other.finish();
    map.borders.push_back({static_cast<float>(x), 0, 1});
}

void filled(map_rows& map, std::uint32_t seed) {
    const auto first = static_cast<std::int64_t>(seed % 5);
    const patch_key_view anchor{"floor", first, 0};
    const patch_key_view ledge{"ledge", first + 3, 0};
    std::array<std::int32_t, 4096> slots{};
    for (std::size_t slot = 0; slot < slots.size(); ++slot)
        slots[slot] = static_cast<std::int32_t>(slot);
    floor_rows floor(map, {"floor", 1, 1, 100});
    floor_rows shelf(map, {"ledge", 1, 1, 425});
    const auto vertices = chain_vertices(ledge);
    for (std::int64_t z = 0; z < 3; ++z)
        for (std::int64_t column = 0; column < 4; ++column) {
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
            if (column == 3 && z == 0)
                records.push_back({"rim-line", boundary_chain{chain_kind::surface_edge, ledge, vertices}});
            floor.patch(key, records, 0, 0, 64);
        }
    shelf.patch(ledge);
    floor.finish();
    shelf.finish();
    floor.border({"floor", first + 3, 0});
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

generated_map liquid_or_plants(std::uint32_t seed, map_kind kind) {
    const std::string_view assets = kind == map_kind::plants ? "ledge" : "river";
    auto document =
        map_prefab_inventory_trace::file(std::filesystem::path("fixtures/map/maps") / assets / "whole.json");
    const auto at = document.find(kind == map_kind::plants ? "\"spacing\": 0.5" : "\"surfaceY\": 0");
    REQUIRE(at != std::string::npos);
    if (kind == map_kind::plants)
        document.replace(at, std::string_view("\"spacing\": 0.5").size(),
                         seed % 2 == 0 ? "\"spacing\": 0.625" : "\"spacing\": 0.375");
    else
        document.replace(at, std::string_view("\"surfaceY\": 0").size(),
                         seed % 2 == 0 ? "\"surfaceY\": 0.25" : "\"surfaceY\": 0.5");
    return {std::move(document), {{0, 0, 1}}, kind, assets};
}

generated_map buildings(std::uint32_t seed) {
    auto document = map_prefab_inventory_trace::file("fixtures/map/maps/rooms/whole.json");
    const auto east = document.find("\"id\": \"east\"");
    const auto west = document.find("\"id\": \"west\"");
    REQUIRE(east != std::string::npos);
    REQUIRE(west != std::string::npos);
    const auto move_scale = [&](std::size_t i, std::string_view scale) {
        const auto field = document.find("\"scale\": 1", i);
        REQUIRE(field != std::string::npos);
        document.replace(field, std::string_view("\"scale\": 1").size(), scale);
    };
    move_scale(west, "\"scale\": 0.875");
    move_scale(east, seed % 2 == 0 ? "\"scale\": 1.125" : "\"scale\": 1.25");
    const auto placements = document.find("\"placements\"");
    REQUIRE(placements != std::string::npos);
    document.insert(
        placements,
        R"("buildingIntent":{"payloadVersion":1,"roofLinks":[],"roofGroups":[],"markers":[],"storeys":[],"lights":[)"
        R"({"payloadVersion":1,"id":"lamp","owner":null,"position":{"x":-0.5,"y":2,"z":0},)"
        R"("colour":{"x":1,"y":0.75,"z":0.5},"intensity":1,"radius":2,"castShadows":false}]},)");
    return {std::move(document), {{-.5F, 0, 1}, {2.5F, 1, 1}}, map_kind::buildings, "rooms"};
}

void surface_pose(map_rows& map, std::string_view id, double x, double z, double yaw, double scale) {
    if (map.poses.tellp() != 0)
        map.poses << ',';
    map.poses << R"({"kind":"Surface","ownerId":")" << id << R"(","transform":{"x":)" << x << R"(,"y":0,"z":)" << z
              << R"(,"yawRadians":)" << yaw << R"(,"scale":)" << scale << R"(},"sourceDigest":")"
              << std::string(64, 'a') << R"("})";
}

void split_ceiling(map_rows& map, std::uint32_t sample) {
    const auto rows = sample % 2 == 0 ? row_direction::negative_z : row_direction::positive_z;
    const auto span = 3 + static_cast<std::int32_t>(sample % 4);
    const auto reach = 20 + sample % 13;
    const patch_key_view floor_key{"cave-floor", -1, 0};
    const patch_key_view ceiling_near{"cave-ceiling", -1, 0};
    const patch_key_view ceiling_side{"cave-ceiling", 0, 0};
    const patch_key_view far_key{"cave-yard", reach, 0};
    const record_ref cave{"cave", floor_key};
    const record_ref parent{"cave-yard", far_key};
    const std::array<std::int32_t, 1> cell{63};
    const std::array floor_records{
        topology_record{cave.id, space_record{space_kind::cave, {}, {}, {}, {}, {}, {}}},
        topology_record{"cave-cell", space_footprint{cave,
                                                     floor_key,
                                                     cell,
                                                     {bound_kind::support_floor, floor_key.surface_id, {}},
                                                     {bound_kind::ceiling, ceiling_near.surface_id, {}}}},
    };
    const std::array<water_rect, 1> outline{{{2, 0, span, 2}}};
    const std::array side_records{
        topology_record{"side-exterior", space_record{space_kind::exterior, parent, {}, {}, {}, {}, {}}},
        topology_record{"side-room", space_record{space_kind::room, parent, {}, {}, {}, {}, {}}},
        topology_record{"side-ring", prism_domain{{"side-room", ceiling_side},
                                                  parent,
                                                  "",
                                                  "storey",
                                                  {{{1, 1}, {1, 100}, rows}, outline, {}},
                                                  0.5F,
                                                  2.5F}},
    };
    const std::array yard_records{topology_record{parent.id, exterior}};
    floor_rows floor(map, {floor_key.surface_id, 1, 1, 0, surface_role::support_floor, rows});
    floor_rows top(map, {ceiling_near.surface_id, 1, 1, 300, surface_role::ceiling, rows});
    floor_rows yard(map, {far_key.surface_id, 1, 1, 0, surface_role::support_floor, rows});
    floor.patch(floor_key, floor_records, 64 - span, 0, span);
    top.patch(ceiling_near, {}, 64 - span, 0, span);
    top.patch(ceiling_side, side_records, 0, 0, span);
    yard.patch(far_key, yard_records);
    floor.finish();
    top.finish();
    yard.finish();
    surface_pose(map, floor_key.surface_id, 0, 0, 0, 1);
    surface_pose(map, ceiling_near.surface_id, 0, 0, 0, 1);
    map.borders.push_back({0, rows == row_direction::negative_z ? -.5F : .5F, 1});
}

void cancelled(map_rows& map, std::uint32_t sample) {
    constexpr std::array offsets{27, 28, 29, 30, 26, 25, 24, 23, 22, 21, 20, 19, 18, 17};
    constexpr std::array scales{0, 1, 2, 3, 4, 5, 6, 7, 8, -1, -2, -3, -4, -5, -6, -7, -8};
    const auto exponent = offsets[(sample / 2) % offsets.size()];
    const auto scale_power = scales[(sample / (2 * offsets.size())) % scales.size()];
    const auto numerator = static_cast<std::int32_t>(std::ldexp(1.0, std::max(0, -scale_power)));
    const auto denominator = static_cast<std::int32_t>(std::ldexp(1.0, std::max(0, scale_power)));
    const auto yaw = sample % 2 == 0 ? 0.0 : std::numbers::pi / 4;
    const auto own_x = static_cast<std::int64_t>(std::ldexp(1.0, exponent));
    const auto scale = static_cast<double>(denominator) / numerator;
    const auto slot = own_x / (slot_cells_per_side * numerator) * denominator;
    const auto origin = static_cast<double>(slot * 64) * numerator / denominator;
    const auto centimetres = 1 + static_cast<std::int32_t>(sample % 5);
    floor_rows ground(map, {"cancellation", numerator, denominator, centimetres});
    const auto rounded = static_cast<float>(origin);
    const auto adjacent = std::nextafter(rounded, std::numeric_limits<float>::infinity());
    const double midpoint = (static_cast<double>(adjacent) - rounded) * scale / 2;
    const auto gap = static_cast<std::int32_t>(std::max(1.0, midpoint));
    ground.patch({"cancellation", slot + gap / 64, 0}, {}, gap % 64, 0, 4);
    ground.finish();
    const auto cosine = std::cos(yaw);
    const auto sine = std::sin(yaw);
    surface_pose(map, "cancellation", -origin * scale * cosine, origin * scale * sine, yaw, scale);
    map.borders.push_back({0, 0, 1});
    map.borders.push_back({static_cast<float>(midpoint * cosine), static_cast<float>(-midpoint * sine), 1});
    if (gap != midpoint)
        map.borders.push_back({static_cast<float>(gap * cosine), static_cast<float>(-gap * sine), 1});
}

void posed_floor(map_rows& map, map_kind kind, std::uint32_t seed) {
    grid(map, seed % 3);
    const auto pose = [&](std::string_view id, double yaw, double scale) {
        map.poses << R"({"kind":"Surface","ownerId":")" << id << R"(","transform":{"x":0,"y":0,"z":0,"yawRadians":)"
                  << yaw << ",\"scale\":" << scale << R"(},"sourceDigest":")" << std::string(64, 'a') << "\"}";
    };
    if (kind == map_kind::turned)
        pose("floor", 0.7853981633974483, 1);
    else {
        pose("floor", 0, .5);
        map.poses << ',';
        pose("loft", 0, 1.5);
    }
    map.borders.assign(1, {0, 0, 1});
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

std::string encode_map(const map_rows& map, bool uses_storeys) {
    std::ostringstream document;
    document
        << R"({"formatVersion":9,"id":"oracle","displayName":"","bounds":{"minX":-16384,"minZ":-16384,"maxX":16384,"maxZ":16384},)"
        << R"("tileSize":512,"terrain":{"seed":1,"waterLevel":0,"biomeBlend":24,"gentleFrequency":0.02,)"
        << R"("gentleAmplitude":1.5,"detailFrequency":0.03,"detailOctaves":4,"biomes":[],"features":[]},)"
        << R"("scatterLayers":[],"companionLayers":[],"exclusions":[],"scatterOverrides":[],"placements":[)"
        << map.placements.str()
        << R"(],"spawns":[],"playerSpawns":[],"regions":[],"supportRecipe":"AuthoredBindingsV2",)"
        << (uses_storeys
                ? R"("buildingIntent":{"payloadVersion":1,"roofLinks":[],"roofGroups":[],"lights":[],"markers":[],"storeys":[{"payloadVersion":1,"id":"storey","name":"Storey","instanceId":null}]},)"
                : "")
        << (map.poses.str().empty() ? std::string{} : "\"nativeResourceTransforms\":[" + map.poses.str() + "],")
        << "\"surfaces\":[" << map.surfaces.str() << "],\"surfacePatches\":[" << map.patches.str() << "],"
        << "\"nativeAssets\":[" << (map.numeric_ids == 0 ? std::string{} : shore_assets())
        << "],\"numericIdHighWaterMark\":\"" << map.numeric_ids
        << R"(","resolverIdentity":{"payloadVersion":1,"resolverVersion":2}})";
    return document.str();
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
    case map_kind::turned:
        return "turned";
    case map_kind::scaled:
        return "scaled";
    case map_kind::portal_link:
        return "portal-link";
    case map_kind::plants:
        return "plants";
    case map_kind::water:
        return "water";
    case map_kind::buildings:
        return "buildings";
    case map_kind::split_ceiling:
        return "split-ceiling";
    case map_kind::cancelled:
        return "cancelled";
    case map_kind::count:
        break;
    }
    return {};
}

generated_map make_map(std::uint32_t seed) {
    map_rows map;
    map.poses << std::setprecision(17);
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
    case map_kind::portal_link:
        far_boundaries(map, seed, kind);
        break;
    case map_kind::far_ring:
        far_ring(map, seed);
        break;
    case map_kind::filled:
        filled(map, seed);
        break;
    case map_kind::turned:
    case map_kind::scaled:
        posed_floor(map, kind, seed);
        break;
    case map_kind::plants:
    case map_kind::water:
        return liquid_or_plants(seed, kind);
    case map_kind::buildings:
        return buildings(seed);
    case map_kind::split_ceiling:
        split_ceiling(map, seed / static_cast<std::uint32_t>(map_kind::count));
        break;
    case map_kind::cancelled:
        cancelled(map, seed / static_cast<std::uint32_t>(map_kind::count));
        break;
    case map_kind::count:
        FAIL("Invalid window map kind");
    }
    const auto uses_storeys = kind == map_kind::far_ring || kind == map_kind::split_ceiling;
    return {encode_map(map, uses_storeys), std::move(map.borders), kind, map.numeric_ids == 0 ? "" : "shore"};
}

std::string make_slanted_soft_map(bool turned) {
    map_rows map;
    floor_rows ground(map, {"slope-band", 1, 8, 25});
    constexpr auto side = static_cast<std::size_t>(slot_cells_per_side);
    for (std::int64_t slot_x = 0; slot_x < 4; ++slot_x)
        for (std::int64_t slot_z = std::max<std::int64_t>(0, slot_x - 1);
             slot_z <= std::min<std::int64_t>(3, slot_x + 1); ++slot_z) {
            std::vector<surface_cell> cells(side * side);
            std::vector<std::uint64_t> presence(side * side / 64);
            for (std::size_t z = 0; z < side; ++z)
                for (std::size_t x = 0; x < side; ++x) {
                    const auto difference = (slot_x - slot_z) * slot_cells_per_side + static_cast<std::int64_t>(x) -
                                            static_cast<std::int64_t>(z);
                    if (std::abs(difference) > 3)
                        continue;
                    const auto at = z * side + x;
                    cells[at] = difference > 0    ? surface_cell{1, 2, 0, 0, cell_feather_overlay, 0}
                                : difference == 0 ? surface_cell{1, 2, 1, 2, cell_feather_overlay, 0}
                                                  : surface_cell{1, 0, 0, 0, 0, 0};
                    presence[at / 64] |= std::uint64_t{1} << (at % 64);
                }
            ground.band_patch({"slope-band", slot_x, slot_z}, cells, presence);
        }
    ground.finish();
    if (turned) {
        map.poses << std::setprecision(17);
        surface_pose(map, "slope-band", 2.125, -.875, .375, 1);
    }
    return encode_map(map, false);
}

generated_map make_moved_seat_map() {
    map_rows map;
    constexpr float_xz offset{12.375F, 0};
    seat(map, static_cast<std::uint32_t>(map_kind::seat), offset);
    surface_pose(map, "perch", offset.x, offset.z, 0, 1);
    return {encode_map(map, false), std::move(map.borders), map_kind::seat, "shore"};
}

std::string make_unlinked_opening_map() {
    map_rows map;
    floor_rows floor(map, {"perforated-floor", 1, 1, 0});
    const patch_key_view key{"perforated-floor", 0, 0};
    const std::array<std::int32_t, 1> opening{0};
    const std::array records{topology_record{"unlinked-opening", horizontal_opening{key, opening}}};
    floor.patch(key, records, 0, 0, 2, true);
    floor.finish();
    return encode_map(map, false);
}

std::string make_carried_stair_map(stair_carrier choice, bool distant) {
    const bool ring = choice == stair_carrier::ring;
    map_rows map;
    const patch_key_view near{"carrier-floor", ring ? 0 : 1, 0};
    const patch_key_view other{"carrier-other", 0, 0};
    const patch_key_view storage{"stair-store", 24, 0};
    const auto anchor = distant ? storage : near;
    floor_rows primary(map, {"carrier-floor", 1, 1, 25});
    floor_rows sibling(map, {"carrier-other", 1, 1, 25});
    floor_rows store(map, {"stair-store", 1, 1, 25});
    const auto name = ring ? std::string_view("ring-stair") : std::string_view("seam-stair");
    const auto carrier = ring ? std::string_view("carrier-ring") : std::string_view("carrier-seam");
    const record_ref outside{"outside", near};
    const record_ref landing{"landing", near};
    const std::array link_id{record_ref{name, anchor}};
    const std::array carriers{record_ref{carrier, near}};
    const topology_record stair{name, vertical_link{landing, outside, {}, {}, carriers}};
    std::vector<topology_record> records{
        {"outside", space_record{space_kind::exterior, {}, {}, {}, {}, {}, link_id}},
        {"landing", space_record{space_kind::exterior, {}, {}, {}, {}, {}, link_id}},
        footprint("carrier-cells", outside, near),
    };
    const std::array<water_rect, 1> area{{{0, 0, 2, 2}}};
    const std::array<vertex_pair, 3> pairs{{
        {{near.surface_id, {64, 0, 1}}, {other.surface_id, {64, 0, 1}}},
        {{near.surface_id, {64, 1, 1}}, {other.surface_id, {64, 1, 1}}},
        {{near.surface_id, {64, 2, 1}}, {other.surface_id, {64, 2, 1}}},
    }};
    if (ring) {
        const record_ref room{"carrier-room", near};
        records.push_back({"carrier-room", space_record{space_kind::room, outside, {}, {}, {}, {}, {}}});
        records.push_back(
            {carrier,
             prism_domain{
                 room, outside, "", "storey", {{{1, 1}, {1, 100}, row_direction::positive_z}, area, {}}, 1, 3}});
    } else {
        const std::array<lattice_vertex, 2> first{pairs.front().first, pairs.back().first};
        const std::array<lattice_vertex, 2> second{pairs.front().second, pairs.back().second};
        records.push_back(
            {carrier,
             surface_seam{{near, first.front(), first.back()}, {other, second.front(), second.back()}, pairs}});
    }
    if (distant)
        store.patch(storage, std::span(&stair, 1));
    else
        records.push_back(stair);
    primary.patch(near, records);
    primary.finish();
    if (!ring) {
        sibling.patch(other, {}, 62, 0);
        sibling.finish();
        surface_pose(map, near.surface_id, 128, 0, 0, .75);
        surface_pose(map, other.surface_id, 128, 0, 0, .75);
    }
    if (distant)
        store.finish();
    return encode_map(map, ring);
}

} // namespace map_window_oracle
