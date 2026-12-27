#pragma once

#include "khaoz/khaoz_render.h"

#include <array>
#include <chrono>
#include <cstddef>
#include <cstdint>

namespace khaoz::render {

enum class timing_group : uint8_t { shadow_depth, model, transparents, post, none };

class recording_timing {
  public:
    explicit recording_timing(bool enabled) noexcept : enabled_(enabled) {}

    void enter(timing_group next) noexcept {
        if (!enabled_ || next == active_)
            return;
        const auto now = clock::now();
        if (active_ != timing_group::none)
            elapsed_[static_cast<std::size_t>(active_)] += now - started_;
        started_ = now;
        active_ = next;
    }

    [[nodiscard]] khaoz_render_pass_timings results() const noexcept {
        return {nanoseconds(timing_group::shadow_depth), nanoseconds(timing_group::model),
                nanoseconds(timing_group::transparents), nanoseconds(timing_group::post)};
    }

  private:
    using clock = std::chrono::steady_clock;

    [[nodiscard]] uint64_t nanoseconds(timing_group group) const noexcept {
        return static_cast<uint64_t>(
            std::chrono::duration_cast<std::chrono::nanoseconds>(elapsed_[static_cast<std::size_t>(group)]).count());
    }

    std::array<clock::duration, static_cast<std::size_t>(timing_group::none)> elapsed_{};
    clock::time_point started_{};
    timing_group active_{timing_group::none};
    bool enabled_;
};

} // namespace khaoz::render
