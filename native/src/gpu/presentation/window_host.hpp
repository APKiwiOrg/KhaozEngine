#pragma once

#include "khaoz/khaoz_gpu.h"

#include <vulkan/vulkan_core.h>

#include <span>
#include <thread>

namespace khaoz::gpu {

struct drawable_pixels {
    uint32_t width;
    uint32_t height;
    bool available;
    uint64_t sequence;
    double backing_scale{1};
};

struct window_host;
class window_acquisition;

enum class cocoa_target_kind : uint8_t { content_view, metal_layer };

struct cocoa_window_target {
    cocoa_target_kind kind;
    void* target;
};

struct surface_creation_result {
    VkResult result;
    const char* command;
};

struct vulkan_window_operations {
    std::span<const char* const> (*extensions)(const window_host&);
    // Publish only a destroyable surface. The provider cleans up any work it has not published.
    surface_creation_result (*create)(const window_host&, PFN_vkGetInstanceProcAddr, VkInstance,
                                      const VkAllocationCallbacks*, VkSurfaceKHR*);
    void (*destroy)(const window_host&, PFN_vkGetInstanceProcAddr, VkInstance, const VkAllocationCallbacks*,
                    VkSurfaceKHR) noexcept;
};

struct window_host {
    std::thread::id owner;
    khaoz_gpu_window_kind kind;
    drawable_pixels pixels;
    uint64_t window{};
    uint64_t display_or_module{};
    void* context{};
    // Mark a releasable hold before fallible follow-up work. The provider owns work before that mark.
    void (*retain)(const window_host&, window_acquisition&){};
    void (*release)(const window_host&) noexcept {};
    drawable_pixels (*drawable)(const window_host&){};
    vulkan_window_operations vulkan{};
    cocoa_window_target (*cocoa)(const window_host&){};
};

window_host borrowed_window_host(const khaoz_gpu_borrowed_window_desc&, drawable_pixels);

class window_acquisition {
  public:
    void acquired() noexcept { held_ = true; }

  private:
    friend class window_lease;

    explicit window_acquisition(const window_host& host) noexcept : host_(host) {}
    ~window_acquisition();
    window_acquisition(const window_acquisition&) = delete;
    window_acquisition& operator=(const window_acquisition&) = delete;

    bool transfer() noexcept;

    const window_host& host_;
    bool held_{};
};

class window_lease {
  public:
    window_lease(const window_host&, khaoz_gpu_window_kind expected_kind);
    ~window_lease();
    window_lease(const window_lease&) = delete;
    window_lease& operator=(const window_lease&) = delete;

    const window_host& host() const;
    drawable_pixels drawable() const;
    std::span<const char* const> vulkan_extensions() const;
    cocoa_window_target cocoa_target() const;
    void require_owner() const;

  private:
    friend class vulkan_surface;

    bool on_owner_thread() const noexcept;

    window_host host_;
};

class vulkan_surface {
  public:
    vulkan_surface(const window_lease&, PFN_vkGetInstanceProcAddr, VkInstance, const VkAllocationCallbacks*);
    ~vulkan_surface();
    vulkan_surface(const vulkan_surface&) = delete;
    vulkan_surface& operator=(const vulkan_surface&) = delete;

    VkSurfaceKHR get() const noexcept { return surface_; }

  private:
    void destroy(VkSurfaceKHR) const noexcept;

    const window_lease& lease_;
    PFN_vkGetInstanceProcAddr loader_;
    VkInstance instance_;
    const VkAllocationCallbacks* allocator_;
    PFN_vkDestroySurfaceKHR default_destroy_{};
    VkSurfaceKHR surface_{};
};

struct window_refusal_context {
    uint32_t kind;
    uint32_t backend{};
    uint32_t expected_kind{};
};

[[noreturn]] void refuse_window(khaoz_status, khaoz_gpu_reason, const char*, window_refusal_context,
                                const char* operation = nullptr);

} // namespace khaoz::gpu
