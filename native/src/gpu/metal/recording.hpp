#pragma once

#include "compute_recording.hpp"
#include "render_recording.hpp"
#include "timestamps.hpp"

#include <vector>

namespace khaoz::metal {

class command_slots {
  public:
    static constexpr uint32_t limit = 64;
    void acquire(khaoz_gpu_handle list);
    void release() noexcept { used_.fetch_sub(1); }

  private:
    std::atomic_uint32_t used_{};
};

class command_slot {
  public:
    command_slot(std::shared_ptr<command_slots> slots, khaoz_gpu_handle list);
    ~command_slot() { release(); }
    command_slot(const command_slot&) = delete;
    command_slot& operator=(const command_slot&) = delete;

    void release() noexcept;

  private:
    std::shared_ptr<command_slots> slots_;
};

struct texture_upload {
    std::shared_ptr<texture> target;
    NS::SharedPtr<MTL::Buffer> staging;
};

struct recording {
    recording(MTL::CommandQueue& queue, const std::shared_ptr<command_slots>& slots, khaoz_gpu_handle list,
              bool retains_resources);
    void copy(MTL::Buffer& source, uint64_t source_offset, MTL::Buffer& target, byte_range window);

    NS::SharedPtr<MTL::BlitCommandEncoder> open_blit();
    void close_encoders() noexcept;
    void finish();

    std::shared_ptr<command_slot> slot;
    std::vector<texture_upload> uploads;
    NS::SharedPtr<MTL::CommandBuffer> commands;
    std::vector<buffer_use> uses;
    render_recording render;
    compute_recording compute;
    std::shared_ptr<timestamp_recording> timestamps;
    uint32_t segment{};
    bool tracks_segment{true};
    bool sealed{};
};

struct command_list {
    std::unique_ptr<recording> work;
    uint64_t recording_id{};
    recording& require_recording(khaoz_gpu_handle id) const;
    void require_seal(khaoz_gpu_handle id) const;
};

struct fence {
    std::atomic_uint64_t target{};
};

} // namespace khaoz::metal
