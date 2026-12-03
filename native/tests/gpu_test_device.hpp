#pragma once

#include "gpu/abi_u32.hpp"

#include <doctest/doctest.h>

#include "khaoz/khaoz_gpu.h"

#include <atomic>
#include <cstdlib>
#include <limits>
#include <string>

namespace khaoz::gpu::test {

constexpr uint64_t forever = std::numeric_limits<uint64_t>::max();

inline std::string env_value(const char* name) {
#if defined(_WIN32)
    // MSVC deprecates getenv (C4996), and _dupenv_s is its supported replacement.
    char* raw = nullptr;
    std::size_t size = 0;
    std::string value;
    if (_dupenv_s(&raw, &size, name) == 0 && raw != nullptr)
        value = raw;
    std::free(raw);
    return value;
#else
    const char* raw = std::getenv(name);
    return raw != nullptr ? std::string(raw) : std::string();
#endif
}

inline const char* requested_vulkan_device() {
    static const std::string value = env_value("KE_VULKAN_DEVICE");
    return value.empty() ? nullptr : value.c_str();
}

inline void ok(khaoz_status status) {
    char diagnostic[512]{};
    if (status != KHAOZ_OK)
        khaoz_last_error_message(diagnostic, sizeof(diagnostic));
    INFO(diagnostic);
    REQUIRE(status == KHAOZ_OK);
}

inline khaoz_gpu_device_desc headless_request() {
    khaoz_gpu_device_desc request{};
    request.size = sizeof(request);
    request.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    request.validation = KHAOZ_GPU_VALIDATION_ON;
    request.adapter_name = requested_vulkan_device();
    return request;
}

inline khaoz_status describe_device(khaoz_gpu_handle id, khaoz_gpu_device_info* info, khaoz_gpu_refusal* refusal) {
    khaoz_gpu_device_info_v2 current{};
    current.size = sizeof(current);
    current.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    const auto status = khaoz_gpu_device_describe_v2(id, &current, refusal);
    if (status == KHAOZ_OK)
        *info = current.legacy;
    return status;
}

struct headless {
    khaoz_gpu_handle id{};
    std::atomic_uint32_t validation_errors{};

    explicit headless(khaoz_gpu_device_desc desc = headless_request(), uint32_t diagnostic_features = 0) {
        if (desc.validation_sink == nullptr) {
            desc.validation_sink = [](void* context, uint32_t error, int32_t, const char*, const char*) {
                if (error != 0)
                    ++*static_cast<std::atomic_uint32_t*>(context);
            };
            desc.validation_context = &validation_errors;
        }
        if (diagnostic_features == 0) {
            ok(khaoz_gpu_device_create(&desc, &id, nullptr));
        } else {
            const khaoz_gpu_device_diagnostic_desc request{sizeof(request),
                                                           KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                           desc,
                                                           abi_u32(KHAOZ_GPU_BACKEND_VULKAN),
                                                           diagnostic_features,
                                                           0};
            ok(khaoz_gpu_device_create_v2(&request, &id, nullptr));
        }
    }

    ~headless() {
        if (id != 0)
            khaoz_gpu_device_destroy(id, nullptr);
    }

    void verify_and_close() {
        khaoz_gpu_device_info info{};
        CHECK(describe_device(id, &info, nullptr) == KHAOZ_OK);
        CHECK(info.validation_armed == 1);
        CHECK(info.validation_errors == 0);
        ok(khaoz_gpu_device_destroy(id, nullptr));
        id = 0;
        CHECK(validation_errors.load() == 0);
    }

    khaoz_gpu_handle buffer(uint32_t usage) const {
        const khaoz_gpu_buffer_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 16, usage};
        khaoz_gpu_handle resource{};
        ok(khaoz_gpu_buffer_create(id, &desc, &resource, nullptr));
        return resource;
    }

    khaoz_gpu_handle texture(const khaoz_gpu_texture_desc& desc) const {
        khaoz_gpu_handle resource{};
        ok(khaoz_gpu_texture_create(id, &desc, &resource, nullptr));
        return resource;
    }

    khaoz_gpu_handle fence() const {
        khaoz_gpu_handle completion{};
        ok(khaoz_gpu_fence_create(id, &completion, nullptr));
        return completion;
    }

    khaoz_gpu_handle recording() const {
        khaoz_gpu_handle commands{};
        ok(khaoz_gpu_commands_create(id, &commands, nullptr));
        ok(khaoz_gpu_commands_begin(id, commands, nullptr));
        return commands;
    }
};

} // namespace khaoz::gpu::test
