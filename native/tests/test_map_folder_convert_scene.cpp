#include "map_loose_pieces.hpp"

#include "worlddata/map/folder_check.hpp"
#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/folder_pages.hpp"
#include "worlddata/map/open_map.hpp"
#include "worlddata/map/resource_pose.hpp"
#include "worlddata/map/scene_foliage_metadata.hpp"
#include "worlddata/map/scene_generation.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <charconv>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <map>
#include <memory>
#include <optional>
#include <ostream>
#include <set>
#include <string>
#include <string_view>
#include <system_error>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

using row_set = std::set<std::string>;

std::string_view folder_kind_of(std::string_view kind) {
    constexpr std::array names{std::pair{std::string_view("Prefab"), std::string_view("instance")},
                               std::pair{std::string_view("Placement"), std::string_view("placement")},
                               std::pair{std::string_view("Surface"), std::string_view("surface")},
                               std::pair{std::string_view("Record"), std::string_view("record")},
                               std::pair{std::string_view("Marker"), std::string_view("marker")},
                               std::pair{std::string_view("Light"), std::string_view("light")},
                               std::pair{std::string_view("RoofLink"), std::string_view("roofLink")},
                               std::pair{std::string_view("RoofGroup"), std::string_view("roofGroup")},
                               std::pair{std::string_view("WaterBody"), std::string_view("water")}};
    const auto found = std::ranges::find(names, kind, &decltype(names)::value_type::first);
    REQUIRE(found != names.end());
    return found->second;
}

std::string text_of(square_place square) { return std::to_string(square.x) + "," + std::to_string(square.z); }

std::string text_of(thing_kind kind, std::string_view quoted_id) {
    return std::string(thing_kind_names.at(static_cast<std::size_t>(kind))) + " " + canonical_decoded(quoted_id);
}

/// The four edges as their bits, so that two rectangles are only alike when they are the same.
std::string text_of(const foliage_bounds& bounds) {
    std::string text;
    for (const auto edge : {bounds.min_x, bounds.min_z, bounds.max_x, bounds.max_z})
        text.append(" ").append(std::to_string(std::bit_cast<std::uint64_t>(edge)));
    return text;
}

struct reach_rows {
    row_set plants;
    row_set backs;
};

/// The plant rows and the links back of the pages that the conversion made.
reach_rows made_rows(const converted_folder& folder, std::string_view map_id) {
    reach_rows rows;
    for (const auto& file : folder.files) {
        if (file.name.kind != folder_kind::reach)
            continue;
        folder_budget budget;
        const auto page = read_reach_page(folder_bytes_of(file.text), file.name.place, map_id, budget);
        for (const auto& row : page.plants)
            rows.plants.insert(text_of(row.square) + " layer " + std::to_string(row.layer) + " " +
                               text_of(row.kind, row.id) + " at " + text_of(row.home) +
                               (row.mask_id ? " mask " + canonical_decoded(*row.mask_id) : "") + text_of(row.bounds));
        for (const auto& row : page.backs)
            if (row.source_kind != thing_kind::instance)
                rows.backs.insert(text_of(row.square) + " " + text_of(row.target_kind, row.target_id) + " from " +
                                  text_of(row.source_kind, row.source_id) + " at " + text_of(row.source_square));
    }
    return rows;
}

/// The same rows out of a capture of the old map, which knows no squares and no pages.
class captured_rows {
  public:
    captured_rows(const scene_generation& scene, const converted_folder& folder) : scene_(scene) {
        for (const auto& file : folder.files) {
            if (file.name.kind != folder_kind::ids)
                continue;
            for (const auto line : split(file.text, '\n')) {
                std::array<std::string_view, 5> cells{};
                if (line.starts_with('[') && canonical_cells(line, cells) == 4)
                    homes_.emplace(std::string(canonical_inside(cells[1])) + " " + canonical_decoded(cells[0]),
                                   square_place{number(cells[2]), number(cells[3])});
            }
        }
    }

    [[nodiscard]] reach_rows rows() {
        plants();
        backs();
        return std::move(rows_);
    }

