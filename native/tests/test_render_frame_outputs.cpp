#include "render/frame_pipelines.hpp"
#include "render/frame_targets.hpp"
#include "render/gfx/readback.hpp"
#include "render/gfx/recorder.hpp"
#include "render_program_fixture.hpp"

#include <algorithm>

namespace {
using namespace khaoz::render;
using khaoz::gpu::test::headless;
using khaoz::gpu::test::ok;
using khaoz::render::test::program_fixture;

constexpr frame_target_key p1_key{13, 9, {}};
constexpr auto rgba8 = gfx::pixel_format::rgba8_unorm;
constexpr auto rgba16 = gfx::pixel_format::rgba16_float;
constexpr auto d32s8 = gfx::pixel_format::d32_float_s8_uint;
constexpr auto sampled_target = gfx::texture_usage::sampled | gfx::texture_usage::render_target;

struct pipelines_fixture {
    gfx::device gpu;
    resource_registry resources{gpu};
    program_table programs{gpu, resources, gfx::payload_kind::spirv};
    frame_pipeline_cache cache;

    explicit pipelines_fixture(khaoz_gpu_handle device) : gpu(gfx::device_handle{device}) {}

    void register_rows(std::span<const khaoz_render_program_record> rows) {
        const auto request = khaoz::render::test::table(rows);
        khaoz_render_program_refusal refusal{};
        ok(programs.register_programs(&request, nullptr, 0, refusal));
    }

    const frame_pipeline& pipeline(frame_pipeline_request request, uint32_t samples = 1) {
        const std::array colors{gfx::color_attachment{request.output.color}};
        return cache.ensure(gpu, programs, resources, request, {.colors = colors, .sample_count = samples});
    }
};

struct target_bindings_fixture {
    gfx::owned_handle<gfx::object_kind::sampler> sampler;
    gfx::owned_handle<gfx::object_kind::buffer> buffer;
    gfx::owned_handle<gfx::object_kind::resource_layout> tone;
    gfx::owned_handle<gfx::object_kind::resource_layout> edge;

    explicit target_bindings_fixture(gfx::device gpu)
        : sampler(gpu.create_sampler({})), buffer(gpu.create_buffer(16, gfx::buffer_usage::uniform)),
          tone(gpu.create_layout(std::array{image, sampling, uniform})),
          edge(gpu.create_layout(std::array{image, image, image, sampling, uniform})) {}

    frame_target_bindings bindings() const {
        const gfx::resource_binding data{buffer.borrow().id(), 0, 16};
        return {tone.borrow(), edge.borrow(), tone.borrow(), data, data, data, sampler.borrow(), sampler.borrow()};
    }

    static constexpr gfx::layout_element image{gfx::resource_kind::sampled_texture, gfx::shader_stage::fragment};
    static constexpr gfx::layout_element sampling{gfx::resource_kind::sampler, gfx::shader_stage::fragment};
    static constexpr gfx::layout_element uniform{gfx::resource_kind::uniform_buffer, gfx::shader_stage::fragment};
};

auto shader_with_second_set(uint32_t slot) {
    auto words = draw_shader_words;
    constexpr std::array extra_set_decoration{0x00040047u, 9u, 0x22u, 0u};
    const auto decoration = std::ranges::search(words, extra_set_decoration);
    REQUIRE(!decoration.empty());
    decoration.begin()[3] = slot;
    constexpr std::array extra_binding_decoration{0x00040047u, 9u, 0x21u, 1u};
    const auto binding = std::ranges::search(words, extra_binding_decoration);
    REQUIRE(!binding.empty());
    binding.begin()[3] = 0;
    return words;
}
} // namespace

TEST_SUITE("RenderOutputLayout") {
    TEST_CASE("P1DescriptionsKeepModelAttachmentOrderAndPostFormats") {
        using enum frame_target;
        const frame_target_layout layout{p1_key};
        constexpr std::array expected{color, normal, depth_color};
        CHECK(std::ranges::equal(layout.opaque_colors(), expected));
        const auto check = [&](frame_target target, gfx::pixel_format format, gfx::texture_usage usage) {
            const auto desc = layout.describe(target);
            CHECK(desc.width == 13);
            CHECK(desc.height == 9);
            CHECK(desc.format == format);
            CHECK(desc.usage == usage);
            CHECK(desc.mip_levels == 1);
            CHECK(desc.array_layers == 1);
            CHECK(desc.sample_count == 1);
        };
        check(color, rgba16, sampled_target);
        check(normal, rgba8, sampled_target);
        check(depth_color, gfx::pixel_format::r32_float, sampled_target);
        check(depth, d32s8, gfx::texture_usage::depth_stencil);
        check(ping_a, rgba16, sampled_target);
        check(ping_b, rgba16, sampled_target);
    }
}

