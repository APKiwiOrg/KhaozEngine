#pragma once

#include "khaoz/khaoz_gpu.h"

#include <vulkan/vulkan.h>

#include <SDL3/SDL.h>

#include <cstdint>
#include <stdexcept>
#include <string>
#include <string_view>
#include <vector>

inline void require(bool condition, std::string_view operation) {
    if (!condition)
        throw std::runtime_error(std::string(operation));
}

inline void check(VkResult result, std::string_view operation) {
    if (result != VK_SUCCESS)
        throw std::runtime_error(std::string(operation) + " returned VkResult " + std::to_string(result));
}

template <class Record> Record vk_record(VkStructureType type) {
    Record value{};
    value.sType = type;
    return value;
}

template <class Record, class Query> std::vector<Record> enumerate(Query query, const char* operation) {
    uint32_t count{};
    check(query(&count, nullptr), operation);
    std::vector<Record> values(count);
    if (count != 0) {
        check(query(&count, values.data()), operation);
        values.resize(count);
    }
    return values;
}

struct window {
    SDL_Window* handle{};

    explicit window(const char* requested);
    ~window();

    const char* extension() const;
    khaoz_gpu_borrowed_window_desc borrowed() const;
    VkSurfaceKHR surface(VkInstance instance) const;

    window(const window&) = delete;
    window& operator=(const window&) = delete;
};

struct device_profile {
    VkPhysicalDevice adapter{};
    uint32_t graphics_family{};
    uint32_t present_family{};
};

struct completion_options {
    bool khr_surface_maintenance{};
    bool ext_surface_maintenance{};
};

bool has_extension(const std::vector<VkExtensionProperties>&, const char*);

bool present_frame(const window&, VkSurfaceKHR, device_profile, completion_options);
