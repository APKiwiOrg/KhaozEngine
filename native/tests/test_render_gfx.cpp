#include "gpu/handles.hpp"
#include "gpu_draw_shader_fixture.hpp"
#include "gpu_metal_draw_shader_fixture.hpp"
#include "gpu_test_device.hpp"
#include "render/compute_pipeline.hpp"
#include "render/frame_pipelines.hpp"
#include "render/gfx/device.hpp"
#include "render/gfx/error.hpp"
#include "render/gfx/readback.hpp"
#include "render/gfx/recorder.hpp"
#include "render_dispatch_fixture.hpp"

#include <algorithm>
#include <array>
#include <cstring>
#include <span>
#include <stdexcept>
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

struct dispatch_pipelines {
    gfx::device gpu;
    khaoz::render::resource_registry resources{gpu};
    khaoz::render::program_table programs;
    khaoz::render::frame_pipeline_cache graphics{};

    dispatch_pipelines(gfx::device device, gfx::payload_kind format) : gpu(device), programs(gpu, resources, format) {
        khaoz::render::test::register_dispatch_programs(programs, format);
    }

    khaoz::render::compute_pipeline compute(std::string_view id) { return {gpu, programs, resources, id, {}}; }
    const khaoz::render::frame_pipeline& draw(std::string_view id,
                                              std::span<const khaoz::render::dynamic_uniform> dynamic = {}) {
        return graphics.ensure(gpu, programs, resources, {id, {}, dynamic}, {.colors = attachments});
    }
    const khaoz::render::frame_pipeline& draw_added(std::string_view id) {
        constexpr std::array added{gfx::color_attachment{
            .format = triangle_target.format, .blend = true, .destination_color = gfx::blend_factor::one}};
        return graphics.ensure(gpu, programs, resources, {id, {}}, {.colors = added});
    }
};

std::vector<uint32_t> read_cells(const gfx::device& gpu, gfx::buffer_handle staging, uint32_t count) {
    const auto owner = gpu.borrow().id();
    void* mapped{};
    ok(khaoz_gpu_buffer_map(owner, staging.id(), KHAOZ_GPU_MAP_READ, &mapped, nullptr));
    REQUIRE(mapped != nullptr);
    std::vector<uint32_t> cells(count);
    std::memcpy(cells.data(), mapped, count * sizeof(uint32_t));
    ok(khaoz_gpu_buffer_unmap(owner, staging.id(), nullptr));
    return cells;
}

