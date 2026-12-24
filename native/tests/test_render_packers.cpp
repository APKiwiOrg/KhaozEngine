#include "render/frame_packet.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstring>
#include <limits>
#include <utility>

namespace {

using khaoz::render::frame_packet;
using khaoz::render::prepared_frame;

struct packet_fixture {
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(packet_fixture), 3};
    std::array<khaoz_render_packet_block, 3> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(packet_fixture, view), sizeof(khaoz_render_frame_view), 1,
         sizeof(khaoz_render_frame_view), 0},
        {KHAOZ_RENDER_BLOCK_POST_SETTINGS, offsetof(packet_fixture, post), sizeof(khaoz_render_post_settings), 1,
         sizeof(khaoz_render_post_settings), 1},
        {KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS, offsetof(packet_fixture, quality), sizeof(khaoz_render_quality_settings),
         1, sizeof(khaoz_render_quality_settings), 1},
    }};
    khaoz_render_frame_view view{};
    khaoz_render_post_settings post{};
    khaoz_render_quality_settings quality{};
};

frame_packet make_frame() {
    frame_packet frame{};
    frame.view.internal_width = 64;
    frame.view.internal_height = 32;
    frame.view.display_width = 128;
    frame.view.display_height = 96;
    frame.view.view_projection[0] = 2.0F;
    frame.view.view_projection[1] = -3.0F;
    frame.view.view_projection[4] = -0.0F;
    frame.view.view_projection[15] = 1.0F;
    frame.view.render_origin[0] = 128.0F;
    frame.view.render_origin[2] = -128.0F;
    frame.view.camera_position[0] = 130.0F;
    frame.view.camera_position[1] = 8.0F;
    frame.view.camera_position[2] = -125.0F;
    frame.post.key_direction[0] = 0.6F;
    frame.post.key_direction[1] = -0.8F;
    frame.post.fill_direction[1] = -0.0F;
    frame.post.fill_direction[2] = 1.0F;
    frame.post.key_color[0] = 0.125F;
    frame.post.key_color[3] = 1.0F;
    frame.post.fill_color[1] = 0.25F;
    frame.post.fill_color[3] = 1.0F;
    frame.post.ambient_color[2] = 0.5F;
    frame.post.ambient_color[3] = 1.0F;
    frame.post.cel_bands = 4;
    return frame;
}

template <std::size_t N>
// Equality is symmetric and both operands must match the ABI image shape.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
void check_float_bytes(const std::array<float, N>& actual, const std::array<float, N>& expected) {
    const auto actual_bytes = std::bit_cast<std::array<uint32_t, N>>(actual);
    const auto expected_bytes = std::bit_cast<std::array<uint32_t, N>>(expected);
    for (std::size_t i = 0; i < N; ++i) {
        CAPTURE(i);
        CHECK(actual_bytes[i] == expected_bytes[i]);
    }
}

} // namespace

