#pragma once

#include "map_both_formats.hpp"
#include "map_lone_masks.hpp"
#include "map_paint_places.hpp"

#include "worlddata/map/answer_errors.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/folder_areas.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scene_ground_search.hpp"
#include "worlddata/map/scene_observer.hpp"
#include "worlddata/map/scoped_scene.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <limits>
#include <map>
#include <optional>
#include <set>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map::test_folder {

/// Why format 9 places a thing without a box of its own elsewhere than a folder.
enum class box_cause : std::uint8_t {
    hanging_light,
    far_points,
    no_box,
    lone_group,
    floor_without_cells,
    /// Paint without a transform, which lies on its floor and which format 9 also finds where its own lattice lies.
    moved_paint
};

/// Format 9 with the boxes that a folder has and with floors where they really stand. A thing without a box of its own
/// has the box of its whole building or object, with every light and every point where it really stands. This is worked
/// out from what format 9 says about the whole map and from nothing that the reader of a folder uses.
class scene_with_whole_boxes final : public scene_on_ground {
  public:
    explicit scene_with_whole_boxes(const both_formats& map)
        : scene_with_whole_boxes(map, std::make_shared<const crossed_paint>(map)) {}
    scene_with_whole_boxes(const both_formats& map, std::shared_ptr<const crossed_paint> crossed)
        : scene_on_ground(map.nine, std::make_shared<const corrected_ground>(*map.nine)), native_(map.nine->native()),
          plants_(map), paints_(moved_paint_of(*map.nine)), crossed_(std::move(crossed)) {
        seen_things seen;
        const scene_observer observer{.context = &seen, .thing = see};
        const auto captured = scene_generation::capture(*map.map, map.assets, {}, observer);
        REQUIRE((std::holds_alternative<std::shared_ptr<const scene_generation>>(captured) && seen.complete));
        ground_box everything{-64, -64, 64, 64};
        for (const auto* row : map.nine->metadata())
            if (row->bounds && std::isfinite(row->bounds->min_x) && std::abs(row->bounds->min_x) < 10'000) {
                everything.min_x = std::min(everything.min_x, row->bounds->min_x);
                everything.min_z = std::min(everything.min_z, row->bounds->min_z);
                everything.max_x = std::max(everything.max_x, row->bounds->max_x);
                everything.max_z = std::max(everything.max_z, row->bounds->max_z);
            }
        auto scope = scope_of(everything, static_cast<scene_channels>(47));
        scope.surfaces.limits = {.candidate_patches = 32'768,
                                 .inspected_faces = 1'048'576,
                                 .support_intersections = 4096,
                                 .page_reads = 32'768,
                                 .record_reads = 4096,
                                 .record_depth = 64,
                                 .refinement = std::nullopt};
        auto world = acquire_scene(*map.map, map.nine, scope, {{.selected_resources = 65'536}, 4096, 4'194'304});
        CAPTURE(static_cast<int>(world.status));
        CAPTURE((world.detail ? reason_text(*world.detail) : std::string()));
        CAPTURE((world.capacity ? std::string(world.capacity->budget().view()) : std::string()));
        REQUIRE(world.scene);
        const auto source = world.scene->product().context().source();
        const auto& contents = map.nine->contents();
        const fp::FpScope fp;
        for (const auto& light : world.scene->product().annotations().lights) {
            CAPTURE(light.value.id);
            const auto row = contents.rows.find({"Light", light.value.id});
            REQUIRE((row != contents.rows.end() && row->second.bounds.has_value()));
            const auto box = filled(row->second.bounds);
            CHECK((box.min_x + box.max_x) / 2 == doctest::Approx(light.point.x.to_double(fp)).epsilon(0.001));
            CHECK((box.min_z + box.max_z) / 2 == doctest::Approx(light.point.z.to_double(fp)).epsilon(0.001));
        }
        for (const auto* row : map.nine->metadata())
            rows_.emplace(row->key, *row);
        for (const auto& [id, owner] : contents.owners)
            correct(contents, source, seen, owner);
        for (auto& [key, row] : rows_)
            if (key.kind == "RoofGroup" && contents.owners.find(filled(row.owner))->second.roof_group != nullptr)
                change(key, std::nullopt, box_cause::lone_group);
            else if (key.kind == "Surface" && !row.owner)
                change(key, std::nullopt, box_cause::floor_without_cells);
        for (const auto& [key, paint] : paints_)
            changed_.insert_or_assign(key, box_cause::moved_paint);
        world_ = std::move(world.scene);
    }

    const scene_resource* row(scene_dependency_key key) const override {
        const auto found = rows_.find(key);
        return found != rows_.end() ? &found->second : nullptr;
    }
    /// A floor without cells looks for the floor that it paints where format 9 does it, as long as that has an end.
    const scene_owner* owner(std::string_view id) const override {
        const auto found = owners_.find(id);
        return found != owners_.end() ? &found->second : scene_on_ground::owner(id);
    }
    std::vector<scene_dependency_key> touching(scene_box box, scene_channels, scene_row_filter filter,
                                               std::size_t maximum, std::uint64_t&) const override {
        return hits(box, filter, maximum, [&](const moved_paint& paint) { return touches(box, paint.box()); });
    }

    std::vector<scene_dependency_key> found_by(const scene_ground_search& window, std::size_t maximum,
                                               std::uint64_t&) const override {
        const auto box = window.box(native_.search_reach, native_.posed_floors);
        return hits(box, window.filter(), maximum, [&](const moved_paint& paint) {
            return window.placed() ? touches(window.own_box(), paint.box()) : paint.found_in(window.extent());
        });
    }

    std::vector<scene_painter> painters_near(const membership_rect& window) const override {
        return crossed_->without(scene_on_ground::painters_near(window), window);
    }

    const scene_plants& foliage_metadata() const override { return plants_; }

    [[nodiscard]] const scene_owners::row_map& rows() const noexcept { return rows_; }
    /// The whole map as one window of format 9.
    [[nodiscard]] const std::shared_ptr<const scoped_scene>& world() const noexcept { return world_; }
    /// The things whose box format 9 has otherwise.
    [[nodiscard]] const std::map<scene_dependency_key, box_cause, scene_key_less>& changed() const noexcept {
        return changed_;
    }

    /// Paint without a transform on floors with one.
    [[nodiscard]] const moved_paints& paints() const noexcept { return paints_; }

  private:
    /// Moved paint counts only where it also lies on its floor.
    template <typename Lies>
    std::vector<scene_dependency_key> hits(const scene_box& box, scene_row_filter filter, std::size_t maximum,
                                           const Lies& lies) const {
        std::vector<scene_dependency_key> found;
        for (const auto& [key, row] : rows_) {
            if (!row.bounds || !touches(box, *row.bounds) || !filter.accepts(filter.context, row))
                continue;
            if (const auto paint = paints_.find(key); paint != paints_.end() && !lies(paint->second))
                continue;
            if (found.size() == maximum)
                throw limit_reached(refusal(refusal_reason::work_capacity_exceeded)
                                        .budget("MaxSelectedResources")
                                        .actual_count(static_cast<std::int64_t>(maximum) + 1)
                                        .limit(static_cast<std::int64_t>(maximum)));
            found.push_back(row.key);
        }
        return found;
    }

    struct seen_things {
        /// The names of everything for which the capture knows no box.
        std::set<std::pair<std::string, std::string>> bare;
        bool complete = true;
    };
    static void see(void* context, const observed_thing& thing) noexcept {
        auto& seen = *static_cast<seen_things*>(context);
        try {
            if (!thing.box)
                seen.bare.emplace(thing.child.key.kind, thing.child.key.key);
        } catch (...) {
            seen.complete = false;
        }
    }

    void change(scene_dependency_key key, std::optional<scene_box> box, box_cause cause) {
        rows_.find(key)->second.bounds = box;
        changed_.insert_or_assign(rows_.find(key)->first, cause);
    }

    static const topology_record* record_of(const effective_source_input& source, std::string_view id) {
        for (const auto& patch : source.patches)
            for (const auto& record : patch.patch->data().records)
                if (record.id == id)
                    return &record;
        return nullptr;
    }

    void correct(const scene_owners& contents, const effective_source_input& source, const seen_things& seen,
                 const scene_owner& owner) {
        if (owner.instance == nullptr && !owner.placement)
            return;
        const auto is_bare = [&](scene_dependency_key key) {
            return seen.bare.contains({std::string(key.kind), std::string(key.id)});
        };
        const auto cover = [](std::optional<scene_box>& all, const scene_box& box) {
            all = all ? scene_union(*all, box) : box;
        };
        std::optional<scene_box> parts, whole;
        bool hangs = false;
        for (const auto key : owner.resources) {
            const auto& row = contents.rows.find(key)->second;
            if (is_bare(key))
                continue;
            cover(whole, filled(row.bounds));
            const auto light = key.kind == "Light" && row.dependencies.size() == 1 &&
                               contents.rows.contains(row.dependencies.front()) &&
                               contents.rows.find(row.dependencies.front())->second.owner != row.owner;
            hangs = hangs || light;
            if (!light)
                cover(parts, filled(row.bounds));
        }
        floor_points points;
        const auto add = [&](std::string_view id) {
            if (const auto* record = record_of(source, id))
                add_points(points, *record);
        };
        for (const auto key : owner.resources) {
            const auto* record = key.kind == "Record" ? record_of(source, key.id) : nullptr;
            if (record == nullptr)
                continue;
            add(key.id);
            if (const auto* strip = std::get_if<wall_strip>(&record->value)) {
                add(strip->lower_chain.id);
                add(strip->upper_chain.id);
            } else if (const auto* portal = std::get_if<cave_portal>(&record->value)) {
                add(portal->band_bottom.id);
                if (portal->band_top)
                    add(portal->band_top->id);
            }
        }
        for (auto& [name, list] : points) {
            const auto floor =
                std::ranges::find(source.surfaces, name, [](const effective_surface& row) { return row.ground.id; });
            if (floor == source.surfaces.end())
                continue;
            const auto& pose = floor->pose;
            cover(whole, widened_box({floor->ground.frame.lattice, std::move(list),
                                      pose ? std::optional(effective_transform{pose->x, pose->y, pose->z,
                                                                               pose->yaw_radians, pose->scale})
                                           : std::nullopt}));
        }
        std::optional<scene_box> written;
        if (whole) {
            const auto box = widened_area(*whole).box;
            const auto metres = [&](std::size_t at) { return static_cast<double>(box.at(at)) / 100; };
            constexpr auto infinity = std::numeric_limits<double>::infinity();
            written = {metres(0), -infinity, metres(1), metres(2), infinity, metres(3)};
            boxes_.insert_or_assign(
                std::string(owner.instance != nullptr ? owner.instance->id : filled(owner.placement).id),
                filled(written));
        }
        for (const auto key : owner.resources) {
            const auto& row = contents.rows.find(key)->second;
            // A link stands at its roof, and a group comes with its link or with a room.
            if (!is_bare(key) || !row.bounds || (key.kind == "RoofLink" && has_roof(contents, row)))
                continue;
            change(key, written, !whole ? box_cause::no_box : hangs ? box_cause::hanging_light : box_cause::far_points);
            if (key.kind == "Surface") {
                auto& copy = owners_.try_emplace(filled(row.owner), owner).first->second;
                copy.bare_floors.push_back(key.id);
                if (whole)
                    copy.bare_area = row.bounds;
            }
        }
    }

    static bool has_roof(const scene_owners& contents, const scene_resource& link) {
        return std::ranges::any_of(link.dependencies, [&](scene_dependency_key key) {
            return key.kind == "Placement" && contents.rows.contains(key);
        });
    }

    const scene_native_rows& native_;
    plants_with_lone_masks plants_;
    moved_paints paints_;
    std::shared_ptr<const crossed_paint> crossed_;
    std::shared_ptr<const scoped_scene> world_;
    scene_owners::row_map rows_;
    std::map<scene_dependency_key, box_cause, scene_key_less> changed_;
    std::map<std::string, scene_box, std::less<>> boxes_;
    /// Those with a floor without cells.
    std::map<std::string_view, scene_owner, std::less<>> owners_;

  public:
    /// The box of every building and every object that has one, by its name.
    [[nodiscard]] const std::map<std::string, scene_box, std::less<>>& boxes() const noexcept { return boxes_; }
};

} // namespace khaoz::worlddata::map::test_folder
