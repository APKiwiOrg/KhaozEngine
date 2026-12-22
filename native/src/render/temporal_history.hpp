#pragma once

#include "gfx/device.hpp"
#include "temporal_state.hpp"

#include <array>
#include <memory>

namespace khaoz::render {

struct history_extent {
    uint32_t width;
    uint32_t height;
    uint32_t internal_width;
    uint32_t internal_height;
    gfx::token device;
    uint32_t detail;
    bool operator==(const history_extent&) const = default;
};

struct history_slot {
    gfx::owned_handle<gfx::object_kind::texture> color;
    gfx::owned_handle<gfx::object_kind::texture> confidence;
    gfx::owned_handle<gfx::object_kind::texture> depth;
    gfx::owned_handle<gfx::object_kind::framebuffer> resolve;
    gfx::owned_handle<gfx::object_kind::framebuffer> depth_store;
    void abandon() noexcept;
};

class temporal_history {
  public:
    void prepare(gfx::device gpu, const temporal_frame& frame, khaoz_render_temporal_diagnostics& diagnostics);
    [[nodiscard]] const history_slot& read() const { return targets_->slots[read_]; }
    [[nodiscard]] const history_slot& write() const { return targets_->slots[1 - read_]; }
    void abandon() noexcept;

  private:
    struct targets {
        history_extent extent{};
        std::array<history_slot, 2> slots;
        targets(gfx::device gpu, history_extent size);
    };
    std::shared_ptr<targets> targets_;
    int64_t index_{-1};
    uint32_t read_{};
    uint32_t generation_{};
};

} // namespace khaoz::render
