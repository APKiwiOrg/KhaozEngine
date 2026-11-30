#include "gpu/abi_u32.hpp"
#include "gpu_mipmap_shader_fixture.hpp"
#include "gpu_test_device.hpp"

#if !defined(_WIN32)
#include "gpu_wait_control.hpp"
#endif

#include <algorithm>
#include <array>
#include <span>

namespace {

using khaoz::gpu::abi_u32;
using namespace khaoz::gpu::test;

constexpr auto rgba = abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM);
constexpr auto sampled = abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED);
constexpr auto mip_usage = sampled | abi_u32(KHAOZ_GPU_TEXTURE_GENERATE_MIPMAPS);
using pixel = std::array<uint8_t, 4>;

struct shape {
    uint32_t width;
    uint32_t height;
};

constexpr shape base{8, 4};
constexpr uint32_t last_level = 3;
constexpr pixel average{128, 128, 128, 255};

khaoz_gpu_device_desc sync_mip_request() {
    auto request = headless_request();
    request.validation = abi_u32(KHAOZ_GPU_VALIDATION_SYNC);
    return request;
}

khaoz_gpu_texture_desc image(shape size, uint32_t usage, uint32_t levels = 1) {
    return {sizeof(khaoz_gpu_texture_desc),
            KHAOZ_GPU_DESCRIPTOR_VERSION,
            size.width,
            size.height,
            levels,
            1,
            rgba,
            usage,
            1,
            0};
}

pixel checker(shape size, uint32_t x, uint32_t y, uint32_t level) {
    const uint8_t red = level == 0 ? ((x + y) % 2 == 0 ? 32 : 224) : 128;
    const uint8_t green = size.width == 1 ? 128 : (x < size.width / 2 ? 32 : 224);
    const uint8_t blue = size.height == 1 ? 128 : (y < size.height / 2 ? 48 : 208);
    return {red, green, blue, 255};
}

khaoz_gpu_handle upload_checker(const headless& gpu) {
    const auto texture = gpu.texture(image(base, mip_usage, last_level + 1));
    std::array<pixel, size_t{base.width} * base.height> bytes{};
    for (uint32_t y = 0; y < base.height; ++y) {
        for (uint32_t x = 0; x < base.width; ++x)
            bytes[size_t{y} * base.width + x] = checker(base, x, y, 0);
    }

    const khaoz_gpu_texture_region region{sizeof(region), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0, 0, base.width,
                                          base.height};
    ok(khaoz_gpu_texture_update(gpu.id, texture, &region, bytes.data(), static_cast<uint32_t>(sizeof(bytes)), nullptr));
    return texture;
}

void submit(const headless& gpu, khaoz_gpu_handle commands) {
    ok(khaoz_gpu_commands_end(gpu.id, commands, nullptr));
    ok(khaoz_gpu_submit(gpu.id, commands, nullptr, 0, nullptr));
}

#if !defined(_WIN32)
uint32_t wait(const headless& gpu, uint64_t timeout) {
    uint32_t completed{};
    ok(khaoz_gpu_device_wait(gpu.id, timeout, &completed, nullptr));
    return completed;
}
#endif

void generate(const headless& gpu, khaoz_gpu_handle texture) {
    const auto commands = gpu.recording();
    ok(khaoz_gpu_commands_generate_mipmaps(gpu.id, commands, texture, nullptr));
    submit(gpu, commands);
}

