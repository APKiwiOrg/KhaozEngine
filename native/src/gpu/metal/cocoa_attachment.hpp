#pragma once

#include "gpu/device_open.hpp"
#include "gpu/presentation/window_host.hpp"

#include <memory>

namespace khaoz::metal {

gpu::cocoa_window_target borrowed_cocoa_target(const gpu::window_host&);

class cocoa_attachment {
  public:
    explicit cocoa_attachment(std::unique_ptr<gpu::window_lease>);
    ~cocoa_attachment();
    cocoa_attachment(const cocoa_attachment&) = delete;
    cocoa_attachment& operator=(const cocoa_attachment&) = delete;

    void* layer() const noexcept { return layer_; }
    bool has_provider_layer() const noexcept { return view_ == nullptr; }
    void restore_host();
    const char* detach_for_close() noexcept;
    void* content_view() const noexcept { return view_; }
    const gpu::window_lease& lease() const noexcept { return *lease_; }

  private:
    cocoa_attachment() = default;

    const char* rollback_operation(bool allow_replacement = false) noexcept;

    std::unique_ptr<gpu::window_lease> lease_;
    void* window_{};
    void* view_{};
    void* layer_{};
    bool installed_{};
    bool wanted_layer_{};
    long redraw_policy_{};
    bool hosting_restore_pending_{};
    bool restore_checked_{};
};

khaoz_gpu_handle admit_cocoa_window(gpu::device_open_options, std::unique_ptr<gpu::window_lease>);

} // namespace khaoz::metal
