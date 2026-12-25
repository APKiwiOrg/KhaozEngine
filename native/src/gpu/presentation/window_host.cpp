#include "foreign_vulkan_window.hpp"

#include "gpu/abi.hpp"
#if defined(__APPLE__)
#include "gpu/metal/cocoa_attachment.hpp"
#endif

#include <array>
#include <bit>
#include <exception>
#include <utility>

namespace khaoz::gpu {
namespace {

std::span<const char* const> borrowed_vulkan_extensions(const window_host& host) {
    static constexpr std::array win32{VK_KHR_SURFACE_EXTENSION_NAME, "VK_KHR_win32_surface"};
    static constexpr std::array xlib{VK_KHR_SURFACE_EXTENSION_NAME, "VK_KHR_xlib_surface"};
    static constexpr std::array wayland{VK_KHR_SURFACE_EXTENSION_NAME, "VK_KHR_wayland_surface"};
    switch (host.kind) {
    case KHAOZ_GPU_WINDOW_WIN32:
#if defined(_WIN32)
        require_win32_window(host);
#endif
        return win32;
    case KHAOZ_GPU_WINDOW_XLIB:
        return xlib;
    case KHAOZ_GPU_WINDOW_WAYLAND:
        return wayland;
    case KHAOZ_GPU_WINDOW_COCOA:
        refuse_window(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_COCOA_UNAVAILABLE,
                      "The Cocoa presentation adapter is unavailable", {.kind = abi_u32(host.kind)});
    case KHAOZ_GPU_WINDOW_PLATFORM:
        refuse_window(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_PLATFORM_LEASE_UNAVAILABLE,
                      "The platform window lease is unavailable", {.kind = abi_u32(host.kind)});
    }
    std::terminate();
}

decltype(vulkan_window_operations::create) borrowed_surface_creator(uint32_t kind) {
#if defined(_WIN32)
    if (kind == KHAOZ_GPU_WINDOW_WIN32)
        return win32_surface_creator();
#elif defined(__linux__)
    if (kind == KHAOZ_GPU_WINDOW_XLIB)
        return xlib_surface_creator();
    if (kind == KHAOZ_GPU_WINDOW_WAYLAND)
        return wayland_surface_creator();
#else
    static_cast<void>(kind);
#endif
    return nullptr;
}

} // namespace

void refuse_window(khaoz_status status, khaoz_gpu_reason reason, const char* message, window_refusal_context context,
                   const char* operation) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(reason);
    details.actual_kind = context.kind;
    details.expected_kind = context.expected_kind;
    details.invalid_value = context.backend;
    details.driver_call = operation;
    throw refusal_error{status, details, message};
}

window_host borrowed_window_host(const khaoz_gpu_borrowed_window_desc& window, drawable_pixels pixels) {
    window_host host{.owner = std::this_thread::get_id(),
                     .kind = static_cast<khaoz_gpu_window_kind>(window.kind),
                     .pixels = pixels,
                     .window = window.window,
                     .display_or_module = window.display_or_module,
                     .vulkan = {.extensions = borrowed_vulkan_extensions,
                                .create = borrowed_surface_creator(window.kind),
                                .destroy = nullptr}};
#if defined(__APPLE__)
    if (window.kind == KHAOZ_GPU_WINDOW_COCOA)
        host.cocoa = metal::borrowed_cocoa_target;
#endif
    return host;
}

window_acquisition::~window_acquisition() {
    if (held_)
        host_.release(host_);
}

bool window_acquisition::transfer() noexcept { return std::exchange(held_, false); }

window_lease::window_lease(const window_host& host, khaoz_gpu_window_kind expected_kind) : host_(host) {
    require_owner();
    if (host_.kind != expected_kind)
        refuse_window(KHAOZ_ERROR_WRONG_KIND, KHAOZ_GPU_REASON_WINDOW_KIND, "The window host kind does not match",
                      {.kind = abi_u32(host_.kind), .expected_kind = abi_u32(expected_kind)});
    if ((host_.retain == nullptr) != (host_.release == nullptr))
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
               "The window lease hooks must be paired");
    if (host_.retain != nullptr) {
        window_acquisition pending{host_};
        host_.retain(host_, pending);
        if (!pending.transfer())
            refuse(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                   "The window provider returned without a hold");
    }
}

