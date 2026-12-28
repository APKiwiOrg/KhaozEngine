#include "gpu/abi_u32.hpp"
#include "gpu_draw_shader_fixture.hpp"
#include "gpu_framebuffer_fixture.hpp"
#include "gpu_shader_fixture.hpp"
#include "gpu_test_device.hpp"

#include <algorithm>
#include <array>
#include <limits>
#include <span>
#include <string_view>

namespace {

using khaoz::gpu::abi_u32;
using namespace khaoz::gpu::test;

constexpr auto rgba = abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM);
constexpr uint32_t second_window = 256;
constexpr uint32_t uniform_segment_stride = 2 * second_window;
using pixel = std::array<uint8_t, 4>;
constexpr pixel red{255, 0, 0, 255};
constexpr pixel green{0, 255, 0, 255};
constexpr pixel blue{0, 0, 255, 255};
constexpr pixel yellow{255, 255, 0, 255};
enum class uniform_mode : uint8_t { static_uniform, dynamic_uniform, two_dynamic_uniforms };
enum class target_sampling : uint8_t { single, multisampled };
constexpr std::array<float, 4> red_uniform{1, 0, 0, 1};
constexpr std::array<float, 4> green_uniform{0, 1, 0, 1};

khaoz_gpu_device_desc sync_request() {
    auto request = headless_request();
    request.validation = abi_u32(KHAOZ_GPU_VALIDATION_SYNC);
    return request;
}

constexpr khaoz_gpu_shader_binding shader_binding(uint32_t set, uint32_t binding, khaoz_gpu_resource_kind kind) {
    return {sizeof(khaoz_gpu_shader_binding), KHAOZ_GPU_DESCRIPTOR_VERSION, set, binding, abi_u32(kind)};
}

khaoz_gpu_handle fullscreen_program(khaoz_gpu_handle owner, std::string_view fragment_entry,
                                    std::span<const khaoz_gpu_shader_binding> bindings) {
    constexpr auto bytes = static_cast<uint32_t>(draw_shader_words.size() * sizeof(uint32_t));
    const khaoz_gpu_shader_stage_desc vertex{
        sizeof(vertex), KHAOZ_GPU_DESCRIPTOR_VERSION, draw_shader_words.data(), "vert", bytes, 4, 0};
    auto fragment = vertex;
    fragment.entry_point = fragment_entry.data();
    fragment.entry_point_bytes = static_cast<uint32_t>(fragment_entry.size());
    const khaoz_gpu_shader_program_desc desc{sizeof(desc),    KHAOZ_GPU_DESCRIPTOR_VERSION,          &vertex, &fragment,
                                             bindings.data(), static_cast<uint32_t>(bindings.size())};
    khaoz_gpu_handle program{};
    ok(khaoz_gpu_shader_program_create(owner, &desc, &program, nullptr));
    return program;
}

khaoz_gpu_handle fullscreen_program(khaoz_gpu_handle owner, bool dual) {
    const std::array uniforms{shader_binding(0, 0, KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER),
                              shader_binding(0, 1, KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER)};
    return fullscreen_program(owner, dual ? "fragd" : "frag", std::span(uniforms).first(dual ? 2 : 1));
}

khaoz_gpu_handle uniform_layout(khaoz_gpu_handle owner, uniform_mode mode) {
    const khaoz_gpu_resource_layout_element element{
        sizeof(element), KHAOZ_GPU_DESCRIPTOR_VERSION, abi_u32(KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER),
        abi_u32(KHAOZ_GPU_SHADER_FRAGMENT), mode == uniform_mode::static_uniform ? 0u : 1u};
    const std::array elements{element, element};
    const khaoz_gpu_resource_layout_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, elements.data(),
                                              mode == uniform_mode::two_dynamic_uniforms ? 2u : 1u};
    khaoz_gpu_handle layout{};
    ok(khaoz_gpu_resource_layout_create(owner, &desc, &layout, nullptr));
    return layout;
}

constexpr khaoz_gpu_pipeline_attachment fullscreen_color{
    sizeof(khaoz_gpu_pipeline_attachment), KHAOZ_GPU_DESCRIPTOR_VERSION, rgba, 0, 0, 0, 0, 0, 0, 0};

khaoz_gpu_graphics_pipeline_desc fullscreen_pipeline(khaoz_gpu_handle program,
                                                     std::span<const khaoz_gpu_handle> layouts, uint32_t samples = 1) {
    khaoz_gpu_graphics_pipeline_desc graphics{};
    graphics.size = sizeof(graphics);
    graphics.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    graphics.program = program;
    graphics.layouts = layouts.data();
    graphics.layout_count = static_cast<uint32_t>(layouts.size());
    graphics.colors = &fullscreen_color;
    graphics.color_count = 1;
    graphics.depth_clip = 1;
    graphics.sample_count = samples;
    graphics.topology = abi_u32(KHAOZ_GPU_TOPOLOGY_TRIANGLE_LIST);
    graphics.cull = abi_u32(KHAOZ_GPU_CULL_NONE);
    return graphics;
}

