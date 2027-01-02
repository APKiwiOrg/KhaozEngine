#pragma once

#include "effective_children.hpp"
#include "scene_capture_checks.hpp"
#include "scene_observer.hpp"

namespace khaoz::worlddata::map {

class scene_foliage_capture;
class scene_paint_catalog;

/// The rows beside the objects out of which owners are made, of a whole map or of a part of it. The rows outlive this.
struct scene_owner_lists {
    std::span<const standalone_transform> transforms;
    std::span<const prefab_attachment_transfer> attachments;
    std::span<const prefab_instance> instances;
    std::span<const prefab_light> lights;
    std::span<const prefab_marker> markers;
    std::span<const prefab_reference> roofs;
    std::span<const prefab_roof_link> roof_links;
    std::span<const prefab_roof_group> roof_groups;
    std::span<const prefab_storey> storeys;
    std::span<const water_medium> water_media;
    std::span<const water_body> water_bodies;
    /// Tells which floors are ground of the map. Null for a part of a map, which knows only its own.
    const map_lease* ground = nullptr;
    /// No object has a higher number.
    std::int64_t high_water = 0;
};

[[nodiscard]] scene_owner_lists owner_lists_of(const map_lease& lease);

class scene_owner_capture {
  public:
    /// A light that stands where an object stands.
    struct owned_light {
        scene_dependency_key key;
        std::string_view placement;
        prefab_light light;
        /// How a building hangs it on the object. Nothing for a light that stands right there.
        std::optional<effective_transform> local;
        /// The transform of its own, which goes before its object.
        std::optional<effective_transform> moved;
    };
    /// What only the rest of the map can answer.
    struct loose_ends {
        /// Lights whose object stands elsewhere. Their rows have no box yet.
        std::vector<owned_light> lights;
        /// The names by which the map and its buildings say what is a roof.
        std::vector<std::string_view> roofs;
    };

    /// Without a world the output keeps every row without a box that has none of its own. Somebody else can share the
    /// layouts.
    scene_owner_capture(std::shared_ptr<const map_root> root, const scene_owner_lists& lists,
                        std::shared_ptr<const verified_assets> assets, std::string_view digest,
                        std::optional<scene_box> world, scene_owners& output, scene_scan& scan,
                        scene_foliage_capture& foliage, const scene_observer& observer,
                        std::shared_ptr<effective_layout_cache> layouts = {});
    void capture_paint(scene_paint_catalog& paint) noexcept { paint_ = &paint; }
    void add_placement(prefab_placement value, map_tile_coord storage);
    /// Checks the whole document and adds everything but the objects, for a whole map.
    void add_globals(const scene_owners::record_places& records);
    /// The same for a part of a map that is checked already.
    [[nodiscard]] loose_ends add_part();
    [[nodiscard]] effective_transform native_pose(scene_dependency_key name) const noexcept;
    /// The box of a light whose object stands here.
    [[nodiscard]] static scene_box light_bounds(const owned_light& light, const effective_transform& object);

  private:
    class owner_rows;

    void add_rows();
    void add_instance(const prefab_instance& instance);
    void capture_rows(std::string_view id, scene_owner& owner);
    void add_light(const owned_light& light);
    /// Gives each light that it cannot place to the work.
    template <typename Missing> void patch_lights(const Missing& missing);
    void place_footprints();
    [[nodiscard]] prefab_placement own_placement(prefab_placement value);

    std::shared_ptr<const map_root> root_;
    scene_owner_lists lists_;
    std::shared_ptr<const verified_assets> assets_;
    std::string_view digest_;
    std::optional<scene_box> world_;
    scene_owners& output_;
    scene_scan& scan_;
    scene_foliage_capture& foliage_;
    const scene_observer& observer_;
    scene_shape_reach shapes_;
    std::shared_ptr<const prefab_document::prefab_base_cache> bases_;
    std::shared_ptr<effective_layout_cache> layouts_;
    std::map<scene_dependency_key, const standalone_transform*, scene_key_less> native_poses_;
    std::map<std::string_view, std::vector<const standalone_transform*>, ordinal_less> poses_by_owner_;
    std::map<std::string_view, std::vector<const prefab_attachment_transfer*>, ordinal_less> attachments_;
    std::vector<owned_light> lights_;
    // Floors of buildings whose cells differ from the usual ones.
    std::map<std::string_view, ground_frame, ordinal_less> frames_;
    scene_roof_names roof_names_;
    std::set<std::string_view, ordinal_less> placements_;
    std::set<std::int64_t> numeric_;
    std::uint64_t media_bytes_ = 0;
    scene_paint_catalog* paint_ = nullptr;
};

} // namespace khaoz::worlddata::map
