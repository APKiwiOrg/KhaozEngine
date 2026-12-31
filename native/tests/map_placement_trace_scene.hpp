#pragma once

#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/window_placements.hpp"
#include "worlddata/map/window_plants.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <charconv>
#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace map_placement_trace {

namespace map = khaoz::worlddata::map;

inline constexpr std::array scene_roles{map::surface_role::support_floor, map::surface_role::ceiling,
                                        map::surface_role::paint_override};

struct captured_scene {
    std::unique_ptr<map::open_map> document;
    map::scene_acquisition_result window;
};

inline map::scene_scope full_window() {
    map::scene_scope scope{};
    scope.surfaces.roles = scene_roles;
    scope.surfaces.minimum = {-8.0F, -8.0F};
    scope.surfaces.maximum = {16.0F, 12.0F};
    scope.draw = {-8, -64, -8, 16, 32, 12};
    scope.channels = map::scene_channels::all;
    return scope;
}

inline captured_scene capture(std::string_view path, const map::scene_scope& scope, std::string_view assets_name) {
    auto opened = map::open_map::from_file(path);
    REQUIRE(std::holds_alternative<std::unique_ptr<map::open_map>>(opened));
    auto document = std::get<std::unique_ptr<map::open_map>>(std::move(opened));
    auto assets =
        map::verify_assets(map_prefab_inventory_trace::source(*document->lease().picture().root, assets_name));
    REQUIRE(std::holds_alternative<std::shared_ptr<const map::verified_assets>>(assets));
    auto captured = map::scene_generation::capture(
        *document, std::get<std::shared_ptr<const map::verified_assets>>(std::move(assets)));
    REQUIRE(std::holds_alternative<std::shared_ptr<const map::scene_generation>>(captured));
    auto result = map::acquire_scene(
        *document, std::get<std::shared_ptr<const map::scene_generation>>(std::move(captured)), scope);
    REQUIRE(result.scene);
    return {std::move(document), std::move(result)};
}

/// The union map with its door named like a chunk of the first layer.
inline std::string named_chunk(std::string_view chunk) {
    auto text = map_prefab_inventory_trace::file("fixtures/map/placement-cell-roof-union.json");
    constexpr std::string_view door = R"("id": "door")";
    for (auto at = text.find(door); at != std::string::npos; at = text.find(door))
        text.replace(at, door.size(), std::string(R"("id": ")").append(chunk).append("\""));
    return text;
}

struct opened_window {
    std::unique_ptr<map::open_map> document;
    std::shared_ptr<const map::scene_generation> generation;
    map::scene_scope scope;
};

/// The window that the name, the size and the policy of a row stand for.
inline opened_window open_window(std::string_view name, bool border, std::string_view policy = {}) {
    const bool named = name == "shore-union-named" || name == "shore-union-beside";
    const bool roof_union = name == "shore-union" || named;
    const bool two_layers = name == "shore-two-layers" || name == "shore-moved-member";
    const bool painted = name == "shore-painted";
    auto opened =
        named        ? map::open_map::from_memory(named_chunk(name == "shore-union-named" ? "bank/0/0" : "bank/-1/0"))
        : roof_union ? map::open_map::from_file("fixtures/map/placement-cell-roof-union.json")
        : two_layers || painted
            ? map::open_map::from_file(std::string("fixtures/map/placement-cell-").append(name).append(".json"))
            : map::open_map::from_folder(std::string("fixtures/map/maps/").append(name).append("/tiled"));
    REQUIRE(std::holds_alternative<std::unique_ptr<map::open_map>>(opened));
    auto document = std::get<std::unique_ptr<map::open_map>>(std::move(opened));
    const auto lease = document->lease();
    const auto& root = *lease.picture().root;
    auto graph = roof_union || two_layers ? map_prefab_inventory_trace::placement_union_graph(root)
                                          : map_prefab_inventory_trace::source(root, painted ? "shore" : name);
    auto assets = map::verify_assets(std::move(graph));
    REQUIRE(std::holds_alternative<std::shared_ptr<const map::verified_assets>>(assets));
    auto captured = map::scene_generation::capture(
        *document, std::get<std::shared_ptr<const map::verified_assets>>(std::move(assets)));
    REQUIRE(std::holds_alternative<std::shared_ptr<const map::scene_generation>>(captured));
    auto scope = full_window();
    if (border) {
        scope.draw = name == "cave"      ? map::scene_box{2, -64, 2.5, 6, 32, 3.5}
                     : name == "yard"    ? map::scene_box{-2, -64, -6, 4, 32, -1}
                     : name == "stacked" ? map::scene_box{6, -64, -3, 8, 32, -1}
                                         : map::scene_box{-1, -64, -1, 2, 32, 2};
    } else if (name == "yard") {
        scope.draw = {-8, -64, -32, 72, 32, 0};
    }
    scope.surfaces.minimum = {static_cast<float>(scope.draw.min_x), static_cast<float>(scope.draw.min_z)};
    scope.surfaces.maximum = {static_cast<float>(scope.draw.max_x), static_cast<float>(scope.draw.max_z)};
    if (policy.find("wide") != std::string_view::npos)
        scope.surfaces.limits.candidate_patches = 2048;
    if (policy.find("placed") != std::string_view::npos)
        scope.motion_padding = .25;
    return {std::move(document), std::get<std::shared_ptr<const map::scene_generation>>(std::move(captured)), scope};
}