void check_plane(const headless& gpu, khaoz_gpu_handle texture, shape size, uint32_t level) {
    const auto staging = gpu.texture(image(size, abi_u32(KHAOZ_GPU_TEXTURE_STAGING)));
    const auto commands = gpu.recording();
    const khaoz_gpu_texture_copy_desc copy{sizeof(copy), KHAOZ_GPU_DESCRIPTOR_VERSION, level, 0, 0, 0, size.width,
                                           size.height};
    ok(khaoz_gpu_commands_copy_texture(gpu.id, commands, texture, staging, &copy, nullptr));
    submit(gpu, commands);

    khaoz_gpu_texture_mapping mapped{};
    ok(khaoz_gpu_texture_try_map(gpu.id, staging, 0, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, nullptr));
    REQUIRE(mapped.data != nullptr);
    const auto bytes = std::span(static_cast<const uint8_t*>(mapped.data), mapped.size_bytes);
    for (uint32_t y = 0; y < size.height; ++y) {
        for (uint32_t x = 0; x < size.width; ++x) {
            const auto offset = size_t{y} * mapped.row_pitch + size_t{x} * sizeof(pixel);
            REQUIRE(offset + sizeof(pixel) <= bytes.size());
            const auto expected = size.width == 1 && size.height == 1 ? average : checker(size, x, y, level);
            CHECK(std::ranges::equal(bytes.subspan(offset, sizeof(pixel)), expected));
        }
    }
    ok(khaoz_gpu_texture_unmap(gpu.id, staging, nullptr));
}

#if !defined(_WIN32)
khaoz_gpu_handle sampled_layout(const headless& gpu) {
    const std::array elements{
        khaoz_gpu_resource_layout_element{sizeof(khaoz_gpu_resource_layout_element), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                          abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY),
                                          abi_u32(KHAOZ_GPU_SHADER_FRAGMENT), 0},
        khaoz_gpu_resource_layout_element{sizeof(khaoz_gpu_resource_layout_element), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                          abi_u32(KHAOZ_GPU_RESOURCE_SAMPLER), abi_u32(KHAOZ_GPU_SHADER_FRAGMENT), 0}};
    const khaoz_gpu_resource_layout_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, elements.data(), 2};
    khaoz_gpu_handle result{};
    ok(khaoz_gpu_resource_layout_create(gpu.id, &desc, &result, nullptr));
    return result;
}

struct sampled_resources {
    khaoz_gpu_handle layout;
    khaoz_gpu_handle texture;
};

khaoz_gpu_handle sampled_set(const headless& gpu, sampled_resources resources) {
    constexpr auto clamp = abi_u32(KHAOZ_GPU_ADDRESS_CLAMP);
    const khaoz_gpu_sampler_desc sampler_desc{
        sizeof(sampler_desc), KHAOZ_GPU_DESCRIPTOR_VERSION, clamp, clamp, clamp, abi_u32(KHAOZ_GPU_FILTER_POINT), 1, 0};
    khaoz_gpu_handle sampler{};
    ok(khaoz_gpu_sampler_create(gpu.id, &sampler_desc, &sampler, nullptr));
    const std::array elements{
        khaoz_gpu_resource_binding{sizeof(khaoz_gpu_resource_binding), KHAOZ_GPU_DESCRIPTOR_VERSION, resources.texture,
                                   0, 0},
        khaoz_gpu_resource_binding{sizeof(khaoz_gpu_resource_binding), KHAOZ_GPU_DESCRIPTOR_VERSION, sampler, 0, 0}};
    const khaoz_gpu_resource_set_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, resources.layout,
                                           elements.data(), 2};
    khaoz_gpu_handle result{};
    ok(khaoz_gpu_resource_set_create(gpu.id, &desc, &result, nullptr));
    return result;
}

