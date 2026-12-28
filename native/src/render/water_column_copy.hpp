#pragma once

#include "recording_pass.hpp"

namespace khaoz::render {

inline constexpr recording_target water_column_color{std::string_view{"water.column-color"}};

// The scene color as it stood before the first water draw. Only a frame that copied it has one.
[[nodiscard]] gfx::texture_handle copied_scene_color(const pass_context& context);

// Lets a look that lights the water column read the bed behind it, while the water blends over the same color target.
class water_column_copy final : public recording_pass {
  public:
    water_column_copy() : recording_pass(recording_slot::after_opaque, timing_group::transparents) {}

    [[nodiscard]] pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void abandon() noexcept override {}
};

} // namespace khaoz::render
