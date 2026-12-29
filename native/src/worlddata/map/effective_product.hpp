#pragma once

#include "effective_context.hpp"
#include "effective_marker_resolution.hpp"
#include "effective_roofs.hpp"
#include "paint_regions.hpp"
#include "plant_chunk_view.hpp"
#include "roof_evaluation.hpp"

#include <cstddef>
#include <limits>

namespace khaoz::worlddata::map {

struct effective_product_request {
    std::shared_ptr<const map_lease> native;
    space_query_limits limits;
    bool authored_water_present = false;
    std::size_t prepared_bytes = std::numeric_limits<std::size_t>::max();
    std::optional<std::span<const std::size_t>> native_rows{};
    paint_face_work* scene_faces = nullptr;
    scene_surface_admission* admission = nullptr;
};

class effective_product;
using effective_product_result =
    std::variant<std::shared_ptr<const effective_product>, refusal, findings_refusal, paint_capacity_refusal>;

class effective_product {
  public:
    [[nodiscard]] const effective_context& context() const noexcept { return *context_; }
    [[nodiscard]] const effective_product_source& source() const noexcept { return source_; }
    [[nodiscard]] const effective_annotation_geometry& annotations() const noexcept { return annotations_; }
    [[nodiscard]] const effective_marker_resolution& markers() const noexcept { return markers_; }
    [[nodiscard]] const effective_seats& seating() const noexcept { return seating_; }
    [[nodiscard]] std::span<const standalone_transform> transforms() const noexcept {
        return seating_.supports.empty() ? std::span(context_->enumeration().transforms)
                                         : std::span(seating_.seated_transforms);
    }
    [[nodiscard]] std::string_view annotation_digest() const noexcept { return annotation_digest_; }
    [[nodiscard]] const effective_roof_intent& building_intent() const noexcept { return roof_; }
    [[nodiscard]] roof_resources roofs() const noexcept { return {context_->source().digest, roof_.view()}; }
    [[nodiscard]] std::span<const paint_region_set> paint_regions() const noexcept { return paint_; }
    [[nodiscard]] std::span<const plant_paint_region> plant_paint_regions() const noexcept { return plant_paint_; }
    [[nodiscard]] std::span<const plant_blocker> plant_blockers() const noexcept { return plant_blockers_; }
    /// The supplied view and this product both outlive the result.
    [[nodiscard]] map_effective_view bind_building_intent(map_effective_view view) const noexcept;

  private:
    friend effective_product_result build_effective_product(std::shared_ptr<const effective_context>,
                                                            const effective_product_request&) noexcept;
    effective_product(std::shared_ptr<const effective_context> context, effective_product_source source) noexcept
        : context_(std::move(context)), source_(std::move(source)) {}
    void prepare_membership_and_plants();

    std::shared_ptr<const effective_context> context_;
    effective_product_source source_;
    effective_seats seating_;
    effective_annotation_geometry annotations_;
    effective_marker_resolution markers_;
    effective_roof_intent roof_;
    std::string annotation_digest_;
    std::vector<paint_region_set> paint_;
    std::vector<std::string_view> roof_ids_;
    std::vector<std::string_view> group_ids_;
    std::vector<std::vector<std::string_view>> link_groups_;
    std::vector<space_roof_link> links_;
    std::vector<std::vector<exact_xz>> plant_polygons_;
    std::vector<plant_paint_region> plant_paint_;
    std::vector<plant_blocker> plant_blockers_;
};

/// Seats against an immutable initial source and publishes one validated effective product.
[[nodiscard]] effective_product_result build_effective_product(std::shared_ptr<const effective_context> initial,
                                                               const effective_product_request& request = {}) noexcept;

} // namespace khaoz::worlddata::map
