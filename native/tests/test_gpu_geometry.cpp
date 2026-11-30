#include "gpu/abi_u32.hpp"
#include "gpu_geometry_shader_fixture.hpp"
#include "gpu_test_device.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <optional>
#include <span>

namespace {

using khaoz::gpu::abi_u32;
using namespace khaoz::gpu::test;

constexpr auto rgba = abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM);
constexpr uint32_t width = 4;
constexpr uint32_t height = 2;
constexpr uint32_t index_offset = 4;
constexpr uint32_t first_index = 1;
constexpr uint32_t first_instance = 1;
constexpr int32_t base_vertex = -1;

using pixel = std::array<uint8_t, 4>;
using image_pixels = std::array<pixel, size_t{width} * height>;
constexpr pixel red{255, 0, 0, 255};
constexpr pixel green{0, 255, 0, 255};
constexpr image_pixels instances_expected{red, red, green, green, red, red, green, green};
constexpr image_pixels near_expected{red, red, red, red, red, red, red, red};

struct vertex {
    std::array<float, 3> position;
    std::array<float, 3> tint{1, 1, 1};
    std::array<float, 2> padding{};
};
using instance = std::array<float, 4>;
constexpr std::array quad{vertex{{4, 4, 0}},  vertex{{-1, -1, 0}}, vertex{{-1, 1, 0}},
                          vertex{{0, -1, 0}}, vertex{{0, 1, 0}},   vertex{{4, 4, 0}}};
constexpr std::array tints{instance{4, 1, 1, 1}, instance{4, 1, 1, 1}, instance{0, 1, 0, 0}, instance{1, 0, 1, 0}};
constexpr std::array<uint16_t, 10> indices16{5, 5, 5, 1, 2, 3, 3, 2, 4, 5};
constexpr std::array<uint32_t, 9> indices32{5, 5, 1, 2, 3, 3, 2, 4, 5};

khaoz_gpu_device_desc sync_request() {
    auto request = headless_request();
    request.validation = abi_u32(KHAOZ_GPU_VALIDATION_SYNC);
    return request;
}

khaoz_gpu_handle geometry_program(khaoz_gpu_handle owner) {
    constexpr auto bytes = static_cast<uint32_t>(geometry_shader_words.size() * sizeof(uint32_t));
    const khaoz_gpu_shader_stage_desc vertex_code{
        sizeof(vertex_code), KHAOZ_GPU_DESCRIPTOR_VERSION, geometry_shader_words.data(), "vert", bytes, 4, 0};
    auto fragment_code = vertex_code;
    fragment_code.entry_point = "frag";
    const khaoz_gpu_shader_program_desc desc{
        sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, &vertex_code, &fragment_code, nullptr, 0};
    khaoz_gpu_handle program{};
    ok(khaoz_gpu_shader_program_create(owner, &desc, &program, nullptr));
    return program;
}

struct geometry_target {
    khaoz_gpu_handle color{};
    khaoz_gpu_handle staging{};
    khaoz_gpu_handle framebuffer{};
};

struct geometry_mesh {
    khaoz_gpu_handle vertices{};
    khaoz_gpu_handle instances{};
    khaoz_gpu_handle indices{};
    khaoz_gpu_index_format format{};
};

class geometry_fixture {
  public:
    headless device{sync_request()};