  private:
    [[nodiscard]] std::optional<square_place> home_of(std::string_view kind, std::string_view id) const {
        const auto found = homes_.find(std::string(folder_kind_of(kind)) + " " + std::string(id));
        return found == homes_.end() ? std::nullopt : std::optional(found->second);
    }

    /// The square of the owner of a resource, whose name holds its kind in front of its id.
    [[nodiscard]] std::optional<square_place> owner_home(scene_dependency_key key) const {
        const auto& rows = scene_.contents().rows;
        const auto found = rows.find(key);
        const auto owner = found == rows.end() ? std::string_view{} : found->second.owner.value_or(std::string_view{});
        if (owner.empty())
            return std::nullopt;
        const auto colon = owner.find(':');
        const auto home = home_of(owner.substr(0, colon), owner.substr(colon + 1));
        CAPTURE(owner);
        REQUIRE(home.has_value());
        return home;
    }

    void add_plant(std::size_t layer, scene_dependency_key key, const foliage_bounds& bounds, square_place home,
                   std::string_view mask = {}) {
        const auto slot = [](double metres) { return static_cast<std::int32_t>(std::floor(metres / 64)); };
        for (auto z = slot(bounds.min_z); z <= slot(bounds.max_z); ++z)
            for (auto x = slot(bounds.min_x); x <= slot(bounds.max_x); ++x)
                if (const square_place square{x, z}; square != home)
                    rows_.plants.insert(text_of(square) + " layer " + std::to_string(layer) + " " +
                                        std::string(folder_kind_of(key.kind)) + " " + std::string(key.id) + " at " +
                                        text_of(home) + (mask.empty() ? "" : " mask " + std::string(mask)) +
                                        text_of(bounds));
    }

    void add_owners(std::size_t layer, const std::vector<foliage_owner_bounds>& owners) {
        for (const auto& [key, bounds] : owners) {
            auto home = owner_home(key);
            if (!home)
                home = home_of(key.kind, key.id);
            if (home)
                add_plant(layer, key, bounds, *home);
            else
                // A floor of the settings stands nowhere, so each of its masks has a row of its own.
                CHECK(key.kind == "Surface");
        }
    }

    void plants() {
        const auto& metadata = scene_.foliage_metadata();
        add_owners(0, metadata.placement_bounds());
        const khaoz::fp::FpScope scope;
        const auto* block = scene_.lease().picture().root->foliage();
        REQUIRE(block != nullptr);
        for (std::size_t at = 0; at < block->layers.size(); ++at) {
            const auto& layer = block->layers[at];
            add_owners(at + 1, metadata.owner_bounds(layer.id));
            for (const auto& mask : layer.masks) {
                const scene_dependency_key owner{foliage::child_names.at(static_cast<std::size_t>(mask.owner.kind)),
                                                 mask.owner.id};
                if (owner_home(owner) || home_of(owner.kind, owner.id))
                    continue;
                const auto door =
                    mask.kind == foliage::clearance_kind::door ? std::optional(layer.door_clearance) : std::nullopt;
                const auto corner = [](float metres) {
                    return static_cast<std::int32_t>(std::floor(double{metres} / 64));
                };
                add_plant(at + 1, owner, foliage_proxy(scope, {0, 0, 0, 0, 1}, mask.footprint, door),
                          {corner(mask.footprint.min_x), corner(mask.footprint.min_z)}, mask.id);
            }
        }
    }

    void backs() {
        const auto& contents = scene_.contents();
        for (const auto key : contents.encounter) {
            const auto& row = contents.rows.find(key)->second;
            const auto from = owner_home(key);
            if (!from ||
                (key.kind != "RoofLink" && key.kind != "RoofGroup" && key.kind != "Light" && key.kind != "Surface"))
                continue;
            for (const auto target : row.dependencies)
                if (const auto to = owner_home(target); to && *to != *from)
                    rows_.backs.insert(text_of(*to) + " " + std::string(folder_kind_of(target.kind)) + " " +
                                       std::string(target.id) + " from " + std::string(folder_kind_of(key.kind)) + " " +
                                       std::string(key.id) + " at " + text_of(*from));
        }
    }