khaoz_gpu_handle storage_layout(khaoz_gpu_handle owner, khaoz_gpu_resource_kind kind) {
    const khaoz_gpu_resource_layout_element element{sizeof(element), KHAOZ_GPU_DESCRIPTOR_VERSION, abi_u32(kind),
                                                    abi_u32(KHAOZ_GPU_SHADER_FRAGMENT), 0};
    const khaoz_gpu_resource_layout_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, &element, 1};
    khaoz_gpu_handle layout{};
    ok(khaoz_gpu_resource_layout_create(owner, &desc, &layout, nullptr));
    return layout;
}

khaoz_gpu_handle storage_buffer(khaoz_gpu_handle owner) {
    const khaoz_gpu_buffer_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, sizeof(red_uniform),
                                     abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE)};
    khaoz_gpu_handle buffer{};
    ok(khaoz_gpu_buffer_create(owner, &desc, &buffer, nullptr));
    return buffer;
}

struct storage_slot {
    khaoz_gpu_handle layout;
    khaoz_gpu_handle buffer;
};

khaoz_gpu_handle storage_set(khaoz_gpu_handle owner, const storage_slot& slot) {
    const khaoz_gpu_resource_binding binding{sizeof(binding), KHAOZ_GPU_DESCRIPTOR_VERSION, slot.buffer, 0,
                                             sizeof(red_uniform)};
    const khaoz_gpu_resource_set_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, slot.layout, &binding, 1};
    khaoz_gpu_handle set{};
    ok(khaoz_gpu_resource_set_create(owner, &desc, &set, nullptr));
    return set;
}

// Slot 0 is the uniform that colors the draw, the slots after it declare storage of one kind.
khaoz_gpu_handle storage_pipeline(khaoz_gpu_handle owner, std::span<const khaoz_gpu_handle> layouts,
                                  khaoz_gpu_resource_kind storage) {
    const std::array declared{shader_binding(0, 0, KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER), shader_binding(1, 0, storage),
                              shader_binding(2, 0, storage)};
    const auto program = fullscreen_program(owner, "frag", std::span(declared).first(layouts.size()));
    const auto desc = fullscreen_pipeline(program, layouts);
    khaoz_gpu_handle pipeline{};
    ok(khaoz_gpu_graphics_pipeline_create(owner, &desc, &pipeline, nullptr));
    return pipeline;
}

struct draw_target {
    khaoz_gpu_handle texture{};
    khaoz_gpu_handle staging{};
    khaoz_gpu_handle framebuffer{};
};

struct fullscreen_fixture {
    headless device{sync_request()};
    static constexpr uint32_t width = 3;
    static constexpr uint32_t height = 2;
    draw_target output;
    khaoz_gpu_handle pipeline{};
    khaoz_gpu_handle constants{};
    khaoz_gpu_handle set{};

    explicit fullscreen_fixture(uniform_mode mode = uniform_mode::dynamic_uniform,
                                target_sampling sampling = target_sampling::single) {
        const bool dual = mode == uniform_mode::two_dynamic_uniforms;
        const auto samples = sampling == target_sampling::multisampled ? multisample_count() : 1u;
        output = create_target(samples);

        const auto layout = uniform_layout(device.id, mode);
        const khaoz_gpu_buffer_desc buffer{sizeof(buffer), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                           second_window + sizeof(red_uniform), abi_u32(KHAOZ_GPU_BUFFER_UNIFORM)};
        ok(khaoz_gpu_buffer_create(device.id, &buffer, &constants, nullptr));
        const std::array uniforms{
            khaoz_gpu_resource_binding{sizeof(khaoz_gpu_resource_binding), KHAOZ_GPU_DESCRIPTOR_VERSION, constants, 0,
                                       sizeof(red_uniform)},
            khaoz_gpu_resource_binding{sizeof(khaoz_gpu_resource_binding), KHAOZ_GPU_DESCRIPTOR_VERSION, constants,
                                       second_window, sizeof(green_uniform)}};
        const khaoz_gpu_resource_set_desc bindings{sizeof(bindings), KHAOZ_GPU_DESCRIPTOR_VERSION, layout,
                                                   uniforms.data(), dual ? 2u : 1u};
        ok(khaoz_gpu_resource_set_create(device.id, &bindings, &set, nullptr));

        const auto graphics = fullscreen_pipeline(fullscreen_program(device.id, dual), std::span(&layout, 1), samples);
        ok(khaoz_gpu_graphics_pipeline_create(device.id, &graphics, &pipeline, nullptr));
    }

    uint32_t multisample_count() const {
        khaoz_gpu_device_info_v3 caps{};
        caps.size = sizeof(caps);
        caps.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        ok(khaoz_gpu_device_describe_v3(device.id, &caps, nullptr));
        const auto multisampling = caps.sample_count_mask & ~1u;
        REQUIRE(multisampling != 0);
        return multisampling & (0u - multisampling);
    }