    geometry_target target(std::optional<uint32_t> depth_format = {}) const {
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
        geometry_target result;
        result.color = device.texture(image);
        image.usage = abi_u32(KHAOZ_GPU_TEXTURE_STAGING);
        result.staging = device.texture(image);
        khaoz_gpu_handle depth{};
        if (depth_format) {
            image.format = *depth_format;
            image.usage = abi_u32(KHAOZ_GPU_TEXTURE_DEPTH_STENCIL);
            depth = device.texture(image);
        }
        const khaoz_gpu_framebuffer_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, &result.color, 1, depth};
        ok(khaoz_gpu_framebuffer_create(device.id, &desc, &result.framebuffer, nullptr));
        return result;
    }

    uint32_t depth_format() const {
        khaoz_gpu_device_info info{};
        ok(khaoz_gpu_device_describe(device.id, &info, nullptr));
        REQUIRE(info.depth_attachment_formats != 0);
        return static_cast<uint32_t>(std::countr_zero(info.depth_attachment_formats));
    }

    khaoz_gpu_handle pipeline(std::optional<uint32_t> depth = {}) const {
        const std::array bindings{
            khaoz_gpu_vertex_binding{sizeof(khaoz_gpu_vertex_binding), KHAOZ_GPU_DESCRIPTOR_VERSION, sizeof(vertex), 0},
            khaoz_gpu_vertex_binding{sizeof(khaoz_gpu_vertex_binding), KHAOZ_GPU_DESCRIPTOR_VERSION, sizeof(instance),
                                     1}};
        constexpr auto float3 = abi_u32(KHAOZ_GPU_VERTEX_FORMAT_FLOAT3);
        const std::array attributes{
            khaoz_gpu_vertex_attribute{sizeof(khaoz_gpu_vertex_attribute), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, float3},
            khaoz_gpu_vertex_attribute{sizeof(khaoz_gpu_vertex_attribute), KHAOZ_GPU_DESCRIPTOR_VERSION, 0,
                                       offsetof(vertex, tint), float3},
            khaoz_gpu_vertex_attribute{sizeof(khaoz_gpu_vertex_attribute), KHAOZ_GPU_DESCRIPTOR_VERSION, 1, 0,
                                       abi_u32(KHAOZ_GPU_VERTEX_FORMAT_FLOAT4)}};
        const khaoz_gpu_pipeline_attachment color{
            sizeof(color), KHAOZ_GPU_DESCRIPTOR_VERSION, rgba, 0, 0, 0, 0, 0, 0, 0};
        khaoz_gpu_graphics_pipeline_desc desc{};
        desc.size = sizeof(desc);
        desc.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        desc.program = program_;
        desc.vertex_bindings = bindings.data();
        desc.vertex_binding_count = static_cast<uint32_t>(bindings.size());
        desc.vertex_attributes = attributes.data();
        desc.vertex_attribute_count = static_cast<uint32_t>(attributes.size());
        desc.colors = &color;
        desc.color_count = 1;
        desc.depth_clip = 1;
        desc.sample_count = 1;
        desc.topology = abi_u32(KHAOZ_GPU_TOPOLOGY_TRIANGLE_LIST);
        desc.cull = abi_u32(KHAOZ_GPU_CULL_NONE);
        if (depth) {
            desc.has_depth = desc.depth_test = desc.depth_write = 1;
            desc.depth_format = *depth;
            desc.depth_compare = abi_u32(KHAOZ_GPU_COMPARE_LESS);
        }
        khaoz_gpu_handle result{};
        ok(khaoz_gpu_graphics_pipeline_create(device.id, &desc, &result, nullptr));
        return result;
    }

    khaoz_gpu_handle buffer(uint32_t bytes, khaoz_gpu_buffer_usage usage) const {
        khaoz_gpu_handle result{};
        const khaoz_gpu_buffer_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, bytes, abi_u32(usage)};
        ok(khaoz_gpu_buffer_create(device.id, &desc, &result, nullptr));
        return result;
    }

    template <class T, size_t N>
    void upload(khaoz_gpu_handle commands, khaoz_gpu_handle buffer_id, const std::array<T, N>& data) const {
        ok(khaoz_gpu_commands_update_buffer(device.id, commands, buffer_id, 0, data.data(),
                                            static_cast<uint32_t>(sizeof(data)), nullptr));
    }

    geometry_mesh mesh(khaoz_gpu_handle commands, khaoz_gpu_index_format format) const {
        geometry_mesh result;
        result.format = format;
        result.vertices = buffer(sizeof(quad), KHAOZ_GPU_BUFFER_VERTEX);
        result.instances = buffer(sizeof(tints), KHAOZ_GPU_BUFFER_VERTEX);
        result.indices =
            buffer(format == KHAOZ_GPU_INDEX_UINT16 ? uint32_t{sizeof(indices16)} : uint32_t{sizeof(indices32)},
                   KHAOZ_GPU_BUFFER_INDEX);
        upload(commands, result.vertices, quad);
        upload(commands, result.instances, tints);
        if (format == KHAOZ_GPU_INDEX_UINT16)
            upload(commands, result.indices, indices16);
        else
            upload(commands, result.indices, indices32);
        return result;
    }

    void bind_frame(khaoz_gpu_handle commands, const geometry_target& target, khaoz_gpu_handle state) const {
        ok(khaoz_gpu_commands_set_framebuffer(device.id, commands, target.framebuffer, nullptr, nullptr));
        ok(khaoz_gpu_commands_set_pipeline(device.id, commands, state, nullptr));
    }

    void bind_mesh(khaoz_gpu_handle commands, const geometry_mesh& mesh) const {
        ok(khaoz_gpu_commands_set_vertex_buffer(device.id, commands, mesh.vertices, 0, sizeof(vertex), nullptr));
        ok(khaoz_gpu_commands_set_vertex_buffer(device.id, commands, mesh.instances, 1, sizeof(instance), nullptr));
        ok(khaoz_gpu_commands_set_index_buffer(device.id, commands, mesh.indices, abi_u32(mesh.format), index_offset,
                                               nullptr));
    }

    void draw_mesh(khaoz_gpu_handle commands) const {
        const khaoz_gpu_draw_indexed_desc draw{
            sizeof(draw), KHAOZ_GPU_DESCRIPTOR_VERSION, 6, 2, first_index, base_vertex, first_instance};
        ok(khaoz_gpu_commands_draw_indexed(device.id, commands, &draw, nullptr));
    }

    void copy_to_staging(khaoz_gpu_handle commands, const geometry_target& target) const {
        ok(khaoz_gpu_commands_copy_texture(device.id, commands, target.color, target.staging, nullptr, nullptr));
    }

    void submit(khaoz_gpu_handle commands) const {
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        ok(khaoz_gpu_submit(device.id, commands, nullptr, 0, nullptr));
    }

    void wait() const {
        uint32_t completed{};
        ok(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr));
        REQUIRE(completed == 1u);
    }

    void check_pixels(const geometry_target& target, const image_pixels& expected) const {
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
                CAPTURE(x);
                CAPTURE(y);
                const auto actual = pixels.subspan(y * pitch + x * sizeof(pixel), sizeof(pixel));
                CHECK(std::ranges::equal(actual, expected[y * width + x]));
            }
        }
        ok(khaoz_gpu_texture_unmap(device.id, target.staging, nullptr));
    }

  private:
    khaoz_gpu_handle program_ = geometry_program(device.id);
};

} // namespace

