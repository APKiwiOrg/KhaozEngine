#pragma once

#include "point_shadow_casters.hpp"
#include "point_shadow_slots.hpp"

#include <vector>

namespace khaoz::render {

struct point_shadow_history {
    point_shadow_slots slots;
    uint64_t frame{};
    uint32_t static_requests{};
    uint32_t transient_demand{};
    bool layout_pending{};
};

struct point_shadow_row {
    std::size_t request;
    uint32_t row;
    point_caster_layer layer;
    bool transient{};
    bool skins{};
};

class point_shadow_schedule {
  public:
    // The skinned lights are the packet indices of the lights that see a casting skin, in any order.
    void prepare(const point_shadow_history& current, const khaoz_render_frame_view& view,
                 const khaoz_render_point_shadow_settings& settings, std::span<const point_shadow_source> sources,
                 point_shadow_casters& casters, uint32_t transient_rows, std::span<const uint32_t> skinned_lights = {});
    void finish(bool draw_rows = true) noexcept;
    [[nodiscard]] const auto& history() const noexcept { return history_; }
    [[nodiscard]] const auto& requests() const noexcept { return requests_; }
    [[nodiscard]] const auto& rows() const noexcept { return rows_; }
    [[nodiscard]] bool has_receivers() const noexcept { return !requests_.empty() && history_.slots.size() != 0; }

    khaoz_render_point_shadow_diagnostics diagnostics{};

  private:
    void acquire(point_shadow_casters& casters);
    void choose_base(const khaoz_render_point_shadow_settings& settings);
    void choose_transient(uint32_t capacity);
    void prepare_rows();

    point_shadow_history history_;
    std::vector<point_shadow_request> requests_;
    std::vector<point_base_work> work_;
    std::vector<uint8_t> selected_;
    std::vector<std::size_t> base_;
    std::vector<std::size_t> transient_;
    std::vector<point_shadow_row> rows_;
};

} // namespace khaoz::render