TEST_SUITE("RenderTargetPipelines") {
    TEST_CASE("ChangingTheSignatureOrSizeReplacesTheTargetsAndAliases") {
        headless host;
        {
            const gfx::device gpu{gfx::device_handle{host.id}};
            const target_bindings_fixture sets{gpu};
            frame_target_cache cache;
            const auto& first = cache.ensure(gpu, p1_key, sets.bindings());
            const auto generation = first.generation();
            const auto opaque = first.opaque().id();
            const auto alias = first.color_depth().id();
            CHECK(cache.ensure(gpu, p1_key, sets.bindings()).opaque().id() == opaque);

            auto key = p1_key;
            key.output.color = rgba8;
            key.output.motion = true;
            key.output.lit_visibility = true;
            key.output.ambient = true;
            const auto& changed = cache.ensure(gpu, key, sets.bindings());
            CHECK(changed.generation() > generation);
            CHECK(changed.opaque().id() != opaque);
            CHECK(changed.color_depth().id() != alias);
            constexpr std::array expected{frame_target::color,  frame_target::normal,         frame_target::depth_color,
                                          frame_target::motion, frame_target::lit_visibility, frame_target::ambient};
            CHECK(std::ranges::equal(changed.layout().opaque_colors(), expected));
            CHECK(changed.texture(frame_target::ambient).id() != 0);

            const auto changed_generation = changed.generation();
            ++key.width;
            const auto resized_generation = cache.ensure(gpu, key, sets.bindings()).generation();
            CHECK(resized_generation > changed_generation);

            key.output.motion = false;
            key.output.ambient = false;
            key.output.samples = 4;
            const auto& multisample = cache.ensure(gpu, key, sets.bindings());
            CHECK(multisample.generation() > resized_generation);
            CHECK(multisample.layout().describe(frame_target::color).sample_count == 4);
            CHECK(multisample.layout().describe(frame_target::ping_a).sample_count == 1);
            CHECK(multisample.attachment(frame_target::color).id() != multisample.texture(frame_target::color).id());
        }
        host.verify_and_close();
    }

    TEST_CASE("PipelineCacheSeparatesProgramVariantsAndOutputSignatures") {
        headless host;
        {
            pipelines_fixture context{host.id};
            program_fixture program;
            constexpr std::string_view alternate = "other";
            auto other = program.record;
            other.key.variant = alternate.data();
            other.key.variant_bytes = static_cast<uint32_t>(alternate.size());
            const std::array rows{program.record, other};
            context.register_rows(rows);

            frame_pipeline_request request{program.id, program.variant, {.color = rgba8}};
            const auto first = context.pipeline(request).pipeline().id();
            CHECK(context.pipeline(request).pipeline().id() == first);
            CHECK(context.pipeline(request, 4).pipeline().id() != first);
            request.variant = alternate;
            CHECK(context.pipeline(request).pipeline().id() != first);
            request.variant = program.variant;
            request.output.color = rgba16;
            CHECK(context.pipeline(request).pipeline().id() != first);
        }
        host.verify_and_close();
    }

    TEST_CASE("ReflectedSetsBindBothUniformsAcrossDenseAndSparseSlots") {
        uint32_t slot = 1;
        SUBCASE("Adjacent sets") {}
        SUBCASE("An unused set between reflected sets") { slot = 2; }

        headless host;
        {
            pipelines_fixture context{host.id};
            program_fixture program;
            const auto words = shader_with_second_set(slot);
            program.vertex.bytes = words.data();
            program.fragment.bytes = words.data();
            program.fragment.entry_point = "fragd";
            program.fragment.entry_point_bytes = 5;
            auto second = program.binding;
            second.set = slot;
            const std::array reflection{second, program.binding};
            program.record.bindings = reflection.data();
            program.record.binding_count = 2;
            context.register_rows(std::span{&program.record, 1});

            const auto& pipeline = context.pipeline({program.id, program.variant, {.color = rgba8}});
            const auto first_buffer = context.gpu.create_buffer(16, gfx::buffer_usage::uniform);
            const auto second_buffer = context.gpu.create_buffer(16, gfx::buffer_usage::uniform);
            const auto first_set = context.gpu.create_set(
                pipeline.layout(0), std::array{gfx::resource_binding{first_buffer.borrow().id(), 0, 16}});
            const auto second_set = context.gpu.create_set(
                pipeline.layout(slot), std::array{gfx::resource_binding{second_buffer.borrow().id(), 0, 16}});
            constexpr gfx::texture_desc image{3, 3, rgba8, gfx::texture_usage::render_target};
            const auto texture = context.gpu.create_texture(image);
            const auto target = context.gpu.create_framebuffer(std::array{texture.borrow()});
            const auto commands = context.gpu.create_commands();
            const gfx::recorder recording{context.gpu.borrow(), commands.borrow()};
            constexpr std::array<float, 4> first{1, 0, 0, 1};
            constexpr std::array<float, 4> second_color{0, 1, 0, 1};
            recording.begin();
            recording.update_buffer(first_buffer.borrow(), 0, std::as_bytes(std::span{first}));
            recording.update_buffer(second_buffer.borrow(), 0, std::as_bytes(std::span{second_color}));
            recording.set_framebuffer(target.borrow());
            const std::array sets{gfx::graphics_set_binding{0, first_set.borrow()},
                                  gfx::graphics_set_binding{slot, second_set.borrow()}};
            pipeline.bind(recording, sets);
            recording.draw(3);
            recording.end();
            context.gpu.submit(commands.borrow());
            REQUIRE(context.gpu.drain());
            const auto pixels = gfx::read_rgba(context.gpu, texture.borrow(), image);
            REQUIRE(pixels.size() == 3 * 3 * 4);
            constexpr std::array<uint8_t, 4> yellow{255, 255, 0, 255};
            CHECK(std::ranges::equal(std::span{pixels}.subspan<16, 4>(), yellow));
        }
        host.verify_and_close();
    }
}
