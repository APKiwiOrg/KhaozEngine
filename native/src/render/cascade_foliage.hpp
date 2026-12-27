#pragma once

#include "asset_store.hpp"
#include "directional_cascade_images.hpp"
#include "frustum_planes.hpp"
#include "staged_buffer.hpp"

#include <array>
#include <cstdint>
#include <map>
#include <vector>

namespace khaoz::render {

class foliage_upload;
struct casting_patch;

// What the vertices of a plant read of one cascade. The camera decides how large a blade is, and so whether wind moves
// it.
struct foliage_cascade_slot {
    std::array<float, 16> light_view_projection{};
    std::array<float, 16> camera_view_projection{};
    std::array<float, 3> render_origin{};
    std::array<float, 29> unread{};
};

static_assert(sizeof(foliage_cascade_slot) == cascade_depth_slot_bytes);

// Draws the casting patches with their wind into the cascades, seen by the camera or not.
class cascade_foliage {
  public:
    explicit cascade_foliage(const foliage_upload& uploads) : uploads_(uploads) {}

    // Wind leaves nothing to compare the atlas by, so plants redraw it while they cast, and once more to lift them off.
    [[nodiscard]] bool redraws() const noexcept;
    void prepare(pass_context& context, const cascade_fits& fits, const cascade_depth_image& cascades);
    void upload_slots(pass_context& context) const;
    // One draw for each patch the cascade reaches, in submission order.
    void draw(pass_context& context, uint32_t cascade);
    void keep_calls(pass_context& context) const;
    void publish() noexcept;
    void discard() noexcept;
    void abandon() noexcept;

  private:
    struct program {
        const frame_pipeline* pipeline{};
        gfx::set_handle cascades;
        gfx::set_handle slots;
    };

    void use_program(pass_context& context, const casting_patch& item);

    const foliage_upload& uploads_;
    staged_buffer buffer_{{sizeof(foliage_cascade_slot), KHAOZ_RENDER_MAX_CASCADES, gfx::buffer_usage::uniform}};
    std::array<foliage_cascade_slot, KHAOZ_RENDER_MAX_CASCADES> image_{};
    std::array<frustum_planes, KHAOZ_RENDER_MAX_CASCADES> volumes_{};
    // The solid program and the one that cuts out, then both for anchored plants. One that nothing draws has no
    // pipeline.
    std::array<program, 4> programs_{};
    std::vector<khaoz_render_foliage_call> calls_;
    std::map<uint64_t, gfx::owned_handle<gfx::object_kind::resource_set>> cutouts_;
    bool casts_{};
    bool holds_{}; // The atlas shows plants.
};

} // namespace khaoz::render
