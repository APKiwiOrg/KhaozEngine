#pragma once

#include "map_both_formats.hpp"
#include "map_whole_boxes.hpp"

#include "worlddata/map/effective_children.hpp"
#include "worlddata/map/folder_check_facts.hpp"
#include "worlddata/map/map_expansion.hpp"
#include "worlddata/map/scene_effective_input.hpp"
#include "worlddata/map/scene_merge.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <functional>
#include <map>
#include <memory>
#include <set>
#include <sstream>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map::test_folder {

/// Everything but the plants.
constexpr auto all_but_plants = static_cast<scene_channels>(47);

inline std::string name_of(scene_dependency_key key) { return std::string(key.kind).append(" ").append(key.id); }

/// What a window takes of its map, before anything is worked out.
inline std::string choice_of(const scene_demand_result& demand) {
    std::ostringstream out;
    out << "status " << static_cast<int>(demand.status);
    if (const auto& detail = demand.detail)
        out << " reason " << static_cast<int>(detail->reason) << ' ' << detail->entity_id().view();
    out << '\n';
    for (const auto owner : demand.owners)
        out << "owner " << owner << '\n';
    for (const auto key : demand.required)
        out << "needs " << name_of(key) << '\n';
    for (const auto key : demand.native_patches)
        out << "patch " << key.surface_id << ' ' << key.slot_x << ' ' << key.slot_z << '\n';
    std::set<std::string_view> floors(demand.native_surfaces.begin(), demand.native_surfaces.end());
    for (const auto floor : floors)
        out << "floor " << floor << '\n';
    out << demand.memberships << " edges, " << demand.metadata_rows << " rows, " << demand.payload_reads << " reads\n";
    return out.str();
}

/// The first lines that only one of two texts has.
inline std::string difference(const std::string& left, const std::string& right) {
    const auto lines = [](const std::string& text) {
        std::set<std::string> all;
        std::istringstream in(text);
        for (std::string line; std::getline(in, line);)
            all.insert(line);
        return all;
    };
    const auto a = lines(left), b = lines(right);
    std::string out;
    for (const bool of_left : {true, false})
        for (const auto& line : of_left ? a : b)
            if (!(of_left ? b : a).contains(line) && out.size() < 1200)
                out.append(of_left ? "- " : "+ ").append(line).append("\n");
    return out;
}

/// Every effective object of a window, where it stands, on what and under which roof. Without storeys, because a window
/// of a folder has only those that its rooms name.
inline std::string product_of(scene_manifest manifest, const std::shared_ptr<const scene_source>& source,
                              const scene_scope& scope, const scoped_scene& scene) {
    const auto demand = discover_scene(manifest, source, scope);
    REQUIRE(demand.status == scene_status::ready);
    auto merged = merge_scene_owners(source, demand.owners);
    REQUIRE(std::holds_alternative<scene_merge_result>(merged));
    scene_native_work work;
    auto native = acquire_scene_native(source->ground(), *source->root(), demand.native_patches,
                                       {scope.surfaces.limits, 1000}, work);
    REQUIRE(std::holds_alternative<scene_native_input>(native));
    const auto input =
        make_scene_effective_input(source, std::get<scene_merge_result>(std::move(merged)),
                                   std::get<scene_native_input>(std::move(native)), demand.native_surfaces, true);
    const auto children = enumerate_effective_children(source->root(), source->assets_owner(), input.enumeration);
    REQUIRE(std::holds_alternative<std::shared_ptr<const effective_enumeration>>(children));
    const std::shared_ptr<const effective_product> product(std::shared_ptr<const void>(), &scene.product());
    folder_budget budget;
    conversion::conversion_memory memory(budget);
    check::fact_list facts(memory);
    const check::outline_moves no_moves;
    const khaoz::fp::FpScope fp;
    check::add_products(facts, {product, {}, {}, std::get<std::shared_ptr<const effective_enumeration>>(children)},
                        {no_moves, false}, fp);
    std::set<std::string> lines;
    for (const auto& fact : facts.rows()) {
        std::string line(fact.name);
        std::ranges::replace(line, '\n', ' ');
        if (fact.name.find("\nStorey") == std::string_view::npos)
            lines.insert(line.append(" ").append(hex_text(fact.digest)));
    }
    std::string text("roofs, lights and markers ");
    text.append(scene.product().annotation_digest()).append("\n");
    for (const auto& line : lines)
        text.append(line).append("\n");
    return text;
}

/// The whole box and small windows at each side and each corner, just inside, just outside and exactly on it.
inline void add_windows(std::vector<ground_box>& windows, const scene_box& box) {
    if (!std::isfinite(box.min_x) || box.max_x - box.min_x > 1000)
        return;
    const auto add = [&](double x, double z) { windows.push_back({x - 0.5, z - 0.5, x + 0.5, z + 0.5}); };
    windows.push_back({box.min_x, box.min_z, box.max_x, box.max_z});
    const auto middle_x = (box.min_x + box.max_x) / 2, middle_z = (box.min_z + box.max_z) / 2;
    // These touch it in one point, where the widened box of the thing ends.
    windows.push_back({box.max_x, middle_z, box.max_x + 1, middle_z + 1});
    windows.push_back({middle_x, box.max_z, middle_x + 1, box.max_z + 1});
    windows.push_back({box.min_x - 1, middle_z, box.min_x, middle_z + 1});
    windows.push_back({middle_x, box.min_z - 1, middle_x + 1, box.min_z});
    for (const double beyond : {0.25, 0.75}) {
        add(box.min_x - beyond, middle_z);
        add(box.max_x + beyond, middle_z);
        add(middle_x, box.min_z - beyond);
        add(middle_x, box.max_z + beyond);
        add(box.max_x + beyond, box.max_z + beyond);
        add(box.min_x - beyond, box.min_z - beyond);
    }
}

