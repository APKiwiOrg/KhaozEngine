#include <doctest/doctest.h>

#include "gpu/backend_device.hpp"
#include "gpu/dispatch.hpp"

#include <memory>

namespace {
using namespace khaoz::gpu;

class frame_backend final : public backend_device {
  public:
    backend_kind backend() const noexcept override { return backend_kind::metal; }
    void require_call(khaoz_gpu_handle) override {}
    void frame_boundary(khaoz_gpu_handle owner) override {
        const auto child = registry().add(owner, KHAOZ_GPU_KIND_BUFFER, std::make_shared<int>());
        registry().remove(owner, child);
        advanced = owner;
    }

    khaoz_gpu_handle advanced{};
};

uint32_t KHAOZ_CALL observe_arm(void* context) {
    *static_cast<bool*>(context) = false;
    return 1;
}

const char* KHAOZ_CALL take_arm(void* context) {
    *static_cast<bool*>(context) = false;
    return "trace.gputrace";
}

struct frame_fixture {
    ~frame_fixture() {
        call(nullptr, [&] { registry().detach_device(owner); });
    }

    std::shared_ptr<frame_backend> backend{std::make_shared<frame_backend>()};
    khaoz_gpu_handle owner{registry().add_device(backend)};
    khaoz_gpu_refusal refusal{};
};
} // namespace

TEST_SUITE("GpuFrameBoundary") {
    TEST_CASE("FrameBoundaryRoutesToTheOwningBackend") {
        frame_fixture first;
        frame_fixture second;
        REQUIRE(khaoz_gpu_device_frame_boundary(second.owner, &second.refusal) == KHAOZ_OK);
        CHECK(second.backend->advanced == second.owner);
        CHECK(first.backend->advanced == 0);
        CHECK(second.refusal.reason == 0);
    }

    TEST_CASE("FrameBoundaryRejectsAStaleDevice") {
        frame_fixture live;
        const auto expired = registry().add_device(std::make_shared<frame_backend>());
        registry().detach_device(expired);
        CHECK(khaoz_gpu_device_frame_boundary(expired, &live.refusal) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_STALE));
        CHECK(live.refusal.subject == expired);
        CHECK(live.refusal.expected_kind == abi_u32(KHAOZ_GPU_KIND_DEVICE));
    }

    TEST_CASE("FrameBoundaryRejectsAResourceHandle") {
        frame_fixture fixture;
        const auto child = registry().add(fixture.owner, KHAOZ_GPU_KIND_BUFFER, std::make_shared<int>());
        CHECK(khaoz_gpu_device_frame_boundary(child, &fixture.refusal) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(fixture.refusal.reason == abi_u32(KHAOZ_GPU_REASON_KIND));
        CHECK(fixture.refusal.subject == child);
        CHECK(fixture.refusal.expected_kind == abi_u32(KHAOZ_GPU_KIND_DEVICE));
        CHECK(fixture.refusal.actual_kind == abi_u32(KHAOZ_GPU_KIND_BUFFER));
    }

    TEST_CASE("FrameBoundaryTraceRefusalLeavesTheArmUntouched") {
        frame_fixture fixture;
        bool armed = true;
        const khaoz_gpu_trace_arm_desc arm{sizeof(arm), KHAOZ_GPU_DESCRIPTOR_VERSION, observe_arm, take_arm, &armed};
        CHECK(khaoz_gpu_device_frame_boundary_with_trace(fixture.owner, &arm, &fixture.refusal) ==
              KHAOZ_ERROR_UNSUPPORTED);
        CHECK(fixture.refusal.reason == abi_u32(KHAOZ_GPU_REASON_UNSUPPORTED));
        CHECK(fixture.refusal.subject == fixture.owner);
        CHECK(armed);
        CHECK(fixture.backend->advanced == 0);
        REQUIRE(khaoz_gpu_device_frame_boundary(fixture.owner, &fixture.refusal) == KHAOZ_OK);
        CHECK(fixture.backend->advanced == fixture.owner);
    }
}