TEST_SUITE("GpuDevice") {
    TEST_CASE("IndexedGeometryReadsBothIndexWidths") {
        auto format = KHAOZ_GPU_INDEX_UINT16;
        SUBCASE("16-bit indices") {}
        SUBCASE("32-bit indices") { format = KHAOZ_GPU_INDEX_UINT32; }

        geometry_fixture fixture;
        const auto output = fixture.target();
        const auto pipeline = fixture.pipeline();
        const auto commands = fixture.device.recording();
        const auto mesh = fixture.mesh(commands, format);
        fixture.bind_frame(commands, output, pipeline);
        fixture.bind_mesh(commands, mesh);
        fixture.draw_mesh(commands);
        fixture.copy_to_staging(commands, output);
        fixture.submit(commands);
        fixture.wait();
        fixture.check_pixels(output, instances_expected);
        fixture.device.verify_and_close();
    }

    TEST_CASE("GeometryDepthTestKeepsNearDrawInEitherOrder") {
        geometry_fixture fixture;
        const auto depth = fixture.depth_format();
        const auto near_first = fixture.target(depth);
        const auto far_first = fixture.target(depth);
        const auto pipeline = fixture.pipeline(depth);
        const auto commands = fixture.device.recording();

        constexpr std::array triangles{vertex{{-1, -1, 0.25f}}, vertex{{3, -1, 0.25f}}, vertex{{-1, 3, 0.25f}},
                                       vertex{{-1, -1, 0.75f}}, vertex{{3, -1, 0.75f}}, vertex{{-1, 3, 0.75f}}};
        constexpr std::array colors{instance{4, 1, 1, 1}, instance{0, 1, 0, 0}, instance{0, 0, 1, 0}};
        const auto vertices = fixture.buffer(sizeof(triangles), KHAOZ_GPU_BUFFER_VERTEX);
        const auto instances = fixture.buffer(sizeof(colors), KHAOZ_GPU_BUFFER_VERTEX);
        fixture.upload(commands, vertices, triangles);
        fixture.upload(commands, instances, colors);
        ok(khaoz_gpu_commands_set_vertex_buffer(fixture.device.id, commands, vertices, 0, 0, nullptr));
        ok(khaoz_gpu_commands_set_vertex_buffer(fixture.device.id, commands, instances, 1, 0, nullptr));
        const khaoz_gpu_draw_desc near_draw{sizeof(near_draw), KHAOZ_GPU_DESCRIPTOR_VERSION, 3, 1, 0, 1};
        const khaoz_gpu_draw_desc far_draw{sizeof(far_draw), KHAOZ_GPU_DESCRIPTOR_VERSION, 3, 1, 3, 2};

        fixture.bind_frame(commands, near_first, pipeline);
        ok(khaoz_gpu_commands_clear_depth(fixture.device.id, commands, 1, nullptr));
        ok(khaoz_gpu_commands_draw(fixture.device.id, commands, &near_draw, nullptr));
        ok(khaoz_gpu_commands_draw(fixture.device.id, commands, &far_draw, nullptr));
        fixture.bind_frame(commands, far_first, pipeline);
        ok(khaoz_gpu_commands_clear_depth(fixture.device.id, commands, 1, nullptr));
        ok(khaoz_gpu_commands_draw(fixture.device.id, commands, &far_draw, nullptr));
        ok(khaoz_gpu_commands_draw(fixture.device.id, commands, &near_draw, nullptr));

        fixture.copy_to_staging(commands, near_first);
        fixture.copy_to_staging(commands, far_first);
        fixture.submit(commands);
        fixture.wait();
        fixture.check_pixels(near_first, near_expected);
        fixture.check_pixels(far_first, near_expected);
        fixture.device.verify_and_close();
    }
}

