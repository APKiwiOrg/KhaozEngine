#pragma once

#include "cascade_depth_routes.hpp"
#include "directional_cascade_images.hpp"
#include "skinned_upload.hpp"

namespace khaoz::render {

// The constants of one caster in one cascade. A solid program reads only the first matrix.
struct cascade_skin_slot {
    std::array<float, 16> light_transform{};
    std::array<float, 16> model{};
    std::array<float, 4> render_origin{};
    float noise_scale{};
    float dissolve{};
    float dissolve_complement{};
    float reserved{};
    std::array<float, 24> tail{};
};

static_assert(sizeof(cascade_skin_slot) == cascade_depth_slot_bytes);

// Draws the kept skins that cast. Each goes into every cascade, because a pose can leave the bounds a skin is kept by.
class cascade_skins {
  public:
    explicit cascade_skins(const skinned_upload& posed) : posed_(posed) {}

    void prepare(pass_context& context, const cascade_depth_image& cascades, uint32_t cascade_count);
    void upload_slots(pass_context& context) const;
    // Draws the skins the vertex shader deforms, after the rigid casters of every cascade.
    [[nodiscard]] uint32_t draw_posed(pass_context& context, uint32_t cascade) const;
    void publish() noexcept { buffer_.publish(); }
    void discard() noexcept { buffer_.discard(); }
    void abandon() noexcept { buffer_.abandon(); }

  private:
    void pack(const packed_skins& skins, const cascade_depth_image& cascades, uint32_t cascade_count, bool fused);

    const skinned_upload& posed_;
    staged_buffer buffer_{{sizeof(cascade_skin_slot), 8, gfx::buffer_usage::uniform}};
    std::vector<cascade_skin_slot> slots_;
    uint32_t packed_bytes_{};
    std::array<const frame_pipeline*, caster_kinds> pipelines_{};
    gfx::set_handle slot_set_;
    gfx::set_handle palette_set_;
};

} // namespace khaoz::render
