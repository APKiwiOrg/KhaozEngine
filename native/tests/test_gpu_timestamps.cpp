#include "gpu/abi_u32.hpp"
#include "gpu/vulkan/timestamp_normalize.hpp"
#include "gpu_test_device.hpp"

#include <array>
#include <bit>
#include <cmath>

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;

TEST_SUITE("GpuAbi") {
    TEST_CASE("TimestampNormalizationAccountsForWidthWrapAndRejectsCumulativeOverflow") {
        using khaoz::vulkan::normalize_timestamps;
        using khaoz::vulkan::timestamp_sample;
        constexpr std::array wrapped{timestamp_sample{254, 1}, timestamp_sample{1, 1}, timestamp_sample{5, 1}};
        std::array<uint64_t, 4> output{91, 92, 93, 94};
        REQUIRE(normalize_timestamps(wrapped, 8, output));
        CHECK(output == std::array<uint64_t, 4>{0, 3, 7, 94});
        constexpr std::array overflow{timestamp_sample{0, 1}, timestamp_sample{std::numeric_limits<uint64_t>::max(), 1},
                                      timestamp_sample{0, 1}};
        output = {91, 92, 93, 94};
        CHECK_FALSE(normalize_timestamps(overflow, 64, output));
        CHECK(output == std::array<uint64_t, 4>{91, 92, 93, 94});
    }
}

TEST_SUITE("GpuDevice") {
    TEST_CASE("TimestampBatchesResolveAfterCompletionAndKeepTheirTerminalValue") {
        auto request = headless_request();
        request.validation = KHAOZ_GPU_VALIDATION_SYNC;
        headless device(request);
        khaoz_gpu_device_info_v3 caps{};
        caps.size = sizeof(caps);
        caps.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        ok(khaoz_gpu_device_describe_v3(device.id, &caps, nullptr));
        CHECK((caps.features & abi_u32(KHAOZ_GPU_FEATURE_TIMESTAMPS)) != 0);
        CHECK(caps.timestamp_valid_bits > 0);
        const double period = std::bit_cast<double>(caps.timestamp_period_bits);
        CHECK(std::isfinite(period));
        CHECK(period > 0);

        const khaoz_gpu_timestamp_pool_desc pool_request{sizeof(pool_request), KHAOZ_GPU_DESCRIPTOR_VERSION, 2};
        khaoz_gpu_handle pool{};
        ok(khaoz_gpu_timestamp_pool_create(device.id, &pool_request, &pool, nullptr));
        const auto commands = device.recording();
        const auto fence = device.fence();
        const auto record = [&](khaoz_gpu_timestamp_operation operation, uint32_t value) {
            const khaoz_gpu_timestamp_command_desc marker{sizeof(marker), KHAOZ_GPU_DESCRIPTOR_VERSION, pool,
                                                          abi_u32(operation), value};
            ok(khaoz_gpu_commands_timestamps(device.id, commands, &marker, nullptr));
        };
        record(KHAOZ_GPU_TIMESTAMP_BEGIN, 2);
        record(KHAOZ_GPU_TIMESTAMP_WRITE, 0);
        record(KHAOZ_GPU_TIMESTAMP_ARM_FINAL, 1);
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));

        std::array<uint64_t, 3> ticks{17, 19, 23};
        const khaoz_gpu_timestamp_resolve_desc read{sizeof(read), KHAOZ_GPU_DESCRIPTOR_VERSION, fence, ticks.data(),
                                                    static_cast<uint32_t>(ticks.size())};
        khaoz_gpu_timestamp_resolve_result result{sizeof(result), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0};
        const auto resolve = [&] { ok(khaoz_gpu_timestamp_try_resolve(device.id, pool, &read, &result, nullptr)); };
        resolve();
        CHECK(result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_PENDING));
        CHECK(ticks == std::array<uint64_t, 3>{17, 19, 23});

        ok(khaoz_gpu_submit(device.id, commands, &fence, 1, nullptr));
        uint32_t drained{};
        ok(khaoz_gpu_device_wait(device.id, forever, &drained, nullptr));
        REQUIRE(drained == 1);
        resolve();
        REQUIRE(result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_READY));
        CHECK(result.written_ticks == 2);
        CHECK(result.period_bits == caps.timestamp_period_bits);
        CHECK(ticks[0] == 0);
        CHECK(ticks[2] == 23);
        const auto first = ticks;
        ok(khaoz_gpu_fence_reset(device.id, fence, nullptr));
        ticks = {29, 31, 23};
        resolve();
        CHECK(result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_READY));
        CHECK(ticks == first);

        ok(khaoz_gpu_commands_begin(device.id, commands, nullptr));
        record(KHAOZ_GPU_TIMESTAMP_BEGIN, 1);
        record(KHAOZ_GPU_TIMESTAMP_WRITE, 0);
        record(KHAOZ_GPU_TIMESTAMP_END, 0);
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        resolve();
        CHECK(result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_PENDING));
        ok(khaoz_gpu_submit(device.id, commands, &fence, 1, nullptr));
        ok(khaoz_gpu_device_wait(device.id, forever, &drained, nullptr));
        resolve();
        CHECK(result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_READY));
        CHECK(result.written_ticks == 1);
        CHECK(ticks[0] == 0);
        device.verify_and_close();
    }
}
