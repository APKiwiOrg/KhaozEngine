#include "window_frames.hpp"

#include "device.hpp"

#include <algorithm>

namespace khaoz::metal {
namespace {

std::shared_ptr<framebuffer> frame_target(gpu::drawable_pixels pixels, NS::SharedPtr<MTL::Texture> image) {
    khaoz_gpu_texture_desc desc{};
    desc.width = pixels.width;
    desc.height = pixels.height;
    desc.mip_levels = desc.array_layers = desc.sample_count = 1;
    desc.format = KHAOZ_GPU_FORMAT_BGRA8_UNORM;
    desc.usage = KHAOZ_GPU_TEXTURE_RENDER_TARGET;
    auto result = std::make_shared<framebuffer>();
    result->width = pixels.width;
    result->height = pixels.height;
    result->samples = 1;
    result->presentation_metadata = !image;
    result->colors.push_back(std::make_shared<texture>(desc, std::move(image)));
    return result;
}

[[noreturn]] void unavailable(khaoz_gpu_handle framebuffer) {
    gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_FRAME_UNAVAILABLE,
                "The Metal presentation framebuffer has no drawable", framebuffer);
}

} // namespace

window_frames::window_frames(std::unique_ptr<gpu::window_lease> lease, MTL::Device& adapter,
                             gpu::device_open_options options, cocoa_frame_policy policy)
    : attachment_(std::move(lease)), policy_(policy) {
    try {
        auto pixels = attachment_.pixels();
        host_available_ = pixels.available;
        pixels.width = std::max(1u, pixels.width);
        pixels.height = std::max(1u, pixels.height);
        if (pixels.width > texture_extent_limit || pixels.height > texture_extent_limit)
            gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                        "The Cocoa drawable extent exceeds the Metal texture limit");
        metadata_ = frame_target(pixels, {});
        const auto extent =
            !attachment_.has_provider_layer() || policy_.fixture_owns_extent ? std::optional{pixels} : std::nullopt;
        configure_cocoa_drawable_layer(attachment_.layer(), adapter, extent, options.frames_in_flight,
                                       options.window_vsync, policy_.framebuffer_only);
        snapshot_.size = sizeof(snapshot_);
        snapshot_.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        snapshot_.width = pixels.width;
        snapshot_.height = pixels.height;
        snapshot_.format = KHAOZ_GPU_FORMAT_BGRA8_UNORM;
        snapshot_.sequence = 1;
        snapshot_.generation = 1;
        if (options.window_vsync)
            snapshot_.flags = KHAOZ_GPU_PRESENTATION_VSYNC;
    } catch (...) {
        attachment_.restore_host();
        throw;
    }
}

void window_frames::publish(khaoz_gpu_handle owner) {
    snapshot_.framebuffer = gpu::registry().add(owner, KHAOZ_GPU_KIND_FRAMEBUFFER, metadata_);
}

std::shared_ptr<const framebuffer> window_frames::bind_target(const recording& work) const noexcept {
    return work.window_target ? work.window_target : metadata_;
}

void window_frames::require_current(const recording& work) const {
    if (work.frame_sequence == 0 || work.frame_sequence == sequence())
        return;
    khaoz_gpu_refusal details{};
    details.reason = KHAOZ_GPU_REASON_WINDOW_FRAME_STALE;
    details.subject = work.command_id;
    details.dynamic_offset.ring_base = work.frame_sequence;
    details.limit = sequence();
    throw gpu::refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The Metal recording refers to an earlier frame"};
}

void window_frames::acquire(device& device, recording& work) {
    {
        const std::lock_guard lock(device.state());
        require_current(work);
        if (work.frame_sequence != 0)
            return;
        if (target_) {
            work.frame_sequence = sequence();
            work.window_target = target_;
            work.frame_drawable_id = drawable_id_;
            return;
        }
        if (!host_available_ || acquiring_thread_ != std::thread::id{})
            unavailable(framebuffer_token());
        acquiring_thread_ = std::this_thread::get_id();
    }
    try {
        auto acquired = next_cocoa_drawable(attachment_.layer());
        device.route().require_live();
        if (!acquired.texture || acquired.texture->width() != snapshot_.width ||
            acquired.texture->height() != snapshot_.height ||
            acquired.texture->pixelFormat() != MTL::PixelFormatBGRA8Unorm)
            unavailable(framebuffer_token());
        const auto id = acquired.drawable->drawableID();
        auto target = frame_target({snapshot_.width, snapshot_.height, true, 0}, std::move(acquired.texture));
        const std::lock_guard lock(device.state());
        drawable_ = std::move(acquired.drawable);
        drawable_id_ = id;
        target_ = std::move(target);
        ++snapshot_.acquisitions;
        snapshot_.flags |= KHAOZ_GPU_PRESENTATION_DRAWABLE;
        work.frame_sequence = sequence();
        work.window_target = target_;
        work.frame_drawable_id = drawable_id_;
        acquiring_thread_ = {};
    } catch (...) {
        release_acquire(device);
        throw;
    }
}

void window_frames::release_acquire(device& device) noexcept {
    const std::lock_guard lock(device.state());
    acquiring_thread_ = {};
}

void window_frames::accept_writer(render_receipt writer) noexcept {
    writer_ = std::move(writer);
    ++snapshot_.image_submissions;
}

void window_frames::check_boundary(khaoz_gpu_handle owner) const {
    if (acquiring_thread_ != std::thread::id{})
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY,
                    "The Metal frame is acquiring a drawable", owner);
}

void window_frames::check_close(khaoz_gpu_handle owner) const {
    if (acquiring_thread_ == std::this_thread::get_id())
        check_boundary(owner);
}

void window_frames::decorate_present_buffer(NS::SharedPtr<MTL::CommandBuffer>& commands) const {
    if (policy_.decorate_present_buffer != nullptr)
        commands = policy_.decorate_present_buffer(attachment_.layer(), *commands.get());
}

NS::SharedPtr<MTL::Drawable> window_frames::withdraw() {
    ++snapshot_.sequence;
    snapshot_.flags &= ~gpu::abi_u32(KHAOZ_GPU_PRESENTATION_DRAWABLE);
    writer_ = {};
    target_.reset();
    return std::move(drawable_);
}

void window_frames::describe_present(present_receipt& receipt) const {
    receipt.sequence = sequence();
    receipt.writer = writer_;
}

void window_frames::publish_present(std::shared_ptr<present_receipt> receipt) {
    latest_present_ = std::move(receipt);
    ++snapshot_.presents;
}

} // namespace khaoz::metal