inline constexpr std::array<std::string_view, 1> tree{"tree"};
inline constexpr std::array<std::string_view, 1> ordinary_tree{"ordinary-tree"};
inline constexpr std::array<std::string_view, 1> item{"item"};
inline constexpr std::array<std::string_view, 1> roof{"roof"};
inline constexpr std::array items{map::placement_layer_routing{"props", item, 0, true}};
inline constexpr std::array roofs{map::placement_layer_routing{"props", roof, 0, true}};
inline constexpr std::array layers{
    map::placement_layer_routing{"props", tree, 0, true},
    map::placement_layer_routing{"landscape", ordinary_tree, 0, true},
};
inline constexpr std::array unclustered{
    map::placement_layer_routing{"landscape", ordinary_tree, 0, false},
    map::placement_layer_routing{"props", tree, 0, false},
};
inline constexpr std::array welded{map::placement_layer_routing{"props", tree, 0, true, .5F}};

inline map::placement_routing_policy routing(std::string_view policy) {
    const auto choices = std::span<const map::placement_layer_routing>(layers);
    if (policy == "cluster-two")
        return {choices, {}};
    if (policy.starts_with("cluster-item"))
        return {items, {}};
    if (policy.starts_with("cluster-roof"))
        return {roofs, {}};
    if (policy == "ordinary-layered")
        return {unclustered, {}};
    if (policy == "cluster-welded")
        return {welded, {}};
    if (policy.find("placed") != std::string_view::npos)
        return {choices.first(policy.starts_with("cluster") ? 1 : 0), ordinary_tree};
    if (policy.starts_with("cluster"))
        return {choices.first(1), policy.starts_with("cluster-animated") ? std::span<const std::string_view>(tree)
                                                                         : std::span<const std::string_view>{}};
    return {};
}

/// The anchor, the matrix from there and the box of one placement, bit for bit.
inline std::string geometry_text(const map::placement_render_geometry& row) {
    std::ostringstream text;
    text << row.anchor.x << ',' << row.anchor.y << ',' << row.anchor.z;
    for (const auto value : row.matrix)
        text << ',' << std::bit_cast<std::uint32_t>(value);
    const auto& box = row.bounds;
    for (const auto value : {box.min_x, box.min_y, box.min_z, box.max_x, box.max_y, box.max_z})
        text << ',' << std::bit_cast<std::uint64_t>(value);
    return text.str();
}

inline std::uint64_t trace_number(std::string_view field) {
    std::uint64_t value{};
    const auto result = std::from_chars(field.data(), field.data() + field.size(), value);
    REQUIRE(result.ec == std::errc{});
    REQUIRE(result.ptr == field.data() + field.size());
    return value;
}

/// Takes the rest of the ledger once the scene of the window is there.
class ballast final : public map::window_product {
  private:
    [[nodiscard]] bool joins(map::window_step step) const noexcept override { return step == map::window_step::scene; }
    [[nodiscard]] bool advance(map::window_step, map::window_inputs& window) override {
        charge_.emplace(window.ledger().begin());
        charge_->reserve(static_cast<std::uint64_t>(window.ledger().limits().demand.prepared_bytes) - window.held());
        return true;
    }
    void discard() noexcept override { charge_.reset(); }

