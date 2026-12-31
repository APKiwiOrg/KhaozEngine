#pragma once

#include "placement_render_rows.hpp"
#include "placement_roofs.hpp"
#include "window_preparation.hpp"

#include <string>
#include <vector>

namespace khaoz::worlddata::map {

struct window_placement_cell {
    placement_cell_key key;
    placement_domain domain;
    std::size_t first;
    std::size_t count;
    /// Around all members, as each row has it.
    scene_box bounds;
    /// The place of each member, only where the layer is welded.
    std::vector<weld_placement> welds;
    /// Of the part of each member in the merged mesh, only in a cell of roofs.
    std::vector<drawn_stamp> outlines;
    /// Of the merged mesh.
    drawn_stamp stamp;
    std::shared_ptr<const scoped_scene> scene;
    std::optional<placement_roof_product> roofs;
};

struct window_placement_rows {
    scene_acquisition_admission::workspace charge;
    std::shared_ptr<const scoped_scene> scene{};
    std::vector<std::string> layer_ids{};
    std::optional<placement_roof_product> roofs{};
    /// The ordinary rows, then the members of one cell after the other.
    std::vector<placement_render_row> rows{};
    std::vector<window_placement_cell> cells{};
    /// The route of every placement of the scene, in its order. Animated ones have no row.
    std::vector<placement_route> routes{};
};

/// The placements of a window: the routes, one cell for each piece, the rows, and last the roofs of the window itself.
class window_placements final : public window_product {
  public:
    /// The policy is read until the window has ended.
    explicit window_placements(const placement_routing_policy& policy) noexcept;
    ~window_placements() override;

    /// Null until the window is whole.
    [[nodiscard]] const window_placement_rows* rows() const noexcept { return whole() ? rows_.get() : nullptr; }
    /// For a product of the same window whose step comes after the placements.
    [[nodiscard]] std::span<const placement_route> routes() const noexcept {
        return rows_ ? std::span<const placement_route>(rows_->routes) : std::span<const placement_route>{};
    }

  private:
    struct selection;

    [[nodiscard]] bool joins(window_step step) const noexcept override;
    [[nodiscard]] bool advance(window_step step, window_inputs& window) override;
    void discard() noexcept override;

    void select(window_inputs& window);
    void add_cell(window_inputs& window);
    void make_rows(window_inputs& window);
    void evaluate_roofs(window_inputs& window);

    placement_routing_policy policy_;
    std::unique_ptr<selection> selection_;
    std::unique_ptr<window_placement_rows> rows_;
    bool ordinary_roofs_ = false;
};

} // namespace khaoz::worlddata::map
