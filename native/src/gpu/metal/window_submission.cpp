#include "device.hpp"

namespace khaoz::metal {

void device::prepare_window(std::unique_ptr<gpu::window_lease> lease, gpu::device_open_options options,
                            cocoa_frame_policy policy) {
    window_ = std::make_unique<window_frames>(std::move(lease), adapter(), options, policy);
    cocoa_owner_ = true;
}

khaoz_gpu_handle device::publish_window(const khaoz_gpu_device_desc& request) {
    try {
        owner_ = gpu::registry().add_device(shared_from_this());
        route().bind(owner_);
        window_->publish(owner_);
        report_identity(owner_, request);
    } catch (...) {
        route().bind(0);
        if (owner_ != 0)
            gpu::registry().rollback_presentation({owner_, window_->framebuffer_token()});
        window_->restore_host();
        throw;
    }
    return owner_;
}

khaoz_gpu_handle open_cocoa_frame_device(const khaoz_gpu_device_desc& request, gpu::device_open_options options,
                                         std::unique_ptr<gpu::window_lease> lease, cocoa_frame_policy policy) {
    require_cocoa_main_thread();
    require_cocoa_frame_count(options.frames_in_flight);
    const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    auto candidate = std::make_shared<device>(options.frames_in_flight);
    candidate->freeze_pipeline_diagnostics(options.diagnostic_features);
    candidate->open(request);
    candidate->prepare_window(std::move(lease), options, policy);
    return candidate->publish_window(request);
}

khaoz_gpu_presentation_snapshot device::read_presentation(khaoz_gpu_handle owner) {
    if (!cocoa_owner_)
        return backend_device::read_presentation(owner);
    const device_activity::lease active(activity_);
    require_call(owner);
    if (!active)
        gpu::refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The Metal device is closing", owner);
    const std::lock_guard lock(state_);
    return window_->snapshot();
}

std::shared_ptr<const framebuffer> device::presentation_target(const recording& work, khaoz_gpu_handle token,
                                                               std::shared_ptr<const framebuffer> requested) const {
    if (window_ && window_->is_framebuffer(token))
        return window_->bind_target(work);
    return requested;
}

void device::prepare_drawable_write(recording& work) {
    if (!work.render.pass.needs_drawable())
        return;
    if (window_->split_enabled() && work.encoded && !work.timestamps)
        submit_prefix(work);
    window_->acquire(*this, work, owner_);
    work.render.pass.attach_drawable(work.window_target);
}

void device::submit_prefix(recording& work) {
    auto prefix_work = open_recording(work.command_id);
    const submission_turn turn(*this);
    flush_setup_under_turn();
    work.finish();
    std::swap(work.commands, prefix_work->commands);
    std::swap(work.slot, prefix_work->slot);
    prefix_work->uses = std::move(work.uses);
    prefix_work->segment = work.segment;
    prefix_work->reservation = work.reservation;
    prefix_work->split_prefix = true;
    command_list prefix{.work = std::move(prefix_work)};
    try {
        commit(prefix, {}, {});
    } catch (...) {
        if (prefix.work) {
            std::swap(work.commands, prefix.work->commands);
            std::swap(work.slot, prefix.work->slot);
            work.uses = std::move(prefix.work->uses);
        }
        throw;
    }
    work.encoded = false;
    route().require_live();
}

std::shared_ptr<const present_receipt> device::latest_present() {
    const std::lock_guard lock(state_);
    return window_ ? window_->latest_present() : nullptr;
}

void device::frame_boundary(khaoz_gpu_handle owner) {
    if (!cocoa_owner_) {
        backend_device::frame_boundary(owner);
        return;
    }
    const device_activity::lease active(activity_);
    require_call(owner);
    if (!active)
        gpu::refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The Metal device is closing", owner);

    std::optional<device_activity::host_call> host;
    const auto refuse_busy = [owner] {
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY,
                    "The Metal device is in a Cocoa host call", owner);
    };
    const auto enter_host = [&] {
        host.emplace(activity_, device_activity::host_operation::present);
        if (*host)
            return;
        if (activity_.closing())
            gpu::refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The Metal device is closing", owner);
        refuse_busy();
    };
    if (activity_.hosting())
        refuse_busy();

    const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    withdrawn_frame frame;
    {
        const submission_turn turn(*this);
        const std::lock_guard lock(state_);
        if (activity_.hosting())
            refuse_busy();
        if (!window_->has_writer()) {
            if (window_->has_drawable())
                enter_host();
            frame = window_->withdraw();
            return;
        }
    }

    auto present = open_recording(owner);
    enter_host();
    window_->decorate_present_buffer(present->commands);
    const auto receipt = std::make_shared<present_receipt>();
    const auto route = completion_;
    const auto slot = present->slot;
    {
        const submission_turn turn(*this);
        route->require_live();
        const std::lock_guard lock(state_);
        if (activity_.hosting(device_activity::host_operation::acquire_drawable))
            refuse_busy();
        if (!window_->has_writer()) {
            frame = window_->withdraw();
            return;
        }
        window_->describe_present(*receipt);
        frame = window_->withdraw();
    }
    receipt->drawable_id = frame.drawable->drawableID();
    frame.drawable->addPresentedHandler(^(MTL::Drawable* reported) {
      const auto callback_pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
      receipt->reported_drawable_id.store(reported->drawableID(), std::memory_order_relaxed);
      receipt->presented_time.store(reported->presentedTime(), std::memory_order_relaxed);
      receipt->presented_callback.store(true, std::memory_order_release);
    });
    present->commands->presentDrawable(frame.drawable.get());
    present->commands->addCompletedHandler(^(MTL::CommandBuffer* finished) {
      if (route->enabled() && finished->status() == MTL::CommandBufferStatusError) {
          const auto callback_pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
          const auto* error = finished->error();
          route->publish(error == nullptr ? -1 : static_cast<int32_t>(error->code()));
      }
      slot->release();
      receipt->buffer_completed.signal();
    });
    const submission_turn turn(*this);
    present->commands->commit();
    const std::lock_guard lock(state_);
    window_->publish_present(receipt);
}

} // namespace khaoz::metal
