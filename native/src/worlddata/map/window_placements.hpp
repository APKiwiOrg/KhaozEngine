#pragma once

#include "map_text.hpp"
#include "placement_render_rows.hpp"
#include "placement_roofs.hpp"
#include "window_preparation.hpp"

#include <set>

namespace khaoz::worlddata::map {

struct window_placement_cell {
    placement_cell_key key;
    placement_domain domain;
    std::size_t first;
    std::size_t count;
    digest256 stamp;
    std::shared_ptr<const scoped_scene> scene;
    std::optional<placement_roof_product> roofs;
};

struct window_placement_rows {
    scene_acquisition_admission::workspace charge;
    std::shared_ptr<const scoped_scene> scene{};
    std::set<std::string, ordinal_less> layer_ids{};
    std::optional<placement_roof_product> roofs{};
    /// The ordinary rows, then the members of one cell after the other.
    std::vector<placement_render_row> rows{};
    std::vector<window_placement_cell> cells{};
};

/// The placements of a window: the routes, one cell for each piece, the rows, and last the roofs of the window itself.
class window_placements final : public window_product {
  public:
    /// The policy is read until the window has ended.
    explicit window_placements(const placement_routing_policy& policy) noexcept;
    ~window_placements() override;

    /// Null until the window is whole.
    [[nodiscard]] const window_placement_rows* rows() const noexcept { return whole() ? rows_.get() : nullptr; }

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
