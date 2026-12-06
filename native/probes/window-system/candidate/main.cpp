#include "gpu/vulkan/dispatch.hpp"
#include "probe.hpp"

#include <atomic>
#include <iomanip>
#include <iostream>

namespace {

struct validation_sink {
    std::atomic_uint warnings{};
    std::atomic_uint errors{};

    static void KHAOZ_CALL receive(void* context, uint32_t error, int32_t, const char* name, const char* message) {
        auto& sink = *static_cast<validation_sink*>(context);
        if (error != 0)
            ++sink.errors;
        else
            ++sink.warnings;
        std::cerr << "candidate-validation: " << name << ' ' << message << std::endl;
    }
};

int32_t KHAOZ_CALL select_adapter(const khaoz_gpu_adapter* candidates, uint32_t count, void*) {
    int32_t selected = -1;
    for (uint32_t i = 0; i < count; ++i) {
        const auto& candidate = candidates[i];
        std::cout << "candidate-adapter=" << candidate.name
                  << " rejection=" << (candidate.rejection == nullptr ? "none" : candidate.rejection) << std::endl;
        if (selected < 0 && candidate.rejection == nullptr)
            selected = static_cast<int32_t>(i);
    }
    return selected;
}

khaoz_gpu_device_windowed_desc request_for(const window& wnd, validation_sink& sink) {
    int width{}, height{};
    require(SDL_GetWindowSizeInPixels(wnd.handle, &width, &height), SDL_GetError());
    khaoz_gpu_device_windowed_desc request{};
    request.size = sizeof(request);
    request.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    request.width = static_cast<uint32_t>(width);
    request.height = static_cast<uint32_t>(height);
    request.flags = KHAOZ_GPU_WINDOW_DRAWABLE_AVAILABLE;
    request.window = wnd.borrowed();
    request.startup.size = sizeof(request.startup);
    request.startup.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    request.startup.legacy.size = sizeof(request.startup.legacy);
    request.startup.legacy.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    request.startup.legacy.validation = KHAOZ_GPU_VALIDATION_SYNC;
    request.startup.legacy.select_adapter = select_adapter;
    request.startup.legacy.validation_sink = validation_sink::receive;
    request.startup.legacy.validation_context = &sink;
    return request;
}

void check_native(khaoz_status status, const khaoz_gpu_refusal& refusal, const char* operation) {
    if (status != KHAOZ_OK) {
        std::cerr << "candidate-operation=" << operation << " status=" << status << " reason=" << refusal.reason
                  << " kind=" << refusal.actual_kind << " value=" << refusal.invalid_value
                  << " driver-result=" << refusal.driver_result
                  << " driver-call=" << (refusal.driver_call == nullptr ? "none" : refusal.driver_call) << std::endl;
        throw std::runtime_error(operation);
    }
}

khaoz_gpu_presentation_snapshot read_presentation(khaoz_gpu_handle device) {
    khaoz_gpu_presentation_snapshot snapshot{};
    snapshot.size = sizeof(snapshot);
    snapshot.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    khaoz_gpu_refusal refusal{};
    check_native(khaoz_gpu_device_read_presentation(device, &snapshot, &refusal), refusal, "read presentation");
    return snapshot;
}

void clear_and_present(khaoz_gpu_handle device) {
    const auto initial = read_presentation(device);
    require(initial.framebuffer != 0 && initial.width > 0 && initial.height > 0 && initial.generation > 0,
            "The candidate did not publish a sized presentation framebuffer");
    khaoz_gpu_handle list{};
    khaoz_gpu_refusal refusal{};
    check_native(khaoz_gpu_commands_create(device, &list, &refusal), refusal, "create command list");
    constexpr uint64_t frames = 2;
    for (uint64_t index = 0; index < frames; ++index) {
        SDL_PumpEvents();
        const auto frame = read_presentation(device);
        require(frame.framebuffer == initial.framebuffer && (frame.flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) != 0,
                "The candidate did not acquire a drawable");
        check_native(khaoz_gpu_commands_begin(device, list, &refusal), refusal, "begin frame recording");
        check_native(khaoz_gpu_commands_set_framebuffer(device, list, frame.framebuffer, nullptr, &refusal), refusal,
                     "bind presentation framebuffer");
        const khaoz_gpu_color_clear_desc clear{sizeof(khaoz_gpu_color_clear_desc),
                                               KHAOZ_GPU_DESCRIPTOR_VERSION,
                                               0,
                                               index == 0 ? 0.25f : 0.75f,
                                               0.5f,
                                               1.0f,
                                               1.0f};
        check_native(khaoz_gpu_commands_clear_color(device, list, &clear, &refusal), refusal,
                     "record shader-free clear");
        check_native(khaoz_gpu_commands_end(device, list, &refusal), refusal, "seal frame recording");
        check_native(khaoz_gpu_submit(device, list, nullptr, 0, &refusal), refusal, "submit frame");
        check_native(khaoz_gpu_device_frame_boundary(device, &refusal), refusal, "present frame");
    }
    const auto last = read_presentation(device);
    require(last.presents == frames && last.image_submissions == frames && last.acquisitions >= frames &&
                last.sequence > initial.sequence && last.generation == initial.generation,
            "The candidate did not submit and present both clear frames");
    std::cout << "candidate-frames=" << last.presents << " acquires=" << last.acquisitions
              << " image-writers=" << last.image_submissions << " pixels=" << last.width << 'x' << last.height
              << " format=" << last.format << " generation=" << last.generation << " sequence=" << last.sequence
              << std::endl;
    check_native(khaoz_gpu_resource_destroy(device, list, &refusal), refusal, "release frame command list");
}

void print_admission(khaoz_gpu_handle token, VkDriverId expected) {
    const auto device = khaoz::vulkan::device_for(token);
    const auto& physical = device->physical;
    require(physical.driver_id == expected, "The candidate selected an unexpected Vulkan driver");
    require(physical.presentation.has_value() && device->present_queue() != VK_NULL_HANDLE,
            "The candidate did not open a presenting queue");
    const auto& admitted = *physical.presentation;
    std::cout << "candidate-api=" << physical.properties.apiVersion
              << " driver-version=" << physical.properties.driverVersion << " driver-id=" << physical.driver_id
              << " uuid=";
    for (const auto byte : physical.persistent_id)
        std::cout << std::hex << std::setw(2) << std::setfill('0') << static_cast<unsigned>(byte);
    std::cout << std::dec << " graphics-family=" << admitted.graphics_family
              << " present-family=" << admitted.present_family << " formats=" << admitted.format_count
              << " present-modes=" << admitted.mode_count << std::endl;
    for (const auto& family : admitted.support)
        std::cout << "vkGetPhysicalDeviceSurfaceSupportKHR family=" << family.family
                  << " graphics-compute=" << family.graphics_compute << " present=" << family.presents << std::endl;
    const auto info = device->describe();
    require(info.validation_armed != 0, "The candidate did not arm Vulkan validation");
    require(info.validation_errors == 0, "Vulkan validation reported errors during candidate admission");
}

} // namespace