    const scene_generation& scene_;
    std::map<std::string, square_place> homes_;
    reach_rows rows_;
};

std::vector<std::string> only_in(const row_set& rows, const row_set& others) {
    std::vector<std::string> result;
    std::ranges::set_difference(rows, others, std::back_inserter(result));
    return result;
}

/// Converts the map and holds its rows against a capture in format 9. Gives the rows.
reach_rows compared(const std::string& text, convert_work work) {
    const auto opened = open_map::from_memory(text);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    const auto models = models_of("yard");
    folder_budget budget;
    const auto answer = convert_folder(map, models, budget, work);
    if (const auto* failure = std::get_if<convert_failure>(&answer)) {
        CAPTURE(static_cast<int>(failure->fault));
        CAPTURE(failure->kind.view());
        CAPTURE(failure->name());
        CAPTURE(static_cast<int>(failure->reason.value_or(refusal_reason{})));
        FAIL("the map did not convert");
    }
    const auto& folder = std::get<converted_folder>(answer);
    CHECK(std::holds_alternative<check_report>(check_folder_links(map, folder.files, models, budget)));
    const auto captured = scene_generation::capture(map, models);
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(captured));
    const auto expected = captured_rows(*std::get<std::shared_ptr<const scene_generation>>(captured), folder).rows();
    auto made = made_rows(folder, value_of(text, "id"));
    CHECK(only_in(expected.plants, made.plants) == std::vector<std::string>{});
    CHECK(only_in(made.plants, expected.plants) == std::vector<std::string>{});
    CHECK(only_in(expected.backs, made.backs) == std::vector<std::string>{});
    CHECK(only_in(made.backs, expected.backs) == std::vector<std::string>{});
    return made;
}

} // namespace

namespace {

std::string shortest(double value) {
    std::array<char, 32> text{};
    const auto written = std::to_chars(text.data(), text.data() + text.size(), value);
    REQUIRE(written.ec == std::errc{});
    return {text.data(), written.ptr};
}

std::string yard() { return canonical_line(read_bytes("fixtures/map/maps/yard/whole.json")); }

std::string world(std::string_view kind, std::string_view id) {
    return R"({"scope":"World","kind":")" + std::string(kind) + R"(","id":")" + std::string(id) + "\"}";
}

/// A box that reaches over at least one border of 64 m from most places in yard.
std::string wide_box(int step) {
    const auto x = -70 + 9 * step, z = 20 - 11 * step;
    return R"({"minX":)" + std::to_string(x) + R"(.5,"minZ":)" + std::to_string(z) + R"(.25,"maxX":)" +
           std::to_string(x + 60 + step) + R"(,"maxZ":)" + std::to_string(z + 45) + "}";
}

std::string clearance(int step) {
    constexpr std::array kinds{"Solid", "Door", "RoofAbove"};
    return R"(","kind":")" + std::string(kinds.at(static_cast<std::size_t>(step) % kinds.size())) +
           R"(","footprint":)" + wide_box(step) + "}";
}

struct rule_target {
    std::string_view asset;
    std::string_view tag{};
};

std::string rule(int step, const rule_target& target) {
    auto text = R"({"id":"r)" + std::to_string(step) + R"(","assetId":")" + std::string(target.asset);
    if (!target.tag.empty())
        text.append(R"(","placementTag":")").append(target.tag);
    return text + clearance(step);
}

std::string mask(int step, const std::string& owner) {
    return R"({"id":"m)" + std::to_string(step) + R"(","owner":)" + owner +
           R"(,"support":{"kind":"Surface","surfaceId":"ledge)" + R"("})" + clearance(step).substr(1);
}

std::string joined(const std::vector<std::string>& rows) {
    std::string text;
    for (const auto& row : rows)
        text.append(text.empty() ? "" : ",").append(row);
    return text;
}

