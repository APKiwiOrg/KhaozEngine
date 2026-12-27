#pragma once

#include "buffer.hpp"

namespace khaoz::metal {

class device;
struct recording;

class uniform_upload {
  public:
    uniform_upload() = default;
    ~uniform_upload() { reset(); }
    uniform_upload(const uniform_upload&) = delete;
    uniform_upload& operator=(const uniform_upload&) = delete;

    void encode(device& owner, recording& work, MTL::Buffer& source, uint64_t source_offset, const buffer_use& target);
    void reset() noexcept;

  private:
    MTL::ComputePipelineState& pipeline_for(MTL::Device& adapter);
    std::atomic<MTL::ComputePipelineState*> pipeline_{};
};

} // namespace khaoz::metal
