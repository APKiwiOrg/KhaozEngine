#pragma once

#include "gpu/device_open.hpp"
#include "gpu_test_device.hpp"

namespace khaoz::gpu::test {

template <class T> T record() {
    T value{};
    value.size = sizeof(T);
    value.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    return value;
}

class metal_fixture {
  public:
    explicit metal_fixture(uint32_t depth = 0) : metal_fixture(device_open_options{depth}) {}

    explicit metal_fixture(device_open_options options) {
        auto request = record<khaoz_gpu_device_diagnostic_desc>();
        request.legacy = record<khaoz_gpu_device_desc>();
        request.backend = abi_u32(KHAOZ_GPU_BACKEND_METAL);
        request.frames_in_flight = options.frames_in_flight;
        request.diagnostic_features = options.diagnostic_features;
        ok(khaoz_gpu_device_create_v2(&request, &owner, nullptr));
    }

    ~metal_fixture() {
        if (owner != 0)
            khaoz_gpu_device_destroy(owner, nullptr);
    }

    metal_fixture(const metal_fixture&) = delete;
    metal_fixture& operator=(const metal_fixture&) = delete;

    khaoz_gpu_handle buffer(uint32_t usage) const {
        auto description = record<khaoz_gpu_buffer_desc>();
        description.size_bytes = 16;
        description.usage = usage;
        khaoz_gpu_handle token{};
        ok(khaoz_gpu_buffer_create(owner, &description, &token, nullptr));
        return token;
    }

    khaoz_gpu_handle list() const {
        khaoz_gpu_handle token{};
        ok(khaoz_gpu_commands_create(owner, &token, nullptr));
        return token;
    }

    khaoz_gpu_handle fence() const {
        khaoz_gpu_handle token{};
        ok(khaoz_gpu_fence_create(owner, &token, nullptr));
        return token;
    }

    void wait() const {
        uint32_t complete{};
        ok(khaoz_gpu_device_wait(owner, forever, &complete, nullptr));
        REQUIRE(complete == 1);
    }

    khaoz_gpu_handle owner{};
};

} // namespace khaoz::gpu::test
