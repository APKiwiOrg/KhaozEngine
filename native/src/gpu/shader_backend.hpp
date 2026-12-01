#pragma once

#include "abi.hpp"

#include <array>
#include <span>

namespace khaoz::gpu {

enum class backend_kind : uint8_t { vulkan, metal };

struct shader_program_request {
    std::span<const khaoz_gpu_shader_payload> stages;
    std::span<const khaoz_gpu_shader_binding_v2> bindings;
    std::array<uint32_t, 3> workgroup;
};

class backend_device {
  public:
    virtual ~backend_device() = default;
    virtual backend_kind backend() const noexcept = 0;
    virtual void require_call(khaoz_gpu_handle owner) = 0;

    // Publish the token under the backend lifetime gate and consume borrowed spans before returning.
    virtual khaoz_gpu_handle create_shader_program(khaoz_gpu_handle owner, khaoz_gpu_kind,
                                                   const shader_program_request&) {
        require_call(owner);
        refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "Typed shader creation is unavailable", owner);
    }

  protected:
    backend_device() = default;
    backend_device(const backend_device&) = delete;
    backend_device& operator=(const backend_device&) = delete;
};

} // namespace khaoz::gpu
