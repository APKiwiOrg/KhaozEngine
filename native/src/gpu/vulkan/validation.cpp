#include "validation.hpp"
#include "gpu/abi_u32.hpp"
#include "gpu/validation_delivery.hpp"
#include "portability_subset.hpp"

#include <algorithm>
#include <array>
#include <cstdio>
#include <string>
#include <string_view>

namespace khaoz::vulkan {
namespace {

struct chained_structure {
    std::string_view rule;
    VkStructureType type;
};

constexpr std::array portability_structures{
    chained_structure{"VUID-VkPhysicalDeviceProperties2-pNext-pNext", portability_subset_properties_type},
    chained_structure{"VUID-VkDeviceCreateInfo-pNext-pNext", portability_subset_features_type},
};

bool rejects_structure(std::string_view text, VkStructureType type) noexcept {
    // The text also lists the whole chain, so match only the structure the layer rejected.
    std::array<char, 48> rejected{};
    std::snprintf(rejected.data(), rejected.size(), "unknown VkStructureType (%u)", gpu::abi_u32(type));
    return text.find(rejected.data()) != std::string_view::npos;
}

// A validation layer that does not know VK_KHR_portability_subset (1.4.370) rejects its correctly chained structures.
bool is_unknown_portability_structure(const VkDebugUtilsMessengerCallbackDataEXT& data) noexcept {
    if (data.pMessageIdName == nullptr || data.pMessage == nullptr)
        return false;
    return std::ranges::any_of(portability_structures, [&](const chained_structure& structure) {
        return structure.rule == data.pMessageIdName && rejects_structure(data.pMessage, structure.type);
    });
}

VKAPI_ATTR VkBool32 VKAPI_CALL callback(VkDebugUtilsMessageSeverityFlagBitsEXT severity,
                                        VkDebugUtilsMessageTypeFlagsEXT,
                                        const VkDebugUtilsMessengerCallbackDataEXT* data, void* user) noexcept {
    static_cast<validation*>(user)->report(severity, *data);
    return VK_FALSE;
}

} // namespace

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
    const bool error =
        severity == VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT && !is_unknown_portability_structure(data);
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
    if (!gpu::validation_delivery::active())
        drain(owner, false, skip_if_busy);
}

void validation::reserve_teardown(khaoz_gpu_handle owner) {
    if (!gpu::validation_delivery::active() || sink == nullptr)
        return;

    std::unique_lock lock(delivery_mutex_, std::try_to_lock);
    if (!lock || delivering_) {
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_VALIDATION_REENTRY,
                    "A validation sink cannot destroy a device delivering validation", owner);
    }
    teardown_reserved_ = true;
}

void validation::cancel_teardown() noexcept {
    if (!gpu::validation_delivery::active() || sink == nullptr)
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
        const gpu::validation_delivery callback_scope{owner};
        sink(context, ordered->error, ordered->id, ordered->name.c_str(), ordered->diagnostic.c_str());
        delete ordered;
        ordered = next;
    }

    lock.lock();
    delivering_ = false;
    delivery_finished_.notify_all();
}

} // namespace khaoz::vulkan
