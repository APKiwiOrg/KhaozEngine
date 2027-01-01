#pragma once

#include "map_both_formats.hpp"
#include "map_moved_ground.hpp"

#include "worlddata/map/filled.hpp"
#include "worlddata/map/scene_foliage_metadata.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <set>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map::test_folder {

/// The plants of format 9 with the one rule of a folder that differs: each mask of a floor of the whole map counts
/// alone, where format 9 takes one rectangle around all of them.
class plants_with_lone_masks final : public scene_plants {
  public:
    explicit plants_with_lone_masks(const both_formats& map) : nine_(map.nine), plants_(map.nine->foliage_metadata()) {
        const auto folder = map.ten();
        for (const auto& floor : folder->root()->surfaces())
            floors_.emplace(floor.id.value_or(""));
    }

    [[nodiscard]] foliage_floor_window floors_for(const khaoz::fp::FpScope& scope, const foliage::layer& layer,
                                                  foliage::coord chunk) const override {
        return plants_.floors_for(scope, layer, chunk);
    }
    [[nodiscard]] std::vector<scene_dependency_key>
    owners_for(const khaoz::fp::FpScope& scope, const foliage::layer& asked, membership_rect rectangle,
               const foliage_owner_queries* queries = nullptr) const override {
        const auto& layer = *std::ranges::find(nine_->root()->foliage()->layers, asked.id, &foliage::layer::id);
        const auto bounds = foliage_envelope(scope, rectangle);
        std::vector<scene_dependency_key> found;
        const auto is_new = [](const foliage_query_progress& progress, std::size_t place) {
            progress.visit(progress.state, 1);
            return std::exchange(progress.emitted.at(place), progress.epoch) != progress.epoch;
        };
        const auto ground = [&](const foliage::binding& binding) {
            if (!binding.id.empty())
                found.push_back({binding.kind == foliage::support_kind::surface ? "Surface" : "Record", binding.id});
        };
        plants_.visit_placements(bounds, [&](std::size_t at, scene_dependency_key owner) {
            if (queries == nullptr || is_new(queries->placements, at))
                found.push_back(owner);
        });
        plants_.visit_owners(layer.id, bounds, [&](std::size_t at, scene_dependency_key owner) {
            if (is_floor(owner) || (queries != nullptr && !is_new(queries->layer_owners, at)))
                return;
            found.push_back(owner);
            if (const auto* needs = plants_.support_of(layer.id, owner))
                found.insert(found.end(), needs->dependencies.begin(), needs->dependencies.end());
        });
        for (std::size_t at = 0; at < layer.masks.size(); ++at) {
            const auto& mask = layer.masks[at];
            const auto owner = foliage_owner_key(mask.owner);
            const auto door =
                mask.kind == foliage::clearance_kind::door ? std::optional(layer.door_clearance) : std::nullopt;
            if (!is_floor(owner) || !foliage_proxy(scope, {0, 0, 0, 0, 1}, mask.footprint, door).meets(bounds) ||
                (queries != nullptr && !is_new(queries->layer_owners, plants_.max_layer_owner_rows() + at)))
                continue;
            found.push_back(owner);
            if (const auto row = std::ranges::find(layer.owners, mask.owner, &foliage::owner_support::owner);
                row != layer.owners.end())
                ground(row->support);
            ground(mask.support);
        }
        return found;
    }
    [[nodiscard]] std::optional<space_scope> seat_for(const khaoz::fp::FpScope& scope, const foliage::layer& layer,
                                                      scene_dependency_key owner,
                                                      space_query_limits limits) const override {
        return plants_.seat_for(scope, layer, owner, limits);
    }
    [[nodiscard]] const foliage::layer* described(const foliage::layer& layer,
                                                  const foliage_owner_queries& queries) const override {
        return plants_.described(layer, queries);
    }
    [[nodiscard]] std::size_t placement_rows() const noexcept override { return plants_.placement_rows(); }
    [[nodiscard]] std::size_t max_layer_owner_rows() const noexcept override {
        std::size_t masks = 0;
        if (const auto* foliage = nine_->root()->foliage())
            for (const auto& layer : foliage->layers)
                masks = std::max(masks, layer.masks.size());
        return plants_.max_layer_owner_rows() + masks;
    }
    [[nodiscard]] std::optional<std::size_t> mask_candidates(std::string_view layer,
                                                             foliage_bounds rectangle) const override {
        return plants_.mask_candidates(layer, rectangle);
    }
    [[nodiscard]] std::optional<std::size_t> placement_candidates(foliage_bounds rectangle) const override {
        return plants_.placement_candidates(rectangle);
    }

  private:
    [[nodiscard]] bool is_floor(scene_dependency_key owner) const {
        return owner.kind == "Surface" && floors_.contains(owner.id);
    }

    std::shared_ptr<const scene_generation> nine_;
    const scene_foliage_metadata& plants_;
    /// The floors that a folder keeps in map.json.
    std::set<std::string, std::less<>> floors_;
};

/// Format 9 with that rule.
class scene_with_lone_masks final : public scene_on_ground {
  public:
    explicit scene_with_lone_masks(const both_formats& map)
        : scene_on_ground(map.nine, map.nine->ground()), plants_(map) {}

    const scene_plants& foliage_metadata() const override { return plants_; }

  private:
    plants_with_lone_masks plants_;
};

} // namespace khaoz::worlddata::map::test_folder
