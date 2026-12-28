#pragma once

#include "scene_capture_checks.hpp"

namespace khaoz::worlddata::map {

void require_scene_foliage(const map_root& root, const asset_graph& assets);

class scene_foliage_capture {
  public:
    scene_foliage_capture(const foliage::block* block, const asset_graph& assets, scene_owners& output,
                          scene_scan& scan);
    void add_floor(std::string_view id, std::uint8_t role, lattice_rect cells, const ground_frame& frame,
                   const effective_transform& pose);
    void add_child(const prefab_child& child, const effective_transform& pose);
    void add_native(scene_dependency_key owner, const effective_transform& pose);
    void publish_rows();
    void finish();

  private:
    struct folded_less {
        bool operator()(std::string_view left, std::string_view right) const;
    };
    using layer_rows = std::set<std::size_t>;
    using rule_rows = std::map<std::string_view, layer_rows, folded_less>;
    using mask_rows = std::map<std::size_t, std::size_t>;

    void add_owner(scene_dependency_key owner, const prefab_placement* placed);
    void exceptional(scene_dependency_key owner);

    const foliage::block* block_;
    const asset_graph& assets_;
    scene_owners& output_;
    scene_scan& scan_;
    std::map<std::string_view, rule_rows, ordinal_less> clearance_;
    std::map<scene_dependency_key, mask_rows, scene_key_less> masks_;
    std::set<scene_dependency_key, scene_key_less> exceptional_;
    std::set<scene_dependency_key, scene_key_less> captured_poses_;
};

} // namespace khaoz::worlddata::map
