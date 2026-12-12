#include "gpu_draw_shader_fixture.hpp"
#include "gpu_metal_draw_shader_fixture.hpp"
#include "gpu_test_device.hpp"
#include "render/gfx/device.hpp"
#include "render/gfx/error.hpp"
#include "render/gfx/readback.hpp"
#include "render/gfx/recorder.hpp"

#include <algorithm>
#include <array>
#include <span>
#include <string>
#include <string_view>

namespace gfx = khaoz::render::gfx;
using khaoz::gpu::test::headless;
using khaoz::gpu::test::ok;

DOCTEST_REGISTER_EXCEPTION_TRANSLATOR(const gfx::error& failure) {
    return doctest::String(("GPU operation " + std::to_string(static_cast<unsigned>(failure.action)) + " status " +
                            std::to_string(failure.status) + " reason " + std::to_string(failure.refusal.reason) +
                            " subject " + std::to_string(failure.refusal.subject))
                               .c_str());
}

namespace {

constexpr gfx::texture_desc triangle_target{13, 9, gfx::pixel_format::rgba8_unorm, gfx::texture_usage::render_target};
constexpr std::array attachments{gfx::color_attachment{triangle_target.format}};
constexpr std::array<uint16_t, 4> indices{0, 1, 2, 0};

void check_triangle(const gfx::device& gpu, const gfx::pipeline_desc& pipeline_desc, gfx::buffer_handle uniforms = {},
                    gfx::set_handle set = {}) {
    const auto image = gpu.create_texture(triangle_target);
    const std::array colors{image.borrow()};
    const auto framebuffer = gpu.create_framebuffer(colors);
    const auto pipeline = gpu.create_pipeline(pipeline_desc);
    const auto index = gpu.create_buffer(sizeof(indices), gfx::buffer_usage::index);
    gpu.upload_buffer(index.borrow(), 0, std::as_bytes(std::span{indices}));
    const auto commands = gpu.create_commands();
    const auto fence = gpu.create_fence();
    const gfx::recorder record{gpu.borrow(), commands.borrow()};

    record.begin();
    if (set.id() != 0) {
        constexpr std::array<float, 4> red{1, 0, 0, 1};
        record.update_buffer(uniforms, 0, std::as_bytes(std::span{red}));
    }
    record.set_framebuffer(framebuffer.borrow());
    record.clear_color(0, {0, 0, 1, 1});
    record.set_scissor(0, {2, 1, 8, 6});
    record.set_pipeline(pipeline.borrow());
    record.set_index_buffer(index.borrow(), gfx::index_format::uint16);
    if (set.id() != 0)
        record.set_resource_set(0, set);
    record.draw_indexed(3);
    record.end();
    CHECK_FALSE(gpu.fence_signaled(fence.borrow()));
    gpu.submit(commands.borrow(), fence.borrow());
    REQUIRE(gpu.drain());

    const auto pixels = gfx::read_rgba(gpu, image.borrow(), triangle_target);
    REQUIRE(pixels.size() == triangle_target.width * triangle_target.height * 4);
    const auto pixel = [&](size_t x, size_t y) {
        return std::span{pixels}.subspan((y * triangle_target.width + x) * 4, 4);
    };
    constexpr std::array<uint8_t, 4> blue{0, 0, 255, 255};
    constexpr std::array<uint8_t, 4> red{255, 0, 0, 255};
    CHECK(std::ranges::equal(pixel(0, 0), blue));
    CHECK(std::ranges::equal(pixel(6, 4), red));
}

void check_preserving_resolve(const gfx::device& gpu) {
    auto multisample = triangle_target;
    multisample.sample_count = 4;
    const auto source = gpu.create_texture(multisample);
    const auto first = gpu.create_texture(triangle_target);
    const auto last = gpu.create_texture(triangle_target);
    const auto target = gpu.create_framebuffer(std::array{source.borrow()});
    const auto first_target = gpu.create_framebuffer(std::array{first.borrow()});
    const auto commands = gpu.create_commands();
    const gfx::recorder record{gpu.borrow(), commands.borrow()};

    record.begin();
    record.set_framebuffer(first_target.borrow());
    record.clear_color(0, {0, 0, 1, 1});
    record.set_framebuffer(target.borrow());
    record.clear_color(0, {1, 0, 0, 1});
    record.end();
    gpu.submit(commands.borrow());

    record.begin();
    record.resolve_texture(source.borrow(), first.borrow(), gfx::resolve_source_store::preserve);
    record.resolve_texture(source.borrow(), last.borrow(), gfx::resolve_source_store::discard);
    record.end();
    gpu.submit(commands.borrow());

    const auto early = gfx::read_rgba(gpu, first.borrow(), triangle_target);
    const auto late = gfx::read_rgba(gpu, last.borrow(), triangle_target);
    REQUIRE(early.size() == triangle_target.width * triangle_target.height * 4);
    constexpr std::array<uint8_t, 4> red{255, 0, 0, 255};
    CHECK(std::ranges::equal(std::span{early}.first<4>(), red));
    CHECK(std::ranges::equal(early, late));
}

#if defined(__APPLE__)
struct validated_metal_device {
    khaoz_gpu_handle id{};
    bool validation_armed{};