    draw_target create_target(uint32_t samples = 1) const {
        khaoz_gpu_texture_desc image{sizeof(image),
                                     KHAOZ_GPU_DESCRIPTOR_VERSION,
                                     width,
                                     height,
                                     1,
                                     1,
                                     rgba,
                                     abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET),
                                     samples,
                                     0};
        draw_target target;
        target.texture = device.texture(image);
        image.usage = abi_u32(KHAOZ_GPU_TEXTURE_STAGING);
        image.sample_count = 1;
        target.staging = device.texture(image);
        const khaoz_gpu_framebuffer_desc frame{sizeof(frame), KHAOZ_GPU_DESCRIPTOR_VERSION, &target.texture, 1, 0};
        ok(khaoz_gpu_framebuffer_create(device.id, &frame, &target.framebuffer, nullptr));
        return target;
    }

    void bind_target(khaoz_gpu_handle commands, const draw_target& target) const {
        ok(khaoz_gpu_commands_set_framebuffer(device.id, commands, target.framebuffer, nullptr, nullptr));
        ok(khaoz_gpu_commands_set_pipeline(device.id, commands, pipeline, nullptr));
    }

    khaoz_gpu_handle begin() const {
        const auto commands = device.recording();
        ok(khaoz_gpu_commands_update_buffer(device.id, commands, constants, 0, red_uniform.data(), sizeof(red_uniform),
                                            nullptr));
        ok(khaoz_gpu_commands_update_buffer(device.id, commands, constants, second_window, green_uniform.data(),
                                            sizeof(green_uniform), nullptr));
        bind_target(commands, output);
        return commands;
    }

    void bind(khaoz_gpu_handle commands, uint32_t offset) const {
        ok(khaoz_gpu_commands_set_graphics_resource_set(device.id, commands, set, 0, offset, nullptr));
    }

    khaoz_status record_draw(khaoz_gpu_handle commands, khaoz_gpu_refusal* refusal, uint32_t instances = 1) const {
        const khaoz_gpu_draw_desc request{sizeof(request), KHAOZ_GPU_DESCRIPTOR_VERSION, 3, instances, 0, 0};
        return khaoz_gpu_commands_draw(device.id, commands, &request, refusal);
    }

    void draw(khaoz_gpu_handle commands, uint32_t instances = 1) const {
        ok(record_draw(commands, nullptr, instances));
    }

    void copy_to_staging(khaoz_gpu_handle commands, const draw_target& target) const {
        ok(khaoz_gpu_commands_copy_texture(device.id, commands, target.texture, target.staging, nullptr, nullptr));
    }

    void submit_and_wait(khaoz_gpu_handle commands) const {
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        ok(khaoz_gpu_submit(device.id, commands, nullptr, 0, nullptr));
        uint32_t completed{};
        ok(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr));
        REQUIRE(completed == 1);
    }

    void check_pixels(const draw_target& target, std::span<const pixel, size_t{width} * height> expected) const {
        khaoz_gpu_texture_mapping mapped{};
        ok(khaoz_gpu_texture_try_map(device.id, target.staging, 0, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, nullptr));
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
        ok(khaoz_gpu_texture_unmap(device.id, target.staging, nullptr));
    }

    void verify_pixels(khaoz_gpu_handle commands, std::span<const pixel, size_t{width} * height> expected) {
        copy_to_staging(commands, output);
        submit_and_wait(commands);
        check_pixels(output, expected);
        device.verify_and_close();
    }
};

} // namespace

