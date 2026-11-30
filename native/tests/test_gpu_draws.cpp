#include "gpu/abi_u32.hpp"
#include "gpu_draw_shader_fixture.hpp"
#include "gpu_test_device.hpp"

#include <algorithm>
#include <array>
#include <span>

namespace {

using khaoz::gpu::abi_u32;
using namespace khaoz::gpu::test;

constexpr auto rgba = abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM);
constexpr uint32_t second_window = 256;
using pixel = std::array<uint8_t, 4>;
constexpr pixel red{255, 0, 0, 255};
constexpr pixel green{0, 255, 0, 255};
constexpr pixel blue{0, 0, 255, 255};
constexpr std::array<float, 4> red_uniform{1, 0, 0, 1};
constexpr std::array<float, 4> green_uniform{0, 1, 0, 1};

khaoz_gpu_device_desc sync_request() {
    auto request = headless_request();
    request.validation = abi_u32(KHAOZ_GPU_VALIDATION_SYNC);
    return request;
}

khaoz_gpu_handle fullscreen_program(khaoz_gpu_handle owner) {
    constexpr auto bytes = static_cast<uint32_t>(draw_shader_words.size() * sizeof(uint32_t));
    const khaoz_gpu_shader_stage_desc vertex{
        sizeof(vertex), KHAOZ_GPU_DESCRIPTOR_VERSION, draw_shader_words.data(), "vert", bytes, 4, 0};
    auto fragment = vertex;
    fragment.entry_point = "frag";
    const khaoz_gpu_shader_binding uniform{sizeof(uniform), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0,
                                           abi_u32(KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER)};
    const khaoz_gpu_shader_program_desc desc{
        sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, &vertex, &fragment, &uniform, 1};
    khaoz_gpu_handle program{};
    ok(khaoz_gpu_shader_program_create(owner, &desc, &program, nullptr));
    return program;
}

khaoz_gpu_handle uniform_layout(khaoz_gpu_handle owner) {
    const khaoz_gpu_resource_layout_element element{sizeof(element), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                    abi_u32(KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER),
                                                    abi_u32(KHAOZ_GPU_SHADER_FRAGMENT), 1};
    const khaoz_gpu_resource_layout_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, &element, 1};
    khaoz_gpu_handle layout{};
    ok(khaoz_gpu_resource_layout_create(owner, &desc, &layout, nullptr));
    return layout;
}

struct fullscreen_fixture {
    headless device{sync_request()};
    static constexpr uint32_t width = 3;
    static constexpr uint32_t height = 2;
    khaoz_gpu_handle target{};
    khaoz_gpu_handle staging{};
    khaoz_gpu_handle framebuffer{};
    khaoz_gpu_handle pipeline{};
    khaoz_gpu_handle constants{};
    khaoz_gpu_handle set{};

    fullscreen_fixture() {
        khaoz_gpu_texture_desc image{sizeof(image),
                                     KHAOZ_GPU_DESCRIPTOR_VERSION,
                                     width,
                                     height,
                                     1,
                                     1,
                                     rgba,
                                     abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET),
                                     1,
                                     0};
        target = device.texture(image);
        image.usage = abi_u32(KHAOZ_GPU_TEXTURE_STAGING);
        staging = device.texture(image);
        const khaoz_gpu_framebuffer_desc frame{sizeof(frame), KHAOZ_GPU_DESCRIPTOR_VERSION, &target, 1, 0};
        ok(khaoz_gpu_framebuffer_create(device.id, &frame, &framebuffer, nullptr));

        const auto layout = uniform_layout(device.id);
        const khaoz_gpu_buffer_desc buffer{sizeof(buffer), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                           second_window + sizeof(red_uniform), abi_u32(KHAOZ_GPU_BUFFER_UNIFORM)};
        ok(khaoz_gpu_buffer_create(device.id, &buffer, &constants, nullptr));
        const khaoz_gpu_resource_binding uniform{sizeof(uniform), KHAOZ_GPU_DESCRIPTOR_VERSION, constants, 0,
                                                 sizeof(red_uniform)};
        const khaoz_gpu_resource_set_desc bindings{sizeof(bindings), KHAOZ_GPU_DESCRIPTOR_VERSION, layout, &uniform, 1};
        ok(khaoz_gpu_resource_set_create(device.id, &bindings, &set, nullptr));

