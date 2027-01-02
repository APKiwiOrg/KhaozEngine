#pragma once

#include "map_ground_searches.hpp"

#include "worlddata/map/effective_source_geometry.hpp"
#include "worlddata/map/scene_ground_search.hpp"
#include "worlddata/map/scoped_scene.hpp"
#include "worlddata/map/surface_records.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstddef>
#include <map>
#include <memory>
#include <optional>
#include <set>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map::test_folder {

/// The walls and the links of a map with the patches that hold their lines, worked out from the whole map.
class map_walls {
  public:
    /// The scene holds every patch of the map.
    map_walls(std::shared_ptr<const scoped_scene> world, std::shared_ptr<const scene_generation> source)
        : world_(std::move(world)), source_(std::move(source)), every_(*source_) {
        for (const auto& floor : world_->surface_view().surfaces)
            floors_.emplace(floor.ground.id, &floor);
        for (const auto& row : world_->patches())
            patches_.emplace(place_of_patch(row.patch->data().key), &row.patch->data());
    }

    /// The patches that one window holds whole, and those that another window of the same ground and its searches read.
    struct read_ground {
        std::set<patch_place> whole;
        std::set<patch_place> read;
        std::set<patch_place> searched;
        /// What the other window holds.
        std::set<std::string> records;
    };
    /// The walls at the ground of a window by whether a search has read their patch for something else, and all other
    /// records that lie over the window.
    struct brought {
        std::size_t unseen = 0;
        std::size_t passed = 0;
        std::size_t over_no_ground = 0;
        std::set<patch_place> patches;
        /// The records themselves and everything that they name, and the floors on which all of that stands.
        std::set<std::string_view> records;
        std::set<std::string_view> floors;
    };

    /// The walls and links that lie over a patch that a window holds whole, although the other window has not read the
    /// patch that stores them, and every record that really lies over the window and that the other window lacks.
    [[nodiscard]] brought missed(const scene_scope& scope, const read_ground& given) const {
        const fp::FpScope fp;
        const auto places = all_places();
        std::vector<membership_rect> ground;
        for (const auto& place : given.whole) {
            const auto& floor = *floors_.at(place.floor);
            ground.push_back(patch_extent(fp, floor.ground.frame, floor.pose, *patches_.at(place)));
        }
        const auto met = [&](const auto& extent) {
            return std::ranges::any_of(ground, [&](const auto& held) { return held.touches(extent); });
        };
        std::set<std::string_view> over;
        for (const auto& record : every_.over(scene_ground_search(*source_, scope.surfaces, false).extent()))
            over.insert(record.id);
        brought found;
        for (const auto& [place, patch] : patches_)
            for (const auto& record : patch->records) {
                if (!given.read.contains(place) && is_wall(record) && record_lies_over(fp, record, places, met))
                    ++(given.searched.contains(place) ? found.passed : found.unseen);
                else if (over.contains(record.id) && !given.records.contains(std::string(record.id)))
                    ++found.over_no_ground;
                else
                    continue;
                add_named(found, {record.id, patch->key});
            }
        return found;
    }

    /// The patches beside a window that hold a line of a wall or a link of a patch that was read.
    [[nodiscard]] std::set<patch_place> lines_beside(const scene_scope& scope,
                                                     const std::set<patch_place>& read) const {
        const fp::FpScope fp;
        const auto places = all_places();
        const scene_ground_search window(*source_, scope.surfaces, false);
        std::set<patch_place> found;
        for (const auto& place : read)
            if (const auto at = patches_.find(place); at != patches_.end())
                for (const auto& record : at->second->records)
                    visit_lines(record, [&](patch_key_view key) {
                        if (window.extent().touches(slots_around(fp, key, places)))
                            found.insert(place_of_patch(key));
                    });
        return found;
    }

    /// Whether two patches touch each other where their floors really stand.
    [[nodiscard]] bool touch(const patch_place& a, const patch_place& b) const {
        const fp::FpScope fp;
        const auto extent = [&](const patch_place& place) {
            const auto& floor = *floors_.at(place.floor);
            return patch_extent(fp, floor.ground.frame, floor.pose, *patches_.at(place));
        };
        return extent(a).touches(extent(b));
    }