    std::optional<map::scene_acquisition_admission::workspace> charge_;
};

/// The products and the ceilings that one row of placement-cell-windows.tsv names.
class window_choice {
  public:
    window_choice(std::span<const std::string_view> row, const map::scene_generation& generation)
        : limits(scene_limits(row)), extents(extents_of(generation.assets().graph(), row[2])),
          placements(std::make_unique<map::window_placements>(routing(row[2]))),
          plants(std::make_unique<map::window_plants>(
              plant_limits(row), map::window_plant_assembly{extents, {true, false}, *placements})) {
        products.push_back(placements.get());
        if (row[2].ends_with("+plants"))
            products.push_back(plants.get());
        if (row[2].ends_with("-budget"))
            products.push_back(&full);
    }

    map::scene_acquisition_limits limits;
    std::vector<map::plant_model_extent> extents;
    std::unique_ptr<map::window_placements> placements;
    std::unique_ptr<map::window_plants> plants;
    ballast full;
    std::vector<map::window_product*> products;

  private:
    /// The faces, the patch scopes, the chunk descriptors and the samples of a row. The last two may be open.
    static std::optional<std::int64_t> ceiling(std::span<const std::string_view> row, std::size_t at) {
        auto text = row[3];
        for (; at != 0; --at)
            text.remove_prefix(text.find(',') + 1);
        text = text.substr(0, text.find(','));
        return text == "-" ? std::nullopt : std::optional(static_cast<std::int64_t>(trace_number(text)));
    }
    static map::scene_acquisition_limits scene_limits(std::span<const std::string_view> row) {
        map::scene_acquisition_limits result;
        result.prepared_faces = static_cast<std::int32_t>(ceiling(row, 0).value_or(0));
        result.patch_scopes = static_cast<std::int32_t>(ceiling(row, 1).value_or(0));
        if (const auto chunks = ceiling(row, 2))
            result.demand.foliage.emplace().chunks = static_cast<std::int32_t>(*chunks);
        // The faces of a chunk follow from the bytes that are left, so only a window without plants takes the peak.
        if (!row[2].ends_with("+plants"))
            result.demand.prepared_bytes = static_cast<std::int64_t>(trace_number(row[4]));
        return result;
    }
    /// All boxes of each asset with an eighth of a unit to spare. A row may take that from one asset, leave the LOD
    /// boxes out or add motion.
    static std::vector<map::plant_model_extent> extents_of(const map::asset_graph& assets, std::string_view policy) {
        const auto has = [policy](std::string_view part) { return policy.find(part) != std::string_view::npos; };
        const std::string_view small = has("placed-small") ? "ordinary-tree" : has("small") ? "tree" : "";
        std::vector<map::plant_model_extent> rows;
        for (const auto* asset : assets.assets()) {
            auto [low, high] = asset->render_bounds;
            if (asset->lod_bounds && !has("untiered"))
                for (std::size_t axis = 0; axis < 3; ++axis) {
                    low[axis] = std::min(low[axis], asset->lod_bounds->minimum[axis]);
                    high[axis] = std::max(high[axis], asset->lod_bounds->maximum[axis]);
                }
            rows.push_back({asset->id,
                            {low[0] - (asset->id == small ? -.015625F : .125F), low[1] - .125F, low[2] - .125F},
                            {high[0] + .125F, high[1] + .125F, high[2] + .125F},
                            asset->source_units_to_metres,
                            has("placed") || has("moving") ? .25F : 0});
        }
        return rows;
    }
    static map::window_plant_limits plant_limits(std::span<const std::string_view> row) {
        map::window_plant_limits result;
        if (const auto samples = ceiling(row, 3))
            result.declared.emplace().chunk.query_samples = *samples;
        return result;
    }
};

inline map::window_state finish(map::window_preparation& window) {
    while (window.advance() == map::window_state::working) {
    }
    return window.state();
}

inline std::uint64_t held(const map::window_preparation& window) {
    const auto counts = window.admitted();
    return counts.retained_bytes + counts.transient_bytes;
}

} // namespace map_placement_trace
