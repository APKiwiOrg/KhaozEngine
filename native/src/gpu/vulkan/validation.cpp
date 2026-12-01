#include "validation.hpp"

#include <string>

namespace khaoz::vulkan {
namespace {

struct delivery_scope;
thread_local const delivery_scope* delivering_on_thread{};

struct delivery_scope {
    khaoz_gpu_handle owner;
    const delivery_scope* previous = delivering_on_thread;

    explicit delivery_scope(khaoz_gpu_handle id) noexcept : owner(id) { delivering_on_thread = this; }
    ~delivery_scope() { delivering_on_thread = previous; }

    delivery_scope(const delivery_scope&) = delete;
    delivery_scope& operator=(const delivery_scope&) = delete;
};

VKAPI_ATTR VkBool32 VKAPI_CALL callback(VkDebugUtilsMessageSeverityFlagBitsEXT severity,
                                        VkDebugUtilsMessageTypeFlagsEXT,
                                        const VkDebugUtilsMessengerCallbackDataEXT* data, void* user) noexcept {
    static_cast<validation*>(user)->report(severity, *data);
    return VK_FALSE;
}

} // namespace

void require_outside_validation(khaoz_gpu_handle owner) {
    if (owner == 0)
        return;
    for (auto* scope = delivering_on_thread; scope != nullptr; scope = scope->previous) {
        if (scope->owner == owner) {
            gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_VALIDATION_REENTRY,
                        "A validation sink reentered its GPU device", owner);
        }
    }
}

struct validation::message {
    uint32_t error;
    int32_t id;
    std::string name;
    std::string diagnostic;
    message* next{};
};

VkDebugUtilsMessengerCreateInfoEXT validation::create_info() noexcept {
    auto desc = info<VkDebugUtilsMessengerCreateInfoEXT>(VK_STRUCTURE_TYPE_DEBUG_UTILS_MESSENGER_CREATE_INFO_EXT);
    desc.messageSeverity =
        VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT | VK_DEBUG_UTILS_MESSAGE_SEVERITY_WARNING_BIT_EXT;
    desc.messageType = VkDebugUtilsMessageTypeFlagsEXT{VK_DEBUG_UTILS_MESSAGE_TYPE_GENERAL_BIT_EXT} |
                       VK_DEBUG_UTILS_MESSAGE_TYPE_VALIDATION_BIT_EXT | VK_DEBUG_UTILS_MESSAGE_TYPE_PERFORMANCE_BIT_EXT;
    desc.pfnUserCallback = callback;
    desc.pUserData = this;
    return desc;
}

void validation::report(VkDebugUtilsMessageSeverityFlagBitsEXT severity,
                        const VkDebugUtilsMessengerCallbackDataEXT& data) noexcept {
    const bool error = severity == VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT;
    if (error)
        ++errors;
    if (sink == nullptr)
        return;

    try {
        auto* entry =
            new message{error, data.messageIdNumber, data.pMessageIdName == nullptr ? "" : data.pMessageIdName,
                        data.pMessage == nullptr ? "" : data.pMessage};
        entry->next = pending_.load(std::memory_order_relaxed);
        while (
            !pending_.compare_exchange_weak(entry->next, entry, std::memory_order_release, std::memory_order_relaxed)) {
        }
    } catch (...) {
        abi::set_last_error("Could not retain a GPU validation diagnostic");
    }
}

void validation::deliver(khaoz_gpu_handle owner, bool skip_if_busy) noexcept {
    if (delivering_on_thread == nullptr)
        drain(owner, false, skip_if_busy);
}

void validation::reserve_teardown(khaoz_gpu_handle owner) {
    if (delivering_on_thread == nullptr || sink == nullptr)
        return;

    std::unique_lock lock(delivery_mutex_, std::try_to_lock);
    if (!lock || delivering_) {
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_VALIDATION_REENTRY,
                    "A validation sink cannot destroy a device delivering validation", owner);
    }
    teardown_reserved_ = true;
}

void validation::cancel_teardown() noexcept {
    if (delivering_on_thread == nullptr || sink == nullptr)
        return;

    std::lock_guard lock(delivery_mutex_);
    teardown_reserved_ = false;
}

void validation::finish(khaoz_gpu_handle owner) noexcept { drain(owner, true, false); }

void validation::drain(khaoz_gpu_handle owner, bool finishing, bool skip_if_busy) noexcept {
    if (sink == nullptr)
        return;

    std::unique_lock lock(delivery_mutex_, std::defer_lock);
    if (skip_if_busy) {
        if (!lock.try_lock() || delivering_)
            return;
    } else {
        lock.lock();
    }
    if (closed_ || (teardown_reserved_ && !finishing))
        return;
    if (finishing)
        closed_ = true;
    if (!skip_if_busy)
        delivery_finished_.wait(lock, [&] { return !delivering_; });
    if (!finishing && (closed_ || teardown_reserved_))
        return;
    auto* batch = pending_.exchange(nullptr, std::memory_order_acquire);
    if (batch == nullptr)
        return;
    delivering_ = true;
    lock.unlock();

    // Reverse the detached stack to deliver diagnostics in publication order.
    message* ordered = nullptr;
    while (batch != nullptr) {
        auto* next = batch->next;
        batch->next = ordered;
        ordered = batch;
        batch = next;
    }
    while (ordered != nullptr) {
        auto* next = ordered->next;
        const delivery_scope callback_scope{owner};
        sink(context, ordered->error, ordered->id, ordered->name.c_str(), ordered->diagnostic.c_str());
        delete ordered;
        ordered = next;
    }

    lock.lock();
    delivering_ = false;
    delivery_finished_.notify_all();
}

} // namespace khaoz::vulkan