void check_dispatches_inside_a_pass(dispatch_pipelines& pipelines) {
    constexpr khaoz::render::test::dispatch_grid earlier{.step = 3};
    constexpr khaoz::render::test::dispatch_grid grid{.step = 5};
    constexpr auto layers = grid.layers;
    constexpr uint32_t slot_bytes = 256;
    constexpr auto cell_bytes = static_cast<uint32_t>(grid.cells() * sizeof(uint32_t));
    constexpr gfx::texture_desc layer{grid.width, grid.height, gfx::pixel_format::rgba8_unorm,
                                      gfx::texture_usage::staging};
    constexpr gfx::texture_desc stacked{grid.width, grid.height * layers + 1, gfx::pixel_format::rgba8_unorm,
                                        gfx::texture_usage::render_target};
    const auto& gpu = pipelines.gpu;
    const auto seed = pipelines.compute("seed");
    const auto paint = pipelines.compute("paint");
    const auto& show = pipelines.draw_added("show");

    const auto parameters = gpu.create_buffer(slot_bytes * 2, gfx::buffer_usage::uniform);
    const auto cells = gpu.create_buffer(cell_bytes, gfx::buffer_usage::structured_write);
    const auto copied_cells = gpu.create_buffer(cell_bytes, gfx::buffer_usage::staging);
    gpu.upload_buffer(cells.borrow(), 0, std::vector<std::byte>(cell_bytes));
    const auto map = gpu.create_texture({.width = grid.width,
                                         .height = grid.height,
                                         .format = gfx::pixel_format::rgba8_unorm,
                                         .usage = gfx::texture_usage::storage | gfx::texture_usage::sampled,
                                         .array_layers = layers,
                                         .is_array = true});
    const auto sampler = gpu.create_sampler({});
    const std::array written{gfx::resource_binding{parameters.borrow().id(), slot_bytes, sizeof(grid)},
                             gfx::resource_binding{cells.borrow().id(), 0, cell_bytes},
                             gfx::resource_binding{map.borrow().id()}};
    const auto seed_set = gpu.create_set(seed.layout(0), std::span{written}.first<2>());
    const auto earlier_set = gpu.create_set(
        seed.layout(0), std::array{gfx::resource_binding{parameters.borrow().id(), 0, sizeof(grid)}, written[1]});
    const auto paint_set = gpu.create_set(paint.layout(0), written);
    const auto show_set =
        gpu.create_set(show.layout(0), std::array{written[2], gfx::resource_binding{sampler.borrow().id()}});
    const auto image = gpu.create_texture(stacked);
    const auto target = gpu.create_framebuffer(std::array{image.borrow()});
    std::vector<gfx::owned_handle<gfx::object_kind::texture>> copied_layers;
    copied_layers.reserve(layers);
    for (uint32_t index = 0; index < layers; ++index)
        copied_layers.push_back(gpu.create_texture(layer));

    const auto commands = gpu.create_commands();
    const gfx::recorder record{gpu.borrow(), commands.borrow()};
    record.begin();
    record.update_buffer(parameters.borrow(), 0, std::as_bytes(std::span{&earlier, 1}));
    record.update_buffer(parameters.borrow(), slot_bytes, std::as_bytes(std::span{&grid, 1}));
    record.set_framebuffer(target.borrow());
    record.clear_color(0, {0, 0, 1, 1});
    record.set_scissor(0, {0, 0, grid.width, grid.height * layers});
    show.bind(record, std::array{gfx::graphics_set_binding{0, show_set.borrow()}});
    for (const auto cells_set : {earlier_set.borrow(), seed_set.borrow()}) {
        record.set_compute_pipeline(seed.pipeline());
        record.set_compute_set(0, cells_set);
        record.dispatch(grid.width, grid.height, layers);
        record.set_compute_pipeline(paint.pipeline());
        record.set_compute_set(0, paint_set.borrow());
        record.dispatch(grid.width, grid.height, layers);
        record.draw(3);
    }
    for (uint32_t index = 0; index < layers; ++index) {
        const gfx::texture_copy copy{.width = grid.width, .height = grid.height, .source_layer = index};
        record.copy_texture(map.borrow(), copied_layers[index].borrow(), &copy);
    }
    ok(khaoz_gpu_commands_copy_buffer(gpu.borrow().id(), commands.borrow().id(), cells.borrow().id(), 0,
                                      copied_cells.borrow().id(), 0, cell_bytes, nullptr));
    record.end();
    gpu.submit(commands.borrow());
    REQUIRE(gpu.drain());

    const auto seeded = read_cells(gpu, copied_cells.borrow(), grid.cells());
    const auto drawn = gfx::read_rgba(gpu, image.borrow(), stacked);
    REQUIRE(drawn.size() == size_t{stacked.width} * stacked.height * 4);
    const auto layer_texels = grid.width * grid.height;
    for (uint32_t index = 0; index < layers; ++index) {
        const auto painted = gfx::read_staged_rgba8(gpu, copied_layers[index].borrow(), layer);
        REQUIRE(painted.size() == size_t{layer_texels} * 4);
        for (uint32_t texel = 0; texel < layer_texels; ++texel) {
            const auto cell = index * layer_texels + texel;
            CAPTURE(cell);
            CHECK(seeded[cell] == grid.value(cell));
            CHECK(painted[size_t{texel} * 4] == grid.value(cell));
            CHECK(drawn[size_t{cell} * 4] == earlier.value(cell) + grid.value(cell));
        }
    }
    constexpr std::array<uint8_t, 4> cleared{0, 0, 255, 255};
    CHECK(std::ranges::equal(std::span{drawn}.last<4>(), cleared));
}

template <typename Create> gfx::error graphics_refusal(const Create& create) {
    try {
        static_cast<void>(create());
    } catch (const gfx::error& failure) {
        return failure;
    }
    throw std::runtime_error("The GPU accepted a creation it should refuse");
}

template <typename Create> uint32_t program_refusal(const Create& create) {
    try {
        static_cast<void>(create());
    } catch (const khaoz::render::frame_program_failure& failure) {
        return failure.refusal.render.reason;
    }
    return KHAOZ_RENDER_REASON_NONE;
}