khaoz_gpu_handle sampled_pipeline(const headless& gpu, khaoz_gpu_handle layout) {
    constexpr auto bytes = static_cast<uint32_t>(mipmap_shader_words.size() * sizeof(uint32_t));
    const khaoz_gpu_shader_stage_desc vertex{
        sizeof(vertex), KHAOZ_GPU_DESCRIPTOR_VERSION, mipmap_shader_words.data(), "vert", bytes, 4, 0};
    auto fragment = vertex;
    fragment.entry_point = "frag";
    const std::array bindings{khaoz_gpu_shader_binding{sizeof(khaoz_gpu_shader_binding), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                       0, 0, abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY)},
                              khaoz_gpu_shader_binding{sizeof(khaoz_gpu_shader_binding), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                       0, 1, abi_u32(KHAOZ_GPU_RESOURCE_SAMPLER)}};
    const khaoz_gpu_shader_program_desc program_desc{
        sizeof(program_desc), KHAOZ_GPU_DESCRIPTOR_VERSION, &vertex, &fragment, bindings.data(), 2};
    khaoz_gpu_handle program{};
    ok(khaoz_gpu_shader_program_create(gpu.id, &program_desc, &program, nullptr));

    const khaoz_gpu_pipeline_attachment color{sizeof(color), KHAOZ_GPU_DESCRIPTOR_VERSION, rgba, 0, 0, 0, 0, 0, 0, 0};
    khaoz_gpu_graphics_pipeline_desc desc{};
    desc.size = sizeof(desc);
    desc.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    desc.program = program;
    desc.layouts = &layout;
    desc.layout_count = 1;
    desc.colors = &color;
    desc.color_count = 1;
    desc.depth_clip = 1;
    desc.sample_count = 1;
    desc.topology = abi_u32(KHAOZ_GPU_TOPOLOGY_TRIANGLE_LIST);
    desc.cull = abi_u32(KHAOZ_GPU_CULL_NONE);
    khaoz_gpu_handle pipeline{};
    ok(khaoz_gpu_graphics_pipeline_create(gpu.id, &desc, &pipeline, nullptr));
    return pipeline;
}
#endif

} // namespace

TEST_SUITE("GpuDevice") {
    TEST_CASE("MipBlitsLeaveBaseAndFilterEveryScale") {
        headless gpu{sync_mip_request()};
        const auto texture = upload_checker(gpu);
        generate(gpu, texture);
        check_plane(gpu, texture, base, 0);
        check_plane(gpu, texture, {2, 1}, 2);
        check_plane(gpu, texture, {1, 1}, last_level);
        gpu.verify_and_close();
    }

    TEST_CASE("MipAdmissionChecksLayerCountWithoutArrayViewFlag") {
        headless gpu;
        auto desc = image(base, mip_usage, last_level + 1);
        desc.array_layers = 2;
        khaoz_gpu_handle texture{};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_texture_create(gpu.id, &desc, &texture, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_UNSUPPORTED));
        desc.array_layers = 1;
        CHECK(gpu.texture(desc) != 0);
        gpu.verify_and_close();
    }
}

