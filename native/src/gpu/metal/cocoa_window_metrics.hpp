#pragma once

#include "gpu/presentation/window_host.hpp"

#include <mutex>

namespace khaoz::metal {

class device_activity;

struct cocoa_metrics_snapshot {
    gpu::drawable_pixels pixels;
    uint64_t epoch{};
    uint64_t notified_change_epoch{};
    bool dirty{};
};

class cocoa_window_metrics {
  public:
    cocoa_window_metrics(void* view, gpu::drawable_pixels initial, device_activity&);
    ~cocoa_window_metrics();
    cocoa_window_metrics(const cocoa_window_metrics&) = delete;
    cocoa_window_metrics& operator=(const cocoa_window_metrics&) = delete;

    cocoa_metrics_snapshot snapshot() const;
    void refresh(const gpu::window_lease&);
    void invalidate(bool renew);
    bool publish_if_current(uint64_t epoch, gpu::drawable_pixels);

  private:
    mutable std::mutex mutex_;
    gpu::drawable_pixels pixels_;
    gpu::drawable_pixels notified_pixels_;
    uint64_t epoch_;
    bool dirty_{};
    void* observer_{};
};

} // namespace khaoz::metal
