#include "gpu/abi_u32.hpp"
#include "gpu_wait_control.hpp"

#include <cstdint>
#include <future>
#include <latch>
#include <optional>
#include <string_view>

using namespace khaoz::gpu::test;

namespace {

enum class sink_operation : std::uint8_t { create_buffer, destroy_device };

struct sink_state {
    sink_operation operation;
    std::latch& start;
    std::latch& finish;
    std::promise<void> entered;
    khaoz_gpu_handle other{};
    khaoz_status status{};
    khaoz_gpu_refusal refusal{};
    unsigned messages{};
};

khaoz_gpu_device_desc validation_request(sink_state& state) {
    auto request = headless_request();
    request.validation_context = &state;
    request.validation_sink = [](void* context, uint32_t, int32_t id, const char* name, const char*) {
        if (id != 42 || name == nullptr || std::string_view{name} != "KE-fixture-message")
            return;
        auto& sink = *static_cast<sink_state*>(context);
        if (++sink.messages != 1)
            return;

        sink.entered.set_value();
        sink.start.wait();
        if (sink.operation == sink_operation::create_buffer) {
            const khaoz_gpu_buffer_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 16,
                                             khaoz::gpu::abi_u32(KHAOZ_GPU_BUFFER_VERTEX)};
            khaoz_gpu_handle buffer{};
            sink.status = khaoz_gpu_buffer_create(sink.other, &desc, &buffer, &sink.refusal);
        } else {
            sink.status = khaoz_gpu_device_destroy(sink.other, &sink.refusal);
        }
        sink.finish.arrive_and_wait();
    };
    return request;
}

auto begin_delivery(headless& device, sink_state& state, const wait_control& control) {
    auto entered = state.entered.get_future();
    control.invoke(gpu_fixture_command::report_validation_error);
    auto work = std::async(std::launch::async, [&device] {
        khaoz_gpu_handle fence{};
        return khaoz_gpu_fence_create(device.id, &fence, nullptr);
    });
    entered.get();
    control.invoke(gpu_fixture_command::report_validation_error);
    return work;
}

void exercise_cross_device_delivery(sink_operation operation) {
    const wait_control control;
    std::latch start{1};
    std::latch finish{2};
    sink_state first{operation, start, finish, {}};
    sink_state second{operation, start, finish, {}};

    headless a(validation_request(first));
    auto delivery_a = begin_delivery(a, first, control);
    headless b(validation_request(second));
    auto delivery_b = begin_delivery(b, second, control);
    first.other = b.id;
    second.other = a.id;
    start.count_down();
    ok(delivery_a.get());
    ok(delivery_b.get());

    for (const auto* state : {&first, &second}) {
        if (operation == sink_operation::create_buffer) {
            CHECK(state->status == KHAOZ_OK);
        } else {
            CHECK(state->status == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(state->refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_VALIDATION_REENTRY));
            CHECK(state->refusal.subject == state->other);
        }
        CHECK(state->messages == 1);
    }
    static_cast<void>(a.fence());
    CHECK(first.messages == 2);
    ok(khaoz_gpu_device_destroy(a.id, nullptr));
    a.id = 0;
    ok(khaoz_gpu_device_destroy(b.id, nullptr));
    b.id = 0;
    CHECK(first.messages == 2);
    CHECK(second.messages == 2);
}

} // namespace

TEST_SUITE("GpuWait") {
    TEST_CASE("FinalValidationSinkRefusesSameDeviceFrameBoundary") {
        struct sink_result {
            khaoz_gpu_handle owner{};
            std::optional<khaoz_status> status;
            khaoz_gpu_refusal refusal{};
        } result;
        auto request = headless_request();
        request.validation_context = &result;
        request.validation_sink = [](void* context, uint32_t, int32_t id, const char*, const char*) {
            if (id != 42)
                return;
            auto& observed = *static_cast<sink_result*>(context);
            observed.status = khaoz_gpu_device_frame_boundary(observed.owner, &observed.refusal);
        };

        const wait_control control;
        headless device(request);
        result.owner = device.id;
        control.invoke(gpu_fixture_command::report_validation_error);
        CHECK_FALSE(result.status.has_value());

        const auto status = khaoz_gpu_device_destroy(device.id, nullptr);
        if (status == KHAOZ_OK)
            device.id = 0;
        ok(status);
        REQUIRE(result.status.has_value());
        CHECK(result.status == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(result.refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_VALIDATION_REENTRY));
        CHECK(result.refusal.subject == result.owner);
    }

    TEST_CASE("ValidationSinksCanCreateBuffersOnEachOthersDevices") {
        exercise_cross_device_delivery(sink_operation::create_buffer);
    }

    TEST_CASE("ValidationSinksCannotDestroyAnotherDeliveringDevice") {
        exercise_cross_device_delivery(sink_operation::destroy_device);
    }
}
