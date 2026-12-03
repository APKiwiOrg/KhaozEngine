#include <doctest/doctest.h>

#include "gpu/backend_device.hpp"
#include "gpu_registry_test_access.hpp"

namespace {
using namespace khaoz::gpu;

class counter_backend final : public backend_device {
  public:
    backend_kind backend() const noexcept override { return backend_kind::vulkan; }
    void require_call(khaoz_gpu_handle) override {}
};

khaoz_gpu_device_counters counter_output() {
    khaoz_gpu_device_counters result{};
    result.size = sizeof(result);
    result.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    return result;
}
} // namespace

TEST_SUITE("GpuCounterContract") {
    TEST_CASE("CounterReadDoesNotTakeTheRegistryGate") {
        device_counter_values* counters{};
        const auto owner = registry().add_device(std::make_shared<counter_backend>(), &counters);
        counters->defer(1);
        auto snapshot = counter_output();
        khaoz_status status{};
        const bool completed = registry_test_access::completes_with_gate_held(
            registry(), [&] { status = khaoz_gpu_device_read_counters(owner, &snapshot, nullptr); });
        registry().detach_device(owner);
        CHECK(completed);
        CHECK(status == KHAOZ_OK);
        CHECK(snapshot.off_timeline_deferred == 1);
        CHECK(snapshot.off_timeline_outstanding == 1);
    }

    TEST_CASE("CounterReadPreservesRefusedOutput") {
        auto snapshot = counter_output();
        snapshot.drain_count = 42;
        khaoz_gpu_refusal refusal{};
        SUBCASE("short header") { snapshot.size--; }
        SUBCASE("wrong version") { snapshot.version++; }
        CHECK(khaoz_gpu_device_read_counters(0, &snapshot, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(snapshot.drain_count == 42);
    }

    TEST_CASE("CounterReadRejectsAnOldGeneration") {
        device_counter_values* counters{};
        const auto expired = registry().add_device(std::make_shared<counter_backend>(), &counters);
        counters->defer(1);
        registry().detach_device(expired);
        const auto owner = registry().add_device(std::make_shared<counter_backend>(), &counters);
        auto snapshot = counter_output();
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_device_read_counters(expired, &snapshot, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_STALE));
        CHECK(refusal.subject == expired);
        CHECK(khaoz_gpu_device_read_counters(owner, &snapshot, nullptr) == KHAOZ_OK);
        CHECK(snapshot.off_timeline_deferred == 0);
        CHECK(snapshot.off_timeline_outstanding == 0);
        registry().detach_device(owner);
    }
}
