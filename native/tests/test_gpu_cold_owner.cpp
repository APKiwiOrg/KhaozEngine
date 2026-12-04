#include <doctest/doctest.h>

#include "gpu/handles.hpp"

#include <cstdlib>
#include <new>

namespace {
thread_local bool reject_registry_allocation{};

khaoz_status with_registry_allocation_refused(auto call) {
    reject_registry_allocation = true;
    const auto status = call();
    reject_registry_allocation = false;
    return status;
}

} // namespace

void* operator new(std::size_t size) {
    if (reject_registry_allocation && size == sizeof(khaoz::gpu::handles))
        throw std::bad_alloc{};
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): This executable replaces scalar allocation for the cold ABI test.
    if (auto* memory = std::malloc(size == 0 ? 1 : size))
        return memory;
    throw std::bad_alloc{};
}

void operator delete(void* memory) noexcept {
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Match the test executable's scalar allocation.
    std::free(memory);
}

void operator delete(void* memory, std::size_t) noexcept { ::operator delete(memory); }

TEST_CASE("ColdLegacyCallsPreserveAdmissionBeforeRegistryAllocation") {
    khaoz_gpu_refusal refusal{};
    const auto describe =
        with_registry_allocation_refused([&] { return khaoz_gpu_device_describe_v2(0, nullptr, &refusal); });
    CHECK(describe == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));

    const auto counters =
        with_registry_allocation_refused([&] { return khaoz_gpu_device_read_counters(0, nullptr, &refusal); });
    CHECK(counters == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));

    uint32_t signaled{1};
    const auto poll =
        with_registry_allocation_refused([&] { return khaoz_gpu_fence_signaled(0, 0, &signaled, &refusal); });
    CHECK(poll == KHAOZ_ERROR_OUT_OF_MEMORY);
    CHECK(refusal.reason == 0);
    CHECK(signaled == 0);
}
