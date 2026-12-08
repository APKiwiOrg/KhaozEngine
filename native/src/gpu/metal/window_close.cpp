#include "device.hpp"

namespace khaoz::metal {
namespace {

class close_attempt {
  public:
    close_attempt(bool& active, khaoz_gpu_handle owner) : active_(active) {
        if (active_)
            refuse_busy(owner);
        active_ = true;
    }

    ~close_attempt() { active_ = false; }
    close_attempt(const close_attempt&) = delete;
    close_attempt& operator=(const close_attempt&) = delete;

    [[noreturn]] static void refuse_busy(khaoz_gpu_handle owner) {
        khaoz_gpu_refusal refusal{};
        refusal.reason = KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY;
        refusal.subject = owner;
        refusal.actual_kind = KHAOZ_GPU_WINDOW_COCOA;
        throw gpu::refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, refusal, "The Metal device is in a Cocoa host call"};
    }

  private:
    bool& active_;
};

[[noreturn]] void refuse_close(khaoz_gpu_handle owner, const char* operation, int32_t fault) {
    khaoz_gpu_refusal refusal{};
    refusal.reason = KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE;
    refusal.subject = owner;
    refusal.actual_kind = KHAOZ_GPU_WINDOW_COCOA;
    refusal.driver_call = operation;
    refusal.driver_result = fault;
    throw gpu::refusal_error{KHAOZ_ERROR_FAULTED, refusal, "The Metal window could not finish closing"};
}

} // namespace

void device::close_cocoa(khaoz_gpu_handle owner) {
    require_cocoa_main_thread();
    const close_attempt attempt(cocoa_closing_, owner);
    if (activity_.admit_close() == device_activity::close_result::host_busy)
        close_attempt::refuse_busy(owner);

    constexpr int64_t close_budget_ns = NSEC_PER_SEC;
    const auto deadline = dispatch_time(DISPATCH_TIME_NOW, close_budget_ns);
    if (!activity_.wait_for_idle(deadline))
        refuse_close(owner, "device_activity", route().fault());

    const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    for (const auto& item : pending_)
        if (!item->completion->wait(deadline))
            refuse_close(owner, "MTLCommandBuffer.renderCompletion", route().fault());
    if (const auto* operation = window_->finish_retirement(deadline))
        refuse_close(owner, operation, route().fault());

    if (window_->has_target())
        static_cast<void>(window_->withdraw());
    if (const auto* operation = window_->detach_for_close())
        refuse_close(owner, operation, route().fault());
    try {
        destroy_after_drain(owner);
    } catch (const std::bad_alloc&) {
        refuse_close(owner, "detach_device", route().fault());
    }
}

} // namespace khaoz::metal
