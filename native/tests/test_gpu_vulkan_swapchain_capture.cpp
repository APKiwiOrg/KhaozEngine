#include "gpu_opened_window.hpp"

#include "gpu/vulkan/texture.hpp"

namespace {

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;

khaoz_gpu_handle destination_for(const opened_window& window, uint32_t width_delta = 0) {
    const auto frame = window.snapshot();
    khaoz_gpu_texture_desc desc{};
    desc.size = sizeof(desc);
    desc.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    desc.width = frame.width - width_delta;
    desc.height = frame.height;
    desc.format = frame.format;
    desc.mip_levels = desc.array_layers = desc.sample_count = 1;
    desc.usage = KHAOZ_GPU_TEXTURE_RENDER_TARGET;
    khaoz_gpu_handle destination{};
    REQUIRE(khaoz_gpu_texture_create(window.token, &desc, &destination, nullptr) == KHAOZ_OK);
    return destination;
}

khaoz_gpu_handle begin_window_clear(const opened_window& window, khaoz_gpu_handle framebuffer) {
    const auto list = window.commands();
    REQUIRE(khaoz_gpu_commands_set_framebuffer(window.token, list, framebuffer, nullptr, nullptr) == KHAOZ_OK);
    const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 1, 1};
    REQUIRE(khaoz_gpu_commands_clear_color(window.token, list, &clear, nullptr) == KHAOZ_OK);
    return list;
}

void request_capture(const opened_window& window) {
    window.configure(KHAOZ_GPU_PRESENTATION_FIELD_CAPTURE, 0, 0, false, true);
    window.present();
}

} // namespace