    validated_metal_device() {
        khaoz_gpu_device_diagnostic_desc request{};
        request.size = sizeof(request);
        request.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        request.backend = KHAOZ_GPU_BACKEND_METAL;
        request.legacy.size = sizeof(request.legacy);
        request.legacy.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        request.legacy.validation_context = &validation_armed;
        request.legacy.validation_sink = observe_identity;
        ok(khaoz_gpu_device_create_v2(&request, &id, nullptr));
    }

    ~validated_metal_device() {
        if (id != 0)
            khaoz_gpu_device_destroy(id, nullptr);
    }

    validated_metal_device(const validated_metal_device&) = delete;
    validated_metal_device& operator=(const validated_metal_device&) = delete;

  private:
    // The argument order is fixed by the public validation sink signature.
    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
    static void observe_identity(void* context, uint32_t, int32_t, const char* name, const char* details) noexcept {
        if (std::string_view{name} == "MetalDeviceClass")
            *static_cast<bool*>(context) = std::string_view{details} == "MTLDebugDevice";
    }
};
#endif

} // namespace

TEST_SUITE("RenderGfx") {
    TEST_CASE("PreservingResolveLeavesTheMultisampleSourceAvailable") {
        headless host;
        check_preserving_resolve(gfx::device{gfx::device_handle{host.id}});
        host.verify_and_close();
    }

    TEST_CASE("RendersFixtureTriangleAndReadsPackedRgba") {
        headless host;
        {
            const gfx::device gpu{gfx::device_handle{host.id}};
            const auto bytes = std::as_bytes(std::span{draw_shader_words});
            const std::array reflected{
                gfx::shader_binding{0, 0, gfx::resource_kind::uniform_buffer, gfx::shader_stage::fragment}};
            const auto program =
                gpu.create_program({gfx::shader_stage::vertex, gfx::payload_kind::spirv, bytes, "vert"},
                                   {gfx::shader_stage::fragment, gfx::payload_kind::spirv, bytes, "frag"}, reflected);
            const std::array elements{
                gfx::layout_element{gfx::resource_kind::uniform_buffer, gfx::shader_stage::fragment, true}};
            const auto layout = gpu.create_layout(elements);
            const std::array layouts{layout.borrow()};
            const auto uniforms = gpu.create_buffer(16, gfx::buffer_usage::uniform);
            const std::array bindings{gfx::resource_binding{uniforms.borrow().id(), 0, 16}};
            const auto set = gpu.create_set(layout.borrow(), bindings);

            check_triangle(gpu, {.program = program.borrow(), .layouts = layouts, .colors = attachments},
                           uniforms.borrow(), set.borrow());
            gpu.frame_boundary();
        }
        host.verify_and_close();
    }

    TEST_CASE("MovedOwnerReleasesItsTokenAndLeavesOtherResourcesLive") {
        headless host;
        {
            const gfx::device gpu{gfx::device_handle{host.id}};
            const auto other = gpu.create_fence();
            gfx::token id{};
            uint32_t signaled{};
            {
                auto original = gpu.create_fence();
                id = original.borrow().id();
                const auto owner = std::move(original);
                CHECK(owner.borrow().id() == id);
                ok(khaoz_gpu_fence_signaled(host.id, id, &signaled, nullptr));
            }
            CHECK(khaoz_gpu_fence_signaled(host.id, id, &signaled, nullptr) == KHAOZ_ERROR_STALE_HANDLE);
            ok(khaoz_gpu_fence_signaled(host.id, other.borrow().id(), &signaled, nullptr));
        }
        host.verify_and_close();
    }

    TEST_CASE("MoveAssignmentRetainsBothTokensWhenDestinationReleaseRefuses") {
        headless host;
        {
            const gfx::device gpu{gfx::device_handle{host.id}};
            auto destination = gpu.create_fence();
            auto incoming = gpu.create_fence();
            const auto retired = destination.borrow().id();
            const auto live = incoming.borrow().id();
            ok(khaoz_gpu_resource_destroy(host.id, retired, nullptr));

            const auto assign = [&] { destination = std::move(incoming); };
            try {
                assign();
                FAIL_CHECK("Expected a graphics refusal");
            } catch (const gfx::error& failure) {
                CHECK(failure.action == gfx::operation::destroy_resource);
                CHECK(failure.status == KHAOZ_ERROR_STALE_HANDLE);
                CHECK(failure.refusal.reason == KHAOZ_GPU_REASON_STALE);
                CHECK(failure.refusal.subject == retired);
            }
            CHECK(destination.borrow().id() == retired);
            CHECK(incoming.borrow().id() == live);
            uint32_t signaled{};
            ok(khaoz_gpu_fence_signaled(host.id, live, &signaled, nullptr));
        }
        host.verify_and_close();
    }

    TEST_CASE("BorrowedFrameObjectsStayLiveAfterTheRecordingViewEnds") {
        headless host;
        const khaoz_gpu_texture_desc image_desc{
            sizeof(image_desc),           KHAOZ_GPU_DESCRIPTOR_VERSION,    3, 2, 1, 1,
            KHAOZ_GPU_FORMAT_RGBA8_UNORM, KHAOZ_GPU_TEXTURE_RENDER_TARGET, 1, 0};
        const auto image = host.texture(image_desc);
        const khaoz_gpu_framebuffer_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, &image, 1, 0};
        khaoz_gpu_handle framebuffer{};
        khaoz_gpu_handle commands{};
        ok(khaoz_gpu_framebuffer_create(host.id, &desc, &framebuffer, nullptr));
        ok(khaoz_gpu_commands_create(host.id, &commands, nullptr));
        {
            const gfx::device gpu{gfx::device_handle{host.id}};
            const gfx::recorder record{gpu.borrow(), gfx::command_handle{commands}};
            const gfx::texture_handle target{image};
            record.begin();
            record.set_framebuffer(gfx::framebuffer_handle{framebuffer});
            record.clear_color(0, {0, 0, 1, 1});
            record.end();
            gpu.submit(gfx::command_handle{commands});
            CHECK(gfx::read_rgba(gpu, target, {3, 2, gfx::pixel_format::rgba8_unorm, gfx::texture_usage::render_target})
                      .size() == 24);
        }
        ok(khaoz_gpu_commands_begin(host.id, commands, nullptr));
        ok(khaoz_gpu_commands_set_framebuffer(host.id, commands, framebuffer, nullptr, nullptr));
        ok(khaoz_gpu_commands_end(host.id, commands, nullptr));
        ok(khaoz_gpu_resource_destroy(host.id, commands, nullptr));
        ok(khaoz_gpu_resource_destroy(host.id, framebuffer, nullptr));
        ok(khaoz_gpu_resource_destroy(host.id, image, nullptr));
        host.verify_and_close();
    }

    TEST_CASE("RefusalKeepsTheOperationAndInnerHandleDetails") {
        headless host;
        {
            const gfx::device gpu{gfx::device_handle{host.id}};
            const auto buffer = gpu.create_buffer(16, gfx::buffer_usage::vertex);
            const auto id = buffer.borrow().id();
            const gfx::recorder record{gpu.borrow(), gfx::command_handle{id}};
            try {
                record.begin();
                FAIL_CHECK("Expected a graphics refusal");
            } catch (const gfx::error& failure) {
                CHECK(failure.action == gfx::operation::begin);
                CHECK(failure.status == KHAOZ_ERROR_WRONG_KIND);
                CHECK(failure.refusal.reason == KHAOZ_GPU_REASON_KIND);
                CHECK(failure.refusal.subject == id);
                CHECK(failure.refusal.expected_kind == KHAOZ_GPU_KIND_COMMANDS);
                CHECK(failure.refusal.actual_kind == KHAOZ_GPU_KIND_BUFFER);
            }
        }
        host.verify_and_close();
    }
}

