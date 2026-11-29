#define DOCTEST_CONFIG_IMPLEMENT_WITH_MAIN
#include <doctest/doctest.h>

#include "khaoz/khaoz_gpu.h"

#include <array>
#include <atomic>
#include <cstdlib>
#include <limits>
#include <string_view>
#include <utility>

namespace {

constexpr uint64_t forever = std::numeric_limits<uint64_t>::max();

void ok(khaoz_status status) {
    char diagnostic[512]{};
    if (status != KHAOZ_OK)
        khaoz_last_error_message(diagnostic, sizeof(diagnostic));
    INFO(diagnostic);
    REQUIRE(status == KHAOZ_OK);
}

struct headless {
    khaoz_gpu_handle id{};
    std::atomic_uint32_t validation_errors{};

    headless() {
        const char* requested = std::getenv("KE_VULKAN_DEVICE");
        khaoz_gpu_device_desc desc{};
        desc.size = sizeof(desc);
        desc.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        desc.validation = KHAOZ_GPU_VALIDATION_ON;
        desc.adapter_name = requested;
        desc.validation_sink = [](void* context, uint32_t error, int32_t, const char*, const char*) {
            if (error != 0)
                ++*static_cast<std::atomic_uint32_t*>(context);
        };
        desc.validation_context = &validation_errors;
        ok(khaoz_gpu_device_create(&desc, &id, nullptr));
    }

    ~headless() {
        if (id != 0)
            khaoz_gpu_device_destroy(id, nullptr);
    }

    void verify_and_close() {
        khaoz_gpu_device_info info{};
        CHECK(khaoz_gpu_device_describe(id, &info, nullptr) == KHAOZ_OK);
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

    khaoz_gpu_handle recording() const {
        khaoz_gpu_handle commands{};
        ok(khaoz_gpu_commands_create(id, &commands, nullptr));
        ok(khaoz_gpu_commands_begin(id, commands, nullptr));
        return commands;
    }
};

} // namespace

TEST_SUITE("GpuAbi") {
    TEST_CASE("DescriptorSize") {
        alignas(khaoz_gpu_device_desc) const uint32_t size = sizeof(size);
        khaoz_gpu_handle device{};
        khaoz_gpu_refusal refusal{};
        // A truncated caller descriptor promises access only to its size field.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        auto* truncated = reinterpret_cast<const khaoz_gpu_device_desc*>(&size);
        CHECK(khaoz_gpu_device_create(truncated, &device, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_DESCRIPTOR);
        CHECK(device == 0);
    }

    TEST_CASE("DescriptorVersion") {
        khaoz_gpu_device_desc desc{};
        desc.size = sizeof(desc);
        khaoz_gpu_handle device{};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_device_create(&desc, &device, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_DESCRIPTOR);
    }

    TEST_CASE("InvalidDevice") {
        khaoz_gpu_device_info info{};
        khaoz_gpu_refusal refusal{};
        constexpr khaoz_gpu_handle unknown = 123;
        CHECK(khaoz_gpu_device_describe(unknown, &info, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(refusal.subject == unknown);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_STALE);
    }

    TEST_CASE("LoaderUnavailable") {
        khaoz_gpu_device_desc desc{};
        desc.size = sizeof(desc);
        desc.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        khaoz_gpu_handle device{};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_device_create(&desc, &device, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_LOADER);
        CHECK(device == 0);
    }
}

TEST_SUITE("GpuDevice") {
    TEST_CASE("HeadlessDevice") {
        headless device;
        khaoz_gpu_device_info info{};
        ok(khaoz_gpu_device_describe(device.id, &info, nullptr));
        CHECK(info.adapter_name[0] != '\0');
        const auto* requested = std::getenv("KE_VULKAN_DEVICE");
        if (requested != nullptr && std::string_view(requested) == "llvmpipe")
            CHECK(info.software_adapter == 1);
        device.verify_and_close();
    }

    TEST_CASE("BufferTransfer") {
        headless device;
        const auto source = device.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        const auto target = device.buffer(KHAOZ_GPU_BUFFER_STAGING);
        const auto list = device.recording();
        khaoz_gpu_handle fence{};
        ok(khaoz_gpu_fence_create(device.id, &fence, nullptr));

        std::array<uint8_t, 7> expected{0x01, 0x23, 0x45, 0x67, 0x89, 0xab, 0xcd};
        ok(khaoz_gpu_buffer_update(device.id, source, 4, expected.data(), sizeof(expected), nullptr));
        ok(khaoz_gpu_commands_copy_buffer(device.id, list, source, 4, target, 8, sizeof(expected), nullptr));
        ok(khaoz_gpu_commands_end(device.id, list, nullptr));
        ok(khaoz_gpu_submit(device.id, list, &fence, 1, nullptr));

        uint32_t completed{};
        ok(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr));
        REQUIRE(completed == 1);

        decltype(expected) actual{};
        ok(khaoz_gpu_buffer_try_read(device.id, target, fence, 8, actual.data(), sizeof(actual), &completed, nullptr));
        REQUIRE(completed == 1);
        CHECK(actual == expected);
        ok(khaoz_gpu_fence_reset(device.id, fence, nullptr));
        ok(khaoz_gpu_fence_signaled(device.id, fence, &completed, nullptr));
        CHECK(completed == 0);
        device.verify_and_close();
    }

    TEST_CASE("WrongOwner") {
        headless owner;
        headless other;
        const auto source = owner.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        const auto target = owner.buffer(KHAOZ_GPU_BUFFER_STAGING);
        const auto foreign = other.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        const auto list = owner.recording();

        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_commands_copy_buffer(owner.id, list, foreign, 0, target, 0, 4, &refusal) ==
              KHAOZ_ERROR_WRONG_OWNER);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_OWNER);
        CHECK(refusal.subject == foreign);
        CHECK(refusal.expected_owner == owner.id);
        CHECK(refusal.actual_owner == other.id);
        ok(khaoz_gpu_commands_copy_buffer(owner.id, list, source, 0, target, 0, 4, nullptr));
        owner.verify_and_close();
        other.verify_and_close();
    }

