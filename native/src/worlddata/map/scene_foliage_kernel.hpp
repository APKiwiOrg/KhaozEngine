#pragma once

#include "effective_product.hpp"
#include "scene_foliage_window.hpp"

#include <set>

namespace khaoz::worlddata::map {

struct foliage_window_witness {
    std::size_t required{};
    std::size_t present{};
    std::size_t known_empty{};
    std::size_t unavailable{};
    std::size_t product_bytes{};
};

struct foliage_paint_target {
    std::string_view id;
    std::vector<plant_paint_region> regions;
    std::string digest;
};

struct foliage_placements {
    std::vector<plant_blocker> blockers;
    std::size_t candidates{};
};

struct foliage_mask_owner {
    const foliage::mask* mask;
    plant_owner owner;
};

struct foliage_masks {
    std::vector<foliage_mask_owner> rows;
    std::size_t candidates{};
};

class effective_annotation_frames;
class scene_foliage_kernel;
using scene_foliage_kernel_result =
    std::variant<std::shared_ptr<const scene_foliage_kernel>, scene_foliage_window_failure>;

class scene_foliage_kernel {
  public:
    [[nodiscard]] std::string_view snapshot_id() const noexcept { return snapshot_; }
    [[nodiscard]] std::string_view input_snapshot_id() const noexcept { return input_snapshot_; }
    [[nodiscard]] std::size_t inventory_bytes() const noexcept { return inventory_bytes_; }
    [[nodiscard]] const foliage_window_witness& witness() const noexcept { return witness_; }

    [[nodiscard]] std::span<const effective_surface> declared_surfaces() const noexcept;
    [[nodiscard]] const scene_foliage_layer* captured_layer(std::string_view layer) const noexcept;
    [[nodiscard]] std::span<const foliage::chunk* const> density_digests(std::string_view layer) const noexcept;
    [[nodiscard]] std::vector<foliage_floor> support_floors_for(const fp::FpScope& scope, const foliage::layer& layer,
                                                                foliage::coord chunk) const;
    [[nodiscard]] std::vector<foliage_paint_target> paint_for(const space_scope& scope) const;
    [[nodiscard]] foliage_placements placements_in(foliage_bounds bounds) const;
    [[nodiscard]] foliage_masks masks_in(const foliage::layer& layer, foliage_bounds bounds) const;
    [[nodiscard]] std::optional<plant_owner> owner_for(const fp::FpScope& scope, const foliage::layer& layer,
                                                       scene_dependency_key key, const plant_limits& limits,
                                                       plant_work& work, plant_dependency_parts* dependencies = nullptr,
                                                       plant_ledger* ledger = nullptr) const;
    [[nodiscard]] plant_status require_chunk(std::string_view layer, foliage::coord key) const noexcept;
    [[nodiscard]] scoped_acquisition_result acquire(space_scope scope) const noexcept;

  private:
    friend scene_foliage_kernel_result build_scene_foliage_kernel(const scene_foliage_window&,
                                                                  std::shared_ptr<const effective_product>,
                                                                  std::shared_ptr<const scene_foliage_result>,
                                                                  foliage_window_witness, std::size_t) noexcept;

    friend class scene_plant_input;

    struct paint_entry {
        std::string_view target;
        plant_paint_region region;
        membership_rect bounds;
        std::string digest;
    };

    struct owner_row {
        effective_transform pose;
        const support_result* support;
    };
    struct mask_index {
        std::vector<const foliage::mask*> masks;
        scene_foliage_index spatial;
        std::map<scene_dependency_key, const foliage::binding*, scene_key_less> bindings;
    };

    void build_clearance_owners(const fp::FpScope& scope, const effective_annotation_frames& frames);
    [[nodiscard]] std::string_view stable_surface_id(std::string_view id) const noexcept;
    [[nodiscard]] std::size_t build_floors(const fp::FpScope& scope, effective_source_input source);

    std::shared_ptr<const scene_generation> generation_;
    std::shared_ptr<const effective_product> product_;
    std::shared_ptr<const scene_foliage_result> foliage_;
    foliage_window_witness witness_;
    std::string input_snapshot_;
    std::string snapshot_;
    std::size_t inventory_bytes_{};
    space_query_limits limits_;
    std::optional<effective_source> retained_source_;
    std::map<std::string_view, std::vector<foliage::coord>, ordinal_less> chunks_;
    std::map<std::string_view, const scene_foliage_layer*, ordinal_less> density_;
    std::vector<plant_blocker> owner_placements_;
    std::vector<std::string_view> owner_ids_;
    std::map<scene_dependency_key, owner_row, scene_key_less> owner_rows_;
    std::map<std::string_view, mask_index, ordinal_less> mask_layers_;
    std::set<std::string_view, ordinal_less> surface_ids_;
    scene_foliage_index owners_;
    std::vector<paint_entry> paint_;
    scene_foliage_index paint_index_;
    scene_foliage_metadata floors_;
};

[[nodiscard]] scene_foliage_kernel_result
build_scene_foliage_kernel(const scene_foliage_window& window, std::shared_ptr<const effective_product> product,
                           std::shared_ptr<const scene_foliage_result> foliage, foliage_window_witness witness,
                           std::size_t prepared_bytes = std::numeric_limits<std::size_t>::max()) noexcept;

} // namespace khaoz::worlddata::map