TEST_SUITE("GpuDevice") {
    TEST_CASE("FramebufferDescriptionMatchesPipelineCompatibility") {
        headless device(sync_request());
        const khaoz_gpu_shader_stage_desc vertex{sizeof(vertex),
                                                 KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                 shader_fixture_words.data(),
                                                 "vert",
                                                 shader_fixture_bytes,
                                                 4,
                                                 0};
        auto fragment = vertex;
        fragment.entry_point = "frag";
        const khaoz_gpu_shader_program_desc sources{
            sizeof(sources), KHAOZ_GPU_DESCRIPTOR_VERSION, &vertex, &fragment, nullptr, 0};
        khaoz_gpu_handle program{};
        ok(khaoz_gpu_shader_program_create(device.id, &sources, &program, nullptr));
        framebuffer_fixture(device.id).check_pipelines(program);
        device.verify_and_close();
    }

    TEST_CASE("FramebufferDescriptionRefusesInvalidInputs") {
        headless device(sync_request());
        headless other(sync_request());
        framebuffer_fixture(device.id).check_refusals(other.id);
        device.verify_and_close();
        other.verify_and_close();
    }

    TEST_CASE("GraphicsPipelineV2RequiresAWitnessAndLegacyCreationStillWorks") {
        headless device(sync_request());
        const auto layout = uniform_layout(device.id, uniform_mode::static_uniform);
        const auto graphics = fullscreen_pipeline(fullscreen_program(device.id, false), std::span(&layout, 1));
        khaoz_gpu_handle pipeline{123};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_graphics_pipeline_create_v2(device.id, &graphics, nullptr, &pipeline, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(pipeline == 0);
        constexpr std::string_view escaped{R"({"CompilerFlags":"\""})"};
        std::array<uint8_t, escaped.size()> escaped_bytes{};
        std::ranges::copy(escaped, escaped_bytes.begin());
        const khaoz_gpu_pipeline_witness_desc escaped_witness{sizeof(escaped_witness), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                              escaped_bytes.data(),
                                                              static_cast<uint32_t>(escaped_bytes.size())};
        CHECK(khaoz_gpu_graphics_pipeline_create_v2(device.id, &graphics, &escaped_witness, &pipeline, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_INVALID_ARGUMENT));
        CHECK(pipeline == 0);
        ok(khaoz_gpu_graphics_pipeline_create(device.id, &graphics, &pipeline, nullptr));
        CHECK(pipeline != 0);

        constexpr std::string_view document{R"({"CompilerFlags":"","CallerTag":7})"};
        std::array<uint8_t, document.size()> input{};
        std::ranges::copy(document, input.begin());
        const khaoz_gpu_pipeline_witness_desc witness{sizeof(witness), KHAOZ_GPU_DESCRIPTOR_VERSION, input.data(),
                                                      static_cast<uint32_t>(input.size())};
        ok(khaoz_gpu_graphics_pipeline_create_v2(device.id, &graphics, &witness, &pipeline, nullptr));
        input.fill(0);
        std::array<uint8_t, document.size() + 1> output{};
        output.back() = 0x71;
        const khaoz_gpu_diagnostic_read_desc read{sizeof(read),
                                                  KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                  abi_u32(KHAOZ_GPU_DIAGNOSTIC_CONSTRUCTION_IDENTITY),
                                                  static_cast<uint32_t>(output.size()),
                                                  output.data(),
                                                  1,
                                                  0,
                                                  0,
                                                  64,
                                                  1,
                                                  1};
        khaoz_gpu_diagnostic_read_result result{sizeof(result), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0, 0};
        ok(khaoz_gpu_pipeline_read_diagnostics(device.id, pipeline, &read, &result, nullptr));
        CHECK(result.status == abi_u32(KHAOZ_GPU_DIAGNOSTIC_AVAILABLE));
        CHECK(result.written_bytes == document.size());
        CHECK(std::ranges::equal(std::span{output}.first(document.size()), document));
        CHECK(output.back() == 0x71);
        device.verify_and_close();
    }

    TEST_CASE("PipelineMetadataReportsCaptureWasNotRequested") {
        fullscreen_fixture scene;
        using namespace khaoz::gpu;
        uint8_t canary = 0x71;
        const khaoz_gpu_diagnostic_read_desc request{sizeof(request),
                                                     KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                     abi_u32(KHAOZ_GPU_DIAGNOSTIC_PIPELINE_METADATA),
                                                     1,
                                                     &canary,
                                                     1,
                                                     1,
                                                     1,
                                                     64,
                                                     256,
                                                     4};
        khaoz_gpu_diagnostic_read_result result{sizeof(result), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0, 0};
        ok(khaoz_gpu_pipeline_read_diagnostics(scene.device.id, scene.pipeline, &request, &result, nullptr));
        CHECK(result.status == abi_u32(KHAOZ_GPU_DIAGNOSTIC_UNSUPPORTED));
        CHECK(result.reason == abi_u32(KHAOZ_GPU_DIAGNOSTIC_NOT_REQUESTED));
        CHECK(result.written_bytes == 0);
        CHECK(canary == 0x71);
        scene.device.verify_and_close();
    }

    TEST_CASE("PreservingResolveSurvivesAPartialDraw") {
        fullscreen_fixture fixture(uniform_mode::static_uniform, target_sampling::multisampled);
        const auto early = fixture.create_target();
        const auto final = fixture.create_target();
        const auto commands = fixture.begin();
        const auto owner = fixture.device.id;
        const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0, 1, 1};
        ok(khaoz_gpu_commands_clear_color(owner, commands, &clear, nullptr));
        khaoz_gpu_texture_resolve_desc resolve{sizeof(resolve), KHAOZ_GPU_DESCRIPTOR_VERSION, fixture.output.texture,
                                               early.texture, 1};
        ok(khaoz_gpu_commands_resolve_texture(owner, commands, &resolve, nullptr));
        const khaoz_gpu_scissor_desc rect{sizeof(rect), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0, 1, fixture.height};
        ok(khaoz_gpu_commands_set_scissor(owner, commands, &rect, nullptr));
        fixture.bind(commands, 0);
        fixture.draw(commands);
        resolve.destination = final.texture;
        resolve.preserve_source = 0;
        ok(khaoz_gpu_commands_resolve_texture(owner, commands, &resolve, nullptr));

        fixture.copy_to_staging(commands, early);
        fixture.copy_to_staging(commands, final);
        fixture.submit_and_wait(commands);
        fixture.check_pixels(early, std::array{blue, blue, blue, blue, blue, blue});
        fixture.check_pixels(final, std::array{red, blue, blue, red, blue, blue});
        fixture.device.verify_and_close();
    }

    TEST_CASE("FullscreenDrawRespectsScissorAndMidpassClear") {
        fullscreen_fixture fixture;
        const auto commands = fixture.begin();
        fixture.bind(commands, 0);
        fixture.draw(commands);
        const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0, 1, 1};
        ok(khaoz_gpu_commands_clear_color(fixture.device.id, commands, &clear, nullptr));
        const khaoz_gpu_scissor_desc rect{sizeof(rect), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 2, 1};
        ok(khaoz_gpu_commands_set_scissor(fixture.device.id, commands, &rect, nullptr));
        const khaoz_gpu_scissor_desc second_output{
            sizeof(second_output), KHAOZ_GPU_DESCRIPTOR_VERSION, 1, 0, 0, fixture.width, fixture.height};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_commands_set_scissor(fixture.device.id, commands, &second_output, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_SCISSOR_INDEX));
        CHECK(refusal.invalid_value == second_output.index);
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

    // Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2328
    TEST_CASE("DrawIgnoresTheBoundSetInAnEmptyLayout") {
        fullscreen_fixture fixture;
        const auto owner = fixture.device.id;
        const auto uniform = uniform_layout(owner, uniform_mode::dynamic_uniform);
        const khaoz_gpu_resource_layout_desc no_bindings{sizeof(no_bindings), KHAOZ_GPU_DESCRIPTOR_VERSION, nullptr, 0};
        khaoz_gpu_handle empty{};
        ok(khaoz_gpu_resource_layout_create(owner, &no_bindings, &empty, nullptr));
        const auto pipeline = [&](khaoz_gpu_handle middle, std::string_view entry) {
            const std::array layouts{uniform, middle, uniform};
            const std::array bindings{shader_binding(0, 0, KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER),
                                      shader_binding(2, 0, KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER),
                                      shader_binding(1, 0, KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER)};
            const auto program = fullscreen_program(owner, entry, std::span(bindings).first(middle == empty ? 2 : 3));
            const auto desc = fullscreen_pipeline(program, layouts);
            khaoz_gpu_handle result{};
            ok(khaoz_gpu_graphics_pipeline_create(owner, &desc, &result, nullptr));
            return result;
        };
        const auto filled = pipeline(uniform, "fragMiddle");
        const auto gapped = pipeline(empty, "fragTail");
        const auto commands = fixture.begin();
        const auto bind = [&](uint32_t slot, khaoz_gpu_handle set, uint32_t offset) {
            ok(khaoz_gpu_commands_set_graphics_resource_set(owner, commands, set, slot, offset, nullptr));
        };
        ok(khaoz_gpu_commands_set_pipeline(owner, commands, filled, nullptr));
        fixture.bind(commands, second_window);
        bind(2, fixture.set, second_window);
        khaoz_gpu_refusal refusal{};
        REQUIRE(fixture.record_draw(commands, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DRAW_SET_MISSING));
        CHECK(refusal.binding == 1u);

        const auto foreign_layout = uniform_layout(owner, uniform_mode::static_uniform);
        const khaoz_gpu_resource_binding range{sizeof(range), KHAOZ_GPU_DESCRIPTOR_VERSION, fixture.constants, 0,
                                               sizeof(red_uniform)};
        const khaoz_gpu_resource_set_desc foreign{sizeof(foreign), KHAOZ_GPU_DESCRIPTOR_VERSION, foreign_layout, &range,
                                                  1};
        khaoz_gpu_handle foreign_set{};
        ok(khaoz_gpu_resource_set_create(owner, &foreign, &foreign_set, nullptr));
        bind(1, foreign_set, 0);
        REQUIRE(fixture.record_draw(commands, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DRAW_SET_INCOMPATIBLE));
        CHECK(refusal.binding == 1u);
        bind(1, fixture.set, 0);

        khaoz_gpu_scissor_desc rect{sizeof(rect), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0, 1, fixture.height};
        ok(khaoz_gpu_commands_set_scissor(owner, commands, &rect, nullptr));
        fixture.draw(commands);
        ok(khaoz_gpu_commands_set_pipeline(owner, commands, gapped, nullptr));
        fixture.bind(commands, 0);
        rect.x = 1;
        ok(khaoz_gpu_commands_set_scissor(owner, commands, &rect, nullptr));
        fixture.draw(commands);
        fixture.draw(commands);
        ok(khaoz_gpu_commands_set_pipeline(owner, commands, filled, nullptr));
        rect.x = 2;
        ok(khaoz_gpu_commands_set_scissor(owner, commands, &rect, nullptr));
        fixture.draw(commands);
        const std::array expected{red, green, red, red, green, red};
        fixture.verify_pixels(commands, expected);
    }

    TEST_CASE("OrdinarySetBindSuppliesZeroForEveryDynamicUniform") {
        fullscreen_fixture fixture(uniform_mode::two_dynamic_uniforms);
        const auto commands = fixture.begin();
        fixture.bind(commands, 0);
        fixture.draw(commands);
        const std::array expected{yellow, yellow, yellow, yellow, yellow, yellow};
        fixture.verify_pixels(commands, expected);
    }

    TEST_CASE("DrawRefusesInvalidDynamicOffsets") {
        auto mode = uniform_mode::dynamic_uniform;
        uint32_t offset{};
        khaoz_gpu_reason reason{};
        SUBCASE("no dynamic element") {
            mode = uniform_mode::static_uniform;
            offset = second_window;
            reason = KHAOZ_GPU_REASON_DRAW_DYNAMIC_ELEMENT;
        }
        SUBCASE("misaligned within the allocation") {
            offset = 1;
            reason = KHAOZ_GPU_REASON_DRAW_DYNAMIC_ALIGNMENT;
        }
        SUBCASE("aligned past the allocation") {
            offset = 2 * second_window;
            reason = KHAOZ_GPU_REASON_DRAW_DYNAMIC_RANGE;
        }

        fullscreen_fixture fixture(mode);
        const auto commands = fixture.begin();
        khaoz_gpu_refusal refusal{};
        const auto bound =
            khaoz_gpu_commands_set_graphics_resource_set(fixture.device.id, commands, fixture.set, 0, offset, &refusal);
        if (mode == uniform_mode::static_uniform) {
            REQUIRE(bound == KHAOZ_ERROR_INVALID_ARGUMENT);
        } else {
            ok(bound);
            REQUIRE(fixture.record_draw(commands, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.shader_stage == 0u);
            CHECK(refusal.expected_owner == 0u);
            CHECK(refusal.actual_owner == sizeof(red_uniform));
            CHECK(refusal.subject == uniform_segment_stride);
            CHECK(refusal.dynamic_offset.ring_base == 0u);
            CHECK(refusal.dynamic_offset.range_offset == 0u);
            CHECK(refusal.dynamic_offset.caller_offset == offset);
            CHECK(refusal.dynamic_offset.range_bytes == sizeof(red_uniform));
            CHECK(refusal.dynamic_offset.segment_stride == uniform_segment_stride);
            if (reason == KHAOZ_GPU_REASON_DRAW_DYNAMIC_ALIGNMENT)
                CHECK(refusal.limit == second_window);
        }
        CHECK(refusal.reason == abi_u32(reason));
        CHECK(refusal.binding == 0u);
        CHECK(refusal.invalid_value == offset);
        const auto valid_offset = mode == uniform_mode::static_uniform ? 0u : second_window;
        fixture.bind(commands, valid_offset);
        fixture.draw(commands);
        const auto colour = valid_offset == 0 ? red : green;
        const std::array expected{colour, colour, colour, colour, colour, colour};
        fixture.verify_pixels(commands, expected);
    }
}