    TEST_CASE("StaleHandle") {
        headless device;
        const auto stale = device.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        ok(khaoz_gpu_resource_destroy(device.id, stale, nullptr));
        const auto source = device.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        const auto target = device.buffer(KHAOZ_GPU_BUFFER_STAGING);
        const auto list = device.recording();

        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_commands_copy_buffer(device.id, list, stale, 0, target, 0, 4, &refusal) ==
              KHAOZ_ERROR_STALE_HANDLE);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_STALE);
        CHECK(refusal.subject == stale);
        ok(khaoz_gpu_commands_copy_buffer(device.id, list, source, 0, target, 0, 4, nullptr));
        device.verify_and_close();
    }

    TEST_CASE("RecordedBufferSurvivesDisposal") {
        headless device;
        const auto source = device.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        const auto target = device.buffer(KHAOZ_GPU_BUFFER_STAGING);
        const auto list = device.recording();
        uint32_t expected = 0x12345678;
        ok(khaoz_gpu_commands_update_buffer(device.id, list, source, 0, &expected, sizeof(expected), nullptr));
        ok(khaoz_gpu_commands_copy_buffer(device.id, list, source, 0, target, 0, sizeof(expected), nullptr));
        ok(khaoz_gpu_resource_destroy(device.id, source, nullptr));
        ok(khaoz_gpu_commands_end(device.id, list, nullptr));
        ok(khaoz_gpu_submit(device.id, list, nullptr, 0, nullptr));
        ok(khaoz_gpu_resource_destroy(device.id, list, nullptr));
        void* mapped{};
        ok(khaoz_gpu_buffer_map(device.id, target, KHAOZ_GPU_MAP_READ, &mapped, nullptr));
        REQUIRE(mapped != nullptr);
        CHECK(*static_cast<const uint32_t*>(mapped) == expected);
        ok(khaoz_gpu_buffer_unmap(device.id, target, nullptr));
        device.verify_and_close();
    }
}

