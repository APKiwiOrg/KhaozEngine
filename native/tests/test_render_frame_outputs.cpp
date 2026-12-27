#include "render/frame_pipelines.hpp"
#include "render/frame_targets.hpp"
#include "render/gfx/readback.hpp"
#include "render/gfx/recorder.hpp"
#include "render_program_fixture.hpp"

#include <algorithm>
#include <initializer_list>
#include <ostream>
#include <span>
#include <string_view>
#include <vector>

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

    const frame_pipeline& pipeline(frame_pipeline_request request, gfx::pixel_format format, uint32_t samples = 1) {
        const std::array colors{gfx::color_attachment{format}};
        return cache.ensure(gpu, programs, resources, request, {.colors = colors, .sample_count = samples});
    }
};

gfx::framebuffer_handle scene_framebuffer(frame_targets& targets) {
    std::array<gfx::texture_handle, frame_target_layout::max_color_count> colors{};
    const auto attachments = targets.layout().opaque_colors();
    std::ranges::transform(attachments, colors.begin(), [&](auto target) { return targets.attachment(target); });
    return targets.framebuffer(std::span{colors}.first(attachments.size()), targets.attachment(frame_target::depth));
}

gfx::framebuffer_handle scene_color_alias(frame_targets& targets) {
    return targets.framebuffer(std::array{targets.attachment(frame_target::color)},
                               targets.attachment(frame_target::depth));
}

// Moves the uniform at binding 1 of set 0 to binding 0 of the given set.
auto shader_with_second_set(uint32_t slot) {
    constexpr size_t header_words = 5;
    constexpr uint32_t decorate = 0x00040047u;
    constexpr uint32_t binding = 0x21u;
    constexpr uint32_t descriptor_set = 0x22u;
    auto words = draw_shader_words;
    std::vector<std::span<uint32_t>> decorations;
    for (size_t at = header_words; at < words.size(); at += words[at] >> 16u) {
        if (words[at] == decorate) {
            decorations.push_back(std::span{words}.subspan(at + 1, 3));
        }
    }
    const auto second = std::ranges::find_if(
        decorations, [](std::span<const uint32_t> entry) { return entry[1] == binding && entry[2] == 1; });
    REQUIRE(second != decorations.end());
    const auto set = std::ranges::find_if(decorations, [&](std::span<const uint32_t> entry) {
        return entry[0] == (*second)[0] && entry[1] == descriptor_set;
    });
    REQUIRE(set != decorations.end());
    (*second)[2] = 0;
    (*set)[2] = slot;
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

        // The bundled variants are named after the attachment slots they add.
        CHECK(frame_output_signature{}.model_variant().empty());
        CHECK(frame_output_signature{.ambient = true}.model_variant() == "ambient3");
        CHECK(frame_output_signature{.motion = true, .ambient = true}.model_variant() == "ambient4");
        CHECK(frame_output_signature{.lit_visibility = true, .ambient = true}.model_variant() ==
              "visibility3-ambient4");
        const frame_output_signature full{.motion = true, .lit_visibility = true, .ambient = true};
        CHECK(full.model_variant() == "visibility4-ambient5");
        CHECK(frame_target_layout{{13, 9, full}}.opaque_colors().back() == ambient);
    }

    TEST_CASE("OutputRoutesMatchRasterSamplesAndKeepOnlyBlitSourcesMipped") {
        using enum frame_target;
        using enum gfx::texture_usage;

        const frame_target_layout ldr{{13, 9, {.color = rgba8}, true}};
        CHECK(ldr.describe(color).format == rgba8);
        CHECK(ldr.describe(ping_a).format == rgba8);
        CHECK(ldr.describe(ping_b).format == rgba8);

        const frame_target_layout hdr_msaa{{13, 9, {.samples = 4}, true}};
        for (const auto target : {color, normal, depth_color}) {
            CAPTURE(target);
            CHECK(hdr_msaa.describe(target).sample_count == 4);
            CHECK(hdr_msaa.describe(target).mip_levels == 1);
            CHECK(hdr_msaa.describe(target).usage == render_target);
            CHECK(hdr_msaa.describe_resolved(target).sample_count == 1);
        }
        CHECK(hdr_msaa.describe(depth).sample_count == 4);
        CHECK(hdr_msaa.describe(depth).usage == depth_stencil);
        CHECK(hdr_msaa.describe_resolved(color).format == rgba16);
        for (const auto target : {color, ping_a, ping_b}) {
            CAPTURE(target);
            CHECK(ldr.describe(target).mip_levels == 4);
            CHECK(hdr_msaa.describe_resolved(target).mip_levels == 4);
            CHECK(hdr_msaa.describe_resolved(target).usage == (sampled_target | generate_mipmaps));
        }
        CHECK(hdr_msaa.describe_resolved(normal).mip_levels == 1);
        CHECK(hdr_msaa.describe_resolved(depth_color).mip_levels == 1);
    }
}