#if !defined(_WIN32)
TEST_SUITE("GpuWait") {
    TEST_CASE("GeneratedMipChainIsSampledByTheNextSubmission") {
        const wait_control control;
        control.invoke(gpu_fixture_command::require_sync_validation);
        headless gpu{sync_mip_request()};
        control.invoke(gpu_fixture_command::observe_mipmap_view);
        constexpr shape size{1, 1};
        const auto texture = upload_checker(gpu);
        const auto output = gpu.texture(image(size, abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET)));
        const khaoz_gpu_framebuffer_desc frame{sizeof(frame), KHAOZ_GPU_DESCRIPTOR_VERSION, &output, 1, 0};
        khaoz_gpu_handle framebuffer{};
        ok(khaoz_gpu_framebuffer_create(gpu.id, &frame, &framebuffer, nullptr));
        const auto layout = sampled_layout(gpu);
        const auto set = sampled_set(gpu, {.layout = layout, .texture = texture});
        const auto pipeline = sampled_pipeline(gpu, layout);
        generate(gpu, texture);
        CHECK(control.mipmap_state().ordered);

        const auto commands = gpu.recording();
        ok(khaoz_gpu_commands_set_framebuffer(gpu.id, commands, framebuffer, nullptr, nullptr));
        ok(khaoz_gpu_commands_set_pipeline(gpu.id, commands, pipeline, nullptr));
        ok(khaoz_gpu_commands_set_graphics_resource_set(gpu.id, commands, set, 0, 0, nullptr));
        const khaoz_gpu_draw_desc draw{sizeof(draw), KHAOZ_GPU_DESCRIPTOR_VERSION, 3, 1, 0, 0};
        ok(khaoz_gpu_commands_draw(gpu.id, commands, &draw, nullptr));
        submit(gpu, commands);

        check_plane(gpu, output, size, 0);
        gpu.verify_and_close();
    }

    TEST_CASE("MipGenerationBreaksRenderingAndOrdersAdjacentBlits") {
        const wait_control control;
        control.invoke(gpu_fixture_command::require_sync_validation);
        headless gpu{sync_mip_request()};
        control.invoke(gpu_fixture_command::observe_mipmap_view);
        const auto texture = upload_checker(gpu);

        constexpr shape size{1, 1};
        const auto sampled_pixel = gpu.texture(image(size, sampled));
        const khaoz_gpu_texture_region region{sizeof(region), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0, 0, 1, 1};
        ok(khaoz_gpu_texture_update(gpu.id, sampled_pixel, &region, average.data(),
                                    static_cast<uint32_t>(average.size()), nullptr));
        const auto output = gpu.texture(image(size, abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET)));
        const khaoz_gpu_framebuffer_desc frame{sizeof(frame), KHAOZ_GPU_DESCRIPTOR_VERSION, &output, 1, 0};
        khaoz_gpu_handle framebuffer{};
        ok(khaoz_gpu_framebuffer_create(gpu.id, &frame, &framebuffer, nullptr));
        const auto layout = sampled_layout(gpu);
        const auto set = sampled_set(gpu, {.layout = layout, .texture = sampled_pixel});
        const auto pipeline = sampled_pipeline(gpu, layout);

        const auto commands = gpu.recording();
        ok(khaoz_gpu_commands_set_framebuffer(gpu.id, commands, framebuffer, nullptr, nullptr));
        ok(khaoz_gpu_commands_set_pipeline(gpu.id, commands, pipeline, nullptr));
        ok(khaoz_gpu_commands_set_graphics_resource_set(gpu.id, commands, set, 0, 0, nullptr));
        const khaoz_gpu_draw_desc draw{sizeof(draw), KHAOZ_GPU_DESCRIPTOR_VERSION, 3, 1, 0, 0};
        ok(khaoz_gpu_commands_draw(gpu.id, commands, &draw, nullptr));
        ok(khaoz_gpu_commands_generate_mipmaps(gpu.id, commands, texture, nullptr));

        const auto observed = control.mipmap_state();
        REQUIRE(observed.pass_broken);
        REQUIRE(observed.adjacent_blits_ordered);
        submit(gpu, commands);
        check_plane(gpu, output, size, 0);
        check_plane(gpu, texture, {2, 1}, 2);
        gpu.verify_and_close();
    }

    TEST_CASE("RevokedMipTextureRetiresWithItsRecording") {
        const wait_control control;
        control.invoke(gpu_fixture_command::require_sync_validation);
        headless gpu{sync_mip_request()};
        control.invoke(gpu_fixture_command::observe_mipmap_view);
        const auto texture = upload_checker(gpu);
        REQUIRE(wait(gpu, forever) == 1);
        const auto commands = gpu.recording();
        ok(khaoz_gpu_commands_generate_mipmaps(gpu.id, commands, texture, nullptr));
        ok(khaoz_gpu_resource_destroy(gpu.id, texture, nullptr));
        REQUIRE(control.mipmap_state().live);
        submit(gpu, commands);
        CHECK(wait(gpu, 0) == 0);
        CHECK(control.mipmap_state().live);
        REQUIRE(wait(gpu, forever) == 1);
        CHECK_FALSE(control.mipmap_state().live);
        gpu.verify_and_close();
    }
}
#endif
