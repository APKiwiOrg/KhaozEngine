#pragma once

#include "foliage_rule_limit.hpp"
#include "foliage_rule_matches.hpp"

#include "scene_capture_checks.hpp"
#include "scene_foliage_metadata.hpp"

namespace khaoz::worlddata::map {

void require_scene_foliage(const map_root& root, const asset_graph& assets);

/// The clearance rules of every layer, by the model and the tag that they name.
class foliage_rule_index {
  public:
    using layer_rules = std::map<std::size_t, std::vector<const foliage::rule*>>;
    using tagged_rules = std::map<std::string_view, layer_rules, foliage_tag_less>;
    using rows = std::map<std::string_view, tagged_rules, ordinal_less>;

    /// The block outlives this.
    explicit foliage_rule_index(const foliage::block& block);
    [[nodiscard]] const rows& by_model() const noexcept { return rows_; }

  private:
    rows rows_;
};

class scene_foliage_capture {
  public:
    /// The rules are those of the block, unless another index has them. Its layers stand in the same order.
    scene_foliage_capture(const foliage::block* block, const asset_graph& assets, scene_owners& output,
                          scene_scan& scan, scene_foliage_metadata& metadata,
                          std::uint64_t rule_limit = max_foliage_rule_checks,
                          const foliage_rule_index* rules = nullptr);
    void add_floor(std::string_view id, std::uint8_t role, lattice_rect cells, const ground_frame& frame,
                   const effective_transform& pose);
    void add_child(const prefab_child& child, const effective_transform& pose);
    void add_native(scene_dependency_key owner, const effective_transform& pose);
    void publish_rows();
    void finish();

  private:
    using mask_rows = std::map<std::size_t, std::vector<const foliage::mask*>>;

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
    std::optional<foliage_rule_index> own_rules_;
    const foliage_rule_index* rules_;
    std::map<scene_dependency_key, mask_rows, scene_key_less> masks_;
    std::set<scene_dependency_key, scene_key_less> exceptional_;
    std::vector<layer_bounds> layer_bounds_;
    std::vector<foliage_bounds> floor_bounds_;
    std::vector<foliage_bounds> placement_bounds_;
    std::map<scene_dependency_key, std::size_t, scene_key_less> placement_indices_;
    std::uint64_t rule_checks_{};
    std::uint64_t rule_limit_;
};

} // namespace khaoz::worlddata::map
