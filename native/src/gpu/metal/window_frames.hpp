#pragma once

#include "cocoa_frame_drawable.hpp"
#include "timeline.hpp"

#include <Metal/Metal.hpp>

namespace khaoz::metal {

class device;
struct framebuffer;
struct recording;

struct withdrawn_frame {
    NS::SharedPtr<MTL::Drawable> drawable;
    std::shared_ptr<const framebuffer> target;
};

struct render_receipt {
    uint64_t value{};
    std::shared_ptr<completion_signal> completion;
};

struct present_receipt {
    uint64_t sequence{};
    uint64_t drawable_id{};
    render_receipt writer;
    completion_signal buffer_completed;
    std::atomic_uint64_t reported_drawable_id{};
    std::atomic<double> presented_time{};
    std::atomic_bool presented_callback{};
};

class window_frames {
  public:
    window_frames(std::unique_ptr<gpu::window_lease>, MTL::Device&, gpu::device_open_options, cocoa_frame_policy);
    void publish(khaoz_gpu_handle owner);
    void restore_host() { attachment_.restore_host(); }

    khaoz_gpu_handle framebuffer_token() const noexcept { return snapshot_.framebuffer; }
    bool is_framebuffer(khaoz_gpu_handle id) const noexcept { return id == framebuffer_token(); }
    bool split_enabled() const noexcept { return policy_.split; }
    bool has_drawable() const noexcept { return static_cast<bool>(drawable_); }
    bool has_writer() const noexcept { return writer_.value != 0; }
    uint64_t sequence() const noexcept { return snapshot_.sequence; }
    khaoz_gpu_presentation_snapshot snapshot() const noexcept { return snapshot_; }
    std::shared_ptr<const present_receipt> latest_present() const noexcept { return latest_present_; }

    std::shared_ptr<const framebuffer> bind_target(const recording&) const noexcept;
    void acquire(device&, recording&, khaoz_gpu_handle owner);
    void require_current(const recording&) const;
    void accept_writer(render_receipt writer) noexcept;
    void decorate_present_buffer(NS::SharedPtr<MTL::CommandBuffer>& commands) const;
    withdrawn_frame withdraw();
    void describe_present(present_receipt&) const;
    void publish_present(std::shared_ptr<present_receipt>);

  private:
    cocoa_attachment attachment_;
    const cocoa_frame_policy policy_;
    khaoz_gpu_presentation_snapshot snapshot_{};
    std::shared_ptr<framebuffer> metadata_;
    std::shared_ptr<const framebuffer> target_;
    NS::SharedPtr<MTL::Drawable> drawable_;
    uint64_t drawable_id_{};
    bool host_available_{};
    render_receipt writer_;
    std::shared_ptr<present_receipt> latest_present_;
};

} // namespace khaoz::metal