/// The plants of yard twice, with masks and rules for owners of every kind.
std::string with_owners(std::string map) {
    const auto layers = value_of(value_of(map, "foliage"), "layers");
    const auto moss = std::string(layers.substr(1, layers.size() - 2));
    struct changes {
        std::string_view id;
        std::string_view door_clearance;
    };
    const auto layer = [&](const changes& own, const std::vector<std::string>& rules,
                           const std::vector<std::string>& masks) {
        auto text = changed(moss, {R"("id":"moss")", R"("id":")" + std::string(own.id) + "\""});
        text =
            changed(std::move(text), {R"("doorClearance":0)", R"("doorClearance":)" + std::string(own.door_clearance)});
        return with_rows(with_rows(std::move(text), {"clearanceRules", joined(rules)}),
                         {"exceptionMasks", joined(masks)});
    };
    std::vector<std::string> masks;
    for (const auto& owner :
         {world("Placement", "crate"), world("Placement", "post"), world("Placement", "b/deck"),
          world("Placement", "a/extra-furniture"), world("Placement", "tower/item"),
          world("Surface", "prefab/b/Surface/deck%2Fdeck-support%2Ffloor"), world("Surface", "tower/floor"),
          world("Surface", "ledge"), world("Surface", "exterior"), world("Record", "a/room"), world("Record", "b/room"),
          world("Record", "tower/room"), world("Marker", "a/entry"), world("Marker", "tower/entry"),
          world("Marker", "well"), world("Marker", "b/entry"), world("Surface", "exterior")})
        masks.push_back(mask(static_cast<int>(masks.size()), owner));
    const auto fern = layer({"fern", "2.5"},
                            {rule(0, {"item"}), rule(1, {"item", "first"}), rule(2, {"deck"}), rule(4, {"doorway"}),
                             rule(5, {"roof", "none"})},
                            masks);
    const auto second = layer({"moss", "0.75"}, {rule(3, {"item", "second"})},
                              {mask(7, world("Placement", "post")), mask(8, world("Marker", "well")),
                               mask(9, world("Surface", "tower/floor"))});
    map = changed(std::move(map), {layers, "[" + fern + "," + second + "]"});
    return changed(std::move(map),
                   {R"("id":"post","kind":"item","x":-2,"z":-2,"y":0,"yaw":0,"scale":1,"tags":[])",
                    R"("id":"post","kind":"item","x":-2,"z":-2,"y":0,"yaw":1.25,"scale":2.5,"tags":["first"])"});
}

struct paint_fixture {
    std::string_view target = "tower/floor";
    bool cells = true;
};

/// Yard with two buildings in other squares, and with links between them and the rest.
std::string with_links(const paint_fixture& fixture = {}) {
    auto map = yard();
    map = changed(std::move(map),
                  {R"("position":{"x":2.25,"y":0.25,"z":-3.125})", R"("position":{"x":200,"y":0.25,"z":130})"});
    map = changed(std::move(map),
                  {R"("position":{"x":24.25,"y":0.25,"z":-3.125})", R"("position":{"x":-150,"y":0.25,"z":90})"});
    map = with_rows(std::move(map), {"roofLinks", R"({"id":"across","roof":)" + world("Placement", "b/roof") +
                                                      R"(,"rooms":[)" + world("Record", "a/room") + "," +
                                                      world("Record", "b/room") + "," + world("Record", "tower/room") +
                                                      R"(],"groups":[)" + world("RoofGroup", "shared-huts") + "," +
                                                      world("RoofGroup", "towers") + R"(],"aboveY":3})"});
    map = with_rows(std::move(map), {"roofGroups", R"({"id":"towers","rooms":[)" + world("Record", "a/room") + "," +
                                                       world("Record", "tower/room") + "]}"});
    map = with_rows(std::move(map), {"roofs", world("Placement", "tower/roof")});
    // The paint of the first hut lies on the floor of the tower now, and belongs to its room.
    const auto hut = canonical_line(read_bytes("fixtures/map/maps/yard/assets/hut"));
    for (const auto child : canonical_items(value_of(hut, "children")))
        if (value_of(child, "key") == R"({"kind":"Surface","key":"paint"})") {
            std::string paint(child);
            constexpr std::string_view old_floor = R"("exterior")";
            paint = changed_everywhere(std::move(paint), {old_floor, "\"" + std::string(fixture.target) + "\""});
            if (!fixture.cells) {
                const std::string patches(value_of(paint, "patches"));
                paint = changed(std::move(paint), {patches, "[]"});
                paint = changed(
                    std::move(paint),
                    {R"({"path":"/patches/0/key/surfaceId","target":{"scope":"Local","kind":"Surface","id":"paint"}},)",
                     ""});
            } else if (fixture.target == "tower/floor") {
                paint = changed(
                    std::move(paint),
                    {R"("indoorSpan":null)",
                     R"("indoorSpan":{"id":"cellar","parentSpace":{"id":"tower/room","anchor":{"surfaceId":"tower/floor",)"
                     R"("slotX":"0","slotZ":"0"}},"lowerOffsetUnits":1,"upperOffsetUnits":2,"domainTags":["cellar"]})"});
                std::string named = R"({"path":"/surface/indoorSpan/parentSpace/anchor/surfaceId","target":)" +
                                    world("Surface", "tower/floor") +
                                    R"(},{"path":"/surface/indoorSpan/parentSpace/id","target":)" +
                                    world("Record", "tower/room") + "},";
                constexpr std::string_view last = R"({"path":"/surface/paintTargetSurfaceId")";
                paint = changed(std::move(paint), {last, named.append(last)});
            }
            return with_rows(
                std::move(map),
                {"overrides", R"({"type":"Replace","child":{"kind":"Surface","key":"paint"},"value":)" + paint + "}"});
        }
    FAIL("the hut has no paint");
    return map;
}

} // namespace