TEST_SUITE("GpuWait") {
    TEST_CASE("InconclusiveWait") {
        headless device;
        const auto source = device.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        const auto target = device.buffer(KHAOZ_GPU_BUFFER_STAGING);
        const auto list = device.recording();
        khaoz_gpu_handle fence{};
        ok(khaoz_gpu_fence_create(device.id, &fence, nullptr));

        const uint32_t expected = 0x12345678;
        ok(khaoz_gpu_commands_update_buffer(device.id, list, source, 0, &expected, sizeof(expected), nullptr));
        ok(khaoz_gpu_commands_copy_buffer(device.id, list, source, 0, target, 0, sizeof(expected), nullptr));
        ok(khaoz_gpu_commands_end(device.id, list, nullptr));
        ok(khaoz_gpu_submit(device.id, list, &fence, 1, nullptr));
        ok(khaoz_gpu_resource_destroy(device.id, source, nullptr));
        ok(khaoz_gpu_resource_destroy(device.id, list, nullptr));

        uint32_t completed{};
        ok(khaoz_gpu_device_wait(device.id, 0, &completed, nullptr));
        REQUIRE(completed == 0);
        uint32_t actual = ~expected;
        ok(khaoz_gpu_buffer_try_read(device.id, target, fence, 0, &actual, sizeof(actual), &completed, nullptr));
        CHECK(completed == 0);
        CHECK(actual == ~expected);
        ok(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr));
        REQUIRE(completed == 1);
        ok(khaoz_gpu_buffer_try_read(device.id, target, fence, 0, &actual, sizeof(actual), &completed, nullptr));
        REQUIRE(completed == 1);
        CHECK(actual == expected);
        device.verify_and_close();
    }
}

#ifndef _WIN32
#include "gpu_fixture_control.hpp"

#include <dlfcn.h>
#include <future>

namespace {

class wait_control {
  public:
    wait_control() : module_(dlopen(std::getenv("KHAOZ_NATIVE_VULKAN_LOADER"), RTLD_NOW | RTLD_LOCAL)) {
        REQUIRE(module_ != nullptr);
    }

    ~wait_control() { dlclose(module_); }

    void invoke(gpu_fixture_command command) const {
        // POSIX defines dlsym conversion to the named function's declared type.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        const auto control = reinterpret_cast<void (*)(gpu_fixture_command)>(dlsym(module_, "gpu_fixture_control"));
        REQUIRE(control != nullptr);
        control(command);
    }

  private:
    void* module_;
};

struct transfer_destination {
    khaoz_gpu_handle staging;
    khaoz_gpu_handle completion;
};

void submit_transfer(const headless& device, const transfer_destination& target) {
    const auto buffer = device.buffer(KHAOZ_GPU_BUFFER_VERTEX);
    const auto list = device.recording();
    const uint32_t contents = 0xfeed;
    ok(khaoz_gpu_commands_update_buffer(device.id, list, buffer, 0, &contents, sizeof(contents), nullptr));
    ok(khaoz_gpu_commands_copy_buffer(device.id, list, buffer, 0, target.staging, 0, sizeof(contents), nullptr));
    ok(khaoz_gpu_commands_end(device.id, list, nullptr));
    ok(khaoz_gpu_submit(device.id, list, &target.completion, 1, nullptr));
    ok(khaoz_gpu_resource_destroy(device.id, list, nullptr));
    ok(khaoz_gpu_resource_destroy(device.id, buffer, nullptr));
}

} // namespace

