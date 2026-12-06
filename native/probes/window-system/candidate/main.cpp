#include "gpu/vulkan/dispatch.hpp"
#include "probe.hpp"

#include <algorithm>
#include <array>
#include <atomic>
#include <cstdlib>
#include <iomanip>
#include <iostream>
#include <span>

namespace {

constexpr int frame_failure_exit = 3;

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

void report_native(khaoz_status status, const khaoz_gpu_refusal& refusal, const char* operation) {
    std::cerr << "candidate-operation=" << operation << " status=" << status << " reason=" << refusal.reason
              << " kind=" << refusal.actual_kind << " value=" << refusal.invalid_value
              << " driver-result=" << refusal.driver_result
              << " driver-call=" << (refusal.driver_call == nullptr ? "none" : refusal.driver_call) << std::endl;
}

void check_native(khaoz_status status, const khaoz_gpu_refusal& refusal, const char* operation) {
    if (status == KHAOZ_OK)
        return;
    report_native(status, refusal, operation);
    throw std::runtime_error(operation);
}

void close_window_device(khaoz_gpu_handle token) noexcept {
    constexpr auto operation = "khaoz_gpu_device_destroy";
    khaoz_gpu_refusal refusal{};
    auto status = khaoz_gpu_device_destroy(token, &refusal);
    if (status != KHAOZ_OK && refusal.reason == KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE) {
        report_native(status, refusal, operation);
        std::cerr << "candidate-close=retrying" << std::endl;
        SDL_PumpEvents();
        status = khaoz_gpu_device_destroy(token, &refusal);
    }
    if (status != KHAOZ_OK) {
        report_native(status, refusal, operation);
        std::cerr << "candidate-close=abandoned" << std::endl;
        // The live Vulkan borrower still holds the SDL window and validation context.
        std::_Exit(frame_failure_exit);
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

void resize(khaoz_gpu_handle device, VkExtent2D extent) {
    const khaoz_gpu_presentation_config config{sizeof(config),
                                               KHAOZ_GPU_DESCRIPTOR_VERSION,
                                               KHAOZ_GPU_PRESENTATION_FIELD_EXTENT,
                                               extent.width,
                                               extent.height,
                                               0,
                                               0};
    khaoz_gpu_refusal refusal{};
    check_native(khaoz_gpu_device_configure_presentation(device, &config, &refusal), refusal,
                 "configure window extent");
    check_native(khaoz_gpu_device_frame_boundary(device, &refusal), refusal, "apply window extent");
}

void enable_capture(khaoz_gpu_handle device, const khaoz_gpu_presentation_snapshot& initial) {
    require((initial.flags & KHAOZ_GPU_PRESENTATION_CAPTURE_SUPPORTED) != 0, "Surface lacks transfer source usage");
    require((initial.flags & KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED) == 0, "Capture was enabled before the request");
    const khaoz_gpu_presentation_config config{
        sizeof(config), KHAOZ_GPU_DESCRIPTOR_VERSION, KHAOZ_GPU_PRESENTATION_FIELD_CAPTURE, 0, 0, 0, 1};
    khaoz_gpu_refusal refusal{};
    check_native(khaoz_gpu_device_configure_presentation(device, &config, &refusal), refusal, "request capture");
    const auto pending = read_presentation(device);
    require((pending.flags & KHAOZ_GPU_PRESENTATION_CAPTURE_REQUESTED) != 0 &&
                (pending.flags & KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED) == 0,
            "The capture request changed the held image");
    check_native(khaoz_gpu_device_frame_boundary(device, &refusal), refusal, "apply capture request");
}

using rgba = std::array<uint8_t, 4>;

class frame_capture {
  public:
    frame_capture(khaoz_gpu_handle device, const khaoz_gpu_presentation_snapshot& frame, bool via_image)
        : device_(device), width_(frame.width), height_(frame.height), format_(frame.format) {
        require((frame.flags & KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED) != 0, "Candidate frame is not copyable");
        khaoz_gpu_refusal refusal{};
        try {
            check_native(khaoz_gpu_fence_create(device_, &fence, &refusal), refusal, "create capture fence");
            staging_ = texture(KHAOZ_GPU_TEXTURE_STAGING);
            if (via_image)
                image_ = texture(KHAOZ_GPU_TEXTURE_SAMPLED);
        } catch (...) {
            release();
            throw;
        }
    }

    ~frame_capture() { release(); }
    frame_capture(const frame_capture&) = delete;
    frame_capture& operator=(const frame_capture&) = delete;

    void record(khaoz_gpu_handle list, const frame_capture* prior) const {
        khaoz_gpu_refusal refusal{};
        if (prior != nullptr) {
            const auto status = khaoz_gpu_commands_copy_swapchain_color(device_, list, prior->staging_, &refusal);
            require(status == KHAOZ_ERROR_INVALID_ARGUMENT && refusal.reason == KHAOZ_GPU_REASON_SWAPCHAIN_COPY_SHAPE &&
                        refusal.subject == prior->staging_ && refusal.limit == width_ &&
                        refusal.invalid_value == height_ && refusal.actual_kind == format_,
                    "Capture did not refuse the previous generation's extent");
        }
        const auto target = image_ == 0 ? staging_ : image_;
        check_native(khaoz_gpu_commands_copy_swapchain_color(device_, list, target, &refusal), refusal,
                     "record swapchain capture");
        if (image_ != 0) {
            check_native(khaoz_gpu_commands_copy_texture(device_, list, image_, staging_, nullptr, &refusal), refusal,
                         "record capture image to staging");
        }
    }

    void verify(rgba expected, const char* phase) const {
        khaoz_gpu_refusal refusal{};
        khaoz_gpu_texture_mapping mapped{};
        check_native(khaoz_gpu_texture_try_map(device_, staging_, fence, KHAOZ_GPU_MAP_READ, &mapped, &refusal),
                     refusal, "map fenced capture");
        require(mapped.data != nullptr, "Capture fence did not make staging readable");
        const auto row_bytes = uint64_t{width_} * expected.size();
        const bool layout_ok =
            mapped.row_pitch == row_bytes && mapped.size_bytes == uint64_t{mapped.row_pitch} * height_;
        const bool named_format = format_ == KHAOZ_GPU_FORMAT_BGRA8_UNORM || format_ == KHAOZ_GPU_FORMAT_RGBA8_UNORM;
        if (format_ == KHAOZ_GPU_FORMAT_BGRA8_UNORM)
            std::swap(expected[0], expected[2]);
        bool pixels_match = named_format && layout_ok;
        const auto* bytes = static_cast<const uint8_t*>(mapped.data);
        for (uint32_t y = 0; pixels_match && y < height_; ++y) {
            const auto* row = bytes + uint64_t{y} * mapped.row_pitch;
            for (uint32_t x = 0; pixels_match && x < width_; ++x)
                pixels_match = std::ranges::equal(expected, std::span{row + x * expected.size(), expected.size()});
        }
        check_native(khaoz_gpu_texture_unmap(device_, staging_, &refusal), refusal, "unmap fenced capture");
        require(layout_ok, "Capture staging layout did not match the framebuffer");
        require(pixels_match, "Captured pixels did not match the clear");
        std::cout << "candidate-capture=" << phase << " pixels=" << width_ << 'x' << height_ << " format=" << format_
                  << " row-pitch=" << mapped.row_pitch << " bytes=" << mapped.size_bytes
                  << " first-texel=" << unsigned{expected[0]} << ',' << unsigned{expected[1]} << ','
                  << unsigned{expected[2]} << ',' << unsigned{expected[3]} << std::endl;
    }

    khaoz_gpu_handle fence{};

  private:
    khaoz_gpu_handle texture(khaoz_gpu_texture_usage usage) const {
        const khaoz_gpu_texture_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, width_, height_, 1, 1,
                                          format_,      static_cast<uint32_t>(usage), 1,      0};
        khaoz_gpu_handle handle{};
        khaoz_gpu_refusal refusal{};
        check_native(khaoz_gpu_texture_create(device_, &desc, &handle, &refusal), refusal, "create capture texture");
        return handle;
    }

    void release() const noexcept {
        for (const auto handle : {image_, staging_, fence}) {
            if (handle != 0)
                static_cast<void>(khaoz_gpu_resource_destroy(device_, handle, nullptr));
        }
    }

    khaoz_gpu_handle device_;
    uint32_t width_;
    uint32_t height_;
    uint32_t format_;
    khaoz_gpu_handle staging_{};
    khaoz_gpu_handle image_{};
};

VkExtent2D drawable_pixels(const window& wnd) {
    int width{}, height{};
    require(SDL_GetWindowSizeInPixels(wnd.handle, &width, &height), SDL_GetError());
    require(width > 0 && height > 0, "Window has no drawable extent");
    return {static_cast<uint32_t>(width), static_cast<uint32_t>(height)};
}

void clear_and_present(khaoz_gpu_handle device, khaoz_gpu_handle list, const khaoz_gpu_presentation_snapshot& frame,
                       rgba color, const frame_capture* capture = nullptr, const frame_capture* prior = nullptr) {
    require(frame.framebuffer != 0 && frame.width > 0 && frame.height > 0 && frame.generation > 0 &&
                (frame.flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) != 0,
            "The candidate did not acquire a sized drawable");
    khaoz_gpu_refusal refusal{};
    check_native(khaoz_gpu_commands_begin(device, list, &refusal), refusal, "begin frame recording");
    check_native(khaoz_gpu_commands_set_framebuffer(device, list, frame.framebuffer, nullptr, &refusal), refusal,
                 "bind presentation framebuffer");
    const khaoz_gpu_color_clear_desc clear{
        sizeof(clear),    KHAOZ_GPU_DESCRIPTOR_VERSION, 0, color[0] / 255.0f, color[1] / 255.0f, color[2] / 255.0f,
        color[3] / 255.0f};
    check_native(khaoz_gpu_commands_clear_color(device, list, &clear, &refusal), refusal, "record shader-free clear");
    if (capture != nullptr)
        capture->record(list, prior);
    check_native(khaoz_gpu_commands_end(device, list, &refusal), refusal, "seal frame recording");
    check_native(khaoz_gpu_submit(device, list, capture != nullptr ? &capture->fence : nullptr,
                                  capture != nullptr ? 1u : 0u, &refusal),
                 refusal, "submit frame");
    if (capture != nullptr) {
        uint32_t completed{};
        check_native(khaoz_gpu_device_wait(device, 5'000'000'000, &completed, &refusal), refusal,
                     "wait for the probe's graphics work");
        require(completed != 0 && read_presentation(device).presents == frame.presents,
                "Capture evidence must precede presentation");
        capture->verify(color, "before-present");
    }
    check_native(khaoz_gpu_device_frame_boundary(device, &refusal), refusal, "present frame");
    const auto presented = read_presentation(device);
    require(presented.presents > frame.presents && presented.image_submissions > frame.image_submissions,
            "The candidate did not submit and present the clear");
}

void print_frame(const char* phase, const khaoz_gpu_presentation_snapshot& frame) {
    std::cout << "candidate-phase=" << phase << " pixels=" << frame.width << 'x' << frame.height
              << " format=" << frame.format << " generation=" << frame.generation << " sequence=" << frame.sequence
              << " presents=" << frame.presents << " acquires=" << frame.acquisitions << std::endl;
}

void recover_window(const window& wnd, khaoz_gpu_handle device) {
    enable_capture(device, read_presentation(device));
    const auto initial = read_presentation(device);
    const auto starting_pixels = drawable_pixels(wnd);
    khaoz_gpu_handle list{};
    khaoz_gpu_refusal refusal{};
    check_native(khaoz_gpu_commands_create(device, &list, &refusal), refusal, "create command list");
    constexpr rgba first_color{255, 0, 0, 255};
    const frame_capture first(device, initial, false);
    clear_and_present(device, list, initial, first_color, &first);
    print_frame("initial", read_presentation(device));

    constexpr int wider = 479;
    constexpr int taller = 359;
    require(SDL_SetWindowSize(wnd.handle, wider, taller), SDL_GetError());
    require(SDL_SyncWindow(wnd.handle), SDL_GetError());
    SDL_PumpEvents();
    const auto new_pixels = drawable_pixels(wnd);
    require(new_pixels.width != starting_pixels.width && new_pixels.height != starting_pixels.height,
            "The host did not resize its drawable");
    resize(device, new_pixels);
    const auto resized = read_presentation(device);
    require(resized.width == new_pixels.width && resized.height == new_pixels.height &&
                resized.framebuffer == initial.framebuffer && resized.generation > initial.generation,
            "The candidate did not publish the resized swapchain");
    const frame_capture second(device, resized, true);
    clear_and_present(device, list, resized, {0, 255, 255, 255}, &second, &first);
    first.verify(first_color, "after-resize");
    print_frame("resized", read_presentation(device));

    // xdg-shell has no client restore request for a minimized toplevel.
    const bool host_can_restore = std::string_view(SDL_GetCurrentVideoDriver()) != "wayland";
    const bool minimize_requested = host_can_restore && SDL_MinimizeWindow(wnd.handle);
    if (minimize_requested)
        static_cast<void>(SDL_SyncWindow(wnd.handle));
    SDL_PumpEvents();
    const bool minimized = (SDL_GetWindowFlags(wnd.handle) & SDL_WINDOW_MINIMIZED) != 0;
    if (minimized) {
        resize(device, {});
        const auto unavailable = read_presentation(device);
        require((unavailable.flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) == 0 &&
                    unavailable.framebuffer == initial.framebuffer && unavailable.width > 0 && unavailable.height > 0,
                "The candidate did not suspend presentation on minimize");
        print_frame("minimized-orphan", unavailable);
        require(SDL_RestoreWindow(wnd.handle), SDL_GetError());
        require(SDL_SyncWindow(wnd.handle), SDL_GetError());
        SDL_PumpEvents();
        require((SDL_GetWindowFlags(wnd.handle) & SDL_WINDOW_MINIMIZED) == 0, "The host did not restore its window");
    } else {
        std::cout << "candidate-minimize=unavailable-in-session" << std::endl;
        require(SDL_SetWindowSize(wnd.handle, static_cast<int>(starting_pixels.width),
                                  static_cast<int>(starting_pixels.height)),
                SDL_GetError());
        require(SDL_SyncWindow(wnd.handle), SDL_GetError());
        SDL_PumpEvents();
    }
    const auto restored_pixels = drawable_pixels(wnd);
    resize(device, restored_pixels);
    const auto restored = read_presentation(device);
    require(restored.framebuffer == initial.framebuffer && restored.generation > resized.generation &&
                restored.width == restored_pixels.width && restored.height == restored_pixels.height,
            "The candidate did not publish the restored swapchain");
    clear_and_present(device, list, restored, {0, 255, 0, 255});
    print_frame("restored", read_presentation(device));
    check_native(khaoz_gpu_resource_destroy(device, list, &refusal), refusal, "release frame command list");
}

void print_admission(const khaoz::vulkan::adapter& physical, const khaoz::vulkan::surface_admission& admitted) {
    std::cout << "candidate-api=" << physical.properties.apiVersion
              << " driver-version=" << physical.properties.driverVersion << " driver-id=" << physical.driver_id
              << " uuid=";
    for (const auto byte : physical.persistent_id)
        std::cout << std::hex << std::setw(2) << std::setfill('0') << static_cast<unsigned>(byte);
    std::cout << std::dec << " graphics-family=" << admitted.graphics_family
              << " present-family=" << admitted.present_family << " formats=" << admitted.format_count
              << " present-modes=" << admitted.mode_count << " completion=" << admitted.fence_extension << std::endl;
    for (const auto& family : admitted.support)
        std::cout << "vkGetPhysicalDeviceSurfaceSupportKHR family=" << family.family
                  << " graphics-compute=" << family.graphics_compute << " present=" << family.presents << std::endl;
}

} // namespace

int main(int argc, char** argv) {
    if (argc < 2 || argc > 3 || (argc == 3 && std::string_view(argv[2]) != "swiftshader"))
        return 2;
    const auto expected = argc == 3 ? VK_DRIVER_ID_GOOGLE_SWIFTSHADER : VK_DRIVER_ID_MESA_LLVMPIPE;
    validation_sink sink;
    bool admitted{};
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
            const auto device = khaoz::vulkan::device_for(token);
            const auto& physical = device->physical;
            require(physical.driver_id == expected, "The candidate selected an unexpected Vulkan driver");
            require(physical.presentation.has_value() && device->present_queue() != VK_NULL_HANDLE,
                    "The candidate did not open a presenting queue");
            admitted = true;
            print_admission(physical, physical.presentation.value());
            const auto info = device->describe();
            require(info.validation_armed != 0, "The candidate did not arm Vulkan validation");
            require(info.validation_errors == 0, "Vulkan validation reported errors during candidate admission");
            recover_window(wnd, token);
        } catch (...) {
            close_window_device(token);
            throw;
        }
        close_window_device(token);
        std::cout << "candidate-close=completed" << std::endl;
        require(sink.errors == 0, "Vulkan validation reported errors during candidate teardown");
        std::cout << "candidate-capture-present-completion=observed" << std::endl;
        std::cout << "candidate-admission=observed validation-errors=" << sink.errors.load()
                  << " validation-warnings=" << sink.warnings.load() << std::endl;
        return 0;
    } catch (const std::exception& error) {
        std::cerr << (admitted ? "candidate-frame=failed " : "candidate-admission=unqualified ") << error.what()
                  << " validation-errors=" << sink.errors.load() << std::endl;
        return admitted ? frame_failure_exit : EXIT_FAILURE;
    }
}