void check_refused_compute_pipeline(dispatch_pipelines& pipelines) {
    const auto& gpu = pipelines.gpu;
    const auto token = [&](std::string_view id) { return khaoz::render::program_token(pipelines.programs, id, {}); };
    const auto show = pipelines.resources.borrow<gfx::object_kind::program>(token("show"));
    const auto paint = pipelines.resources.borrow<gfx::object_kind::compute_program>(token("paint"));
    const auto draw = graphics_refusal([&] { return gpu.create_pipeline({.program = show, .colors = attachments}); });
    const auto compute = graphics_refusal([&] { return gpu.create_compute_pipeline(paint, {}); });
    CHECK(compute.action == draw.action);
    CHECK(compute.status == draw.status);
    CHECK(compute.refusal.reason == draw.refusal.reason);
    CHECK(compute.refusal.reason == KHAOZ_GPU_REASON_PIPELINE_BINDINGS);

    CHECK(program_refusal([&] { return pipelines.compute("show"); }) == KHAOZ_RENDER_REASON_PROGRAM_UNKNOWN);
    CHECK(program_refusal([&] { return &pipelines.draw("paint"); }) == KHAOZ_RENDER_REASON_PROGRAM_UNKNOWN);
}

void check_dynamic_offsets_in_a_later_set(dispatch_pipelines& pipelines) {
    using khaoz::render::dynamic_uniform;
    constexpr uint32_t slot_bytes = 256;
    constexpr gfx::texture_desc pair{2, 1, gfx::pixel_format::rgba8_unorm, gfx::texture_usage::render_target};
    constexpr std::array<std::array<float, 4>, 2> colors{{{1, 0, 0, 1}, {0, 1, 0, 1}}};
    const auto& gpu = pipelines.gpu;
    const auto& tint = pipelines.draw("tint", std::array{dynamic_uniform{1, 0}});
    const auto uniforms = gpu.create_buffer(slot_bytes * 2, gfx::buffer_usage::uniform);
    const auto set =
        gpu.create_set(tint.layout(1), std::array{gfx::resource_binding{uniforms.borrow().id(), 0, sizeof(colors[0])}});
    const auto image = gpu.create_texture(pair);
    const auto target = gpu.create_framebuffer(std::array{image.borrow()});

    const auto commands = gpu.create_commands();
    const gfx::recorder record{gpu.borrow(), commands.borrow()};
    record.begin();
    for (uint32_t side = 0; side < colors.size(); ++side)
        record.update_buffer(uniforms.borrow(), side * slot_bytes, std::as_bytes(std::span{colors[side]}));
    record.set_framebuffer(target.borrow());
    for (uint32_t side = 0; side < colors.size(); ++side) {
        record.set_scissor(0, {side, 0, 1, 1});
        tint.bind(record, std::array{gfx::graphics_set_binding{1, set.borrow(), side * slot_bytes}});
        record.draw(3);
    }
    record.end();
    gpu.submit(commands.borrow());
    REQUIRE(gpu.drain());

    constexpr std::array<uint8_t, 8> red_then_green{255, 0, 0, 255, 0, 255, 0, 255};
    CHECK(std::ranges::equal(gfx::read_rgba(gpu, image.borrow(), pair), red_then_green));

    for (const auto misnamed : {dynamic_uniform{0, 0}, dynamic_uniform{0, 2}, dynamic_uniform{1, 0}}) {
        CAPTURE(misnamed.set);
        CAPTURE(misnamed.binding);
        CHECK(program_refusal([&] { return &pipelines.draw("show", std::array{misnamed}); }) ==
              KHAOZ_RENDER_REASON_PROGRAM_MALFORMED);
    }
}