    /// The names of the records of a patch.
    [[nodiscard]] std::set<std::string_view> records_of(const patch_place& place) const {
        std::set<std::string_view> names;
        for (const auto& record : patches_.at(place)->records)
            names.insert(record.id);
        return names;
    }

  private:
    /// Adds a record and everything that it names, with the patches in which all of it stands.
    void add_named(brought& found, const record_ref& reference) const {
        const auto* record = stored(reference);
        if (record == nullptr || !found.records.insert(record->id).second)
            return;
        found.patches.insert(place_of_patch(reference.anchor));
        visit_shape_floors(*record, [&](std::string_view id) { found.floors.insert(id); });
        visit_named(record->value, [&](const record_ref& named) { add_named(found, named); });
        if (const auto* chain = std::get_if<boundary_chain>(&record->value); chain != nullptr && chain->source_patch)
            found.patches.insert(place_of_patch(*chain->source_patch));
        if (const auto* opening = std::get_if<horizontal_opening>(&record->value))
            found.patches.insert(place_of_patch(opening->patch));
        // A room brings its ring out of its own patch.
        if (std::holds_alternative<space_record>(record->value))
            for (const auto& other : patches_.at(place_of_patch(reference.anchor))->records)
                if (const auto* ring = std::get_if<prism_domain>(&other.value); ring != nullptr)
                    if (ring->space.id == record->id)
                        add_named(found, {other.id, reference.anchor});
    }

    template <typename Visit> static void visit_named(const record_payload& payload, const Visit& visit) {
        const auto each = [&](const auto&... names) {
            const auto one = [&](const std::optional<record_ref>& name) {
                if (name)
                    visit(*name);
            };
            (one(names), ...);
        };
        if (const auto* wall = std::get_if<wall_strip>(&payload)) {
            each(wall->lower_chain, wall->upper_chain);
        } else if (const auto* portal = std::get_if<cave_portal>(&payload)) {
            each(portal->from_space, portal->to_space, portal->band_bottom, portal->band_top);
        } else if (const auto* link = std::get_if<vertical_link>(&payload)) {
            each(link->upper_space, link->lower_space);
            for (const auto list : carriers_of(*link))
                for (const auto& carrier : list)
                    visit(carrier);
        } else if (const auto* space = std::get_if<space_record>(&payload)) {
            each(space->parent, space->alias_of);
        } else if (const auto* ring = std::get_if<prism_domain>(&payload)) {
            each(ring->space, ring->parent);
        } else if (const auto* footprint = std::get_if<space_footprint>(&payload)) {
            each(footprint->space, footprint->lower.opening, footprint->upper.opening);
        }
    }

    static bool is_wall(const topology_record& record) noexcept {
        return std::holds_alternative<wall_strip>(record.value) || std::holds_alternative<vertical_link>(record.value);
    }

    [[nodiscard]] const topology_record* stored(const record_ref& reference) const {
        const auto at = patches_.find(place_of_patch(reference.anchor));
        if (at == patches_.end())
            return nullptr;
        for (const auto& record : at->second->records)
            if (record.id == reference.id)
                return &record;
        return nullptr;
    }

    template <typename Visit> void visit_lines(const topology_record& record, const Visit& visit) const {
        visit_carriers(record, [&](const record_ref& carrier) {
            visit(carrier.anchor);
            if (const auto* wall = stored(carrier); wall != nullptr &&
                                                    std::holds_alternative<wall_strip>(wall->value) &&
                                                    !std::holds_alternative<wall_strip>(record.value))
                visit_lines(*wall, visit);
        });
    }

    [[nodiscard]] record_places all_places() const {
        return {[this](std::string_view id) -> const effective_surface& { return *floors_.at(id); },
                [this](const record_ref& reference) { return stored(reference); },
                [this](std::string_view id) -> std::optional<space_pose> {
                    const auto* at = source_->pose({"Record", id});
                    if (at == nullptr)
                        return std::nullopt;
                    return space_pose{at->pose.x, at->pose.y, at->pose.z, at->pose.yaw_radians, at->pose.scale};
                },
                [](patch_key_view) { return true; }};
    }

    std::shared_ptr<const scoped_scene> world_;
    std::shared_ptr<const scene_generation> source_;
    every_record every_;
    std::map<std::string_view, const effective_surface*> floors_;
    std::map<patch_place, const surface_patch_view*> patches_;
};

} // namespace khaoz::worlddata::map::test_folder