TEST_SUITE("GpuWait") {
    TEST_CASE("LossRetainsAcceptedUploadUntilIdleIsEstablished") {
        const wait_control control;
        headless device;
        const auto buffer = device.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        const uint32_t contents = 0xfeed;
        khaoz_gpu_refusal refusal{};
        control.invoke(gpu_fixture_command::lose_next_submit);
        REQUIRE(khaoz_gpu_buffer_update(device.id, buffer, 0, &contents, sizeof(contents), &refusal) ==
                KHAOZ_ERROR_FAULTED);
        REQUIRE(refusal.reason == KHAOZ_GPU_REASON_DEVICE_LOST);
        khaoz_gpu_device_info info{};
        ok(khaoz_gpu_device_describe(device.id, &info, nullptr));
        CHECK(info.device_lost == 1);
        CHECK(info.validation_errors == 0);

        control.invoke(gpu_fixture_command::fail_next_idle);
        REQUIRE(khaoz_gpu_device_destroy(device.id, &refusal) == KHAOZ_ERROR_OUT_OF_MEMORY);
        ok(khaoz_gpu_device_describe(device.id, &info, nullptr));
        CHECK(info.validation_errors == 0);
        device.verify_and_close();
    }

    TEST_CASE("DestroyDrainsWorkHeldInFlight") {
        const wait_control control;
        headless device;
        const auto target = device.buffer(KHAOZ_GPU_BUFFER_STAGING);
        khaoz_gpu_handle completion{};
        ok(khaoz_gpu_fence_create(device.id, &completion, nullptr));
        submit_transfer(device, {target, completion});
        control.invoke(gpu_fixture_command::hold_blocking_wait);
        auto destruction =
            std::async(std::launch::async, [id = device.id] { return khaoz_gpu_device_destroy(id, nullptr); });
        control.invoke(gpu_fixture_command::await_blocking_wait);
        uint32_t signaled{};
        const auto poll = khaoz_gpu_fence_signaled(device.id, completion, &signaled, nullptr);
        control.invoke(gpu_fixture_command::release_blocking_wait);
        ok(destruction.get());
        const auto retired_device = std::exchange(device.id, 0);
        ok(poll);
        CHECK(signaled == 0);
        CHECK(device.validation_errors.load() == 0);
        khaoz_gpu_device_info info{};
        CHECK(khaoz_gpu_device_describe(retired_device, &info, nullptr) == KHAOZ_ERROR_STALE_HANDLE);
    }

    TEST_CASE("PollAndReadDoNotWaitBehindAnActiveDrain") {
        const wait_control control;
        headless device;
        const auto target = device.buffer(KHAOZ_GPU_BUFFER_STAGING);
        khaoz_gpu_handle completion{};
        ok(khaoz_gpu_fence_create(device.id, &completion, nullptr));
        submit_transfer(device, {target, completion});
        control.invoke(gpu_fixture_command::hold_blocking_wait);
        uint32_t drained{};
        auto drain = std::async(std::launch::async,
                                [&] { return khaoz_gpu_device_wait(device.id, forever, &drained, nullptr); });
        control.invoke(gpu_fixture_command::await_blocking_wait);
        uint32_t signaled{};
        uint32_t completed{};
        uint32_t destination = 0x68;
        const auto poll = khaoz_gpu_fence_signaled(device.id, completion, &signaled, nullptr);
        const auto read = khaoz_gpu_buffer_try_read(device.id, target, completion, 0, &destination, sizeof(destination),
                                                    &completed, nullptr);
        control.invoke(gpu_fixture_command::release_blocking_wait);
        ok(drain.get());
        ok(poll);
        ok(read);
        CHECK(signaled == 0);
        CHECK(completed == 0);
        CHECK(destination == 0x68);
        REQUIRE(drained == 1);
        ok(khaoz_gpu_buffer_try_read(device.id, target, completion, 0, &destination, sizeof(destination), &completed,
                                     nullptr));
        REQUIRE(completed == 1);
        CHECK(destination == 0xfeed);
        device.verify_and_close();
    }
}
#endif