TEST_SUITE("RenderPackers") {
    TEST_CASE("PrepareAcceptsPostAndQualitySettings") {
        packet_fixture input;
        input.post.cel_bands = 3;
        input.quality.render_scale = KHAOZ_RENDER_SCALE_MATCH_VIEWPORT;
        frame_packet frame{};
        khaoz_render_refusal refusal{};
        REQUIRE(khaoz::render::read_frame_packet(&input, sizeof(input), frame, refusal));
        CHECK(frame.results.block_count == 3);
        CHECK(frame.post.cel_bands == 3);
        CHECK(frame.quality.render_scale == KHAOZ_RENDER_SCALE_MATCH_VIEWPORT);
    }

    TEST_CASE("SettingsRefuseIncorrectStrideSizeAndCardinalityBeforePacking") {
        packet_fixture input;
        constexpr std::array reasons{KHAOZ_RENDER_REASON_BLOCK_STRIDE, KHAOZ_RENDER_REASON_BLOCK_SIZE,
                                     KHAOZ_RENDER_REASON_BLOCK_COUNT};
        for (auto reason : reasons) {
            CAPTURE(reason);
            auto post = input.blocks[1];
            switch (reason) {
            case KHAOZ_RENDER_REASON_BLOCK_STRIDE:
                --post.stride;
                break;
            case KHAOZ_RENDER_REASON_BLOCK_SIZE:
                --post.size;
                break;
            default:
                post.size = 0;
                post.count = 0;
                break;
            }
            auto malformed = input;
            malformed.blocks[1] = post;
            frame_packet frame{};
            khaoz_render_refusal refusal{};
            CHECK_FALSE(khaoz::render::read_frame_packet(&malformed, sizeof(malformed), frame, refusal));
            CHECK(refusal.reason == reason);
            CHECK(refusal.block_kind == KHAOZ_RENDER_BLOCK_POST_SETTINGS);
            CHECK(refusal.block_index == 1);
        }
    }

    TEST_CASE("ModelImagePacksEveryLaneOnBothCandidateClipConventions") {
        auto frame = make_frame();
        std::array<float, 384> expected{2.0F, -3.0F, 0.0F, 0.0F, -0.0F};
        expected[15] = 1.0F;
        std::array<float, 28> header{0.6F, -0.8F, 0.0F, 0.0F, 0.125F, 0.0F, 0.0F, 1.0F,  0.0F, 0.0F,
                                     0.5F, 1.0F,  4.0F, 0.0F, 0.0F,   0.0F, 0.0F, -0.0F, 1.0F, 0.0F,
                                     0.0F, 0.25F, 0.0F, 1.0F, 2.0F,   8.0F, 3.0F, 1.0F};
        std::ranges::copy(header, expected.begin() + 16);
        expected[248] = 128.0F;
        expected[250] = -128.0F;
        for (std::size_t lane = 252; lane < 316; lane += 4) {
            expected[lane] = -1.0F;
            expected[lane + 3] = -1.0F;
        }
        expected[331] = -1.0F;

        for (auto backend : {KHAOZ_GPU_BACKEND_METAL, KHAOZ_GPU_BACKEND_VULKAN}) {
            CAPTURE(backend);
            prepared_frame prepared{};
            frame.pack(prepared, backend);
            check_float_bytes(prepared.images.model, expected);
        }
    }

    TEST_CASE("FullscreenImagesUseInternalDimensionsPerspectiveDepthAndPingParity") {
        auto frame = make_frame();
        frame.post.flags = static_cast<uint32_t>(KHAOZ_RENDER_POST_HDR) |
                           static_cast<uint32_t>(KHAOZ_RENDER_POST_OUTLINE) |
                           static_cast<uint32_t>(KHAOZ_RENDER_POST_DISTANCE_FADE) |
                           static_cast<uint32_t>(KHAOZ_RENDER_POST_TRANSPARENT);
        frame.post.background = KHAOZ_RENDER_BACKGROUND_STARFIELD;
        frame.post.clear_color[0] = 0.125F;
        frame.post.clear_color[1] = 0.25F;
        frame.post.clear_color[2] = 0.5F;
        frame.post.clear_color[3] = 1.0F;
        frame.post.outline_color[0] = 0.625F;
        frame.post.outline_color[3] = 1.0F;
        frame.post.outline_depth_threshold = 0.25F;
        frame.post.outline_normal_threshold = 0.75F;
        frame.post.outline_fade_start = 3.0F;
        frame.post.outline_fade_end = 9.0F;
        frame.post.exposure = -0.0F;
        frame.post.tone_operator = 2;
        frame.post.chroma_preservation = 2.0F;
        frame.post.grade_strength = 0.5F;
        prepared_frame prepared{};
        frame.pack(prepared, KHAOZ_GPU_BACKEND_METAL);
        const std::array<float, 16> ortho{0.625F, 0.0F,  0.0F, 1.0F, 0.015625F, 0.03125F, 0.0F, 0.0F,
                                          0.25F,  0.75F, 0.0F, 0.0F, 3.0F,      9.0F,     1.0F, 0.0F};
        check_float_bytes(prepared.images.edge, ortho);
        check_float_bytes(prepared.images.tone, {0.0F, 2.0F, 1.0F, 0.5F});
        check_float_bytes(prepared.images.final, {1.0F, 1.0F, 0.0F, 0.0F});
        check_float_bytes(prepared.images.starfield, {0.125F, 0.25F, 0.5F, 0.0F, 0.015625F, 0.03125F, 0.0F, 0.0F});

        frame.post.flags &= ~static_cast<uint32_t>(KHAOZ_RENDER_POST_OUTLINE);
        frame.view.projection[10] = -1.25F;
        frame.view.projection[11] = -1.0F;
        frame.view.projection[14] = -2.5F;
        frame.pack(prepared, KHAOZ_GPU_BACKEND_VULKAN);
        auto perspective = ortho;
        perspective[6] = 1.0F;
        perspective[7] = 1.0F;
        perspective[10] = 2.0F;
        perspective[11] = 10.0F;
        check_float_bytes(prepared.images.edge, perspective);
        check_float_bytes(prepared.images.final, {1.0F, 0.0F, 0.0F, 0.0F});
    }

    TEST_CASE("RigidImagesKeepFirstSeenRunsAndRebaseAnchorsBeforeRounding") {
        std::array<khaoz_render_rigid_instance, 4> rigid{};
        rigid[0].mesh_key = 42;
        rigid[0].flags = KHAOZ_RENDER_RIGID_EARLY_CULLED;
        rigid[1].mesh_key = 9;
        rigid[1].transform[12] = 16'777'218.0F;
        rigid[1].emissive[0] = 0.5F;
        rigid[1].dissolve_edge_color[0] = 1.0F;
        rigid[1].dissolve_edge_width = 0.75F;
        rigid[2].mesh_key = 42;
        rigid[2].anchor_x = 16'777'217;
        rigid[2].anchor_y = 4;
        rigid[2].anchor_z = -1;
        rigid[2].flags = KHAOZ_RENDER_RIGID_ANCHORED | KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS;
        rigid[2].transform[12] = 0.25F;
        rigid[2].transform[13] = 0.5F;
        rigid[2].transform[14] = -0.25F;
        rigid[2].transform[15] = 1.0F;
        rigid[2].tint[0] = 0.625F;
        rigid[2].specular = 0.75F;
        rigid[2].shininess = 48.0F;
        rigid[2].dissolve_complement = 1.0F;
        rigid[2].dissolve_edge_color[2] = 0.5F;
        rigid[2].dissolve_edge_width = 0.25F;
        rigid[3].mesh_key = 42;
        rigid[3].transform[12] = 16'777'220.0F;
        rigid[3].dissolve = 0.25F;
        std::swap(rigid[2], rigid[3]);

        auto frame = make_frame();
        frame.view.render_origin[0] = 16'777'216.0F;
        frame.view.render_origin[2] = 0.0F;
        frame.rigid = std::as_bytes(std::span{rigid});
        frame.results.rigid_instance_count = static_cast<uint32_t>(rigid.size());
        prepared_frame prepared{};
        frame.pack(prepared, KHAOZ_GPU_BACKEND_METAL, {.resolve = [](const void*, uint64_t mesh_key) noexcept {
                       return khaoz::render::rigid_material_image{.alpha_cutoff = mesh_key == 42 ? 0.375F : 0.0F};
                   }});

        const auto& packed = prepared.images.rigid;
        REQUIRE(packed.runs.size() == 2);
        CHECK(packed.runs[0].mesh_key == 42);
        CHECK(packed.runs[0].start == 0);
        CHECK(packed.runs[0].count == 2);
        CHECK(packed.runs[1].mesh_key == 9);
        CHECK(packed.runs[1].start == 2);
        CHECK(packed.runs[1].count == 1);
        REQUIRE(packed.images.size() == 3);
        check_float_bytes(packed.images[0].model, {0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1.25F, 4.5F, -1.25F, 1});
        check_float_bytes(packed.images[0].tint, {0.625F, 0.0F, 0.0F, 0.0F});
        check_float_bytes(packed.images[0].emissive, {0.0F, 0.0F, 0.5F, 0.0F});
        check_float_bytes(packed.images[0].spec_params, {0.75F, 48.0F, 0.375F, 1.0F});
        CHECK(packed.images[0].dynamic == 0.0F);
        CHECK(packed.images[0].dissolve == 0.0F);
        CHECK(packed.images[0].dissolve_edge_width == 0.25F);
        CHECK(packed.images[0].dissolve_complement == 1.0F);
        CHECK(packed.images[1].model[12] == 4.0F);
        CHECK(packed.images[1].dissolve == 0.25F);
        CHECK(packed.images[2].model[12] == 2.0F);
        CHECK(packed.images[2].emissive[0] == 0.5F);
        CHECK(packed.images[2].dissolve_edge_width == 0.0F);
        CHECK(packed.images[2].spec_params[2] == 0.0F);
    }

    TEST_CASE("ShadowSourcesTakeTheirCastKindFromTheDissolveTheCutAndTheOptOut") {
        using khaoz::render::shadow_cast_kind;
        constexpr uint32_t casts = KHAOZ_RENDER_RIGID_CASTS_SHADOWS;
        constexpr uint32_t inverts = casts | KHAOZ_RENDER_RIGID_INVERT_SHADOW_DISSOLVE;
        struct caster {
            uint32_t flags;
            float dissolve;
            float complement;
            shadow_cast_kind kind;
        };
        constexpr std::array<caster, 8> casters{{
            {KHAOZ_RENDER_RIGID_INVERT_SHADOW_DISSOLVE, 0.5F, 1.0F, shadow_cast_kind::none},
            {casts, 0.0F, 0.0F, shadow_cast_kind::opaque},
            {inverts, 0.0F, 0.0F, shadow_cast_kind::opaque},
            {casts, 0.5F, 0.0F, shadow_cast_kind::dissolving},
            {casts, 0.0F, 1.0F, shadow_cast_kind::dissolving},
            {inverts, 0.5F, 0.0F, shadow_cast_kind::dissolving_inverted},
            {casts | KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS, 0.0F, 0.0F, shadow_cast_kind::dissolving},
            {inverts | KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS, 0.0F, 0.0F, shadow_cast_kind::dissolving_inverted},
        }};
        for (const auto& expected : casters) {
            CAPTURE(expected.flags);
            CAPTURE(expected.dissolve);
            khaoz_render_rigid_instance source{};
            source.flags = expected.flags;
            source.dissolve = expected.dissolve;
            source.dissolve_complement = expected.complement;
            khaoz::render::packed_rigid_instances packed;
            packed.pack(std::as_bytes(std::span{&source, 1}), {}, {}, true);
            REQUIRE(packed.shadow_sources.size() == 1);
            const auto& shadow = packed.shadow_sources.front();
            CHECK(shadow.kind == expected.kind);
            CHECK(shadow.dissolve == expected.dissolve);
            CHECK(shadow.complement == (expected.complement == 1.0F));
        }
    }

    TEST_CASE("DisplayLinesPreserveBinary32VerticesAndClearWhenAbsent") {
        const std::array<khaoz_render_line_vertex, 2> lines{
            {{{1.0F, -0.0F, 2.0F}, {0.5F, 0.25F, 0.75F, 1.0F}}, {{3.0F, 4.0F, 5.0F}, {0.25F, 0.5F, 0.75F, 0.5F}}}};
        auto frame = make_frame();
        frame.lines = std::as_bytes(std::span{lines});
        prepared_frame prepared{};
        frame.pack(prepared, KHAOZ_GPU_BACKEND_VULKAN);
        std::span<const std::byte> bytes;
        REQUIRE(prepared.images.image(KHAOZ_RENDER_IMAGE_DISPLAY_LINES, bytes));
        REQUIRE(bytes.size() == 56);
        CHECK(std::ranges::equal(bytes, frame.lines));
        REQUIRE(prepared.images.image(KHAOZ_RENDER_IMAGE_DISPLAY_VIEW_PROJECTION, bytes));
        REQUIRE(bytes.size() == 64);
        CHECK(std::ranges::equal(bytes, std::as_bytes(std::span{frame.view.view_projection})));

        frame.lines = {};
        frame.pack(prepared, KHAOZ_GPU_BACKEND_METAL);
        REQUIRE(prepared.images.image(KHAOZ_RENDER_IMAGE_DISPLAY_LINES, bytes));
        CHECK(bytes.empty());
        REQUIRE(prepared.images.image(KHAOZ_RENDER_IMAGE_DISPLAY_VIEW_PROJECTION, bytes));
        CHECK(bytes.empty());
    }
}
