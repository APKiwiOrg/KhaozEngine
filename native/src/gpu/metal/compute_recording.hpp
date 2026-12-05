#pragma once

#include "compute_pipeline.hpp"

namespace khaoz::metal {

class device;
struct recording;

class compute_recording {
  public:
    ~compute_recording() { close(); }

    void close() noexcept;
    void bind_pipeline(std::shared_ptr<const compute_pipeline> pipeline);
    void bind_set(uint32_t slot, set_binding set);
    void require_pipeline() const;
    void dispatch(device& device, recording& work, const gpu::dispatch_groups& groups);

  private:
    friend class compute_recording_test_access;

    std::vector<buffer_use> prepare_buffers(uniform_segment segment) const;
    void emit_arguments(uint32_t segment) const;

    NS::SharedPtr<MTL::ComputeCommandEncoder> encoder_;
    std::shared_ptr<const compute_pipeline> pipeline_;
    std::array<set_binding, set_limit> sets_;
    bool pipeline_dirty_{true};
    bool arguments_dirty_{true};
};

} // namespace khaoz::metal