TEST_SUITE_BEGIN("map_folder_convert_scene");

TEST_CASE("plant rectangles are those of format 9 to the last bit for owners of every kind") {
    const auto made = compared(with_owners(yard()), convert_work::write_and_check);
    // Without these the comparison would hold for a page that says nothing.
    for (const std::string_view owner :
         {" layer 0 placement post ", " layer 2 placement post ", " surface tower/floor ",
          " surface prefab/b/Surface/deck%2Fdeck-support%2Ffloor ", " record a/room ", " record b/room ",
          " marker well ", " marker tower/entry ", " mask m8 ", " mask m16 "}) {
        CAPTURE(owner);
        CHECK(std::ranges::any_of(made.plants,
                                  [&](const std::string& row) { return row.find(owner) != std::string::npos; }));
    }
}

TEST_CASE("links back between squares are those that format 9 follows") {
    // The seats of the moved huts have no ground, so format 9 does not resolve this map. It captures it.
    const auto made = compared(with_links(), convert_work::write_only);
    for (const std::string_view link :
         {" record a/room from roofLink across ", " roofGroup towers from roofLink across ",
          " record tower/room from roofGroup towers ", " surface tower/floor from surface a/paint ",
          " record tower/room from surface a/paint "}) {
        CAPTURE(link);
        CHECK(std::ranges::any_of(made.backs,
                                  [&](const std::string& row) { return row.find(link) != std::string::npos; }));
    }
}