window_lease::~window_lease() {
    if (!on_owner_thread())
        std::terminate();
    if (host_.release != nullptr)
        host_.release(host_);
}

bool window_lease::on_owner_thread() const noexcept { return host_.owner == std::this_thread::get_id(); }

void window_lease::require_owner() const {
    if (!on_owner_thread())
        refuse_window(KHAOZ_ERROR_WRONG_OWNER, KHAOZ_GPU_REASON_WINDOW_THREAD,
                      "The window operation requires its owner thread", {.kind = abi_u32(host_.kind)});
}

const window_host& window_lease::host() const {
    require_owner();
    return host_;
}

drawable_pixels window_lease::drawable() const {
    const auto& window = host();
    return window.drawable == nullptr ? window.pixels : window.drawable(window);
}

cocoa_window_target window_lease::cocoa_target() const {
    const auto& window = host();
    if (window.kind != KHAOZ_GPU_WINDOW_COCOA)
        refuse_window(KHAOZ_ERROR_WRONG_KIND, KHAOZ_GPU_REASON_WINDOW_KIND, "The host is not a Cocoa window",
                      {.kind = abi_u32(window.kind), .expected_kind = abi_u32(KHAOZ_GPU_WINDOW_COCOA)});
    if (window.cocoa == nullptr)
        refuse_window(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_COCOA_UNAVAILABLE,
                      "The Cocoa presentation adapter is unavailable", {.kind = abi_u32(window.kind)});
    return window.cocoa(window);
}

std::span<const char* const> window_lease::vulkan_extensions() const {
    const auto& window = host();
    if (window.vulkan.extensions == nullptr)
        refuse_window(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_SURFACE_UNAVAILABLE,
                      "The host has no Vulkan extension provider", {.kind = abi_u32(window.kind)});
    return window.vulkan.extensions(window);
}

vulkan_surface::vulkan_surface(const window_lease& lease, PFN_vkGetInstanceProcAddr loader, VkInstance instance,
                               const VkAllocationCallbacks* allocator)
    : lease_(lease), loader_(loader), instance_(instance), allocator_(allocator) {
    const auto& window = lease_.host();
    if (loader_ == nullptr || instance_ == VK_NULL_HANDLE)
        refuse_window(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_SURFACE_UNAVAILABLE,
                      "The surface requires an instance and its loader", {.kind = abi_u32(window.kind)});
    if (window.vulkan.destroy == nullptr)
        // NOLINTNEXTLINE(bugprone-bitwise-pointer-cast) Vulkan returns this named command as PFN_vkVoidFunction.
        default_destroy_ = std::bit_cast<PFN_vkDestroySurfaceKHR>(loader_(instance_, "vkDestroySurfaceKHR"));
    if (window.vulkan.create == nullptr)
        refuse_window(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_SURFACE_UNAVAILABLE,
                      "The host cannot create a Vulkan surface", {.kind = abi_u32(window.kind)});
    if (window.vulkan.destroy == nullptr && default_destroy_ == nullptr)
        refuse_window(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_SURFACE_UNAVAILABLE,
                      "The Vulkan driver lacks a window surface command", {.kind = abi_u32(window.kind)},
                      "vkDestroySurfaceKHR");
    VkSurfaceKHR pending{};
    try {
        const auto [result, command] = window.vulkan.create(window, loader_, instance_, allocator_, &pending);
        if (result != VK_SUCCESS)
            refuse_driver(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_DRIVER, "The host could not create a Vulkan surface",
                          result, command);
        if (pending == VK_NULL_HANDLE)
            refuse_window(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_WINDOW_SURFACE_UNAVAILABLE,
                          "The host returned no Vulkan surface", {.kind = abi_u32(window.kind)});
    } catch (...) {
        if (pending != VK_NULL_HANDLE)
            destroy(pending);
        throw;
    }
    surface_ = pending;
}

vulkan_surface::~vulkan_surface() {
    if (!lease_.on_owner_thread())
        std::terminate();
    destroy(surface_);
}

void vulkan_surface::destroy(VkSurfaceKHR surface) const noexcept {
    const auto& window = lease_.host_;
    if (window.vulkan.destroy != nullptr)
        window.vulkan.destroy(window, loader_, instance_, allocator_, surface);
    else
        default_destroy_(instance_, surface, allocator_);
}

} // namespace khaoz::gpu
