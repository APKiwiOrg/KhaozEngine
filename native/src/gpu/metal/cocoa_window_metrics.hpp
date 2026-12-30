#pragma once

#include "cocoa_fullscreen_entry.hpp"
#include "gpu/presentation/window_host.hpp"

#include <mutex>

namespace khaoz::metal {

class device_activity;

struct cocoa_metrics_snapshot {
    gpu::drawable_pixels pixels;
    uint64_t epoch{};
    bool dirty{};
};

class cocoa_window_metrics {
  public:
    cocoa_window_metrics(void* view, gpu::drawable_pixels initial, device_activity&, cocoa_metrics_clock);
    ~cocoa_window_metrics();
    cocoa_window_metrics(const cocoa_window_metrics&) = delete;
    cocoa_window_metrics& operator=(const cocoa_window_metrics&) = delete;

    cocoa_metrics_snapshot snapshot() const;
    void refresh(const gpu::window_lease&);
    void invalidate(bool renew);
    void begin_fullscreen_entry();
    bool finish_fullscreen_entry();
    uint64_t sample_epoch();
    bool publish_if_current(uint64_t epoch, gpu::drawable_pixels);

  private:
    void invalidate_locked(bool renew) noexcept;

    mutable std::mutex mutex_;
    gpu::drawable_pixels pixels_;
    uint64_t epoch_;
    cocoa_fullscreen_entry fullscreen_entry_;
    bool dirty_{};
    void* observer_{};
};

} // namespace khaoz::metal