#if defined(__APPLE__)
TEST_SUITE("RenderGfxMetal") {
    TEST_CASE("PreservingResolveLeavesTheMultisampleSourceAvailable") {
        const validated_metal_device host;
        REQUIRE(host.validation_armed);
        check_preserving_resolve(gfx::device{gfx::device_handle{host.id}});
    }

    TEST_CASE("RendersFixtureTriangleAndReadsPackedRgba") {
        validated_metal_device host;
        REQUIRE_MESSAGE(host.validation_armed, "Metal API validation requires an MTLDebugDevice");
        {
            const gfx::device gpu{gfx::device_handle{host.id}};
            const auto source = khaoz::gpu::test::fullscreen_msl;
            const auto bytes = std::as_bytes(std::span{source});
            const auto program =
                gpu.create_program({gfx::shader_stage::vertex, gfx::payload_kind::msl, bytes, "triangle"},
                                   {gfx::shader_stage::fragment, gfx::payload_kind::msl, bytes, "shade"});
            check_triangle(gpu, {.program = program.borrow(), .colors = attachments});
        }
        khaoz_gpu_device_info_v3 info{};
        info.size = sizeof(info);
        info.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        ok(khaoz_gpu_device_describe_v3(host.id, &info, nullptr));
        CHECK(info.legacy.device_lost == 0);
        ok(khaoz_gpu_device_destroy(host.id, nullptr));
        host.id = 0;
    }
}
#endif
