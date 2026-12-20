#include <doctest/doctest.h>

#include "gpu_registry_test_access.hpp"

#include <future>

using namespace khaoz::gpu;

TEST_SUITE("GpuHandleBorrow") {
    TEST_CASE("ProbeNeverBorrowsAReplacementAfterValidatingTheOldToken") {
        auto& table = registry();
        const auto owner = table.add(0, KHAOZ_GPU_KIND_DEVICE, std::make_shared<uint32_t>(4));
        const auto original = std::make_shared<uint32_t>(17);
        const auto retired = table.add(owner, KHAOZ_GPU_KIND_FENCE, original);
        CHECK(table.try_get<uint32_t>(owner, retired, KHAOZ_GPU_KIND_FENCE) == original);

        std::promise<void> validated;
        auto validated_signal = validated.get_future();
        std::promise<void> resume;
        auto resume_signal = resume.get_future();
        auto borrowed = std::async(std::launch::async, [&] {
            return registry_test_access::try_get<uint32_t>(table, owner, retired, KHAOZ_GPU_KIND_FENCE, [&] {
                validated.set_value();
                resume_signal.wait();
            });
        });
        validated_signal.wait();
        const auto removed = table.remove(owner, retired);
        const auto next = std::make_shared<uint64_t>(29);
        const auto replacement = table.add(owner, KHAOZ_GPU_KIND_BUFFER, next);
        resume.set_value();
        const auto stale = borrowed.get();
        const auto live = table.try_get<uint64_t>(owner, replacement, KHAOZ_GPU_KIND_BUFFER);
        table.detach_device(owner);

        CHECK(removed == original);
        REQUIRE(registry_test_access::shares_slot(retired, replacement));
        CHECK(replacement != retired);
        CHECK(stale == nullptr);
        CHECK(live == next);
    }
}
