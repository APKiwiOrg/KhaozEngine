#pragma once

#include "effective_authored.hpp"
#include "effective_children.hpp"
#include "folder_areas.hpp"
#include "folder_budget.hpp"
#include "folder_pages.hpp"
#include "folder_paint_reach.hpp"
#include "resource_transforms.hpp"
#include "scene_bounds.hpp"
#include "scene_metadata.hpp"
#include "scene_shape_reach.hpp"

#include <compare>
#include <cstdint>
#include <functional>
#include <map>
#include <memory>
#include <optional>
#include <set>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::map {

class folder_reach_sources;

/// Who sees each thing once, when its building or its object is spread out for good.
struct folder_reach_observation {
    folder_reach_sources* sources = nullptr;
    square_place home{};
    std::string_view instance{};
};

struct asset_descriptor;

/// The name of a patch with a text of its own.
struct patch_name {
    std::string surface;
    std::int64_t slot_x;
    std::int64_t slot_z;

    auto operator<=>(const patch_name&) const = default;
};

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
    /// A name that something in here holds and that nothing in here has.
    struct outside_name {
        thing_kind kind;
        std::string id;
        std::optional<patch_name> patch;
        /// Whether a strip or a portal follows it as one of its chains.
        bool chain;
    };

    struct paint {
        std::string target;
        std::optional<paint_search> search;
    };

    /// The box before adding hanging lights, outside points and the margin of paint.
    std::optional<scene_box> box;
    std::vector<marker> markers;
    std::vector<hanging_light> lights;
    std::vector<paint> paints;
    /// Points of records on floors of the world or of other buildings.
    floor_points outside;
    /// Each once, in the ordinal order of the ids for each kind.
    std::vector<outside_name> names;
    std::vector<std::string> models;

    [[nodiscard]] std::uint64_t retained_bytes() const noexcept;
};

/// What another thing can ask for inside of a building or of what a model brings, by the names in the world.
struct inner_parts {
    struct floor {
        lattice_frame frame;
        effective_transform pose;
    };
    struct chain {
        patch_name patch;
        /// The row that the chain would have if it stood alone.
        std::string row;
        floor_points points;
    };

    /// Where each object stands.
    std::map<std::string, effective_transform, std::less<>> seats;
    std::map<std::string, floor, std::less<>> floors;
    std::map<std::string, chain, std::less<>> chains;
};
using inner_work = std::function<void(const inner_parts&)>;

[[nodiscard]] scene_box light_box(const prefab_vector& position, float radius, const effective_transform& pose);

/// Where the things outside stand that a building or an object follows.
struct outside_places {
    struct standing_floor {
        lattice_frame frame;
        std::optional<effective_transform> pose;
    };
    /// Nothing for a floor that nobody has.
    std::function<std::optional<standing_floor>(std::string_view)> floor;
    /// The points of a chain, or nothing when nobody has it in that patch.
    std::function<const floor_points*(const standing_parts::outside_name&)> chain;
    /// The pose of an object that owns a light.
    std::function<effective_transform(std::string_view)> seat;
};

/// The box of a building or of an object with all that it follows outside. Nothing when nothing of it has a box.
[[nodiscard]] std::optional<scene_box> whole_box(const fp::FpScope& scope, const standing_parts& parts,
                                                 const outside_places& places);
struct searched_thing {
    std::optional<scene_box> box;
    /// Whether paint in it or a floor under that paint is turned, so that its rows have the mark.
    bool turned = false;
};
/// The box of its rows, which also has the margin in which a window searches the floors that it paints.
[[nodiscard]] searched_thing searched_box(const fp::FpScope& scope, const standing_parts& parts,
                                          const outside_places& places);

/// Lets the code of format 9 say what a building or a model with floors and lights brings. The budget is charged for
/// the text of every prefab and attachment that is read, and keeps the charge for what stays.
class folder_buildings {
  public:
    explicit folder_buildings(std::shared_ptr<const verified_assets> assets);

    [[nodiscard]] standing_parts building(const prefab_instance& instance, folder_budget& budget,
                                          folder_reach_observation reach = {});
    /// Lets the work look at what a building has inside, as long as it runs.
    void look_inside(const prefab_instance& instance, folder_budget& budget, const inner_work& work);

    /// An object where it stands, without the parts of its model that it no longer takes from there.
    struct standing_object {
        const prefab_placement& row;
        const effective_transform& pose;
        std::span<const prefab_attachment_transfer> attachments;
    };
    [[nodiscard]] scene_box object(const standing_object& object, folder_budget& budget,
                                   folder_reach_observation reach = {});
    /// The same for an object whose model names something in the world, with all its parts.
    [[nodiscard]] standing_parts object_parts(const standing_object& object, folder_budget& budget,
                                              folder_reach_observation reach = {});
    void look_inside(const standing_object& object, folder_budget& budget, const inner_work& work);
    /// Whether any model has a support that names something in the world, and whether this one has.
    [[nodiscard]] bool any_model_needs_parts() const noexcept { return any_parts_; }
    [[nodiscard]] bool model_needs_parts(std::string_view asset) const noexcept;
    [[nodiscard]] const verified_assets& assets() const noexcept { return *assets_; }
    /// The charge while the parts of an object are read.
    [[nodiscard]] std::uint64_t model_room(const prefab_placement& object) const;
    /// The charge while a building is read. The models that it brings count too, because their floors and lights become
    /// children of it.
    [[nodiscard]] std::uint64_t building_room(const prefab_instance& instance) const;

  private:
    class observer;

    void collect(effective_authored_rows rows, observer& seen);
    void collect(const prefab_instance& instance, folder_budget& budget, observer& seen);
    void collect(const standing_object& object, observer& seen);
    /// Nothing for an object without a model.
    [[nodiscard]] const asset_descriptor* model_of(const prefab_placement& object) const;
    /// The support and the lights of a model. Nothing without one.
    [[nodiscard]] std::size_t files_of(const asset_descriptor* model) const noexcept;
    [[nodiscard]] bool support_needs_parts(const asset_descriptor& model) const noexcept;
    [[nodiscard]] std::size_t text_of(std::string_view resource) const noexcept;

    std::shared_ptr<const verified_assets> assets_;
    std::shared_ptr<effective_layout_cache> layouts_;
    scene_shape_reach shapes_;
    scene_scan scan_;
    /// The prefabs whose layout the cache holds.
    std::set<std::string, std::less<>> known_;
    /// Whether any model names something in the world.
    bool any_parts_;
};

} // namespace khaoz::worlddata::map
