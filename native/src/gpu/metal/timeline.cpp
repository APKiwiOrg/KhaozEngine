#include "timeline.hpp"
#include "driver_refusal.hpp"
#include "gpu/handles.hpp"

#include <Metal/Metal.hpp>

#include <algorithm>
#include <bit>
#include <chrono>

namespace khaoz::metal {
namespace {

// Metal reports every failure through the completion of a command buffer, so each loss has this one site.
constexpr auto loss_call = "addCompletedHandler (a submitted command buffer)";

uint64_t steady_ns() noexcept {
    using namespace std::chrono;
    return static_cast<uint64_t>(duration_cast<nanoseconds>(steady_clock::now().time_since_epoch()).count());
}

} // namespace

completion_signal::completion_signal() : group_(dispatch_group_create()) { dispatch_group_enter(group_); }

completion_signal::~completion_signal() {
    // A signal allocated before commit can be discarded with the unsubmitted work.
    if (!ready())
        dispatch_group_leave(group_);
    dispatch_release(group_);
}

void completion_signal::signal() noexcept {
    ready_.store(true, std::memory_order_release);
    dispatch_group_leave(group_);
}

void completion_signal::rearm() noexcept {
    if (ready_.exchange(false))
        dispatch_group_enter(group_);
}

bool completion_signal::wait(dispatch_time_t deadline) const noexcept {
    if (ready())
        return true;
    // An inactive wait observer costs one relaxed load and branch.
    if (wait_observer_.load(std::memory_order_relaxed) != nullptr)
        if (const auto observer = wait_observer_.exchange(nullptr))
            dispatch_semaphore_signal(observer);
    return dispatch_group_wait(group_, deadline) == 0;
}

bool device_activity::enter() noexcept {
    auto count = count_.load();
    while ((count & closed_bit) == 0) {
        if (count_.compare_exchange_weak(count, count + 1))
            return true;
    }
    return false;
}

void device_activity::leave() noexcept {
    if (count_.fetch_sub(1) == closed_bit + 1)
        idle_.signal();
}

cocoa_host_call::cocoa_host_call(device_activity& activity, cocoa_host_operation operation) noexcept
    : activity_(activity.enter_host(operation) ? &activity : nullptr), operation_(operation) {}

cocoa_host_call::~cocoa_host_call() {
    if (activity_ != nullptr)
        activity_->leave_host(operation_);
}

bool device_activity::enter_host(cocoa_host_operation operation) noexcept {
    const auto bit = static_cast<uint64_t>(operation);
    constexpr auto layer_calls = static_cast<uint64_t>(cocoa_host_operation::acquire_drawable) |
                                 static_cast<uint64_t>(cocoa_host_operation::update_layer);
    auto blocked = closed_bit | layer_calls;
    if (operation == cocoa_host_operation::present)
        blocked = closed_bit | host_bits;
    if (operation == cocoa_host_operation::sample_metrics)
        blocked = closed_bit | bit;
    auto count = count_.load();
    while ((count & blocked) == 0) {
        if (count_.compare_exchange_weak(count, count | bit))
            return true;
    }
    return false;
}

void device_activity::leave_host(cocoa_host_operation operation) noexcept {
    count_.fetch_and(~static_cast<uint64_t>(operation));
}

device_activity::close_result device_activity::close() noexcept {
    const auto result = admit_close();
    if (result == close_result::admitted)
        static_cast<void>(wait_for_idle(DISPATCH_TIME_FOREVER));
    return result;
}

device_activity::close_result device_activity::admit_close() noexcept {
    auto count = count_.load();
    do {
        if ((count & closed_bit) != 0)
            return close_result::already_closing;
        if ((count & host_bits) != 0)
            return close_result::host_busy;
    } while (!count_.compare_exchange_weak(count, count | closed_bit));

    if (count == 0)
        idle_.signal();
    return close_result::admitted;
}

bool device_activity::wait_for_idle(dispatch_time_t deadline) const noexcept { return idle_.wait(deadline); }

void device_activity::cancel_close() noexcept {
    idle_.rearm();
    count_.store(0);
}

void completion_route::bind(khaoz_gpu_handle owner) noexcept {
    const std::lock_guard lock(publication_);
    owner_ = owner;
    if (owner != 0)
        gpu::registry().set_device_fault(owner, {std::bit_cast<uint32_t>(code_.load()), true, loss_call});
}

void completion_route::publish_failure(const MTL::CommandBuffer& finished) noexcept {
    if (!enabled() || finished.status() != MTL::CommandBufferStatusError)
        return;
    const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    const auto* error = finished.error();
    const auto* description = error == nullptr ? nullptr : error->localizedDescription();
    publish(error == nullptr ? 0 : static_cast<int32_t>(error->code()),
            description == nullptr ? nullptr : description->utf8String());
}

void completion_route::publish(int32_t code, const char* detail) noexcept {
    const std::lock_guard lock(publication_);
    if (!enabled() || lost())
        return;
    const auto fault = code == 0 ? -1 : code;
    if (detail != nullptr)
        copy_diagnostic(detail, detail_);
    if (owner_ != 0)
        gpu::registry().set_device_fault(owner_, {std::bit_cast<uint32_t>(fault), true, loss_call});
    code_.store(fault);
}

std::optional<khaoz_gpu_refusal> completion_route::loss() const noexcept {
    const auto code = fault();
    if (code == 0)
        return std::nullopt;
    khaoz_gpu_refusal record{};
    record.reason = gpu::abi_u32(KHAOZ_GPU_REASON_DEVICE_LOST);
    record.driver_result = code;
    record.driver_call = loss_call;
    return record;
}

void completion_route::describe(khaoz_gpu_device_loss& output) const noexcept {
    const std::lock_guard lock(publication_);
    std::ranges::copy(detail_, output.detail);
}

void completion_route::require_live() const {
    if (const auto record = loss())
        throw gpu::refusal_error{KHAOZ_ERROR_FAULTED, *record, "A Metal command buffer failed"};
}

wait_budget::wait_budget(uint64_t timeout_ns) noexcept : timeout_ns_(timeout_ns), started_(steady_ns()) {}

bool wait_budget::wait(const completion_signal& signal, const completion_route& route) const noexcept {
    constexpr uint64_t loss_check_interval_ns = 250'000'000;
    while (!signal.ready() && !route.lost()) {
        const auto elapsed = steady_ns() - started_;
        if (bounded() && elapsed >= timeout_ns_)
            return false;
        const auto slice = bounded() ? std::min(loss_check_interval_ns, timeout_ns_ - elapsed) : loss_check_interval_ns;
        static_cast<void>(signal.wait(dispatch_time(DISPATCH_TIME_NOW, static_cast<int64_t>(slice))));
    }
    return signal.ready();
}

} // namespace khaoz::metal
