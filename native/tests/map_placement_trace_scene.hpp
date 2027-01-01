#pragma once

#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/window_placements.hpp"
#include "worlddata/map/window_plants.hpp"

#include <doctest/doctest.h>

#include <array>
#include <charconv>
#include <cstdint>
#include <memory>
#include <optional>
#include <span>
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

struct opened_window {
    std::unique_ptr<map::open_map> document;
    std::shared_ptr<const map::scene_generation> generation;
    map::scene_scope scope;
};

/// The whole text of a public map with the change of MapPlacementCellTraceTests.
inline std::string changed_map(std::string_view variant) {
    const auto text_of = [](std::string_view name) {
        return map_prefab_inventory_trace::file(std::string("fixtures/map/").append(name));
    };
    const auto swap = [](std::string& text, std::string_view from, std::string_view to) {
        const auto at = text.find(from);
        REQUIRE(at != std::string::npos);
        text.replace(at, from.size(), to);
        REQUIRE(text.find(from) == std::string::npos);
    };
    if (variant == "yard-narrow") {
        // The layer takes some cells of a patch and leaves out the one of the old tile recipe.
        auto text = text_of("maps/yard/whole.json");
        swap(text, "\"originX\": -4,", "\"originX\": -4.5,");
        swap(text, "\"cellSize\": 0.25,", "\"cellSize\": 0.125,");
        return text;
    }
    if (variant == "shore-two-roofs") {
        // The house far away has a roof of its own, which only the cell knows.
        auto text = text_of("placement-cell-roof-union.json");
        swap(text, R"("numericIdHighWaterMark": "3")", R"("numericIdHighWaterMark": "4")");
        swap(text, R"("placements": [)", R"("placements":  [{"id": "shed", "kind": "roof", "x": 2, "z": 0.5, "y": 0.25,
            "yaw": 0, "scale": 1, "tags": [], "numericId": "4", "assetId": "ordinary-tree"},)");
        swap(text, R"("markers": [],)",
             R"("markers":  [], "roofs": [{"scope": "World", "kind": "Placement", "id": "roof"},
            {"scope": "World", "kind": "Placement", "id": "shed"}],)");
        return text;
    }
    // The second chunk of the first layer stands on its raster and has no density.
    REQUIRE(variant == "shore-bare");
    auto text = text_of("maps/shore/whole.json");
    constexpr std::string_view end = "\n          }";
    const auto chunk = text.find(",\n          {\n            \"x\": 1,");
    REQUIRE(chunk != std::string::npos);
    return text.erase(chunk, text.find(end, chunk) + end.size() - chunk);
}

inline std::uint64_t trace_number(std::string_view field) {
    std::uint64_t value{};
    const auto result = std::from_chars(field.data(), field.data() + field.size(), value);
    REQUIRE(result.ec == std::errc{});
    REQUIRE(result.ptr == field.data() + field.size());
    return value;
}

struct window_slice {
    double west, east;
};

/// The window of a row that names its west and its east end and not a size.
inline std::optional<window_slice> sliced(std::string_view window) {
    const auto comma = window.find(',');
    if (comma == std::string_view::npos)
        return std::nullopt;
    return window_slice{static_cast<double>(trace_number(window.substr(0, comma))),
                        static_cast<double>(trace_number(window.substr(comma + 1)))};
}

inline opened_window open_window(std::string_view name, bool border, std::optional<window_slice> slice = {}) {
    const bool roof_union = name == "shore-union" || name == "shore-two-roofs";
    const bool two_layers = name == "shore-two-layers" || name == "shore-moved-member" || name.starts_with("roof-");
    const bool painted = name == "shore-painted";
    const bool changed = name == "yard-narrow" || name == "shore-two-roofs" || name == "shore-bare";
    const auto base = painted || changed ? name.substr(0, name.find('-')) : name;
    auto opened =
        changed      ? map::open_map::from_memory(changed_map(name))
        : roof_union ? map::open_map::from_file("fixtures/map/placement-cell-roof-union.json")
        : two_layers || painted
            ? map::open_map::from_file(std::string("fixtures/map/placement-cell-").append(name).append(".json"))
            : map::open_map::from_folder(std::string("fixtures/map/maps/").append(name).append("/tiled"));
    REQUIRE(std::holds_alternative<std::unique_ptr<map::open_map>>(opened));
    auto document = std::get<std::unique_ptr<map::open_map>>(std::move(opened));
    const auto lease = document->lease();
    const auto& root = *lease.picture().root;
    auto graph = roof_union || two_layers ? map_prefab_inventory_trace::placement_union_graph(root)
                                          : map_prefab_inventory_trace::source(root, base);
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
    } else if (base == "yard") {
        scope.draw = {-8, -64, -32, 72, 32, 0};
    } else if (slice) {
        scope.draw = {slice->west, -64, -4, slice->east, 32, 4};
    }
    scope.surfaces.minimum = {static_cast<float>(scope.draw.min_x), static_cast<float>(scope.draw.min_z)};
    scope.surfaces.maximum = {static_cast<float>(scope.draw.max_x), static_cast<float>(scope.draw.max_z)};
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

inline map::placement_routing_policy routing(std::string_view policy) {
    const auto choices = std::span<const map::placement_layer_routing>(layers);
    if (policy == "cluster-two")
        return {choices, {}};
    if (policy.starts_with("cluster-item"))
        return {items, {}};
    if (policy.starts_with("cluster-roof"))
        return {roofs, {}};
    if (policy == "cluster-placed")
        return {choices.first(1), ordinary_tree};
    if (policy.starts_with("cluster"))
        return {choices.first(1), policy.starts_with("cluster-animated") ? std::span<const std::string_view>(tree)
                                                                         : std::span<const std::string_view>{}};
    return {};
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
    explicit window_choice(std::span<const std::string_view> row)
        : limits(scene_limits(row)), placements(std::make_unique<map::window_placements>(routing(row[2]))),
          plants(std::make_unique<map::window_plants>(plant_limits(row))) {
        products.push_back(placements.get());
        if (row[2].ends_with("+plants"))
            products.push_back(plants.get());
        if (row[2].ends_with("-budget"))
            products.push_back(&full);
    }

    map::scene_acquisition_limits limits;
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