TEST_SUITE("GpuVulkanWindowCapture") {
    TEST_CASE("WindowCaptureRequeriesSurfaceUsageOnRecreation") {
        frame_driver driver;
        const opened_window window(driver);
        CHECK((driver.swapchain.usage & VK_IMAGE_USAGE_TRANSFER_SRC_BIT) == 0);
        CHECK(driver.swapchain.clipped == VK_TRUE);

        driver.caps.supportedUsageFlags &= ~abi_u32(VK_IMAGE_USAGE_TRANSFER_SRC_BIT);
        request_capture(window);
        const auto frame = window.snapshot();
        CHECK((frame.flags & KHAOZ_GPU_PRESENTATION_CAPTURE_REQUESTED) != 0);
        CHECK((frame.flags & KHAOZ_GPU_PRESENTATION_CAPTURE_SUPPORTED) == 0);
        CHECK((frame.flags & KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED) == 0);
        CHECK((driver.swapchain.usage & VK_IMAGE_USAGE_TRANSFER_SRC_BIT) == 0);
        CHECK(driver.swapchain.clipped == VK_TRUE);
        const auto list = window.commands();
        const auto destination = destination_for(window);
        REQUIRE(khaoz_gpu_commands_set_framebuffer(window.token, list, frame.framebuffer, nullptr, nullptr) ==
                KHAOZ_OK);
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_commands_copy_swapchain_color(window.token, list, destination, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_SWAPCHAIN_NOT_COPYABLE);

        driver.caps.supportedUsageFlags |= VK_IMAGE_USAGE_TRANSFER_SRC_BIT;
        driver.next_create_result = VK_ERROR_OUT_OF_DEVICE_MEMORY;
        window.configure(KHAOZ_GPU_PRESENTATION_FIELD_EXTENT, frame.width + 1, frame.height);
        window.present();
        CHECK((window.snapshot().flags & KHAOZ_GPU_PRESENTATION_CAPTURE_SUPPORTED) != 0);
        CHECK((window.snapshot().flags & KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED) == 0);
        window.present();
        const auto capturing = window.snapshot();
        CHECK((capturing.flags & KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED) != 0);
        CHECK((driver.swapchain.usage & VK_IMAGE_USAGE_TRANSFER_SRC_BIT) != 0);
        CHECK(driver.swapchain.clipped == VK_FALSE);

        driver.caps.supportedUsageFlags &= ~abi_u32(VK_IMAGE_USAGE_TRANSFER_SRC_BIT);
        driver.admission.pixels.available = false;
        ++driver.admission.pixels.sequence;
        window.present();
        const auto orphan = window.snapshot();
        CHECK(orphan.generation == capturing.generation);
        CHECK((orphan.flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) == 0);
        CHECK((orphan.flags & KHAOZ_GPU_PRESENTATION_CAPTURE_REQUESTED) != 0);
        CHECK((orphan.flags & KHAOZ_GPU_PRESENTATION_CAPTURE_SUPPORTED) == 0);
        CHECK((orphan.flags & KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED) == 0);

        driver.caps.supportedUsageFlags |= VK_IMAGE_USAGE_TRANSFER_SRC_BIT;
        window.present();
        CHECK((window.snapshot().flags & KHAOZ_GPU_PRESENTATION_CAPTURE_SUPPORTED) == 0);
    }

    TEST_CASE("WindowCaptureRejectsInvalidConfigurationWithoutQueuingAChange") {
        frame_driver driver;
        const opened_window window(driver);
        khaoz_gpu_presentation_config config{
            sizeof(config), KHAOZ_GPU_DESCRIPTOR_VERSION, KHAOZ_GPU_PRESENTATION_FIELD_CAPTURE, 0, 0, 0, 1};
        SUBCASE("nonboolean value") { config.capture = 2; }
        SUBCASE("value without the field") { config.fields = KHAOZ_GPU_PRESENTATION_FIELD_VSYNC; }
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_device_configure_presentation(window.token, &config, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_INVALID_ARGUMENT);
        CHECK((window.snapshot().flags & KHAOZ_GPU_PRESENTATION_CAPTURE_REQUESTED) == 0);
        request_capture(window);
        CHECK((window.snapshot().flags & KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED) != 0);
    }

    TEST_CASE("WindowCaptureRefusesForeignHandlesWithoutRecording") {
        frame_driver driver;
        const opened_window window(driver);
        request_capture(window);
        const auto frame = window.snapshot();
        const auto list = begin_window_clear(window, frame.framebuffer);
        const auto destination = destination_for(window);
        const auto image =
            registry().get<khaoz::vulkan::texture>(window.token, destination, KHAOZ_GPU_KIND_TEXTURE)->handle;
        constexpr khaoz_gpu_handle other_device = 123;
        khaoz_gpu_handle command_operand = list;
        khaoz_gpu_handle target_operand = destination;
        khaoz_gpu_handle foreign{};
        SUBCASE("command list") {
            const auto alias = registry().get<khaoz::vulkan::command_list>(window.token, list, KHAOZ_GPU_KIND_COMMANDS);
            foreign = command_operand = registry().add(other_device, KHAOZ_GPU_KIND_COMMANDS, alias);
        }
        SUBCASE("destination") {
            const auto alias =
                registry().get<khaoz::vulkan::texture>(window.token, destination, KHAOZ_GPU_KIND_TEXTURE);
            foreign = target_operand = registry().add(other_device, KHAOZ_GPU_KIND_TEXTURE, alias);
        }
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_commands_copy_swapchain_color(window.token, command_operand, target_operand, &refusal) ==
              KHAOZ_ERROR_WRONG_OWNER);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_OWNER);
        CHECK(refusal.subject == foreign);
        CHECK(refusal.expected_owner == window.token);
        CHECK(refusal.actual_owner == other_device);
        static_cast<void>(registry().remove(other_device, foreign));
        REQUIRE(khaoz_gpu_commands_end(window.token, list, nullptr) == KHAOZ_OK);
        window.submit(list);
        CHECK(std::ranges::find(driver.captured, image, &frame_driver::capture_receipt::destination) ==
              driver.captured.end());

        const auto valid = begin_window_clear(window, frame.framebuffer);
        REQUIRE(khaoz_gpu_commands_copy_swapchain_color(window.token, valid, destination, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_commands_end(window.token, valid, nullptr) == KHAOZ_OK);
        window.submit(valid);
        const auto copied = std::ranges::find(driver.captured, image, &frame_driver::capture_receipt::destination);
        REQUIRE(copied != driver.captured.end());
        const auto& color = copied->color.float32;
        CHECK(std::array{color[0], color[1], color[2], color[3]} == std::array{1.0f, 0.0f, 1.0f, 1.0f});
    }

    TEST_CASE("WindowCaptureRejectsPreviouslyBoundImageAfterPresent") {
        frame_driver driver;
        const opened_window window(driver);
        request_capture(window);
        const auto framebuffer = window.snapshot().framebuffer;
        const auto stale = window.commands();
        REQUIRE(khaoz_gpu_commands_set_framebuffer(window.token, stale, framebuffer, nullptr, nullptr) == KHAOZ_OK);
        window.submit(window.record_clear(framebuffer));
        window.present();
        const auto destination = destination_for(window);
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_commands_copy_swapchain_color(window.token, stale, destination, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_SWAPCHAIN_NOT_BOUND);
        CHECK(refusal.subject == stale);
        const auto current = window.commands();
        REQUIRE(khaoz_gpu_commands_set_framebuffer(window.token, current, framebuffer, nullptr, nullptr) == KHAOZ_OK);
        CHECK(khaoz_gpu_commands_copy_swapchain_color(window.token, current, destination, nullptr) == KHAOZ_OK);
    }

    TEST_CASE("WindowCaptureReportsTheAcquiredShapeForAMismatchedDestination") {
        frame_driver driver;
        const opened_window window(driver);
        request_capture(window);
        const auto frame = window.snapshot();
        const auto list = window.commands();
        REQUIRE(khaoz_gpu_commands_set_framebuffer(window.token, list, frame.framebuffer, nullptr, nullptr) ==
                KHAOZ_OK);
        const auto narrower = destination_for(window, 1);
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_commands_copy_swapchain_color(window.token, list, narrower, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_SWAPCHAIN_COPY_SHAPE);
        CHECK(refusal.subject == narrower);
        CHECK(refusal.limit == frame.width);
        CHECK(refusal.invalid_value == frame.height);
        CHECK(refusal.actual_kind == frame.format);
        CHECK(khaoz_gpu_commands_copy_swapchain_color(window.token, list, destination_for(window), nullptr) ==
              KHAOZ_OK);
    }

    TEST_CASE("WindowCaptureCopiesThePendingClearOfTheBoundImage") {
        frame_driver driver;
        const opened_window window(driver);
        request_capture(window);
        const auto frame = window.snapshot();
        const auto destination = destination_for(window);
        const auto list = begin_window_clear(window, frame.framebuffer);
        REQUIRE(khaoz_gpu_commands_copy_swapchain_color(window.token, list, destination, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_commands_end(window.token, list, nullptr) == KHAOZ_OK);
        window.submit(list);
        REQUIRE(driver.captured.size() == 1);
        REQUIRE_FALSE(driver.acquired.empty());
        CHECK(driver.captured.front().source == frame_driver::image(driver.acquired.back(), driver.acquired_chain));
        const auto& copied = driver.captured.front().color.float32;
        CHECK(std::array{copied[0], copied[1], copied[2], copied[3]} == std::array{1.0f, 0.0f, 1.0f, 1.0f});
        window.present();
        CHECK(window.snapshot().presents == frame.presents + 1);
    }
}