void check_packed_readback(const gfx::device& gpu) {
    constexpr std::array<uint8_t, 2> shades{40, 200};
    constexpr gfx::texture_desc chain{.width = 4,
                                      .height = 2,
                                      .format = gfx::pixel_format::rgba8_unorm,
                                      .usage = gfx::texture_usage::sampled | gfx::texture_usage::generate_mipmaps,
                                      .mip_levels = 3,
                                      .array_layers = static_cast<uint32_t>(shades.size()),
                                      .is_array = true};
    const auto image = gpu.create_texture(chain);
    std::vector<uint8_t> expected;
    for (uint32_t layer = 0; layer < shades.size(); ++layer) {
        const std::vector<uint8_t> base(size_t{chain.width} * chain.height * 4, shades[layer]);
        gpu.upload_texture(image.borrow(), {.width = chain.width, .height = chain.height, .array_layer = layer},
                           std::as_bytes(std::span{base}));
        // Four by two, two by one and one texel.
        expected.insert(expected.end(), size_t{8 + 2 + 1} * 4, shades[layer]);
    }
    constexpr std::array<uint32_t, 3> words{7, 11, 13};
    const auto cells = gpu.create_buffer(sizeof(words), gfx::buffer_usage::structured_write);
    gpu.upload_buffer(cells.borrow(), 0, std::as_bytes(std::span{words}));

    const auto commands = gpu.create_commands();
    const gfx::recorder record{gpu.borrow(), commands.borrow()};
    record.begin();
    record.generate_mipmaps(image.borrow());
    record.end();
    gpu.submit(commands.borrow());

    CHECK(gfx::read_rgba(gpu, image.borrow(), chain) == expected);
    const auto bytes = gfx::read_buffer(gpu, cells.borrow(), sizeof(words));
    CHECK(std::ranges::equal(std::as_bytes(std::span{bytes}), std::as_bytes(std::span{words})));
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

    TEST_CASE("ReadbackPacksEveryLevelOfEachLayerInTurnAndWholeBuffers") {
        headless host;
        check_packed_readback(gfx::device{gfx::device_handle{host.id}});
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

    TEST_CASE("DispatchesAroundADrawWriteWhatTheNextDispatchAndDrawRead") {
        auto request = khaoz::gpu::test::headless_request();
        request.validation = KHAOZ_GPU_VALIDATION_SYNC;
        headless host{request};
        {
            dispatch_pipelines pipelines{gfx::device{gfx::device_handle{host.id}}, gfx::payload_kind::spirv};
            check_dispatches_inside_a_pass(pipelines);
        }
        host.verify_and_close();
    }

    TEST_CASE("ARefusedComputePipelineReportsLikeAGraphicsOneAndLeavesTheDeviceUsable") {
        headless host;
        {
            dispatch_pipelines pipelines{gfx::device{gfx::device_handle{host.id}}, gfx::payload_kind::spirv};
            check_refused_compute_pipeline(pipelines);
            check_dispatches_inside_a_pass(pipelines);
        }
        host.verify_and_close();
    }

    TEST_CASE("DrawsReadTheirOwnUniformSlotFromASetAfterTheFirst") {
        headless host;
        {
            dispatch_pipelines pipelines{gfx::device{gfx::device_handle{host.id}}, gfx::payload_kind::spirv};
            check_dynamic_offsets_in_a_later_set(pipelines);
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
    TEST_CASE("DrawsReadTheirOwnUniformSlotFromASetAfterTheFirst") {
        const validated_metal_device host;
        REQUIRE(host.validation_armed);
        dispatch_pipelines pipelines{gfx::device{gfx::device_handle{host.id}}, gfx::payload_kind::msl};
        check_dynamic_offsets_in_a_later_set(pipelines);
    }

    TEST_CASE("DispatchesAroundADrawWriteWhatTheNextDispatchAndDrawRead") {
        const validated_metal_device host;
        REQUIRE(host.validation_armed);
        dispatch_pipelines pipelines{gfx::device{gfx::device_handle{host.id}}, gfx::payload_kind::msl};
        check_dispatches_inside_a_pass(pipelines);
    }

    TEST_CASE("ARefusedComputePipelineReportsLikeAGraphicsOneAndLeavesTheDeviceUsable") {
        const validated_metal_device host;
        REQUIRE(host.validation_armed);
        dispatch_pipelines pipelines{gfx::device{gfx::device_handle{host.id}}, gfx::payload_kind::msl};
        check_refused_compute_pipeline(pipelines);
        check_dispatches_inside_a_pass(pipelines);
    }

    TEST_CASE("PreservingResolveLeavesTheMultisampleSourceAvailable") {
        const validated_metal_device host;
        REQUIRE(host.validation_armed);
        check_preserving_resolve(gfx::device{gfx::device_handle{host.id}});
    }

    TEST_CASE("ReadbackPacksEveryLevelOfEachLayerInTurnAndWholeBuffers") {
        const validated_metal_device host;
        REQUIRE(host.validation_armed);
        check_packed_readback(gfx::device{gfx::device_handle{host.id}});
    }

    TEST_CASE("ReadbackAfterADeviceLossIsRefusedAlthoughMetalStillMaps") {
        const validated_metal_device host;
        const gfx::device gpu{gfx::device_handle{host.id}};
        const auto image = gpu.create_texture(triangle_target);
        CHECK_NOTHROW(static_cast<void>(gfx::read_rgba(gpu, image.borrow(), triangle_target)));
        khaoz::gpu::registry().set_device_fault(host.id, {7, true, "completion"});
        try {
            static_cast<void>(gfx::read_rgba(gpu, image.borrow(), triangle_target));
            FAIL("The readback returned pixels from a lost device");
        } catch (const gfx::error& failure) {
            CHECK(failure.action == gfx::operation::map_texture);
            CHECK(failure.refusal.reason == KHAOZ_GPU_REASON_DEVICE_LOST);
            CHECK(failure.refusal.driver_result == 7);
        }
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
