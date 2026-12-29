#include "gpu_test_device.hpp"
#include "khaoz/khaoz_assets.h"
#include "khaoz/khaoz_render.h"
#include "render/frame_feature_admission.hpp"
#include "render/frame_packet_blocks.hpp"
#include "render/recorded_frame_diagnostics.hpp"
#include "render/trail_images.hpp"
#include "render_skin_packet_fixture.hpp"

#if defined(__unix__) || defined(__APPLE__)
#include "gpu_wait_control.hpp"
#endif

#include <algorithm>
#include <array>
#include <cstddef>
#include <limits>
#include <numeric>
#include <span>
#include <thread>
#include <utility>
#include <vector>

using khaoz::gpu::test::headless;
using khaoz::gpu::test::ok;

namespace {

struct renderer_fixture {
    headless device;
    khaoz_renderer_token id{};

    renderer_fixture() {
        const khaoz_render_renderer_desc desc{sizeof(desc),
                                              KHAOZ_RENDER_DESCRIPTOR_VERSION,
                                              device.id,
                                              KHAOZ_GPU_BACKEND_VULKAN,
                                              1,
                                              {KHAOZ_GPU_FORMAT_RGBA8_UNORM},
                                              KHAOZ_RENDER_NO_DEPTH,
                                              1,
                                              0,
                                              0};
        ok(khaoz_render_renderer_create(&desc, &id, nullptr));
    }

    ~renderer_fixture() {
        if (id != 0)
            khaoz_render_renderer_destroy(id, nullptr);
    }
};

struct packet_fixture {
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(packet_fixture), 2};
    std::array<khaoz_render_packet_block, 2> blocks{
        {{KHAOZ_RENDER_BLOCK_RIGID_INSTANCES, offsetof(packet_fixture, rigid), sizeof(khaoz_render_rigid_instance), 1,
          sizeof(khaoz_render_rigid_instance), 13},
         {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(packet_fixture, view), sizeof(khaoz_render_frame_view), 1,
          sizeof(khaoz_render_frame_view), 21}}};
    khaoz_render_frame_view view{};
    uint64_t gap{};
    khaoz_render_rigid_instance rigid{};
};

struct post_packet {
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(post_packet), 4};
    std::array<khaoz_render_packet_block, 4> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(post_packet, view), sizeof(khaoz_render_frame_view), 1,
         sizeof(khaoz_render_frame_view), 0},
        {KHAOZ_RENDER_BLOCK_POST_SETTINGS, offsetof(post_packet, post), sizeof(khaoz_render_post_settings), 1,
         sizeof(khaoz_render_post_settings), 0},
        {KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS, offsetof(post_packet, quality), sizeof(khaoz_render_quality_settings), 1,
         sizeof(khaoz_render_quality_settings), 0},
        {KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES, offsetof(post_packet, required), sizeof(khaoz_render_required_features),
         1, sizeof(khaoz_render_required_features), 0},
    }};
    khaoz_render_frame_view view{};
    khaoz_render_post_settings post{};
    khaoz_render_quality_settings quality{};
    khaoz_render_required_features required{};
};

template <uint32_t Styles = 2, uint32_t Samples = 2> struct effect_packet {
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(effect_packet), 6};
    std::array<khaoz_render_packet_block, 6> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(effect_packet, view), sizeof(khaoz_render_frame_view), 1,
         sizeof(khaoz_render_frame_view), 0},
        {KHAOZ_RENDER_BLOCK_EFFECT_SETTINGS, offsetof(effect_packet, settings), sizeof(khaoz_render_effect_settings), 1,
         sizeof(khaoz_render_effect_settings), 0},
        {KHAOZ_RENDER_BLOCK_DISPLAY_BILLBOARDS, offsetof(effect_packet, billboards),
         4 * sizeof(khaoz_render_display_billboard), 4, sizeof(khaoz_render_display_billboard), 0},
        {KHAOZ_RENDER_BLOCK_TRAIL_STYLES, offsetof(effect_packet, styles), Styles * sizeof(khaoz_render_trail_style),
         Styles, sizeof(khaoz_render_trail_style), 0},
        {KHAOZ_RENDER_BLOCK_TRAIL_SAMPLES, offsetof(effect_packet, samples),
         Samples * sizeof(khaoz_render_trail_sample), Samples, sizeof(khaoz_render_trail_sample), 0},
        {KHAOZ_RENDER_BLOCK_TEXTURED_BILLBOARDS, offsetof(effect_packet, textured),
         2 * sizeof(khaoz_render_textured_billboard), 2, sizeof(khaoz_render_textured_billboard), 0},
    }};
    alignas(KHAOZ_RENDER_PACKET_ALIGNMENT) khaoz_render_frame_view view{};
    alignas(KHAOZ_RENDER_PACKET_ALIGNMENT) khaoz_render_effect_settings settings{};
    alignas(KHAOZ_RENDER_PACKET_ALIGNMENT) std::array<khaoz_render_display_billboard, 4> billboards{};
    alignas(KHAOZ_RENDER_PACKET_ALIGNMENT) std::array<khaoz_render_trail_style, Styles> styles{};
    alignas(KHAOZ_RENDER_PACKET_ALIGNMENT) std::array<khaoz_render_trail_sample, Samples> samples{};

    alignas(KHAOZ_RENDER_PACKET_ALIGNMENT) std::array<khaoz_render_textured_billboard, 2> textured{};

    effect_packet() {
        for (auto& row : textured)
            row.texture_key = 1;
        for (auto& style : styles)
            style.sample_count = Samples;
    }
};

struct packet_refusal_expectation {
    khaoz_render_reason reason{};
    uint32_t index{KHAOZ_RENDER_PACKET_NO_BLOCK};
    uint32_t kind{};
    uint64_t expected{};
    uint64_t actual{};
    uint32_t row{};
};

struct renderer_refusal_expectation {
    khaoz_status status{};
    khaoz_render_reason reason{};
    khaoz_gpu_handle device{};
};

