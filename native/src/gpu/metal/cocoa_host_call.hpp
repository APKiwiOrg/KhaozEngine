#pragma once

#include <cstdint>

namespace khaoz::metal {

class device_activity;

enum class cocoa_host_operation : uint64_t {
    acquire_drawable = uint64_t{1} << 62u,
    present = uint64_t{1} << 61u,
    update_layer = uint64_t{1} << 60u,
    sample_metrics = uint64_t{1} << 59u,
};

class cocoa_host_call {
  public:
    cocoa_host_call(device_activity&, cocoa_host_operation) noexcept;
    ~cocoa_host_call();
    cocoa_host_call(const cocoa_host_call&) = delete;
    cocoa_host_call& operator=(const cocoa_host_call&) = delete;

    explicit operator bool() const noexcept { return activity_ != nullptr; }

  private:
    device_activity* activity_;
    cocoa_host_operation operation_;
};

} // namespace khaoz::metal