TEST_CASE("paint enlarges the building row and follows the frame and pose of its target floor") {
    const auto original =
        changed(with_links(), {R"("position":{"x":-150,"y":0.25,"z":90},"yawRadians":0.371,"scale":1.2)",
                               R"("position":{"x":-150,"y":0.25,"z":90},"yawRadians":0.371,"scale":8)"});
    const auto moved =
        changed(original, {R"("position":{"x":-150,"y":0.25,"z":90})", R"("position":{"x":-145,"y":0.25,"z":90})"});
    struct paint_row {
        square_place square;
        std::array<std::int64_t, 4> box;
        short_digest digest;
    };
    struct evidence {
        std::vector<paint_row> rows;
        bool back = false;
    };
    const auto check = [](const std::string& text) {
        const auto opened = open_map::from_memory(text);
        REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
        const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
        const auto models = models_of("yard");
        folder_budget budget;
        const auto result = convert_folder(map, models, budget, convert_work::write_only);
        if (const auto* failure = std::get_if<convert_failure>(&result))
            INFO(failure->name());
        REQUIRE(std::holds_alternative<converted_folder>(result));
        const auto& files = std::get<converted_folder>(result).files;
        CHECK(std::holds_alternative<check_report>(check_folder_links(map, files, models, budget)));
        const auto capture = scene_generation::capture(map, models);
        REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(capture));
        const auto& scene = *std::get<std::shared_ptr<const scene_generation>>(capture);
        const auto paint = scene.contents().rows.find({"Surface", "a/paint"});
        REQUIRE(paint != scene.contents().rows.end());
        REQUIRE(paint->second.bounds.has_value());
        const auto box = paint->second.bounds.value_or(scene_box{});
        evidence found;
        for (const auto& file : files) {
            if (file.name.kind != folder_kind::reach)
                continue;
            const auto page = read_reach_page(folder_bytes_of(file.text), file.name.place, R"("yard")", budget);
            for (const auto& row : page.things)
                if (row.kind == thing_kind::instance && row.id == R"("a")") {
                    CHECK(static_cast<double>(row.box[0]) / 100 < box.min_x - 7.0);
                    CHECK(static_cast<double>(row.box[2]) / 100 > box.max_x + 7.0);
                    found.rows.push_back({row.square, row.box, row.digest});
                }
            for (const auto& back : page.backs)
                found.back =
                    found.back || (back.target_kind == thing_kind::surface && back.target_id == R"("tower/floor")" &&
                                   back.source_kind == thing_kind::instance && back.source_id == R"("a")");
        }
        CHECK(found.back);
        REQUIRE_FALSE(found.rows.empty());
        return found;
    };
    const auto before = check(original);
    const auto after = check(moved);
    const auto other = std::ranges::find(after.rows, before.rows.front().square, &paint_row::square);
    REQUIRE(other != after.rows.end());
    CHECK(other->box == before.rows.front().box);
    CHECK(other->digest != before.rows.front().digest);
}

namespace {

struct building_paint_rows {
    std::optional<short_digest> digest;
    bool back = false;
    bool checked = false;
};

building_paint_rows building_paint_of(const std::string& text, std::string_view target) {
    const auto opened = open_map::from_memory(text);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    const auto models = models_of("yard");
    folder_budget budget;
    const auto converted = convert_folder(map, models, budget, convert_work::write_only);
    if (const auto* failure = std::get_if<convert_failure>(&converted))
        FAIL(static_cast<int>(failure->fault)
             << " " << static_cast<int>(failure->reason.value_or(refusal_reason{})) << " " << failure->kind.view()
             << " " << failure->name() << (failure->writer ? describe(*failure->writer) : ""));
    REQUIRE(std::holds_alternative<converted_folder>(converted));
    const auto& files = std::get<converted_folder>(converted).files;
    building_paint_rows result;
    result.checked = std::holds_alternative<check_report>(check_folder_links(map, files, models, budget));
    for (const auto& file : files) {
        if (file.name.kind != folder_kind::reach)
            continue;
        const auto page = read_reach_page(folder_bytes_of(file.text), file.name.place, R"("yard")", budget);
        for (const auto& row : page.things)
            if (row.kind == thing_kind::instance && row.id == R"("a")")
                result.digest = row.digest;
        for (const auto& back : page.backs)
            if (back.target_kind == thing_kind::surface && canonical_inside(back.target_id) == target &&
                back.source_kind == thing_kind::instance && back.source_id == R"("a")")
                result.back = true;
    }
    return result;
}

} // namespace

TEST_CASE("a paint child without cells retains the painted floor dependency") {
    const auto original = with_links({.cells = false});
    const auto moved =
        changed(original, {R"("position":{"x":-150,"y":0.25,"z":90})", R"("position":{"x":-145,"y":0.25,"z":90})"});
    const auto before = building_paint_of(original, "tower/floor");
    const auto after = building_paint_of(moved, "tower/floor");
    REQUIRE(before.digest.has_value());
    REQUIRE(after.digest.has_value());
    CHECK(before.back);
    CHECK(after.back);
    CHECK(before.checked);
    CHECK(after.checked);
    CHECK(before.digest != after.digest);
}

