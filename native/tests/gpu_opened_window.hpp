#pragma once

#include "gpu/presentation/windowed_api.hpp"
#include "gpu_window_frame_driver.hpp"

#include <doctest/doctest.h>

namespace khaoz::gpu::test {

using vulkan::open_windowed_gpu_device;

class opened_window {
  public:
    explicit opened_window(frame_driver& driver, bool vsync = true,
                           std::unique_ptr<window_lease> lease = window_driver::lease())
        : token(open_windowed_gpu_device(driver.admission.request(), {.frames_in_flight = 3, .window_vsync = vsync},
                                         std::move(lease), window_driver::loader)) {
        REQUIRE(token != 0);
    }

    ~opened_window() {
        if (token != 0)
            CHECK(khaoz_gpu_device_destroy(token, nullptr) == KHAOZ_OK);
    }
    opened_window(const opened_window&) = delete;
    opened_window& operator=(const opened_window&) = delete;

    khaoz_gpu_presentation_snapshot snapshot() const {
        khaoz_gpu_presentation_snapshot snapshot{};
        snapshot.size = sizeof(snapshot);
        snapshot.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        REQUIRE(khaoz_gpu_device_read_presentation(token, &snapshot, nullptr) == KHAOZ_OK);
        return snapshot;
    }

    khaoz_gpu_handle commands() const {
        khaoz_gpu_handle list{};
        REQUIRE(khaoz_gpu_commands_create(token, &list, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_commands_begin(token, list, nullptr) == KHAOZ_OK);
        return list;
    }

    khaoz_gpu_handle record_clear(khaoz_gpu_handle target) const {
        const auto list = commands();
        REQUIRE(khaoz_gpu_commands_set_framebuffer(token, list, target, nullptr, nullptr) == KHAOZ_OK);
        const khaoz_gpu_color_clear_desc clear{
            sizeof(khaoz_gpu_color_clear_desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0.5f, 0.25f, 1.0f, 1.0f};
        REQUIRE(khaoz_gpu_commands_clear_color(token, list, &clear, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_commands_end(token, list, nullptr) == KHAOZ_OK);
        return list;
    }

    void submit_timestamps() const {
        const khaoz_gpu_timestamp_pool_desc pool_desc{sizeof(pool_desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 2};
        khaoz_gpu_handle pool{};
        REQUIRE(khaoz_gpu_timestamp_pool_create(token, &pool_desc, &pool, nullptr) == KHAOZ_OK);
        const auto list = commands();
        khaoz_gpu_timestamp_command_desc marker{sizeof(marker), KHAOZ_GPU_DESCRIPTOR_VERSION, pool,
                                                KHAOZ_GPU_TIMESTAMP_BEGIN, 2};
        REQUIRE(khaoz_gpu_commands_timestamps(token, list, &marker, nullptr) == KHAOZ_OK);
        marker.operation = KHAOZ_GPU_TIMESTAMP_WRITE;
        for (uint32_t index = 0; index < 2; ++index) {
            marker.value = index;
            REQUIRE(khaoz_gpu_commands_timestamps(token, list, &marker, nullptr) == KHAOZ_OK);
        }
        marker.operation = KHAOZ_GPU_TIMESTAMP_END;
        marker.value = 0;
        REQUIRE(khaoz_gpu_commands_timestamps(token, list, &marker, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_commands_end(token, list, nullptr) == KHAOZ_OK);
        submit(list);
        REQUIRE(khaoz_gpu_resource_destroy(token, pool, nullptr) == KHAOZ_OK);
    }

    void submit(khaoz_gpu_handle list) const {
        REQUIRE(khaoz_gpu_submit(token, list, nullptr, 0, nullptr) == KHAOZ_OK);
    }
    void present() const {
        khaoz_gpu_refusal refusal{};
        const auto status = khaoz_gpu_device_frame_boundary(token, &refusal);
        CAPTURE(refusal.reason);
        CAPTURE(refusal.driver_result);
        CAPTURE(std::string_view(refusal.driver_call != nullptr ? refusal.driver_call : ""));
        REQUIRE(status == KHAOZ_OK);
    }

    void configure(khaoz_gpu_presentation_field fields, uint32_t width, uint32_t height, bool vsync = false,
                   bool capture = false) const {
        const khaoz_gpu_presentation_config config{
            sizeof(config),   KHAOZ_GPU_DESCRIPTOR_VERSION, abi_u32(fields), width, height, vsync ? 1u : 0u,
            capture ? 1u : 0u};
        REQUIRE(khaoz_gpu_device_configure_presentation(token, &config, nullptr) == KHAOZ_OK);
    }

    khaoz_status close(khaoz_gpu_refusal* refusal = nullptr) {
        const auto status = khaoz_gpu_device_destroy(token, refusal);
        if (status == KHAOZ_OK)
            token = 0;
        return status;
    }

    khaoz_gpu_handle token;
};

} // namespace khaoz::gpu::test
