#pragma once

#include "compute_recording.hpp"
#include "render_recording.hpp"
#include "timestamps.hpp"
#include "window_trace.hpp"

#include <list>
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

struct submission;
using submissions = std::list<std::shared_ptr<submission>>;

struct segment_reservation {
    submissions prefixes;
};

struct recording {
  private:
    device& owner_;
    window_trace::buffer_ticket trace_buffer_;

  public:
    recording(device& owner, const std::shared_ptr<command_slots>& slots, khaoz_gpu_handle list);
    void allocate(MTL::CommandQueue&, window_trace::buffer_ticket, bool retains_resources);
    MTL::CommandBuffer& buffer();
    void swap_buffer(recording& other) noexcept;
    void reserve_uses(std::size_t count);
    void copy(MTL::Buffer& source, uint64_t source_offset, MTL::Buffer& target, byte_range window);

    NS::SharedPtr<MTL::BlitCommandEncoder> open_blit();
    void close_encoders() noexcept;
    void finish();

    const khaoz_gpu_handle command_id;
    std::shared_ptr<command_slot> slot;
    std::vector<texture_upload> uploads;
    NS::SharedPtr<MTL::CommandBuffer> commands;
    std::vector<buffer_use> uses;
    render_recording render;
    compute_recording compute;
    std::shared_ptr<timestamp_recording> timestamps;
    std::shared_ptr<segment_reservation> reservation;
    std::shared_ptr<const framebuffer> window_target;
    uint64_t swapchain_binding_sequence{};
    uint64_t frame_sequence{};
    uint64_t frame_drawable_id{};
    uint32_t segment{};
    bool encoded{};
    bool split_prefix{};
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
