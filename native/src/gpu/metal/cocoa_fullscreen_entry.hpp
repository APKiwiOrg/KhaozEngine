#pragma once

#include <chrono>
#include <optional>

namespace khaoz::metal {

struct cocoa_metrics_clock {
    std::chrono::steady_clock::time_point (*read)(void*) noexcept = [](void*) noexcept {
        return std::chrono::steady_clock::now();
    };
    void* context{};

    std::chrono::steady_clock::time_point now() const noexcept { return read(context); }
};

class cocoa_fullscreen_entry {
  public:
    explicit cocoa_fullscreen_entry(cocoa_metrics_clock clock) noexcept : clock_(clock) {}

    void begin() noexcept { deadline_ = clock_.now() + std::chrono::seconds{2}; }
    bool active() const noexcept { return deadline_.has_value(); }
    bool expired() const noexcept { return deadline_ && clock_.now() >= *deadline_; }

    bool finish() noexcept {
        const bool was_active = active();
        deadline_.reset();
        return was_active;
    }

  private:
    const cocoa_metrics_clock clock_;
    std::optional<std::chrono::steady_clock::time_point> deadline_;
};

} // namespace khaoz::metal
