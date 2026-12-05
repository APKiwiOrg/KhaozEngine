#include "gpu_test_device.hpp"

#include <array>
#include <bit>
#include <future>

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;

namespace {

template <class T> T record() {
    T value{};
    value.size = sizeof(T);
    value.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    return value;
}

class metal_queue_fixture {
  public:
    metal_queue_fixture() {
        auto request = record<khaoz_gpu_device_diagnostic_desc>();
        request.legacy = record<khaoz_gpu_device_desc>();
        request.backend = abi_u32(KHAOZ_GPU_BACKEND_METAL);
        ok(khaoz_gpu_device_create_v2(&request, &owner, nullptr));
    }

    ~metal_queue_fixture() {
        if (owner != 0)
            khaoz_gpu_device_destroy(owner, nullptr);
    }

    metal_queue_fixture(const metal_queue_fixture&) = delete;
    metal_queue_fixture& operator=(const metal_queue_fixture&) = delete;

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

} // namespace

TEST_SUITE("GpuMetal") {
    TEST_CASE("MetalBufferBlitReadsBackInSubmitOrder") {
        metal_queue_fixture device;
        const auto owner = device.owner;
        const auto source = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_VERTEX));
        const auto staging = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STAGING));
        const auto first = device.list();
        const auto second = device.list();
        const std::array fences{device.fence(), device.fence()};
        constexpr uint32_t initial = 0x94bacd91;
        constexpr uint32_t changed = 0xace3115c;
        ok(khaoz_gpu_buffer_update(owner, source, 0, &initial, sizeof(initial), nullptr));
        ok(khaoz_gpu_commands_begin(owner, first, nullptr));
        auto copy = std::async(std::launch::async, [&] {
            return std::array{
                khaoz_gpu_commands_begin(owner, second, nullptr),
                khaoz_gpu_commands_copy_buffer(owner, second, source, 0, staging, 0, sizeof(initial), nullptr),
                khaoz_gpu_commands_end(owner, second, nullptr),
            };
        });
        for (const auto status : copy.get())
            ok(status);
        ok(khaoz_gpu_commands_update_buffer(owner, first, source, 0, &changed, sizeof(changed), nullptr));
        ok(khaoz_gpu_commands_copy_buffer(owner, first, source, 0, staging, sizeof(changed), sizeof(changed), nullptr));
        ok(khaoz_gpu_commands_end(owner, first, nullptr));
        ok(khaoz_gpu_resource_destroy(owner, source, nullptr));
        ok(khaoz_gpu_submit(owner, second, nullptr, 0, nullptr));
        ok(khaoz_gpu_submit(owner, first, fences.data(), fences.size(), nullptr));
        device.wait();

        for (const auto fence : fences) {
            uint32_t ready{};
            ok(khaoz_gpu_fence_signaled(owner, fence, &ready, nullptr));
            CHECK(ready == 1);
        }
        std::array<uint32_t, 2> actual{};
        uint32_t complete{};
        ok(khaoz_gpu_buffer_try_read(owner, staging, fences[0], 0, actual.data(), sizeof(actual), &complete, nullptr));
        CHECK(complete == 1);
        CHECK(actual[0] == initial);
        CHECK(actual[1] == changed);
    }

    TEST_CASE("MetalUniformCopiesUseCapturedSegments") {
        metal_queue_fixture device;
        const auto owner = device.owner;
        const auto uniform = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_UNIFORM));
        const auto staging = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STAGING));
        const auto first = device.list();
        const auto second = device.list();
        const auto fence = device.fence();
        constexpr uint32_t first_value = 0x4c867211;
        constexpr uint32_t second_value = 0x13b05278;
        ok(khaoz_gpu_commands_begin(owner, first, nullptr));
        ok(khaoz_gpu_commands_begin(owner, second, nullptr));
        ok(khaoz_gpu_commands_update_buffer(owner, first, uniform, 0, &first_value, sizeof(first_value), nullptr));
        ok(khaoz_gpu_commands_update_buffer(owner, second, uniform, 0, &second_value, sizeof(second_value), nullptr));
        ok(khaoz_gpu_commands_copy_buffer(owner, first, uniform, 0, staging, 0, sizeof(first_value), nullptr));
        ok(khaoz_gpu_commands_copy_buffer(owner, second, uniform, 0, staging, sizeof(first_value), sizeof(second_value),
                                          nullptr));
        ok(khaoz_gpu_commands_end(owner, first, nullptr));
        ok(khaoz_gpu_commands_end(owner, second, nullptr));
        ok(khaoz_gpu_submit(owner, second, nullptr, 0, nullptr));
        ok(khaoz_gpu_submit(owner, first, &fence, 1, nullptr));
        device.wait();

        std::array<uint32_t, 2> actual{};
        uint32_t complete{};
        ok(khaoz_gpu_buffer_try_read(owner, staging, fence, 0, actual.data(), sizeof(actual), &complete, nullptr));
        REQUIRE(complete == 1);
        CHECK(actual[0] == first_value);
        CHECK(actual[1] == second_value);
    }

    TEST_CASE("MetalUniformUpdatesAndCopiesFollowListOrder") {
        metal_queue_fixture device;
        const auto owner = device.owner;
        const auto uniform = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_UNIFORM));
        const auto staging = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STAGING));
        const auto commands = device.list();
        const auto fence = device.fence();
        const std::array<uint8_t, 4> initial{0x93, 0x24, 0xe7, 0x1b};
        std::array<uint8_t, 4> first{0xc1, 0x9a, 0x7e, 0x45};
        std::array<uint8_t, 4> second{0x5a, 0xf1, 0x13, 0x60};
        uint32_t offset = 0;
        uint32_t length = 4;
        SUBCASE("Whole words") {}
        SUBCASE("Unaligned bytes preserve their neighbors") {
            offset = 1;
            length = 2;
            first.front() = second.front() = initial.front();
            first.back() = second.back() = initial.back();
        }

        ok(khaoz_gpu_buffer_update(owner, uniform, 0, initial.data(), initial.size(), nullptr));
        ok(khaoz_gpu_commands_begin(owner, commands, nullptr));
        auto data = first;
        ok(khaoz_gpu_commands_update_buffer(owner, commands, uniform, offset, data.data() + offset, length, nullptr));
        ok(khaoz_gpu_commands_copy_buffer(owner, commands, uniform, 0, staging, 0, first.size(), nullptr));
        data = second;
        ok(khaoz_gpu_commands_update_buffer(owner, commands, uniform, offset, data.data() + offset, length, nullptr));
        ok(khaoz_gpu_commands_copy_buffer(owner, commands, uniform, 0, staging, first.size(), second.size(), nullptr));
        data.fill(0xff);
        ok(khaoz_gpu_commands_end(owner, commands, nullptr));
        ok(khaoz_gpu_submit(owner, commands, &fence, 1, nullptr));
        device.wait();

        std::array<std::array<uint8_t, 4>, 2> actual{};
        uint32_t complete{};
        ok(khaoz_gpu_buffer_try_read(owner, staging, fence, 0, actual.data(), sizeof(actual), &complete, nullptr));
        REQUIRE(complete == 1);
        CHECK(std::bit_cast<uint32_t>(actual[0]) == std::bit_cast<uint32_t>(first));
        CHECK(std::bit_cast<uint32_t>(actual[1]) == std::bit_cast<uint32_t>(second));
    }

    TEST_CASE("MetalQueueCapacityRefusesAnotherUnsubmittedBuffer") {
        metal_queue_fixture device;
        std::array<khaoz_gpu_handle, 64> lists{};
        for (auto& list : lists) {
            list = device.list();
            ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
            ok(khaoz_gpu_commands_end(device.owner, list, nullptr));
        }
        const auto extra = device.list();
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_commands_begin(device.owner, extra, &refusal) == KHAOZ_ERROR_FAULTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DEVICE_STATE));
        CHECK(refusal.subject == extra);
        CHECK(refusal.limit == lists.size());
        ok(khaoz_gpu_resource_destroy(device.owner, lists[0], nullptr));
        ok(khaoz_gpu_commands_begin(device.owner, extra, nullptr));
        ok(khaoz_gpu_commands_end(device.owner, extra, nullptr));
    }

    TEST_CASE("MetalRecordingAndFenceRefusals") {
        metal_queue_fixture device;
        metal_queue_fixture foreign;
        const auto owner = device.owner;
        const auto list = device.list();
        const auto fence = device.fence();
        const auto other_fence = foreign.fence();
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_commands_end(owner, list, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_NOT_RECORDING));
        CHECK(refusal.subject == list);
        CHECK(khaoz_gpu_submit(owner, list, nullptr, 0, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_NOT_SEALED));
        ok(khaoz_gpu_commands_begin(owner, list, nullptr));
        CHECK(khaoz_gpu_commands_begin(owner, list, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_RECORDING));
        ok(khaoz_gpu_commands_end(owner, list, nullptr));
        CHECK(khaoz_gpu_commands_end(owner, list, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_ALREADY_SEALED));
        CHECK(khaoz_gpu_submit(owner, list, &other_fence, 1, &refusal) == KHAOZ_ERROR_WRONG_OWNER);
        CHECK(refusal.subject == other_fence);
        CHECK(refusal.expected_owner == owner);
        CHECK(refusal.actual_owner == foreign.owner);
        ok(khaoz_gpu_submit(owner, list, &fence, 1, nullptr));
        ok(khaoz_gpu_commands_begin(owner, list, nullptr));
        ok(khaoz_gpu_commands_end(owner, list, nullptr));
        CHECK(khaoz_gpu_submit(owner, list, &fence, 1, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_FENCE_BUSY));
        CHECK(refusal.subject == fence);
        ok(khaoz_gpu_fence_reset(owner, fence, nullptr));
        uint32_t signaled{1};
        ok(khaoz_gpu_fence_signaled(owner, fence, &signaled, nullptr));
        CHECK(signaled == 0);
        ok(khaoz_gpu_submit(owner, list, &fence, 1, nullptr));
    }

    TEST_CASE("MetalStagingLeaseAndReadAdmission") {
        metal_queue_fixture device;
        const auto owner = device.owner;
        const auto staging = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STAGING));
        const auto vertex = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_VERTEX));
        const auto fence = device.fence();
        constexpr uint32_t sentinel = 0xa5a5a5a5;
        uint32_t bytes = sentinel;
        uint32_t ready{1};
        khaoz_gpu_refusal refusal{};
        ok(khaoz_gpu_buffer_try_read(owner, staging, fence, 0, &bytes, sizeof(bytes), &ready, nullptr));
        CHECK(ready == 0);
        CHECK(bytes == sentinel);
        CHECK(khaoz_gpu_buffer_try_read(owner, vertex, fence, 0, &bytes, sizeof(bytes), &ready, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_STAGING));
        CHECK(khaoz_gpu_buffer_try_read(owner, staging, fence, 16, &bytes, sizeof(bytes), &ready, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_RANGE));

        void* mapped{};
        ok(khaoz_gpu_buffer_map(owner, staging, abi_u32(KHAOZ_GPU_MAP_WRITE), &mapped, nullptr));
        REQUIRE(mapped != nullptr);
        *static_cast<uint32_t*>(mapped) = 0x78795412;
        CHECK(khaoz_gpu_buffer_try_read(owner, staging, fence, 0, &bytes, sizeof(bytes), &ready, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_ALREADY_MAPPED));
        CHECK(bytes == sentinel);
        ok(khaoz_gpu_buffer_unmap(owner, staging, nullptr));
        ok(khaoz_gpu_buffer_map(owner, staging, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, nullptr));
        REQUIRE(mapped != nullptr);
        CHECK(*static_cast<const uint32_t*>(mapped) == 0x78795412u);
        ok(khaoz_gpu_buffer_unmap(owner, staging, nullptr));
    }

    TEST_CASE("MetalDrainAndLateChildRelease") {
        metal_queue_fixture device;
        const auto owner = device.owner;
        const auto list = device.list();
        const auto staging = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STAGING));
        constexpr uint32_t submitted = 0x8af7d116;
        constexpr uint32_t discarded = 0xe119c452;
        constexpr uint32_t empty = 0;
        ok(khaoz_gpu_buffer_update(owner, staging, 0, &empty, sizeof(empty), nullptr));
        ok(khaoz_gpu_commands_begin(owner, list, nullptr));
        ok(khaoz_gpu_commands_update_buffer(owner, list, staging, 0, &discarded, sizeof(discarded), nullptr));
        ok(khaoz_gpu_commands_end(owner, list, nullptr));
        ok(khaoz_gpu_commands_begin(owner, list, nullptr));
        ok(khaoz_gpu_commands_update_buffer(owner, list, staging, sizeof(submitted), &submitted, sizeof(submitted),
                                            nullptr));
        ok(khaoz_gpu_commands_end(owner, list, nullptr));
        ok(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr));
        device.wait();
        void* mapped{};
        ok(khaoz_gpu_buffer_map(owner, staging, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, nullptr));
        REQUIRE(mapped != nullptr);
        CHECK(static_cast<const uint32_t*>(mapped)[0] == 0u);
        CHECK(static_cast<const uint32_t*>(mapped)[1] == submitted);
        ok(khaoz_gpu_buffer_unmap(owner, staging, nullptr));
        ok(khaoz_gpu_device_destroy(owner, nullptr));
        device.owner = 0;
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_resource_destroy(owner, staging, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_STALE));
    }
}