inline std::vector<ground_box> windows_of(const scene_with_whole_boxes& nine) {
    std::vector<ground_box> windows{{-8, -8, 16, 12}, {0, 0, 64, 64}, {-64, -64, 0, 0}, {63, 63, 65, 65}};
    for (const auto& [key, row] : nine.rows())
        if (row.bounds)
            add_windows(windows, *row.bounds);
    for (const auto& [name, box] : nine.boxes())
        add_windows(windows, box);
    const auto corners = [](const ground_box& box) { return std::array{box.min_x, box.min_z, box.max_x, box.max_z}; };
    std::ranges::sort(windows, std::less{}, corners);
    const auto twice = std::ranges::unique(windows, {}, corners);
    windows.erase(twice.begin(), twice.end());
    return windows;
}

struct tally {
    std::size_t windows = 0;
    std::size_t with_buildings = 0;
    std::size_t products = 0;
    /// The windows that format 9 fills otherwise, by the reason.
    std::map<box_cause, std::size_t> otherwise;
};

/// Compares windows of one map folder with format 9, which has the boxes of a folder here.
class window_comparison {
  public:
    explicit window_comparison(const both_formats& map, tally& counts)
        : map_(map), corrected_(std::make_shared<const scene_with_whole_boxes>(map)), counts_(counts) {}

    [[nodiscard]] const scene_with_whole_boxes& nine() const noexcept { return *corrected_; }

    /// Gives what both take. The folder has read nothing before, unless the source of an earlier window comes along.
    std::string choice(const ground_box& box, scene_channels channels,
                       std::shared_ptr<const scene_source> folder = {}) {
        CAPTURE(box.min_x);
        CAPTURE(box.min_z);
        CAPTURE(box.max_x);
        CAPTURE(box.max_z);
        CAPTURE(static_cast<int>(channels));
        const auto scope = scope_of(box, channels);
        const auto expected = discover_scene(*map_.map, corrected_, scope);
        const auto given = discover_scene(scene_manifest{}, folder ? std::move(folder) : map_.ten(), scope);
        auto taken = choice_of(expected);
        REQUIRE(difference(taken, choice_of(given)) == "");
        ++counts_.windows;
        counts_.with_buildings += taken.find("owner Prefab:") != std::string::npos ? 1 : 0;
        // Format 9 as it is may differ only by a thing whose box stands elsewhere there.
        if (const auto plain = discover_scene(*map_.map, map_.nine, scope); choice_of(plain) != taken) {
            std::set<box_cause> causes;
            for (const auto& [key, cause] : corrected_->changed()) {
                const bool before = std::ranges::binary_search(plain.required, key, scene_key_less{});
                const bool after = std::ranges::binary_search(expected.required, key, scene_key_less{});
                // Where nothing has a box, format 9 looks in the whole world for the ground that a floor paints.
                if (before != after || (before && key.kind == "Surface" && cause == box_cause::no_box))
                    causes.insert(cause);
            }
            CHECK_FALSE(causes.empty());
            for (const auto cause : causes)
                ++counts_.otherwise[cause];
        }
        return taken;
    }

    /// Works out the whole window in both formats. A folder gets a source of its own, as every window has one.
    void product(const ground_box& box, scene_channels channels = all_but_plants) {
        CAPTURE(box.min_x);
        CAPTURE(box.min_z);
        CAPTURE(box.max_x);
        CAPTURE(box.max_z);
        const auto scope = scope_of(box, channels);
        const auto nine = acquire_scene(*map_.map, corrected_, scope, {});
        const auto ten = acquire_scene(scene_manifest{}, map_.ten(), scope, {});
        CHECK(static_cast<int>(ten.status) == static_cast<int>(nine.status));
        REQUIRE((ten.scene != nullptr) == (nine.scene != nullptr));
        if (!ten.scene) {
            REQUIRE((ten.detail.has_value() && nine.detail.has_value()));
            CHECK(static_cast<int>(filled(ten.detail).reason) == static_cast<int>(filled(nine.detail).reason));
            return;
        }
        CHECK(difference(product_of(*map_.map, corrected_, scope, *nine.scene),
                         product_of(scene_manifest{}, map_.ten(), scope, *ten.scene)) == "");
        ++counts_.products;
    }

  private:
    const both_formats& map_;
    std::shared_ptr<const scene_with_whole_boxes> corrected_;
    tally& counts_;
};

/// Compares a window of every kind at every thing of a map, or only one of so many.
inline void compare_map(const both_formats& map, tally& counts, std::size_t step = 1) {
    constexpr std::array channels{scene_channels::terrain, scene_channels::placements, scene_channels::water,
                                  scene_channels::annotations, scene_channels::rooms};
    window_comparison windows(map, counts);
    std::set<std::string> products;
    const auto boxes = windows_of(windows.nine());
    for (std::size_t at = 0; at < boxes.size(); at += step) {
        // The windows at one thing differ less than the channels, so each channel has every fifth of them.
        static_cast<void>(windows.choice(boxes[at], channels.at(at / step % channels.size())));
        // Many windows take the same things, and each of these choices is worked out once.
        const std::shared_ptr<const scene_source> folder = map.ten();
        if (products.insert(windows.choice(boxes[at], all_but_plants, folder)).second)
            windows.product(boxes[at]);
        // What a folder has read by then changes no answer.
        static_cast<void>(windows.choice(boxes[(at + step) % boxes.size()], scene_channels::annotations, folder));
    }
}

} // namespace khaoz::worlddata::map::test_folder