khaoz_render_refusal check_packet_refusal(khaoz_renderer_token renderer, const void* packet, uint32_t size,
                                          const packet_refusal_expectation& expected) {
    khaoz_render_prepare_results results{1, 1, 1, 1};
    khaoz_render_refusal refusal{};
    CHECK(khaoz_render_prepare(renderer, packet, size, &results, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(refusal.reason == expected.reason);
    CHECK(refusal.renderer == renderer);
    CHECK(refusal.block_index == expected.index);
    CHECK(refusal.block_kind == expected.kind);
    CHECK(refusal.expected == expected.expected);
    CHECK(refusal.actual == expected.actual);
    if (expected.row != 0)
        CHECK(refusal.descriptor_value == expected.row);
    CHECK(results.block_count == 0);
    CHECK(results.rigid_instance_count == 0);
    CHECK(results.drawn_skinned_count == 0);
    CHECK(results.culled_skinned_count == 0);
    return refusal;
}

void check_layout_refusal(khaoz_renderer_token renderer, const void* packet, uint32_t size,
                          const packet_refusal_expectation& expected) {
    const auto prepare = check_packet_refusal(renderer, packet, size, expected);
    uint64_t digest = 1;
    khaoz_render_refusal refusal{};
    CHECK(khaoz_render_packet_digest(packet, size, &digest, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(digest == 0);
    CHECK(refusal.reason == prepare.reason);
    CHECK(refusal.block_index == prepare.block_index);
    CHECK(refusal.block_kind == prepare.block_kind);
    CHECK(refusal.expected == prepare.expected);
    CHECK(refusal.actual == prepare.actual);
}

uint64_t digest_of(const void* packet, uint32_t size) {
    uint64_t digest{};
    ok(khaoz_render_packet_digest(packet, size, &digest, nullptr));
    return digest;
}

uint64_t fold_bytes(uint64_t seed, std::span<const std::byte> bytes) {
    return std::accumulate(bytes.begin(), bytes.end(), seed, [](uint64_t hash, std::byte byte) {
        return (hash ^ std::to_integer<uint8_t>(byte)) * UINT64_C(1099511628211);
    });
}

uint64_t fold_semantic_block(uint64_t seed, const khaoz_render_packet_block& block,
                             std::span<const std::byte> payload) {
    const std::array prefix{block.kind, block.size};
    return fold_bytes(fold_bytes(seed, std::as_bytes(std::span{prefix})), payload);
}

} // namespace

TEST_SUITE("RenderPacket") {
    TEST_CASE("RegisteredPacketBlocksReportTheirKindForInvalidStride") {
        renderer_fixture renderer;
        using namespace khaoz::render;
        constexpr std::array p1_kinds{KHAOZ_RENDER_BLOCK_FRAME_VIEW,        KHAOZ_RENDER_BLOCK_RIGID_INSTANCES,
                                      KHAOZ_RENDER_BLOCK_POST_SETTINGS,     KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS,
                                      KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES, KHAOZ_RENDER_BLOCK_DISPLAY_LINES};
        for (const auto kind : p1_kinds)
            CHECK(std::ranges::count(frame_packet_blocks, kind, &frame_packet_block::kind) == 1);
        for (const auto& row : frame_packet_blocks) {
            CAPTURE(row.kind);
            packet_fixture packet;
            packet.blocks[0].kind = row.kind;
            packet.blocks[0].stride = row.stride + 1;
            check_packet_refusal(renderer.id, &packet, sizeof(packet),
                                 {.reason = KHAOZ_RENDER_REASON_BLOCK_STRIDE,
                                  .index = 0,
                                  .kind = static_cast<uint32_t>(row.kind),
                                  .expected = row.stride,
                                  .actual = packet.blocks[0].stride});
        }
    }

    TEST_CASE("DebugVertexBlocksRequireCompletePrimitives") {
        renderer_fixture renderer;
        constexpr uint32_t stride = sizeof(khaoz_render_line_vertex);
        const std::array blocks{std::pair{KHAOZ_RENDER_BLOCK_DISPLAY_FILLS, 3U},
                                std::pair{KHAOZ_RENDER_BLOCK_DEPTH_LINES, 2U}};
        for (const auto& [kind, vertices] : blocks) {
            CAPTURE(kind);
            packet_fixture packet;
            auto& block = packet.blocks[0];
            block = {
                static_cast<uint32_t>(kind), offsetof(packet_fixture, rigid), vertices * stride, vertices, stride, 0};
            khaoz_render_prepare_results results{};
            ok(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &results, nullptr));

            --block.count;
            block.size -= stride;
            check_packet_refusal(
                renderer.id, &packet, sizeof(packet),
                {.reason = KHAOZ_RENDER_REASON_BLOCK_COUNT, .index = 0, .kind = block.kind, .actual = block.count});
        }
    }

    TEST_CASE("EffectRowsRefuseMalformedSizesBlendsAndSampleRanges") {
        renderer_fixture renderer;
        effect_packet packet;
        khaoz_render_prepare_results results{};
        ok(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &results, nullptr));

        SUBCASE("invalid style row size") {
            --packet.blocks[3].size;
            check_packet_refusal(renderer.id, &packet, sizeof(packet),
                                 {.reason = KHAOZ_RENDER_REASON_BLOCK_SIZE,
                                  .index = 3,
                                  .kind = KHAOZ_RENDER_BLOCK_TRAIL_STYLES,
                                  .expected = sizeof(packet.styles),
                                  .actual = packet.blocks[3].size});
        }

        SUBCASE("billboard blend outside its enum") {
            packet.billboards[1].additive = 2;
            check_packet_refusal(renderer.id, &packet, sizeof(packet),
                                 {.reason = KHAOZ_RENDER_REASON_EFFECT_BLEND,
                                  .index = 2,
                                  .kind = KHAOZ_RENDER_BLOCK_DISPLAY_BILLBOARDS,
                                  .expected = 1,
                                  .actual = 2,
                                  .row = 1});
        }

        SUBCASE("textured billboard row with the wrong stride") {
            --packet.blocks[5].stride;
            check_packet_refusal(renderer.id, &packet, sizeof(packet),
                                 {.reason = KHAOZ_RENDER_REASON_BLOCK_STRIDE,
                                  .index = 5,
                                  .kind = KHAOZ_RENDER_BLOCK_TEXTURED_BILLBOARDS,
                                  .expected = sizeof(khaoz_render_textured_billboard),
                                  .actual = packet.blocks[5].stride});
        }

        SUBCASE("textured billboard without a caller key") {
            packet.textured[1].texture_key = 0;
            check_packet_refusal(renderer.id, &packet, sizeof(packet),
                                 {.reason = KHAOZ_RENDER_REASON_EFFECT_TEXTURE_KEY,
                                  .index = 5,
                                  .kind = KHAOZ_RENDER_BLOCK_TEXTURED_BILLBOARDS,
                                  .expected = 1,
                                  .actual = 0,
                                  .row = 1});
        }

        SUBCASE("textured billboard blend outside its enum") {
            packet.textured[1].additive = 2;
            check_packet_refusal(renderer.id, &packet, sizeof(packet),
                                 {.reason = KHAOZ_RENDER_REASON_EFFECT_BLEND,
                                  .index = 5,
                                  .kind = KHAOZ_RENDER_BLOCK_TEXTURED_BILLBOARDS,
                                  .expected = 1,
                                  .actual = 2,
                                  .row = 1});
        }

        SUBCASE("trail blend outside its enum") {
            packet.styles[1].additive = 2;
            check_packet_refusal(renderer.id, &packet, sizeof(packet),
                                 {.reason = KHAOZ_RENDER_REASON_EFFECT_BLEND,
                                  .index = 3,
                                  .kind = KHAOZ_RENDER_BLOCK_TRAIL_STYLES,
                                  .expected = 1,
                                  .actual = 2,
                                  .row = 1});
        }

        SUBCASE("style whose range exceeds its sample block") {
            packet.styles[1].first_sample = 1;
            check_packet_refusal(renderer.id, &packet, sizeof(packet),
                                 {.reason = KHAOZ_RENDER_REASON_TRAIL_SAMPLE_RANGE,
                                  .index = 3,
                                  .kind = KHAOZ_RENDER_BLOCK_TRAIL_STYLES,
                                  .expected = 2,
                                  .actual = 3,
                                  .row = 1});
        }

        SUBCASE("style with fewer than two samples") {
            packet.styles[1].sample_count = 1;
            check_packet_refusal(renderer.id, &packet, sizeof(packet),
                                 {.reason = KHAOZ_RENDER_REASON_TRAIL_SEGMENT_COUNT,
                                  .index = 3,
                                  .kind = KHAOZ_RENDER_BLOCK_TRAIL_STYLES,
                                  .expected = 2,
                                  .actual = 1,
                                  .row = 1});
        }

        SUBCASE("styles sharing samples exceed the segment limit") {
            constexpr auto segments = 4096U;
            constexpr auto capacity = UINT32_MAX / (6U * static_cast<uint32_t>(sizeof(khaoz::render::trail_vertex)));
            constexpr auto last_row = capacity / segments;
            effect_packet<last_row + 1, segments + 1> crowded;
            check_packet_refusal(renderer.id, &crowded, sizeof(crowded),
                                 {.reason = KHAOZ_RENDER_REASON_TRAIL_SEGMENT_COUNT,
                                  .index = 3,
                                  .kind = KHAOZ_RENDER_BLOCK_TRAIL_STYLES,
                                  .expected = capacity % segments,
                                  .actual = segments,
                                  .row = last_row});
        }
    }

    TEST_CASE("BillboardDepthSortUsesAbsolutePositionsAndKeepsEqualDepthSubmissionOrder") {
        renderer_fixture renderer;
        effect_packet packet;
        packet.header.block_count = 3;
        packet.view.render_origin[0] = 1e8F;
        packet.settings.camera_forward[0] = 1.0F;
        const std::array depths{1.0F, 2.0F, 1.0F, std::numeric_limits<float>::quiet_NaN()};
        for (std::size_t index = 0; index < depths.size(); ++index) {
            packet.billboards[index].center[0] = depths[index];
            packet.billboards[index].color[0] = static_cast<float>(index + 1);
        }
        khaoz_render_prepare_results results{};
        ok(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &results, nullptr));
        std::array<khaoz::render::billboard_vertex, 24> vertices{};
        uint32_t size{};
        ok(khaoz_render_copy_packed_image(renderer.id, vertices.data(), sizeof(vertices), &size,
                                          KHAOZ_RENDER_IMAGE_DISPLAY_BILLBOARDS, nullptr));
        REQUIRE(size == sizeof(vertices));
        const std::array order{vertices[0].color[0], vertices[6].color[0], vertices[12].color[0],
                               vertices[18].color[0]};
        CHECK(order == std::array{4.0F, 2.0F, 1.0F, 3.0F});
    }

    TEST_CASE("AdmissionSkipsARegisteredProducerAndReportsTheLowestRemainingFeature") {
        using namespace khaoz::render;
        constexpr auto sky = KHAOZ_RENDER_FEATURE_SKY;
        constexpr auto grade = KHAOZ_RENDER_FEATURE_COLOR_GRADE;
        constexpr auto temporal = KHAOZ_RENDER_FEATURE_TEMPORAL;
        const std::array rules{
            frame_feature_rule{.feature = sky, .producer = "fixture"},
            frame_feature_rule{
                .feature = grade,
                .implied_by = [](const prepared_frame& frame) noexcept { return frame.post.grade_strength != 0.0F; }},
        };
        prepared_frame frame{};
        frame.post.grade_strength = 1.0F;
        frame.required_features = (UINT64_C(1) << (sky - 1U)) | (UINT64_C(1) << (temporal - 1U));
        CHECK(first_unported_feature(frame, rules) == grade);
    }

    TEST_CASE("DiagnosticsCopyRequiresARecordedFrame") {
        renderer_fixture renderer;
        packet_fixture packet;
        khaoz_render_prepare_results prepared{};
        REQUIRE(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &prepared, nullptr) == KHAOZ_OK);
        uint32_t size = 9;
        khaoz_render_refusal refusal{};
        CHECK(khaoz_render_copy_recorded_diagnostics(renderer.id, nullptr, 0, &size, 0, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_FRAME_NOT_RECORDED);
        CHECK(refusal.renderer == renderer.id);
        CHECK(refusal.device == renderer.device.id);
        CHECK(size == 0);
    }

    TEST_CASE("RecordedDiagnosticsDispatchReportsUnknownKindAndCapacity") {
        using namespace khaoz::render;
        constexpr uint32_t fixture_kind = 101;
        const std::array readers{
            recorded_diagnostic_reader{fixture_kind,
                                       [](const recorded_frame_diagnostics& diagnostics) noexcept {
                                           return diagnostics.upload(fixture_kind);
                                       }},
        };
        recorded_frame_diagnostics diagnostics{true};
        diagnostics.recorded = true;
        constexpr std::array payload{std::byte{0x12}, std::byte{0x34}};
        diagnostics.keep_upload(fixture_kind, payload);
        std::array destination{std::byte{0x71}};
        uint32_t size{};
        khaoz_render_refusal refusal{};
        SUBCASE("Unknown kind") {
            constexpr uint32_t unknown = 102;
            REQUIRE(diagnostics.copy({.kind = unknown, .size = size}, refusal, readers) ==
                    KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_RENDER_REASON_RECORDED_DIAGNOSTICS_KIND);
            CHECK(refusal.descriptor_value == unknown);
            CHECK(size == 0);
        }
        SUBCASE("Short destination") {
            REQUIRE(
                diagnostics.copy({.destination = destination.data(), .capacity = 1, .kind = fixture_kind, .size = size},
                                 refusal, readers) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            CHECK(refusal.reason == KHAOZ_RENDER_REASON_RECORDED_DIAGNOSTICS_CAPACITY);
            CHECK(refusal.descriptor_value == fixture_kind);
            CHECK(refusal.expected == 2);
            CHECK(refusal.actual == 1);
            CHECK(size == 2);
            CHECK(destination[0] == std::byte{0x71});
        }
    }

    TEST_CASE("RecordRefusesTheLowestRequiredFeatureAfterSuccessfulPrepare") {
        renderer_fixture renderer;
        post_packet packet;
        packet.post.flags = KHAOZ_RENDER_POST_HDR;
        packet.post.grade_look_key = 42;
        packet.post.grade_strength = 0.625F;
        packet.required.bits = (UINT64_C(1) << (KHAOZ_RENDER_FEATURE_DISTORTION - 1U)) |
                               (UINT64_C(1) << (KHAOZ_RENDER_FEATURE_COLOR_GRADE - 1U));

        auto verify = [&](uint32_t feature) {
            khaoz_render_prepare_results prepare{};
            khaoz_render_record_results record{};
            record.recorded_pass_count = 1;
            record.recorded_draw_count = 1;
            khaoz_render_refusal refusal{};
            REQUIRE(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &prepare, &refusal) == KHAOZ_OK);
            CHECK(khaoz_render_record(renderer.id, 0, 0, 0, &record, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
            CHECK(refusal.reason == KHAOZ_RENDER_REASON_FEATURE_UNPORTED);
            CHECK(refusal.feature == feature);
            CHECK(refusal.renderer == renderer.id);
            CHECK(refusal.device == renderer.device.id);
            CHECK(record.recorded_pass_count == 0);
            CHECK(record.recorded_draw_count == 0);
        };
        verify(KHAOZ_RENDER_FEATURE_DISTORTION);
        packet.post.background = KHAOZ_RENDER_BACKGROUND_SKY;
        verify(KHAOZ_RENDER_FEATURE_SKY);
        packet.post.background = KHAOZ_RENDER_BACKGROUND_SOLID;
        packet.required.bits = UINT64_C(1) << 63U;
        verify(64);
        packet.post.flags = 0;
        verify(64);
        packet.required.bits = UINT64_C(1) << (KHAOZ_RENDER_FEATURE_POINT_LIGHTS - 1U);
        verify(KHAOZ_RENDER_FEATURE_POINT_LIGHTS);

        packet.required.bits = (UINT64_C(1) << (KHAOZ_RENDER_FEATURE_FOLIAGE - 1U)) |
                               (UINT64_C(1) << (KHAOZ_RENDER_FEATURE_PROGRESSIVE_UPLOAD - 1U));
        khaoz_render_prepare_results prepared{};
        REQUIRE(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &prepared, nullptr) == KHAOZ_OK);
        khaoz_render_record_results record{};
        khaoz_render_refusal refusal{};
        CHECK(khaoz_render_record(renderer.id, 0, 0, 0, &record, &refusal) == KHAOZ_ERROR_FAULTED);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_RECORD_GPU_FAILURE);
    }

    TEST_CASE("ExplicitPostRequirementsNeedTheirInputs") {
        renderer_fixture renderer;
        post_packet packet;
        packet.post.flags = KHAOZ_RENDER_POST_HDR;
        khaoz_render_feature feature{KHAOZ_RENDER_FEATURE_RESERVED_1};
        SUBCASE("Bloom needs its enable flag") {
            packet.post.flags = 0;
            feature = KHAOZ_RENDER_FEATURE_BLOOM;
        }
        SUBCASE("Grade needs nonzero strength") {
            packet.post.grade_look_key = 42;
            feature = KHAOZ_RENDER_FEATURE_COLOR_GRADE;
        }
        SUBCASE("Grade needs HDR") {
            packet.post.flags = 0;
            packet.post.grade_look_key = 42;
            packet.post.grade_strength = 0.625F;
            feature = KHAOZ_RENDER_FEATURE_COLOR_GRADE;
        }
        SUBCASE("Quantization needs its enable flag") { feature = KHAOZ_RENDER_FEATURE_QUANTIZATION; }
        SUBCASE("Dither needs quantization") {
            packet.post.flags |= KHAOZ_RENDER_POST_DITHER;
            feature = KHAOZ_RENDER_FEATURE_DITHER;
        }
        SUBCASE("Dither needs its enable flag") {
            packet.post.flags |= KHAOZ_RENDER_POST_QUANTIZE;
            feature = KHAOZ_RENDER_FEATURE_DITHER;
        }
        SUBCASE("FXAA needs the resolved FXAA flag") {
            packet.quality.sample_count = 4;
            feature = KHAOZ_RENDER_FEATURE_FXAA;
        }
        REQUIRE(feature != KHAOZ_RENDER_FEATURE_RESERVED_1);
        packet.required.bits = UINT64_C(1) << (static_cast<uint32_t>(feature) - 1u);
        khaoz_render_prepare_results prepared{};
        khaoz_render_record_results results{};
        khaoz_render_refusal refusal{};
        ok(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &prepared, nullptr));
        CHECK(khaoz_render_record(renderer.id, 0, 0, 0, &results, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_FEATURE_UNPORTED);
        CHECK(refusal.feature == static_cast<uint32_t>(feature));
        CHECK(refusal.renderer == renderer.id);
        CHECK(refusal.device == renderer.device.id);
        CHECK(results.recorded_pass_count == 0);
    }

    TEST_CASE("PreparedToneKeepsTheGradeStrengthFromItsSuccessfulPacket") {
        renderer_fixture renderer;
        post_packet packet;
        packet.post.flags = KHAOZ_RENDER_POST_HDR;
        packet.post.grade_look_key = 42;
        packet.post.grade_strength = 0.625F;

        const std::vector<uint16_t> atlas(KHAOZ_ASSETS_GRADE_ATLAS_BYTES / sizeof(uint16_t), 0x3c00);
        const khaoz_assets_grade_look_desc desc{sizeof(desc), KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                                                packet.post.grade_look_key, atlas.data(),
                                                KHAOZ_ASSETS_GRADE_ATLAS_BYTES};
        khaoz_render_resource_token look{};
        ok(khaoz_assets_grade_look_create(renderer.id, &desc, &look, nullptr));
        khaoz_render_prepare_results results{};
        const auto read_tone = [&] {
            std::array<float, 4> tone{};
            uint32_t size{};
            ok(khaoz_render_copy_packed_image(renderer.id, tone.data(), sizeof(tone), &size, KHAOZ_RENDER_IMAGE_TONE,
                                              nullptr));
            CHECK(size == sizeof(tone));
            return tone;
        };

        ok(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &results, nullptr));
        const auto original = read_tone();
        REQUIRE(original[3] == packet.post.grade_strength);
        ok(khaoz_assets_grade_look_unpublish(renderer.id, look, nullptr));
        CHECK(read_tone() == original);
        const auto version = packet.header.version;
        packet.header.version = 0;
        check_packet_refusal(renderer.id, &packet, sizeof(packet),
                             {.reason = KHAOZ_RENDER_REASON_PACKET_VERSION, .expected = version, .actual = 0});
        CHECK(read_tone() == original);
        packet.header.version = version;
        ok(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &results, nullptr));
        auto ungraded = original;
        ungraded[3] = 0.0F;
        CHECK(read_tone() == ungraded);
        ok(khaoz_assets_release(renderer.id, look, nullptr));
    }

    TEST_CASE("RecordRefusesUnsupportedSettingsWithoutAFeatureBlock") {
        renderer_fixture renderer;
        struct settings_packet {
            khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(settings_packet), 3};
            std::array<khaoz_render_packet_block, 5> blocks{{
                {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(settings_packet, view), sizeof(khaoz_render_frame_view), 1,
                 sizeof(khaoz_render_frame_view), 0},
                {KHAOZ_RENDER_BLOCK_POST_SETTINGS, offsetof(settings_packet, post), sizeof(khaoz_render_post_settings),
                 1, sizeof(khaoz_render_post_settings), 0},
                {KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS, offsetof(settings_packet, quality),
                 sizeof(khaoz_render_quality_settings), 1, sizeof(khaoz_render_quality_settings), 0},
                {KHAOZ_RENDER_BLOCK_POINT_LIGHTS, offsetof(settings_packet, light), sizeof(khaoz_render_point_light), 1,
                 sizeof(khaoz_render_point_light), 0},
                {KHAOZ_RENDER_BLOCK_POINT_SHADOW_SETTINGS, offsetof(settings_packet, point),
                 sizeof(khaoz_render_point_shadow_settings), 1, sizeof(khaoz_render_point_shadow_settings), 0},
            }};
            khaoz_render_frame_view view{};
            khaoz_render_post_settings post{};
            khaoz_render_quality_settings quality{};
            khaoz_render_point_light light{};
            khaoz_render_point_shadow_settings point{};
        } packet;
        packet.post.flags = KHAOZ_RENDER_POST_HDR;
        uint32_t feature{};
        SUBCASE("sky") {
            packet.post.background = KHAOZ_RENDER_BACKGROUND_SKY;
            feature = KHAOZ_RENDER_FEATURE_SKY;
        }
        SUBCASE("atmosphere") {
            packet.post.background = KHAOZ_RENDER_BACKGROUND_ATMOSPHERE;
            feature = KHAOZ_RENDER_FEATURE_ATMOSPHERE;
        }
        SUBCASE("invalid point shadows inferred from the stream and settings") {
            packet.header.block_count = static_cast<uint32_t>(packet.blocks.size());
            packet.light.position_radius[3] = 2.0F;
            packet.light.shadow_mode = KHAOZ_RENDER_POINT_SHADOW_DYNAMIC;
            packet.point.enabled = 1;
            feature = KHAOZ_RENDER_FEATURE_POINT_SHADOWS;
        }
        REQUIRE(feature != 0);
        khaoz_render_prepare_results prepared{};
        REQUIRE(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &prepared, nullptr) == KHAOZ_OK);
        khaoz_render_record_results results{};
        khaoz_render_refusal refusal{};
        CHECK(khaoz_render_record(renderer.id, 0, 0, 0, &results, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_FEATURE_UNPORTED);
        CHECK(refusal.feature == feature);
    }

    TEST_CASE("PackedImageReadbackIdentifiesKindAndRequiredCapacity") {
        renderer_fixture renderer;
        auto copy = [&](uint32_t kind, std::span<std::byte> output, uint32_t& size, khaoz_render_refusal& refusal) {
            return khaoz_render_copy_packed_image(renderer.id, output.data(), static_cast<uint32_t>(output.size()),
                                                  &size, kind, &refusal);
        };
        uint32_t size{};
        khaoz_render_refusal refusal{};
        CHECK(copy(KHAOZ_RENDER_IMAGE_MODEL_FRAME, {}, size, refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_FRAME_NOT_PREPARED);
        CHECK(refusal.descriptor_value == KHAOZ_RENDER_IMAGE_MODEL_FRAME);
        CHECK(refusal.renderer == renderer.id);

        packet_fixture packet;
        packet.view.view_projection[0] = 1.25F;
        khaoz_render_prepare_results prepare{};
        REQUIRE(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &prepare, &refusal) == KHAOZ_OK);
        REQUIRE(copy(KHAOZ_RENDER_IMAGE_MODEL_FRAME, {}, size, refusal) == KHAOZ_OK);
        CHECK(size == 1536);

        std::array<std::byte, 1> small{std::byte{0x71}};
        CHECK(copy(KHAOZ_RENDER_IMAGE_MODEL_FRAME, small, size, refusal) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_PACKED_IMAGE_CAPACITY);
        CHECK(refusal.descriptor_value == KHAOZ_RENDER_IMAGE_MODEL_FRAME);
        CHECK(refusal.expected == 1536);
        CHECK(refusal.actual == 1);
        CHECK(size == 1536);
        CHECK(small[0] == std::byte{0x71});

        packet.header.version++;
        packet.view.view_projection[0] = 2.5F;
        CHECK(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &prepare, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        std::array<float, 384> model{};
        REQUIRE(copy(KHAOZ_RENDER_IMAGE_MODEL_FRAME, std::as_writable_bytes(std::span{model}), size, refusal) ==
                KHAOZ_OK);
        CHECK(model[0] == 1.25F);
        CHECK(copy(KHAOZ_RENDER_IMAGE_STARFIELD, {}, size, refusal) == KHAOZ_OK);
        CHECK(size == 0);
        CHECK(copy(100, {}, size, refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_PACKED_IMAGE_KIND);
        CHECK(refusal.descriptor_value == 100);
        CHECK(size == 0);
    }

    TEST_CASE("PrepareChecksPacketHeader") {
        renderer_fixture renderer;
        packet_fixture packet;
        check_layout_refusal(
            renderer.id, nullptr, sizeof(packet),
            {.reason = KHAOZ_RENDER_REASON_PACKET_BUFFER, .expected = sizeof(packet.header), .actual = 0});
        check_layout_refusal(renderer.id, &packet, sizeof(packet.header) - 1,
                             {.reason = KHAOZ_RENDER_REASON_PACKET_BUFFER,
                              .expected = sizeof(packet.header),
                              .actual = sizeof(packet.header) - 1});

        const auto bytes = std::as_bytes(std::span{&packet, 1});
        check_layout_refusal(
            renderer.id, bytes.data() + 1, sizeof(packet) - 1,
            {.reason = KHAOZ_RENDER_REASON_PACKET_ALIGNMENT, .expected = KHAOZ_RENDER_PACKET_ALIGNMENT, .actual = 1});

        packet.header.version = 2;
        check_layout_refusal(
            renderer.id, &packet, sizeof(packet),
            {.reason = KHAOZ_RENDER_REASON_PACKET_VERSION, .expected = KHAOZ_RENDER_PACKET_VERSION, .actual = 2});
        packet.header.version = KHAOZ_RENDER_PACKET_VERSION;

        packet.header.header_size = sizeof(packet.header) - 1;
        check_layout_refusal(renderer.id, &packet, sizeof(packet),
                             {.reason = KHAOZ_RENDER_REASON_PACKET_HEADER_SIZE,
                              .expected = sizeof(packet.header),
                              .actual = packet.header.header_size});
        packet.header.header_size = sizeof(packet.header);

        packet.header.total_size = sizeof(packet) + 1;
        check_layout_refusal(renderer.id, &packet, sizeof(packet),
                             {.reason = KHAOZ_RENDER_REASON_PACKET_TOTAL_SIZE,
                              .expected = sizeof(packet),
                              .actual = packet.header.total_size});
        packet.header.total_size = sizeof(packet);

        packet.header.block_count = UINT32_MAX;
        check_layout_refusal(renderer.id, &packet, sizeof(packet),
                             {.reason = KHAOZ_RENDER_REASON_PACKET_TABLE_BOUNDS,
                              .expected = sizeof(packet.header) + uint64_t{UINT32_MAX} * sizeof(packet.blocks[0]),
                              .actual = sizeof(packet)});
    }

    TEST_CASE("PrepareChecksBlockMetadata") {
        renderer_fixture renderer;
        constexpr auto rigid = KHAOZ_RENDER_BLOCK_RIGID_INSTANCES;
        constexpr auto view = KHAOZ_RENDER_BLOCK_FRAME_VIEW;
        packet_fixture packet;
        const auto original = packet.blocks;
        auto check = [&](const packet_refusal_expectation& expected) {
            check_layout_refusal(renderer.id, &packet, sizeof(packet), expected);
            packet.blocks = original;
        };

        packet.blocks[0].kind = UINT32_MAX;
        check({.reason = KHAOZ_RENDER_REASON_BLOCK_KIND,
               .index = 0,
               .kind = UINT32_MAX,
               .expected = 0,
               .actual = UINT32_MAX});
        constexpr uint32_t unregistered = KHAOZ_RENDER_BLOCK_FOLIAGE_CASTERS + 1U;
        packet.blocks[0].kind = unregistered;
        check({.reason = KHAOZ_RENDER_REASON_BLOCK_KIND,
               .index = 0,
               .kind = unregistered,
               .expected = 0,
               .actual = unregistered});

        --packet.blocks[0].offset;
        check({.reason = KHAOZ_RENDER_REASON_BLOCK_ALIGNMENT,
               .index = 0,
               .kind = rigid,
               .expected = KHAOZ_RENDER_PACKET_ALIGNMENT,
               .actual = packet.blocks[0].offset});
        packet.blocks[0].offset = sizeof(packet.header);
        check({.reason = KHAOZ_RENDER_REASON_BLOCK_BOUNDS,
               .index = 0,
               .kind = rigid,
               .expected = offsetof(packet_fixture, view),
               .actual = sizeof(packet.header)});
        packet.blocks[0].offset = UINT32_MAX - 7;
        check({.reason = KHAOZ_RENDER_REASON_BLOCK_BOUNDS,
               .index = 0,
               .kind = rigid,
               .expected = sizeof(packet),
               .actual = uint64_t{packet.blocks[0].offset} + packet.blocks[0].size});

        ++packet.blocks[0].stride;
        check({.reason = KHAOZ_RENDER_REASON_BLOCK_STRIDE,
               .index = 0,
               .kind = rigid,
               .expected = sizeof(packet.rigid),
               .actual = packet.blocks[0].stride});
        --packet.blocks[0].size;
        check({.reason = KHAOZ_RENDER_REASON_BLOCK_SIZE,
               .index = 0,
               .kind = rigid,
               .expected = sizeof(packet.rigid),
               .actual = packet.blocks[0].size});
        packet.blocks[0].count = UINT32_MAX;
        check({.reason = KHAOZ_RENDER_REASON_BLOCK_SIZE,
               .index = 0,
               .kind = rigid,
               .expected = uint64_t{UINT32_MAX} * sizeof(packet.rigid),
               .actual = sizeof(packet.rigid)});

        packet.blocks[1].count = 0;
        packet.blocks[1].size = 0;
        check({.reason = KHAOZ_RENDER_REASON_BLOCK_COUNT, .index = 1, .kind = view, .expected = 1, .actual = 0});
        packet.blocks[1] = packet.blocks[0];
        packet.blocks[1].offset = offsetof(packet_fixture, view);
        check({.reason = KHAOZ_RENDER_REASON_BLOCK_DUPLICATE, .index = 1, .kind = rigid, .expected = 0, .actual = 1});
        packet.blocks[0].offset = packet.blocks[1].offset + 8;
        check({.reason = KHAOZ_RENDER_REASON_BLOCK_OVERLAP, .index = 1, .kind = view, .expected = 0, .actual = 1});

        packet.header.block_count = 1;
        check({.reason = KHAOZ_RENDER_REASON_BLOCK_MISSING,
               .index = KHAOZ_RENDER_PACKET_NO_BLOCK,
               .kind = view,
               .expected = 1,
               .actual = 0});
    }

    TEST_CASE("DigestHashesSemanticBlocksInTableOrder") {
        renderer_fixture renderer;
        packet_fixture packet;
        packet.view.frame_index = 17;
        packet.view.internal_width = 800;
        packet.rigid.mesh_key = 0x123456789abcdefULL;
        packet.rigid.anchor_x = -16777217;
        packet.gap = UINT64_MAX;

        khaoz_render_prepare_results results{};
        khaoz_render_refusal refusal{};
        ok(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &results, &refusal));
        const auto rigid = std::as_bytes(std::span{&packet.rigid, 1});
        const auto view = std::as_bytes(std::span{&packet.view, 1});
        constexpr uint64_t fnv_basis = UINT64_C(14695981039346656037);
        const auto original_digest = digest_of(&packet, sizeof(packet));
        CHECK(original_digest ==
              fold_semantic_block(fold_semantic_block(fnv_basis, packet.blocks[0], rigid), packet.blocks[1], view));
        CHECK(results.block_count == 2);
        CHECK(results.rigid_instance_count == 1);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_NONE);

        auto metadata = packet;
        metadata.gap = 0;
        metadata.blocks[0].revision++;
        ok(khaoz_render_prepare(renderer.id, &metadata, sizeof(metadata), &results, nullptr));
        CHECK(digest_of(&metadata, sizeof(metadata)) == original_digest);

        packet.blocks[0].offset = sizeof(packet);
        packet.blocks[0].count = 0;
        packet.blocks[0].size = 0;
        ok(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &results, &refusal));
        CHECK(digest_of(&packet, sizeof(packet)) ==
              fold_semantic_block(fold_semantic_block(fnv_basis, packet.blocks[0], {}), packet.blocks[1], view));
        CHECK(results.rigid_instance_count == 0);

        packet.blocks[0] = packet.blocks[1];
        packet.header.block_count = 1;
        ok(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &results, &refusal));
        CHECK(digest_of(&packet, sizeof(packet)) == fold_semantic_block(fnv_basis, packet.blocks[0], view));
        CHECK(results.block_count == 1);
        CHECK(results.rigid_instance_count == 0);
    }

    TEST_CASE("EveryRegisteredPacketBlockRoundTripsAndHashesItsPayload") {
        using namespace khaoz::render;
        constexpr uint64_t fnv_basis = UINT64_C(14695981039346656037);
        for (const auto& subject : frame_packet_blocks) {
            CAPTURE(subject.kind);
            std::vector<const frame_packet_block*> rows{&subject};
            for (const auto& row : frame_packet_blocks) {
                const bool named =
                    ((subject.kind == KHAOZ_RENDER_BLOCK_WATER_PLANES ||
                      subject.kind == KHAOZ_RENDER_BLOCK_WATER_SURFACES) &&
                     row.kind == KHAOZ_RENDER_BLOCK_WATER_LOOKS) ||
                    ((subject.kind == KHAOZ_RENDER_BLOCK_FOLIAGE_DRAWS ||
                      subject.kind == KHAOZ_RENDER_BLOCK_FOLIAGE_CASTERS) &&
                     row.kind == KHAOZ_RENDER_BLOCK_FOLIAGE_UNIFORMS) ||
                    ((subject.kind == KHAOZ_RENDER_BLOCK_DISPLAY_BILLBOARDS ||
                      subject.kind == KHAOZ_RENDER_BLOCK_BEAMS || subject.kind == KHAOZ_RENDER_BLOCK_TRAIL_STYLES ||
                      subject.kind == KHAOZ_RENDER_BLOCK_OVERLAY_MESHES ||
                      subject.kind == KHAOZ_RENDER_BLOCK_TEXTURED_BILLBOARDS ||
                      subject.kind == KHAOZ_RENDER_BLOCK_PARTICLES) &&
                     row.kind == KHAOZ_RENDER_BLOCK_EFFECT_SETTINGS) ||
                    (subject.kind == KHAOZ_RENDER_BLOCK_TRAIL_STYLES && row.kind == KHAOZ_RENDER_BLOCK_TRAIL_SAMPLES);
                if ((row.required || named) && &row != &subject)
                    rows.push_back(&row);
            }

            const auto make_packet = [&](uint32_t gap, uint32_t revision) {
                const auto table_size = static_cast<uint32_t>(sizeof(khaoz_render_packet_header) +
                                                              rows.size() * sizeof(khaoz_render_packet_block));
                std::vector<std::byte> bytes(table_size + gap);
                auto digest = fnv_basis;
                size_t descriptor_offset = sizeof(khaoz_render_packet_header);
                for (const auto* row : rows) {
                    const auto alignment = row->alignment;
                    const auto offset = (static_cast<uint32_t>(bytes.size()) + alignment - 1) / alignment * alignment;
                    const auto count = row->kind == KHAOZ_RENDER_BLOCK_TRAIL_SAMPLES
                                           ? 2U
                                           : std::clamp(row->count_multiple, row->min_count, row->max_count);
                    const khaoz_render_packet_block block{
                        static_cast<uint32_t>(row->kind), offset, count * row->stride, count, row->stride, revision};
                    bytes.resize(offset);
                    bytes.resize(offset + block.size, static_cast<std::byte>(block.kind));
                    if (row->kind == KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS) {
                        khaoz_render_environment_settings environment{};
                        environment.flags = KHAOZ_RENDER_ENVIRONMENT_SKY;
                        environment.disc_count = KHAOZ_RENDER_MAX_SKY_DISCS;
                        std::memcpy(bytes.data() + offset, &environment, sizeof(environment));
                    }
                    if (row->kind == KHAOZ_RENDER_BLOCK_SKINNED_INSTANCES ||
                        row->kind == KHAOZ_RENDER_BLOCK_PREVIOUS_SKINS)
                        std::memset(bytes.data() + offset + offsetof(khaoz_render_skinned_instance, first_bone), 0,
                                    2 * sizeof(uint32_t));
                    if (row->kind == KHAOZ_RENDER_BLOCK_OUTLINE_GROUPS)
                        std::memset(bytes.data() + offset + offsetof(khaoz_render_outline_group, first_part), 0,
                                    2 * sizeof(uint32_t));
                    if (row->kind == KHAOZ_RENDER_BLOCK_WATER_SETTINGS) {
                        khaoz_render_water_settings water{};
                        water.parts = UINT32_MAX;
                        water.disc_count = KHAOZ_RENDER_MAX_SKY_DISCS;
                        std::memcpy(bytes.data() + offset, &water, sizeof(water));
                    }
                    if (row->kind == KHAOZ_RENDER_BLOCK_WATER_PLANES) {
                        khaoz_render_water_plane plane{};
                        plane.center[0] = 3.0F;
                        plane.focus_axes = KHAOZ_RENDER_WATER_NO_FOCUS;
                        plane.optics = KHAOZ_RENDER_WATER_NO_OPTICS;
                        plane.clipmap_levels = KHAOZ_RENDER_WATER_CLIPMAP_MAX_LEVELS;
                        std::memcpy(bytes.data() + offset, &plane, sizeof(plane));
                    }
                    if (row->kind == KHAOZ_RENDER_BLOCK_WATER_SURFACES)
                        std::memset(bytes.data() + offset + offsetof(khaoz_render_water_surface, look), 0,
                                    sizeof(uint32_t));
                    if (row->kind == KHAOZ_RENDER_BLOCK_FOLIAGE_DRAWS ||
                        row->kind == KHAOZ_RENDER_BLOCK_FOLIAGE_CASTERS)
                        std::memset(bytes.data() + offset + offsetof(khaoz_render_foliage_draw, uniform_slot), 0,
                                    sizeof(uint32_t));
                    if (row->kind == KHAOZ_RENDER_BLOCK_DISPLAY_BILLBOARDS)
                        std::memset(bytes.data() + offset + offsetof(khaoz_render_display_billboard, additive), 0,
                                    sizeof(uint32_t));
                    if (row->kind == KHAOZ_RENDER_BLOCK_TEXTURED_BILLBOARDS)
                        std::memset(bytes.data() + offset + offsetof(khaoz_render_textured_billboard, additive), 0,
                                    sizeof(uint32_t));
                    if (row->kind == KHAOZ_RENDER_BLOCK_PARTICLES) {
                        khaoz_render_particle particle{};
                        particle.atlas_key = 7;
                        particle.motion_key = 11;
                        particle.columns = 4;
                        particle.rows = 2;
                        std::memcpy(bytes.data() + offset, &particle, sizeof(particle));
                    }
                    if (row->kind == KHAOZ_RENDER_BLOCK_TRAIL_STYLES) {
                        khaoz_render_trail_style style{};
                        style.soft_edge = 0.5F;
                        style.sample_count = 2;
                        std::memcpy(bytes.data() + offset, &style, sizeof(style));
                    }
                    std::memcpy(bytes.data() + descriptor_offset, &block, sizeof(block));
                    descriptor_offset += sizeof(block);
                    digest = fold_semantic_block(digest, block, std::span{bytes}.subspan(offset, block.size));
                }
                const khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header),
                                                        static_cast<uint32_t>(bytes.size()),
                                                        static_cast<uint32_t>(rows.size())};
                std::memcpy(bytes.data(), &header, sizeof(header));
                return std::pair{std::move(bytes), digest};
            };

            const auto [original, expected_digest] = make_packet(0, 0);
            const auto [relocated, relocated_digest] = make_packet(subject.alignment, 17);
            CHECK(relocated_digest == expected_digest);
            for (const auto* packet : {&original, &relocated}) {
                frame_packet decoded;
                khaoz_render_refusal refusal{};
                REQUIRE(read_frame_packet(packet->data(), static_cast<uint32_t>(packet->size()), decoded, refusal));
                CHECK(decoded.results.block_count == rows.size());
                CHECK(digest_of(packet->data(), static_cast<uint32_t>(packet->size())) == expected_digest);
                size_t descriptor_offset = sizeof(khaoz_render_packet_header);
                for (const auto* row : rows) {
                    khaoz_render_packet_block block{};
                    std::memcpy(&block, packet->data() + descriptor_offset, sizeof(block));
                    descriptor_offset += sizeof(block);
                    CHECK(std::ranges::equal(row->payload.bytes(decoded),
                                             std::span{*packet}.subspan(block.offset, block.size)));
                }
            }
        }
    }

    TEST_CASE("SkinnedRowsCheckTheirBonesAgainstThePaletteAndTheirMesh") {
        using namespace khaoz::render;
        static constexpr uint64_t live = 7;
        static constexpr uint32_t mesh_bones = 4;
        constexpr uint64_t stale = 8;
        const skinned_mesh_lookup meshes{nullptr, [](const void*, uint64_t key) noexcept {
                                             return key == live
                                                        ? std::optional{skinned_mesh_facts{mesh_bones, 0.0F, {}}}
                                                        : std::nullopt;
                                         }};
        struct bone_case {
            uint64_t key;
            uint32_t first;
            uint32_t count;
            khaoz_render_reason reason;
            uint64_t expected;
            uint64_t actual;
            bool replayed{};
        };
        constexpr uint32_t palette = test::skin_packet::palette_bones;
        constexpr std::array cases{
            bone_case{live, palette - mesh_bones, mesh_bones, KHAOZ_RENDER_REASON_NONE, 0, 0},
            bone_case{live, palette - mesh_bones + 1, mesh_bones, KHAOZ_RENDER_REASON_SKIN_BONE_RANGE, palette,
                      palette + 1},
            bone_case{live, UINT32_MAX, mesh_bones, KHAOZ_RENDER_REASON_SKIN_BONE_RANGE, palette,
                      uint64_t{UINT32_MAX} + mesh_bones},
            bone_case{live, 0, mesh_bones - 1, KHAOZ_RENDER_REASON_SKIN_BONE_COUNT, mesh_bones, mesh_bones - 1},
            bone_case{stale, 0, KHAOZ_RENDER_MAX_SKIN_BONES + 1, KHAOZ_RENDER_REASON_SKIN_BONE_COUNT,
                      KHAOZ_RENDER_MAX_SKIN_BONES, KHAOZ_RENDER_MAX_SKIN_BONES + 1},
            bone_case{stale, 0, mesh_bones - 1, KHAOZ_RENDER_REASON_NONE, 0, 0},
            bone_case{live, 0, mesh_bones - 1, KHAOZ_RENDER_REASON_NONE, 0, 0, true},
            bone_case{live, 0, KHAOZ_RENDER_MAX_SKIN_BONES + 1, KHAOZ_RENDER_REASON_SKIN_BONE_COUNT,
                      KHAOZ_RENDER_MAX_SKIN_BONES, KHAOZ_RENDER_MAX_SKIN_BONES + 1, true},
            bone_case{live, palette, 1, KHAOZ_RENDER_REASON_SKIN_BONE_RANGE, palette, palette + 1, true},
        };
        for (const auto& subject : cases) {
            CAPTURE(subject.first);
            CAPTURE(subject.count);
            CAPTURE(subject.replayed);
            test::skin_packet packet;
            const uint32_t rows =
                subject.replayed ? KHAOZ_RENDER_BLOCK_PREVIOUS_SKINS : KHAOZ_RENDER_BLOCK_SKINNED_INSTANCES;
            packet.blocks[1].kind = rows;
            if (subject.replayed)
                packet.blocks[2].kind = KHAOZ_RENDER_BLOCK_PREVIOUS_BONES;
            packet.rows[0].mesh_key = live;
            packet.rows[0].bone_count = mesh_bones;
            packet.rows[1].mesh_key = subject.key;
            packet.rows[1].first_bone = subject.first;
            packet.rows[1].bone_count = subject.count;
            frame_packet decoded;
            khaoz_render_refusal refusal{};
            const bool accepted = read_frame_packet(&packet, sizeof(packet), decoded, refusal, meshes);
            CHECK(accepted == (subject.reason == KHAOZ_RENDER_REASON_NONE));
            CHECK(refusal.reason == subject.reason);
            CHECK(refusal.expected == subject.expected);
            CHECK(refusal.actual == subject.actual);
            if (!accepted) {
                CHECK(refusal.descriptor_value == 1);
                CHECK(refusal.block_index == 1);
                CHECK(refusal.block_kind == rows);
            }
        }
    }

    TEST_CASE("EachResolvedQualityChoiceContributesToThePacketDigest") {
        packet_fixture packet;
        auto& block = packet.blocks[0];
        block.kind = KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS;
        block.stride = sizeof(khaoz_render_quality_settings);
        block.size = block.stride;
        khaoz_render_quality_settings quality{};
        quality.sample_count = 1;
        const auto quality_digest = [&] {
            std::memcpy(&packet.rigid, &quality, sizeof(quality));
            return digest_of(&packet, sizeof(packet));
        };
        const auto single_sample = quality_digest();
        quality.sample_count = 4;
        const auto multisampled = quality_digest();
        CHECK(multisampled != single_sample);
        quality.flags = KHAOZ_RENDER_QUALITY_FXAA;
        CHECK(quality_digest() != multisampled);
        quality.flags = KHAOZ_RENDER_QUALITY_MIP_DOWNSAMPLE;
        CHECK(quality_digest() != multisampled);
    }

    TEST_CASE("RecordRequiresPreparedFrame") {
        renderer_fixture renderer;
        khaoz_render_record_results results{};
        results.recorded_pass_count = 1;
        results.recorded_draw_count = 1;
        khaoz_render_refusal refusal{};
        CHECK(khaoz_render_record(renderer.id, 0, 0, 0, &results, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_FRAME_NOT_PREPARED);
        CHECK(refusal.feature == 0);
        CHECK(refusal.renderer == renderer.id);
        CHECK(refusal.device == renderer.device.id);
        CHECK(results.recorded_pass_count == 0);
        CHECK(results.recorded_draw_count == 0);
    }

    TEST_CASE("PrepareAndRecordRequireResults") {
        renderer_fixture renderer;
        khaoz_render_refusal refusal{};
        CHECK(khaoz_render_prepare(renderer.id, nullptr, 0, nullptr, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_OUTPUT_REQUIRED);
        CHECK(refusal.renderer == renderer.id);
        CHECK(khaoz_render_record(renderer.id, 0, 0, 0, nullptr, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_OUTPUT_REQUIRED);
        CHECK(refusal.renderer == renderer.id);
    }

    TEST_CASE("PrepareAndRecordCheckRendererIdentityAndOwner") {
        renderer_fixture renderer;
        auto check = [](khaoz_renderer_token token, const renderer_refusal_expectation& expected) {
            khaoz_render_prepare_results prepared{};
            khaoz_render_refusal refusal{};
            CHECK(khaoz_render_prepare(token, nullptr, 0, &prepared, &refusal) == expected.status);
            CHECK(refusal.reason == expected.reason);
            CHECK(refusal.renderer == token);
            CHECK(refusal.device == expected.device);

            khaoz_render_record_results recorded{};
            CHECK(khaoz_render_record(token, 0, 0, 0, &recorded, &refusal) == expected.status);
            CHECK(refusal.reason == expected.reason);
            CHECK(refusal.renderer == token);
            CHECK(refusal.device == expected.device);
        };

        check(renderer.device.id,
              {.status = KHAOZ_ERROR_WRONG_KIND, .reason = KHAOZ_RENDER_REASON_RENDERER_KIND, .device = 0});
        std::thread other([&] {
            check(renderer.id, {.status = KHAOZ_ERROR_WRONG_OWNER,
                                .reason = KHAOZ_RENDER_REASON_WRONG_THREAD,
                                .device = renderer.device.id});
        });
        other.join();

        ok(khaoz_render_renderer_destroy(renderer.id, nullptr));
        check(renderer.id,
              {.status = KHAOZ_ERROR_STALE_HANDLE, .reason = KHAOZ_RENDER_REASON_RENDERER_STALE, .device = 0});
        renderer.id = 0;
    }
}

#if defined(__unix__) || defined(__APPLE__)
TEST_SUITE("RenderDeviceLoss") {
    TEST_CASE("PrepareAndRecordRefuseLostDevice") {
        const khaoz::gpu::test::wait_control control;
        renderer_fixture renderer;
        const auto device = renderer.device.id;
        const auto buffer = renderer.device.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        const uint32_t contents = 1;
        control.invoke(gpu_fixture_command::lose_next_submit);
        ok(khaoz_gpu_buffer_update(device, buffer, 0, &contents, sizeof(contents), nullptr));

        khaoz_gpu_device_info_v3 info{};
        info.size = sizeof(info);
        info.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        ok(khaoz_gpu_device_describe_v3(device, &info, nullptr));
        REQUIRE(info.legacy.device_lost == 1);

        const packet_fixture packet;
        khaoz_render_prepare_results prepared{1, 1, 1, 1};
        khaoz_render_refusal refusal{};
        CHECK(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &prepared, &refusal) == KHAOZ_ERROR_FAULTED);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_DEVICE_UNAVAILABLE);
        CHECK(refusal.device == device);
        CHECK(refusal.renderer == renderer.id);
        CHECK(prepared.block_count == 0);
        CHECK(prepared.rigid_instance_count == 0);
        CHECK(prepared.drawn_skinned_count == 0);
        CHECK(prepared.culled_skinned_count == 0);

        khaoz_render_record_results recorded{};
        recorded.recorded_pass_count = 1;
        recorded.recorded_draw_count = 1;
        CHECK(khaoz_render_record(renderer.id, 0, 0, 0, &recorded, &refusal) == KHAOZ_ERROR_FAULTED);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_DEVICE_UNAVAILABLE);
        CHECK(refusal.device == device);
        CHECK(refusal.renderer == renderer.id);
        CHECK(recorded.recorded_pass_count == 0);
        CHECK(recorded.recorded_draw_count == 0);
    }
}
#endif
