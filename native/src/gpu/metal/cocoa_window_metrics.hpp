#pragma once

#include "gpu/presentation/window_host.hpp"

#include <mutex>

namespace khaoz::metal {

class device_activity;

class cocoa_window_metrics {
  public:
    cocoa_window_metrics(void* view, gpu::drawable_pixels initial, device_activity&);
    ~cocoa_window_metrics();
    cocoa_window_metrics(const cocoa_window_metrics&) = delete;
    cocoa_window_metrics& operator=(const cocoa_window_metrics&) = delete;

    gpu::drawable_pixels snapshot() const;
    void refresh(const gpu::window_lease&);
    void publish(gpu::drawable_pixels, bool renew);

  private:
    mutable std::mutex mutex_;
    gpu::drawable_pixels pixels_;
    void* observer_{};
};

} // namespace khaoz::metal