TEST_CASE("the link check allows a building paint target that no longer lives") {
    constexpr std::string_view missing = "missing-painted-floor";
    const auto result = building_paint_of(with_links({.target = missing}), missing);
    CHECK_FALSE(result.back);
    CHECK(result.checked);
}

TEST_CASE("a roof group that only format 9 shows is named by nobody, and the new map keeps it") {
    const auto text = canonical_line(read_bytes("fixtures/map/scene-roof-groups.json"));
    const auto opened = open_map::from_memory(text);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    const auto models = models_of("rooms");
    const auto captured = scene_generation::capture(map, models);
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(captured));
    const auto& contents = std::get<std::shared_ptr<const scene_generation>>(captured)->contents();
    std::set<std::string_view> placed, brought;
    for (const auto key : contents.encounter) {
        const auto& row = contents.rows.find(key)->second;
        const auto is_group = key.kind == "RoofGroup";
        if (is_group && row.bounds)
            placed.insert(key.id);
        for (const auto target : row.dependencies) {
            const auto found = contents.rows.find(target);
            if (target.kind == "RoofGroup")
                brought.insert(target.id);
            else if (is_group && found != contents.rows.end() && found->second.owner)
                brought.insert(key.id);
        }
    }
    CHECK(placed == std::set<std::string_view>{"open-halls", "without-rooms"});
    for (const auto group : placed)
        CHECK_FALSE(brought.contains(group));

    folder_budget budget;
    const auto answer = convert_folder(map, models, budget);
    REQUIRE(std::holds_alternative<converted_folder>(answer));
    const auto& folder = std::get<converted_folder>(answer);
    const auto groups = canonical_items(value_of(value_of(text, "buildingIntent"), "roofGroups"));
    CHECK(groups.size() == 4);
    CHECK(folder.checked.value_or(check_report{}).of(check_kind::roof_group).equal == groups.size());
    for (const auto group : groups) {
        CAPTURE(group);
        const auto named = "[" + std::string(value_of(group, "id")) + R"(,"roofGroup",)";
        const auto stands = [&](folder_kind kind, std::string_view row) {
            return std::ranges::any_of(folder.files, [&](const written_file& file) {
                return file.name.kind == kind && file.text.find(row) != std::string::npos;
            });
        };
        CHECK(stands(folder_kind::things, group));
        CHECK(stands(folder_kind::ids, named));
    }
}