        khaoz_gpu_graphics_pipeline_desc graphics{};
        graphics.size = sizeof(graphics);
        graphics.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        graphics.program = fullscreen_program(device.id);
        graphics.layouts = &layout;
        graphics.layout_count = 1;
        const khaoz_gpu_pipeline_attachment color{
            sizeof(color), KHAOZ_GPU_DESCRIPTOR_VERSION, rgba, 0, 0, 0, 0, 0, 0, 0};
        graphics.colors = &color;
        graphics.color_count = 1;
        graphics.depth_clip = 1;
        graphics.sample_count = 1;
        graphics.topology = abi_u32(KHAOZ_GPU_TOPOLOGY_TRIANGLE_LIST);
        graphics.cull = abi_u32(KHAOZ_GPU_CULL_NONE);
        ok(khaoz_gpu_graphics_pipeline_create(device.id, &graphics, &pipeline, nullptr));
    }

    khaoz_gpu_handle begin() const {
        const auto commands = device.recording();
        ok(khaoz_gpu_commands_update_buffer(device.id, commands, constants, 0, red_uniform.data(), sizeof(red_uniform),
                                            nullptr));
        ok(khaoz_gpu_commands_update_buffer(device.id, commands, constants, second_window, green_uniform.data(),
                                            sizeof(green_uniform), nullptr));
        ok(khaoz_gpu_commands_set_framebuffer(device.id, commands, framebuffer, nullptr, nullptr));
        ok(khaoz_gpu_commands_set_pipeline(device.id, commands, pipeline, nullptr));
        return commands;
    }

    void bind(khaoz_gpu_handle commands, uint32_t offset) const {
        ok(khaoz_gpu_commands_set_graphics_resource_set(device.id, commands, set, 0, offset, nullptr));
    }

    void draw(khaoz_gpu_handle commands) const {
        const khaoz_gpu_draw_desc request{sizeof(request), KHAOZ_GPU_DESCRIPTOR_VERSION, 3, 1, 0, 0};
        ok(khaoz_gpu_commands_draw(device.id, commands, &request, nullptr));
    }

    void verify_pixels(khaoz_gpu_handle commands, std::span<const pixel, size_t{width} * height> expected) {
        ok(khaoz_gpu_commands_copy_texture(device.id, commands, target, staging, nullptr, nullptr));
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        ok(khaoz_gpu_submit(device.id, commands, nullptr, 0, nullptr));
        uint32_t completed{};
        ok(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr));
        REQUIRE(completed == 1);
        khaoz_gpu_texture_mapping mapped{};
        ok(khaoz_gpu_texture_try_map(device.id, staging, 0, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, nullptr));
        REQUIRE(mapped.data != nullptr);
        const auto pixels = std::span(static_cast<const uint8_t*>(mapped.data), mapped.size_bytes);
        const size_t pitch = mapped.row_pitch;
        constexpr size_t row_bytes = width * sizeof(pixel);
        REQUIRE(pitch >= row_bytes);
        REQUIRE(pixels.size() >= (height - 1) * pitch + row_bytes);
        for (size_t y = 0; y < height; ++y) {
            for (size_t x = 0; x < width; ++x) {
                const auto actual = pixels.subspan(y * pitch + x * sizeof(pixel), sizeof(pixel));
                INFO("Pixel (" << x << ", " << y << ") RGBA " << static_cast<unsigned>(actual[0]) << ", "
                               << static_cast<unsigned>(actual[1]) << ", " << static_cast<unsigned>(actual[2]) << ", "
                               << static_cast<unsigned>(actual[3]));
                CHECK(std::ranges::equal(actual, expected[y * width + x]));
            }
        }
        ok(khaoz_gpu_texture_unmap(device.id, staging, nullptr));
        device.verify_and_close();
    }
};

} // namespace

TEST_SUITE("GpuDevice") {
    TEST_CASE("FullscreenDrawRespectsScissorAndMidpassClear") {
        fullscreen_fixture fixture;
        const auto commands = fixture.begin();
        fixture.bind(commands, 0);
        fixture.draw(commands);
        const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0, 1, 1};
        ok(khaoz_gpu_commands_clear_color(fixture.device.id, commands, &clear, nullptr));
        const khaoz_gpu_scissor_desc rect{sizeof(rect), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 2, 1};
        ok(khaoz_gpu_commands_set_scissor(fixture.device.id, commands, &rect, nullptr));
        fixture.draw(commands);
        const std::array expected{blue, red, red, blue, blue, blue};
        fixture.verify_pixels(commands, expected);
    }

    TEST_CASE("DrawSelectsDifferentDynamicUniformWindows") {
        fullscreen_fixture fixture;
        const auto commands = fixture.begin();
        khaoz_gpu_scissor_desc rect{sizeof(rect), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 2, 0, 1, fixture.height};
        ok(khaoz_gpu_commands_set_scissor(fixture.device.id, commands, &rect, nullptr));
        fixture.bind(commands, 0);
        fixture.draw(commands);
        rect.x = 0;
        rect.width = 2;
        ok(khaoz_gpu_commands_set_scissor(fixture.device.id, commands, &rect, nullptr));
        fixture.bind(commands, second_window);
        fixture.draw(commands);
        const std::array expected{green, green, red, green, green, red};
        fixture.verify_pixels(commands, expected);
    }
}