TEST_SUITE("RenderTargetPipelines") {
    TEST_CASE("ChangingTheSignatureOrSizeReplacesTheTargetsAndAliases") {
        headless host;
        {
            const gfx::device gpu{gfx::device_handle{host.id}};
            frame_target_cache cache;
            auto& first = cache.ensure(gpu, p1_key);
            const auto generation = first.generation();
            const auto opaque = scene_framebuffer(first).id();
            const auto alias = scene_color_alias(first).id();
            CHECK(scene_framebuffer(cache.ensure(gpu, p1_key)).id() == opaque);

            auto key = p1_key;
            key.output.color = rgba8;
            key.output.motion = true;
            key.output.lit_visibility = true;
            key.output.ambient = true;
            auto& changed = cache.ensure(gpu, key);
            CHECK(changed.generation() > generation);
            CHECK(scene_framebuffer(changed).id() != opaque);
            CHECK(scene_color_alias(changed).id() != alias);
            constexpr std::array expected{frame_target::color,  frame_target::normal,         frame_target::depth_color,
                                          frame_target::motion, frame_target::lit_visibility, frame_target::ambient};
            CHECK(std::ranges::equal(changed.layout().opaque_colors(), expected));
            CHECK(changed.texture(frame_target::ambient).id() != 0);

            const auto changed_generation = changed.generation();
            ++key.width;
            const auto resized_generation = cache.ensure(gpu, key).generation();
            CHECK(resized_generation > changed_generation);

            key.output.motion = false;
            key.output.ambient = false;
            key.output.samples = 4;
            const auto& multisample = cache.ensure(gpu, key);
            CHECK(multisample.generation() > resized_generation);
            CHECK(multisample.layout().describe(frame_target::color).sample_count == 4);
            CHECK(multisample.layout().describe(frame_target::ping_a).sample_count == 1);
            CHECK(multisample.attachment(frame_target::color).id() != multisample.texture(frame_target::color).id());

            const auto multisample_generation = multisample.generation();
            key.mip_downsample = true;
            const auto& mipped = cache.ensure(gpu, key);
            const auto mipped_generation = mipped.generation();
            CHECK(mipped_generation > multisample_generation);
            const auto kept = mipped.attachment(frame_target::color).id();
            key.bloom = true;
            const auto& bloomed = cache.ensure(gpu, key);
            CHECK(bloomed.generation() == mipped_generation);
            CHECK(bloomed.attachment(frame_target::color).id() == kept);
        }
        host.verify_and_close();
    }

    TEST_CASE("ADiscardedCandidateLeavesThePublishedTargetsUnchanged") {
        headless host;
        {
            pipelines_fixture context{host.id};
            program_fixture program;
            context.register_rows(std::span{&program.record, 1});
            const auto layout = context.pipeline({program.id, program.variant}, rgba8).layout(0);
            const auto first_buffer = context.gpu.create_buffer(16, gfx::buffer_usage::uniform);
            const auto second_buffer = context.gpu.create_buffer(16, gfx::buffer_usage::uniform);
            const std::array first{gfx::resource_binding{first_buffer.borrow().id(), 0, 16}};
            const std::array second{gfx::resource_binding{second_buffer.borrow().id(), 0, 16}};
            constexpr gfx::texture_desc half{6, 4, rgba8, sampled_target};
            constexpr gfx::texture_desc quarter{3, 2, rgba8, sampled_target};
            constexpr std::string_view set_name = "fixture.uniform";
            constexpr std::string_view image_name = "fixture.image";

            frame_target_cache published;
            auto& live = published.ensure(context.gpu, p1_key);
            const auto set = live.resource_set(set_name, layout, first).id();
            const auto image = live.pass_texture(image_name, half);
            const auto target = live.framebuffer(std::array{image}).id();
            {
                auto candidate = published;
                auto& staged = candidate.ensure(context.gpu, p1_key);
                CHECK(staged.generation() == live.generation());
                CHECK(staged.attachment(frame_target::color).id() == live.attachment(frame_target::color).id());
                CHECK(staged.resource_set(set_name, layout, first).id() == set);
                CHECK(staged.resource_set(set_name, layout, second).id() != set);
                const auto smaller = staged.pass_texture(image_name, quarter);
                CHECK(smaller.id() != image.id());
                CHECK(staged.framebuffer(std::array{smaller}).id() != target);
                staged.release_resource_sets(set_name);
                staged.release_pass_texture(image_name);
            }
            CHECK(live.resource_set(set_name, layout, first).id() == set);
            CHECK(live.pass_texture(image_name, half).id() == image.id());
            CHECK(live.framebuffer(std::array{image}).id() == target);

            auto candidate = published;
            const auto replaced = candidate.ensure(context.gpu, p1_key).resource_set(set_name, layout, second).id();
            published = std::move(candidate);
            CHECK(replaced != set);
            CHECK(published.ensure(context.gpu, p1_key).resource_set(set_name, layout, second).id() == replaced);

            pass_resources alternating{context.gpu};
            const auto even = alternating.resource_set(set_name, layout, first, 0).id();
            const auto odd = alternating.resource_set(set_name, layout, second, 1).id();
            CHECK(odd != even);
            CHECK(alternating.resource_set(set_name, layout, first, 0).id() == even);
            CHECK(alternating.resource_set(set_name, layout, second, 1).id() == odd);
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

            frame_pipeline_request request{program.id, program.variant};
            const auto first = context.pipeline(request, rgba8).pipeline().id();
            CHECK(context.pipeline(request, rgba8).pipeline().id() == first);
            CHECK(context.pipeline(request, rgba8, 4).pipeline().id() != first);
            request.variant = alternate;
            CHECK(context.pipeline(request, rgba8).pipeline().id() != first);
            request.variant = program.variant;
            CHECK(context.pipeline(request, rgba16).pipeline().id() != first);
            constexpr std::array dynamic{dynamic_uniform{0, 0}};
            request.dynamic = dynamic;
            const auto offset = context.pipeline(request, rgba8).pipeline().id();
            CHECK(offset != first);
            CHECK(context.pipeline(request, rgba8).pipeline().id() == offset);
        }
        host.verify_and_close();
    }

    TEST_CASE("DynamicNamesAreCheckedBeforeTheProgramIsCreated") {
        headless host;
        {
            pipelines_fixture context{host.id};
            program_fixture program;
            program.vertex.entry_point = "missing";
            program.vertex.entry_point_bytes = 7;
            auto second = program.binding;
            second.set = 1;
            const std::array reflection{program.binding, second};
            program.record.bindings = reflection.data();
            program.record.binding_count = 2;
            context.register_rows(std::span{&program.record, 1});

            constexpr dynamic_uniform low{0, 0};
            constexpr dynamic_uniform high{1, 0};
            const auto refusal = [&](std::initializer_list<dynamic_uniform> names) -> uint32_t {
                try {
                    static_cast<void>(context.pipeline({program.id, program.variant, names}, rgba8));
                } catch (const frame_program_failure& failure) {
                    return failure.refusal.render.reason;
                }
                return KHAOZ_RENDER_REASON_NONE;
            };
            CHECK(refusal({{0, 1}}) == KHAOZ_RENDER_REASON_PROGRAM_MALFORMED);
            CHECK(refusal({high, low}) == KHAOZ_RENDER_REASON_PROGRAM_MALFORMED);
            CHECK(refusal({low, low}) == KHAOZ_RENDER_REASON_PROGRAM_MALFORMED);
            CHECK(refusal({low, high}) == KHAOZ_RENDER_REASON_PROGRAM_CREATION);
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

            const auto& pipeline = context.pipeline({program.id, program.variant}, rgba8);
            const auto first_buffer = context.gpu.create_buffer(16, gfx::buffer_usage::uniform);
            const auto second_buffer = context.gpu.create_buffer(16, gfx::buffer_usage::uniform);
            frame_target_cache targets;
            auto& target_sets = targets.ensure(context.gpu, p1_key);
            const auto first_set =
                target_sets.resource_set("fixture.uniform", pipeline.layout(0),
                                         std::array{gfx::resource_binding{first_buffer.borrow().id(), 0, 16}});
            const auto second_set =
                target_sets.resource_set("fixture.uniform", pipeline.layout(slot),
                                         std::array{gfx::resource_binding{second_buffer.borrow().id(), 0, 16}});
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
            const std::array sets{gfx::graphics_set_binding{0, first_set}, gfx::graphics_set_binding{slot, second_set}};
            pipeline.bind(recording, sets);
            recording.draw(3);
            recording.end();
            context.gpu.submit(commands.borrow());
            REQUIRE(context.gpu.drain());
            const auto pixels = gfx::read_rgba(context.gpu, texture.borrow(), image);
            REQUIRE(pixels.size() == 3 * 3 * 4);
            constexpr std::array<uint8_t, 4> yellow{255, 255, 0, 255};
            CHECK(std::ranges::equal(std::span{pixels}.subspan<16, 4>(), yellow));

            target_sets.passes().release_sets_naming(std::array{second_buffer.borrow().id()});
            const auto again = [&](uint32_t index, const auto& buffer) {
                return target_sets
                    .resource_set("fixture.uniform", pipeline.layout(index),
                                  std::array{gfx::resource_binding{buffer.borrow().id(), 0, 16}})
                    .id();
            };
            CHECK(again(0, first_buffer) == first_set.id());
            CHECK(again(slot, second_buffer) != second_set.id());
        }
        host.verify_and_close();
    }
}