TEST_CASE("a wall whose chains stand over a window reaches it from the square of its moved floor") {
    const auto text = canonical_line(read_bytes("fixtures/map/scene-through-line-wall-beside.json"));
    const auto opened = open_map::from_memory(text);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    const auto verified = verify_assets(map_prefab_inventory_trace::source(*map.lease().picture().root, "rooms"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    const auto& models = std::get<std::shared_ptr<const verified_assets>>(verified);
    folder_budget budget;
    const auto answer = convert_folder(map, models, budget);
    REQUIRE(std::holds_alternative<converted_folder>(answer));

    constexpr square_place window{0, 0};
    const auto& files = std::get<converted_folder>(answer).files;
    const auto found = std::ranges::find_if(files, [&](const written_file& file) {
        return file.name.kind == folder_kind::reach && file.name.place == region_of(window);
    });
    REQUIRE(found != files.end());
    const auto page = read_reach_page(folder_bytes_of(found->text), found->name.place, value_of(text, "id"), budget);
    const auto wall = std::ranges::find_if(page.things, [&](const reach_entry& row) {
        return row.square == window && row.kind == thing_kind::record && row.id == R"("wall-two")";
    });
    REQUIRE(wall != page.things.end());
    CHECK(wall->owner == square_place{3, 0});
    const auto [min_x, min_z, max_x, max_z] = wall->box;
    CHECK(min_x <= 150);
    CHECK(min_z <= 150);
    CHECK(max_x >= 50);
    CHECK(max_z >= 50);
}

TEST_CASE("the walls of a building meet the ground of a moved floor at the same distance in both formats") {
    constexpr double step = 1.0 / pose_quantum;
    struct meeting {
        double wall_from = 0;
        double floor_to = 0;
        bool in_format_9 = false;
        bool in_format_10 = false;
    };
    const auto models = models_of("yard");
    const auto met = [&](double house_x, double floor_x) {
        auto text = changed(yard(), {R"("position":{"x":2.25,"y":0.25,"z":-3.125})",
                                     R"("position":{"x":)" + shortest(house_x) + R"(,"y":0.25,"z":-3.125})"});
        text = with_rows(std::move(text), {"nativeResourceTransforms",
                                           R"({"kind":"Surface","ownerId":"ledge","transform":{"x":)" +
                                               shortest(floor_x) + R"(,"y":0,"z":0,"yawRadians":0,"scale":1},)" +
                                               R"("sourceDigest":")" + std::string(64, '0') + R"("})"});
        const auto opened = open_map::from_memory(text);
        REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
        const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
        const auto captured = scene_generation::capture(map, models);
        REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(captured));
        std::optional<scene_box> floor, walls;
        for (const auto& [key, row] : std::get<std::shared_ptr<const scene_generation>>(captured)->contents().rows) {
            if (key.kind == "Patch" && key.id.find("ledge") != std::string_view::npos && row.bounds &&
                (!floor || row.bounds->min_x < floor->min_x))
                floor = row.bounds;
            if (key.kind == "Record" && row.owner == "Prefab:a" && row.bounds)
                walls = walls ? scene_union(*walls, *row.bounds) : *row.bounds;
        }
        const auto wall = walls.value_or(scene_box{}), ground = floor.value_or(scene_box{});
        REQUIRE(wall.min_x < wall.max_x);
        REQUIRE(ground.min_x < ground.max_x);
        REQUIRE(wall.min_z <= ground.max_z);
        REQUIRE(wall.max_z >= ground.min_z);
        meeting result{wall.min_x + step, ground.max_x - step, wall.min_x <= ground.max_x, false};

        // A window of format 10 knows a building by its square and by its rows in the squares of the ground. It
        // compares the boxes as well, so a row too many changes nothing, and a missing one would.
        folder_budget budget;
        const auto answer = convert_folder(map, models, budget);
        REQUIRE(std::holds_alternative<converted_folder>(answer));
        std::vector<square_place> houses{{static_cast<std::int32_t>(std::floor(house_x / 64)), -1}};
        for (const auto& file : std::get<converted_folder>(answer).files)
            if (file.name.kind == folder_kind::reach)
                for (const auto& row :
                     read_reach_page(folder_bytes_of(file.text), file.name.place, value_of(text, "id"), budget).things)
                    if (row.kind == thing_kind::instance && row.id == R"("a")")
                        houses.push_back(row.square);
        const auto touched = [](double at) { return static_cast<std::int32_t>(std::floor(at / 64)); };
        result.in_format_10 = result.in_format_9 && std::ranges::any_of(houses, [&](square_place square) {
                                  return square.x >= touched(ground.min_x) && square.x <= touched(ground.max_x) &&
                                         square.z >= touched(ground.min_z) && square.z <= touched(ground.max_z);
                              });
        return result;
    };
    // The western part of the floor ends at 0. Both are moved to some steps beside this border.
    const auto wall_from = std::nearbyint(met(2.25, 0).wall_from / step) * step;
    struct distance {
        int wall;
        int floor;
        bool meet;
    };
    for (const auto& [wall, floor, meet] : {distance{0, 0, true}, distance{1, 1, true}, distance{2, 0, true},
                                            distance{0, 2, true}, distance{4, 4, false}}) {
        CAPTURE(wall);
        CAPTURE(floor);
        const auto found = met(2.25 - wall_from + wall * step, -floor * step);
        CHECK(std::nearbyint(found.wall_from / step) == wall);
        CHECK(std::nearbyint(found.floor_to / step) == -floor);
        CHECK(found.in_format_9 == meet);
        CHECK(found.in_format_10 == meet);
    }
}

TEST_SUITE_END();