#ifndef _WIN32
#include "gpu_wait_control.hpp"

TEST_SUITE("GpuWait") {
    TEST_CASE("LaterGeometryWritesPreserveAnEarlierIndexedDraw") {
        bool change_vertices = true;
        SUBCASE("vertex input read") {}
        SUBCASE("index input read") { change_vertices = false; }
        constexpr pixel black{0, 0, 0, 255};
        constexpr pixel transparent{0, 0, 0, 0};
        constexpr image_pixels changed_vertices{black, black, green, green, black, black, green, green};
        constexpr image_pixels changed_indices{transparent, transparent, transparent, transparent,
                                               transparent, transparent, transparent, transparent};

        const wait_control control;
        control.invoke(gpu_fixture_command::require_sync_validation);
        geometry_fixture fixture;
        const auto earlier = fixture.target();
        const auto later = fixture.target();
        const auto pipeline = fixture.pipeline();
        const auto first = fixture.device.recording();
        const auto mesh = fixture.mesh(first, KHAOZ_GPU_INDEX_UINT32);
        fixture.bind_frame(first, earlier, pipeline);
        fixture.bind_mesh(first, mesh);
        fixture.draw_mesh(first);
        ok(khaoz_gpu_commands_end(fixture.device.id, first, nullptr));
        const auto fence = fixture.device.fence();
        ok(khaoz_gpu_submit(fixture.device.id, first, &fence, 1, nullptr));
        uint32_t signaled{};
        ok(khaoz_gpu_fence_signaled(fixture.device.id, fence, &signaled, nullptr));
        REQUIRE(signaled == 0u);

        const auto second = fixture.device.recording();
        if (change_vertices) {
            auto darker = quad;
            for (auto& point : darker)
                point.tint = {0, 1, 1};
            control.invoke(gpu_fixture_command::observe_next_vertex_write);
            fixture.upload(second, mesh.vertices, darker);
        } else {
            auto degenerate = indices32;
            degenerate.fill(1u);
            control.invoke(gpu_fixture_command::observe_next_index_write);
            fixture.upload(second, mesh.indices, degenerate);
        }
        const auto write = control.buffer_write();
        CHECK(write.offset == 0u);
        CHECK(write.length == (change_vertices ? sizeof(quad) : sizeof(indices32)));
        REQUIRE(write.ordered);

        fixture.bind_frame(second, later, pipeline);
        fixture.bind_mesh(second, mesh);
        fixture.draw_mesh(second);
        fixture.copy_to_staging(second, earlier);
        fixture.copy_to_staging(second, later);
        fixture.submit(second);
        fixture.wait();
        fixture.check_pixels(earlier, instances_expected);
        fixture.check_pixels(later, change_vertices ? changed_vertices : changed_indices);
        fixture.device.verify_and_close();
    }

    TEST_CASE("ReplacedGeometryBuffersRetireWithTheirDraw") {
        const wait_control control;
        geometry_fixture fixture;
        const auto output = fixture.target();
        const auto pipeline = fixture.pipeline();
        const auto upload_commands = fixture.device.recording();
        const auto mesh = fixture.mesh(upload_commands, KHAOZ_GPU_INDEX_UINT16);
        fixture.submit(upload_commands);
        fixture.wait();

        const auto commands = fixture.device.recording();
        fixture.bind_frame(commands, output, pipeline);
        fixture.bind_mesh(commands, mesh);
        control.invoke(gpu_fixture_command::observe_geometry_lifetime);
        fixture.draw_mesh(commands);
        const auto vertex_replacement = fixture.buffer(sizeof(quad), KHAOZ_GPU_BUFFER_VERTEX);
        const auto index_replacement = fixture.buffer(sizeof(indices16), KHAOZ_GPU_BUFFER_INDEX);
        ok(khaoz_gpu_commands_set_vertex_buffer(fixture.device.id, commands, vertex_replacement, 0, 0, nullptr));
        ok(khaoz_gpu_commands_set_index_buffer(fixture.device.id, commands, index_replacement, abi_u32(mesh.format), 0,
                                               nullptr));
        ok(khaoz_gpu_resource_destroy(fixture.device.id, mesh.vertices, nullptr));
        ok(khaoz_gpu_resource_destroy(fixture.device.id, mesh.indices, nullptr));
        const auto before_submit = control.geometry_lifetime();
        REQUIRE(before_submit.vertex_live);
        REQUIRE(before_submit.index_live);

        fixture.copy_to_staging(commands, output);
        fixture.submit(commands);
        uint32_t completed{};
        ok(khaoz_gpu_device_wait(fixture.device.id, 0, &completed, nullptr));
        REQUIRE(completed == 0);
        const auto held = control.geometry_lifetime();
        CHECK(held.vertex_live);
        CHECK(held.index_live);
        fixture.wait();

        const auto retired = control.geometry_lifetime();
        CHECK_FALSE(retired.vertex_live);
        CHECK_FALSE(retired.index_live);
        fixture.check_pixels(output, instances_expected);
        fixture.device.verify_and_close();
    }
}
#endif
