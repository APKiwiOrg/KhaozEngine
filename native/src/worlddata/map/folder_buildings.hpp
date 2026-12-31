#pragma once

#include "effective_authored.hpp"
#include "effective_children.hpp"
#include "folder_areas.hpp"
#include "folder_budget.hpp"
#include "resource_transforms.hpp"
#include "scene_bounds.hpp"
#include "scene_metadata.hpp"
#include "scene_shape_reach.hpp"

#include <map>
#include <memory>
#include <optional>
#include <set>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

/// What a building brings into the world after its own changes, or what a model brings beside itself.
struct standing_parts {
    struct marker {
        std::string id;
        std::string name;
        std::string role;
        std::optional<std::string> archetype;
        bool enabled;
        prefab_vector position;
        effective_transform pose;
    };
    /// A light whose owner stands outside. Its place follows from the pose of the owner.
    struct hanging_light {
        std::string owner;
        effective_transform local;
        prefab_vector position;
        float radius;
    };
    struct standing_floor {
        lattice_frame frame;
        effective_transform pose;
    };

    /// Everything but the hanging lights and the points on floors outside.
    std::optional<scene_box> box;
    std::vector<marker> markers;
    std::vector<hanging_light> lights;
    /// Where each object stands, by its name in the world.
    std::map<std::string, effective_transform, std::less<>> seats;
    /// The floors of the building by their names in the world.
    std::map<std::string, standing_floor, std::less<>> floors;
    /// Points of records on floors of the world or of other buildings.
    floor_points outside;
    std::vector<std::string> models;

    [[nodiscard]] std::uint64_t retained_bytes() const noexcept;
};

[[nodiscard]] scene_box light_box(const prefab_vector& position, float radius, const effective_transform& pose);

/// Lets the code of format 9 say what a building or a model with floors and lights brings. The budget is charged for
/// the text of every prefab and attachment that is read, and keeps the charge for what stays.
class folder_buildings {
  public:
    explicit folder_buildings(std::shared_ptr<const verified_assets> assets);

    [[nodiscard]] standing_parts building(const prefab_instance& instance, folder_budget& budget);
    /// The pose is the one of the object, and the attachments are those that no longer come from its model.
    [[nodiscard]] scene_box object(const prefab_placement& object, const effective_transform& pose,
                                   std::span<const prefab_attachment_transfer> attachments, folder_budget& budget);
    /// The same for an object whose model brings floors or lights, with all its parts.
    [[nodiscard]] standing_parts object_parts(const prefab_placement& object, const effective_transform& pose,
                                              std::span<const prefab_attachment_transfer> attachments);
    [[nodiscard]] const verified_assets& assets() const noexcept { return *assets_; }

  private:
    class observer;

    [[nodiscard]] standing_parts collect(effective_authored_rows rows);
    [[nodiscard]] std::size_t text_of(std::string_view resource) const noexcept;

    std::shared_ptr<const verified_assets> assets_;
    std::shared_ptr<effective_layout_cache> layouts_;
    scene_shape_reach shapes_;
    scene_scan scan_;
    /// The prefabs whose layout the cache holds.
    std::set<std::string, std::less<>> known_;
};

} // namespace khaoz::worlddata::map