#ifndef _WIN32
#include "gpu_wait_control.hpp"

TEST_SUITE("GpuWait") {
    TEST_CASE("MalformedNativeCompilerStatisticLeavesOutputUntouched") {
        const wait_control control;
        bool non_finite{};
        SUBCASE("unknown tag") { non_finite = false; }
        SUBCASE("non-finite value") { non_finite = true; }
        control.invoke(non_finite ? gpu_fixture_command::advertise_pipeline_executables
                                  : gpu_fixture_command::malformed_executable_statistic);
        headless device(sync_request(), abi_u32(KHAOZ_GPU_DIAGNOSTIC_COMPILER_METADATA));
        const auto layout = uniform_layout(device.id, uniform_mode::static_uniform);
        const auto graphics = fullscreen_pipeline(fullscreen_program(device.id, false), std::span(&layout, 1));
        constexpr std::string_view document{R"({"CompilerFlags":"","CallerTag":7})"};
        std::array<uint8_t, document.size()> input{};
        std::ranges::copy(document, input.begin());
        const khaoz_gpu_pipeline_witness_desc witness{sizeof(witness), KHAOZ_GPU_DESCRIPTOR_VERSION, input.data(),
                                                      static_cast<uint32_t>(input.size())};
        khaoz_gpu_handle pipeline{};
        ok(khaoz_gpu_graphics_pipeline_create_v2(device.id, &graphics, &witness, &pipeline, nullptr));

        if (non_finite)
            control.float_statistic(std::numeric_limits<double>::quiet_NaN());
        std::array<uint8_t, 4096> output{};
        output.fill(0x71);
        khaoz_gpu_diagnostic_read_desc read{sizeof(read),
                                            KHAOZ_GPU_DESCRIPTOR_VERSION,
                                            abi_u32(KHAOZ_GPU_DIAGNOSTIC_PIPELINE_METADATA),
                                            static_cast<uint32_t>(output.size()),
                                            output.data(),
                                            2,
                                            1,
                                            2,
                                            256,
                                            16384,
                                            4};
        khaoz_gpu_diagnostic_read_result result{sizeof(result), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0, 0};
        khaoz_gpu_compiler_read_counts counts{};
        counts.size = sizeof(counts);
        counts.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        ok(khaoz_gpu_pipeline_read_budgeted_diagnostics(device.id, pipeline, &read, &result, &counts, nullptr));
        REQUIRE(result.status == abi_u32(KHAOZ_GPU_DIAGNOSTIC_AVAILABLE));
        const auto payload = std::span(output).first(result.written_bytes);
        constexpr std::string_view invalid_value{R"("Value":null)"};
        const auto field = std::ranges::search(payload, invalid_value);
        REQUIRE(!field.empty());
        constexpr std::string_view status_field{R"(,"Status":0)"};
        const auto tight =
            static_cast<uint32_t>(field.end() - payload.begin()) + static_cast<uint32_t>(status_field.size());
        REQUIRE(tight < result.written_bytes);
        for (const auto capacity : {static_cast<uint32_t>(output.size()), tight}) {
            read.byte_capacity = capacity;
            output.fill(0x71);
            ok(khaoz_gpu_pipeline_read_diagnostics(device.id, pipeline, &read, &result, nullptr));
            CHECK(result.status == abi_u32(KHAOZ_GPU_DIAGNOSTIC_INVALID));
            CHECK(result.reason == abi_u32(KHAOZ_GPU_DIAGNOSTIC_QUERY_FAILED));
            CHECK(result.written_bytes == 0);
            CHECK(std::ranges::all_of(output, [](auto byte) { return byte == 0x71; }));
        }
        device.verify_and_close();
    }

    TEST_CASE("RepeatedBindsAndInstancesRecordNoExtraCommands") {
        const wait_control control;
        fullscreen_fixture fixture;
        const auto commands = fixture.begin();
        fixture.bind(commands, 0);
        fixture.draw(commands);

        const auto draw_after = [&](auto change, uint32_t instances = 1) {
            return control.recorded_commands([&] {
                change();
                fixture.draw(commands, instances);
            });
        };
        CHECK(draw_after([] {}) == 1);
        CHECK(draw_after([&] { fixture.bind_target(commands, fixture.output); }) == 1);
        CHECK(draw_after([&] { fixture.bind(commands, 0); }) == 1);
        CHECK(draw_after([] {}, 64) == 1);
        CHECK(draw_after([&] { fixture.bind(commands, second_window); }) == 2);
        const std::array expected{green, green, green, green, green, green};
        fixture.verify_pixels(commands, expected);
    }

    TEST_CASE("RepeatedDrawFollowsTheUniformFrameInsideOneRendering") {
        const wait_control control;
        fullscreen_fixture fixture;
        const auto owner = fixture.device.id;
        const auto clip = [&](khaoz_gpu_handle commands, std::array<uint32_t, 2> columns) {
            const khaoz_gpu_scissor_desc rect{
                sizeof(rect), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, columns[0], 0, columns[1], 2};
            ok(khaoz_gpu_commands_set_scissor(owner, commands, &rect, nullptr));
        };
        const auto held = fixture.begin();
        fixture.bind(held, 0);
        clip(held, {0, 1});
        fixture.draw(held);
        fixture.draw(held);

        ok(khaoz_gpu_device_frame_boundary(owner, nullptr));
        const auto writer = fixture.device.recording();
        ok(khaoz_gpu_commands_update_buffer(owner, writer, fixture.constants, 0, green_uniform.data(),
                                            sizeof(green_uniform), nullptr));
        ok(khaoz_gpu_commands_end(owner, writer, nullptr));
        ok(khaoz_gpu_submit(owner, writer, nullptr, 0, nullptr));

        clip(held, {1, 2});
        fixture.draw(held);
        const std::array expected{red, green, green, red, green, green};
        fixture.verify_pixels(held, expected);
    }

    TEST_CASE("RepeatedDrawsThatWriteStorageStayOrdered") {
        const wait_control control;
        fullscreen_fixture fixture;
        const auto owner = fixture.device.id;
        const auto writes = storage_layout(owner, KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_WRITE);
        const std::array layouts{uniform_layout(owner, uniform_mode::dynamic_uniform), writes};
        const auto pipeline = storage_pipeline(owner, layouts, KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_WRITE);

        const auto commands = fixture.begin();
        ok(khaoz_gpu_commands_set_pipeline(owner, commands, pipeline, nullptr));
        fixture.bind(commands, 0);
        ok(khaoz_gpu_commands_set_graphics_resource_set(
            owner, commands, storage_set(owner, {writes, storage_buffer(owner)}), 1, 0, nullptr));
        fixture.draw(commands);
        // A second draw alone would be one command. The barrier for the first draw's writes comes ahead of it.
        for (int repeat = 0; repeat < 2; ++repeat)
            CHECK(control.recorded_commands([&] { fixture.draw(commands); }) > 1);
        const std::array expected{red, red, red, red, red, red};
        fixture.verify_pixels(commands, expected);
    }

    TEST_CASE("ReadsBeforeAnOrderedChangeStayOrderedBeforeAWrite") {
        const wait_control control;
        fullscreen_fixture fixture;
        const auto owner = fixture.device.id;
        const auto uniform = uniform_layout(owner, uniform_mode::dynamic_uniform);
        const auto reads = storage_layout(owner, KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_ONLY);
        const auto writes = storage_layout(owner, KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_WRITE);
        const std::array reader_layouts{uniform, reads, reads};
        const auto reader = storage_pipeline(owner, reader_layouts, KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_ONLY);
        const std::array writer_layouts{uniform, writes};
        const auto writer = storage_pipeline(owner, writer_layouts, KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_WRITE);
        const auto first = storage_buffer(owner);
        const auto second = storage_buffer(owner);
        const auto commands = fixture.begin();
        const auto bind = [&](uint32_t slot, khaoz_gpu_handle set) {
            ok(khaoz_gpu_commands_set_graphics_resource_set(owner, commands, set, slot, 0, nullptr));
        };
        ok(khaoz_gpu_commands_set_pipeline(owner, commands, writer, nullptr));
        fixture.bind(commands, 0);
        const auto first_write = storage_set(owner, {writes, second});
        bind(1, first_write);
        fixture.draw(commands);

        ok(khaoz_gpu_commands_set_pipeline(owner, commands, reader, nullptr));
        bind(1, storage_set(owner, {reads, first}));
        bind(2, storage_set(owner, {reads, first}));
        fixture.draw(commands);
        CHECK(control.recorded_commands([&] { fixture.draw(commands); }) == 1);
        bind(2, storage_set(owner, {reads, second}));
        // More than the bind and the draw. The read of the second buffer waits for its write.
        CHECK(control.recorded_commands([&] { fixture.draw(commands); }) > 2);

        // More than the pipeline, the bind and the draw. The write waits for the read that slot 1 repeated.
        CHECK(control.recorded_commands([&] {
            ok(khaoz_gpu_commands_set_pipeline(owner, commands, writer, nullptr));
            bind(1, storage_set(owner, {writes, first}));
            fixture.draw(commands);
        }) > 3);
        const std::array expected{red, red, red, red, red, red};
        fixture.copy_to_staging(commands, fixture.output);
        ok(khaoz_gpu_commands_end(owner, commands, nullptr));
        ok(khaoz_gpu_submit(owner, commands, nullptr, 0, nullptr));
        ok(khaoz_gpu_resource_destroy(owner, first_write, nullptr));
        uint32_t completed{};
        ok(khaoz_gpu_device_wait(owner, forever, &completed, nullptr));
        REQUIRE(completed == 1);
        fixture.check_pixels(fixture.output, expected);
        fixture.device.verify_and_close();
    }

    TEST_CASE("LaterSubmissionCannotOverwriteAnEarlierDrawUniform") {
        const wait_control control;
        control.invoke(gpu_fixture_command::require_sync_validation);
        fullscreen_fixture fixture;
        const auto later_output = fixture.create_target();
        const auto first = fixture.begin();
        fixture.bind(first, second_window);
        fixture.draw(first);
        ok(khaoz_gpu_commands_end(fixture.device.id, first, nullptr));
        const auto complete = fixture.device.fence();
        ok(khaoz_gpu_submit(fixture.device.id, first, &complete, 1, nullptr));

        uint32_t signaled{};
        ok(khaoz_gpu_fence_signaled(fixture.device.id, complete, &signaled, nullptr));
        REQUIRE(signaled == 0u);

        control.invoke(gpu_fixture_command::observe_next_buffer_write);
        const auto second = fixture.device.recording();
        ok(khaoz_gpu_commands_update_buffer(fixture.device.id, second, fixture.constants, second_window,
                                            red_uniform.data(), sizeof(red_uniform), nullptr));
        const auto write = control.buffer_write();
        CHECK(write.offset == uniform_segment_stride + second_window);
        CHECK(write.length == sizeof(red_uniform));
        REQUIRE(write.ordered);
        fixture.bind_target(second, later_output);
        fixture.bind(second, second_window);
        fixture.draw(second);
        fixture.copy_to_staging(second, fixture.output);
        fixture.copy_to_staging(second, later_output);
        fixture.submit_and_wait(second);

        const std::array earlier{green, green, green, green, green, green};
        const std::array later{red, red, red, red, red, red};
        fixture.check_pixels(fixture.output, earlier);
        fixture.check_pixels(later_output, later);
        fixture.device.verify_and_close();
    }
}
#endif
