#pragma once

#include "effective_children.hpp"
#include "scene_capture_checks.hpp"

namespace khaoz::worlddata::map {

class scene_foliage_capture;
class scene_paint_catalog;

class scene_owner_capture {
  public:
    scene_owner_capture(std::shared_ptr<const map_root> root, std::shared_ptr<const verified_assets> assets,
                        const map_lease& lease, std::string_view digest, scene_box world, scene_owners& output,
                        scene_scan& scan, scene_foliage_capture& foliage);
    void capture_paint(scene_paint_catalog& paint) noexcept { paint_ = &paint; }
    void add_placement(prefab_placement value, map_tile_coord storage);
    void add_globals(const scene_owners::record_places& records);
    [[nodiscard]] effective_transform native_pose(scene_dependency_key name) const noexcept;

  private:
    struct external_light {
        scene_dependency_key key;
        std::string_view placement;
        effective_transform local;
        prefab_light light;
        bool authored;
    };
    class owner_rows;

    void add_instance(const prefab_instance& instance);
    void capture_rows(std::string_view id, scene_owner& owner);
    void patch_lights();
    void place_footprints();
    [[nodiscard]] prefab_placement own_placement(prefab_placement value);

    std::shared_ptr<const map_root> root_;
    std::shared_ptr<const verified_assets> assets_;
    const map_lease& lease_;
    std::string_view digest_;
    scene_box world_;
    scene_owners& output_;
    scene_scan& scan_;
    scene_foliage_capture& foliage_;
    scene_shape_reach shapes_;
    std::shared_ptr<const prefab_document::prefab_base_cache> bases_;
    std::shared_ptr<effective_layout_cache> layouts_;
    std::map<scene_dependency_key, const standalone_transform*, scene_key_less> native_poses_;
    std::map<std::string_view, std::vector<const standalone_transform*>, ordinal_less> poses_by_owner_;
    std::map<std::string_view, std::vector<const prefab_attachment_transfer*>, ordinal_less> attachments_;
    std::vector<external_light> lights_;
    // Floors of buildings whose cells differ from the usual ones.
    std::map<std::string_view, ground_frame, ordinal_less> frames_;
    scene_roof_names roof_names_;
    std::set<std::string_view, ordinal_less> placements_;
    std::set<std::int64_t> numeric_;
    std::int64_t high_water_ = 0;
    std::uint64_t media_bytes_ = 0;
    scene_paint_catalog* paint_ = nullptr;
};

} // namespace khaoz::worlddata::map