int main(int argc, char** argv) {
    if (argc < 2 || argc > 3 || (argc == 3 && std::string_view(argv[2]) != "swiftshader"))
        return 2;
    const auto expected = argc == 3 ? VK_DRIVER_ID_GOOGLE_SWIFTSHADER : VK_DRIVER_ID_MESA_LLVMPIPE;
    validation_sink sink;
    try {
        const window wnd(argv[1]);
        const auto request = request_for(wnd, sink);
        std::cout << "candidate-window-kind=" << request.window.kind << " abi=" << khaoz_native_abi_version()
                  << std::endl;
        khaoz_gpu_handle token{};
        khaoz_gpu_refusal refusal{};
        check_native(khaoz_gpu_device_create_windowed(&request, &token, &refusal), refusal,
                     "khaoz_gpu_device_create_windowed");
        try {
            print_admission(token, expected);
            clear_and_present(token);
        } catch (...) {
            check_native(khaoz_gpu_device_destroy(token, &refusal), refusal, "khaoz_gpu_device_destroy");
            throw;
        }
        check_native(khaoz_gpu_device_destroy(token, &refusal), refusal, "khaoz_gpu_device_destroy");
        require(sink.errors == 0, "Vulkan validation reported errors during candidate teardown");
        std::cout << "candidate-admission=observed validation-errors=" << sink.errors.load()
                  << " validation-warnings=" << sink.warnings.load() << std::endl;
        return 0;
    } catch (const std::exception& error) {
        std::cerr << "candidate-admission=unqualified " << error.what() << " validation-errors=" << sink.errors.load()
                  << std::endl;
        return 1;
    }
}
