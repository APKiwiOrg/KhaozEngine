#pragma once

#include "scene_capture_checks.hpp"
#include "scene_foliage_metadata.hpp"

namespace khaoz::worlddata::map {

void require_scene_foliage(const map_root& root, const asset_graph& assets);

class scene_foliage_capture {
  public:
    scene_foliage_capture(const foliage::block* block, const asset_graph& assets, scene_owners& output,
                          scene_scan& scan, scene_foliage_metadata& metadata);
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
    template <typename Row> using layer_rows = std::map<std::size_t, std::vector<const Row*>>;
    using rule_rows = std::map<std::string_view, layer_rows<foliage::rule>, folded_less>;

    struct layer_bounds {
        std::vector<foliage_bounds> owners;
        std::vector<foliage_bounds> masks;
    };

    void add_owner(const fp::FpScope& scope, scene_dependency_key owner, const prefab_placement* placed,
                   const effective_transform& pose);
    void exceptional(scene_dependency_key owner, const effective_transform& pose);

    const foliage::block* block_;
    const asset_graph& assets_;
    scene_owners& output_;
    scene_scan& scan_;
    scene_foliage_metadata& metadata_;
    std::map<std::string_view, rule_rows, ordinal_less> clearance_;
    std::map<scene_dependency_key, layer_rows<foliage::mask>, scene_key_less> masks_;
    std::set<scene_dependency_key, scene_key_less> exceptional_;
    std::vector<layer_bounds> layer_bounds_;
    std::vector<foliage_bounds> floor_bounds_;
    std::vector<foliage_bounds> placement_bounds_;
    std::map<scene_dependency_key, std::size_t, scene_key_less> placement_indices_;
};

} // namespace khaoz::worlddata::map
