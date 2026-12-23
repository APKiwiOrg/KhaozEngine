#include "render/frame_packet.hpp"
#include "render/refused_creation.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <new>
#include <span>

namespace khaoz::render {
namespace {

constexpr uint64_t feature_bit(uint32_t id) { return UINT64_C(1) << (id - 1); }

struct ao_packet {
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(ao_packet), 8};
    std::array<khaoz_render_packet_block, 8> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(ao_packet, view), sizeof(view), 1, sizeof(view), 0},
        {KHAOZ_RENDER_BLOCK_POST_SETTINGS, offsetof(ao_packet, post), sizeof(post), 1, sizeof(post), 0},
        {KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS, offsetof(ao_packet, quality), sizeof(quality), 1, sizeof(quality), 0},
        {KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES, offsetof(ao_packet, required), sizeof(required), 1, sizeof(required), 0},
        {KHAOZ_RENDER_BLOCK_TEMPORAL_SETTINGS, offsetof(ao_packet, temporal), sizeof(temporal), 1, sizeof(temporal), 0},
        {KHAOZ_RENDER_BLOCK_RIGID_INSTANCES, offsetof(ao_packet, rigid), sizeof(rigid), 1, sizeof(rigid), 0},
        {KHAOZ_RENDER_BLOCK_TEMPORAL_RESOLVE_SETTINGS, offsetof(ao_packet, resolve), sizeof(resolve), 1,
         sizeof(resolve), 0},
        {KHAOZ_RENDER_BLOCK_AMBIENT_OCCLUSION, offsetof(ao_packet, ao), sizeof(ao), 1, sizeof(ao), 0},
    }};
    khaoz_render_frame_view view{};
    khaoz_render_post_settings post{};
    khaoz_render_quality_settings quality{};
    khaoz_render_required_features required{};
    khaoz_render_temporal_settings temporal{};
    khaoz_render_rigid_instance rigid{};
    khaoz_render_temporal_resolve_settings resolve{};
    khaoz_render_ambient_occlusion ao{};

    ao_packet() {
        view.internal_width = view.display_width = 33;
        view.internal_height = view.display_height = 24;
        post.flags = KHAOZ_RENDER_POST_HDR;
        quality.sample_count = 1;
        required.bits = feature_bit(KHAOZ_RENDER_FEATURE_AMBIENT_OCCLUSION);
        rigid.motion_key = 5;
        request(0.5F);
        ao.has_inverse_projection = 1;
    }

    void request(float strength) {
        ao.radius = temporal.ao_radius = strength == 0.0F ? 0.0F : 1.0F;
        ao.strength = temporal.ao_strength = strength;
    }

    void prepare(prepared_frame_storage& frames) const {
        frame_packet packet;
        khaoz_render_refusal error{};
        REQUIRE(read_frame_packet(this, sizeof(ao_packet), packet, error));
        frames.prepare(packet, KHAOZ_GPU_BACKEND_VULKAN);
    }

    prepared_frame prepare() const {
        prepared_frame_storage frames;
        prepare(frames);
        return frames.current();
    }

    uint32_t refusal() const { return prepare().first_unported_feature(); }
};

} // namespace

TEST_SUITE("RenderAmbientOcclusion") {
    TEST_CASE("AmbientOcclusionNeedsItsSettingsHdrAndOneSample") {
        const ao_packet valid;
        CHECK(valid.refusal() == 0);

        auto packet = valid;
        packet.required.bits = 0;
        packet.post.flags = 0;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_AMBIENT_OCCLUSION);
        packet = valid;
        packet.quality.sample_count = 4;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_AMBIENT_OCCLUSION);
        packet = valid;
        packet.quality.flags = KHAOZ_RENDER_QUALITY_MOTION | KHAOZ_RENDER_QUALITY_MOTION_VISIBILITY;
        CHECK(packet.refusal() == 0);
        packet.quality.flags |= KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE;
        packet.temporal.history_detail = KHAOZ_RENDER_HISTORY_DISPLAY;
        packet.resolve.entry = KHAOZ_RENDER_TEMPORAL_ENTRY_SPLIT;
        CHECK(packet.refusal() == 0);
        packet.temporal.history_detail = KHAOZ_RENDER_HISTORY_FINE;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_TEMPORAL);

        packet = valid;
        --packet.header.block_count;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_AMBIENT_OCCLUSION);
        packet = valid;
        packet.ao.strength = 0.0F;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_AMBIENT_OCCLUSION);
        packet.required.bits = 0;
        CHECK(packet.refusal() == 0);
        CHECK_FALSE(packet.prepare().images.ambient_occlusion.requested);

        packet.request(1.0F);
        CHECK(packet.refusal() == 0);
        constexpr float nan = std::numeric_limits<float>::quiet_NaN();
        constexpr float infinity = std::numeric_limits<float>::infinity();
        constexpr std::array<std::array<float, 2>, 8> refused{{
            {1.0F, -0.5F},
            {1.0F, 1.5F},
            {1.0F, nan},
            {1.0F, infinity},
            {0.0F, 0.5F},
            {-1.0F, 0.5F},
            {nan, 0.5F},
            {infinity, 0.5F},
        }};
        for (const auto& settings : refused) {
            CAPTURE(settings[0]);
            CAPTURE(settings[1]);
            packet.ao.radius = settings[0];
            packet.ao.strength = settings[1];
            CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_AMBIENT_OCCLUSION);
        }
    }

    TEST_CASE("TheUniformUsesUnjitteredScalesAndIsAbsentWithoutAnInverse") {
        ao_packet packet;
        for (uint32_t i = 0; i < 16; ++i) {
            packet.ao.inverse_projection[i] = static_cast<float>(i + 1);
            packet.view.view[i] = static_cast<float>(i + 101);
        }
        packet.view.projection[0] = -2.0F;
        packet.view.projection[5] = 3.0F;
        packet.view.projection[11] = -0.75F;
        packet.view.projection[15] = 1.0F;
        packet.view.jitter_clip[0] = 0.25F;
        packet.post.clear_color[0] = 0.125F;
        packet.quality.flags = KHAOZ_RENDER_QUALITY_MOTION;
        auto frame = packet.prepare();
        const auto& image = frame.images.ambient_occlusion;
        CHECK(std::ranges::equal(std::span{image.frame}.first<16>(), packet.ao.inverse_projection));
        CHECK(std::ranges::equal(std::span{image.frame}.subspan<16, 16>(), packet.view.view));
        constexpr std::array<float, 8> perspective{33.0F, 36.0F, 0.75F, 0.0F, 1.0F, 0.5F, 0.125F, 0.0F};
        CHECK(std::ranges::equal(std::span{image.frame}.last<8>(), perspective));

        packet.view.projection[11] = 1e-5F;
        CHECK(packet.prepare().images.ambient_occlusion.frame[34] == 0.0F);
        packet.view.projection[15] = 0.0F;
        CHECK(packet.prepare().images.ambient_occlusion.frame[34] == 1e-5F);

        packet.ao.has_inverse_projection = 0;
        frame = packet.prepare();
        CHECK(image.requested);
        CHECK_FALSE(image.draws);
        std::span<const std::byte> bytes;
        CHECK(frame.images.image(KHAOZ_RENDER_IMAGE_AMBIENT_OCCLUSION, bytes));
        CHECK(bytes.empty());
        CHECK(frame.first_unported_feature() == 0);
    }

    TEST_CASE("ARefusedRequestRecordsTheHistoryOfZeroSettings") {
        ao_packet packet;
        packet.quality.flags = KHAOZ_RENDER_QUALITY_MOTION;
        packet.temporal.active_at_begin = 1;
        prepared_frame_storage frames;
        const auto next = [&](float strength) -> const khaoz_render_temporal_diagnostics& {
            ++packet.view.frame_index;
            packet.request(strength);
            packet.required.bits = 0;
            packet.prepare(frames);
            return frames.current().temporal.primary.diagnostics;
        };
        const auto record_refused = [&] {
            auto recorded = frames.current();
            recorded.drop_ambient_occlusion();
            frames.note_recorded(recorded.temporal.primary.diagnostics, true);
        };

        SUBCASE("Turning it on keeps the valid history") {
            next(0.0F);
            frames.note_recorded();
            const auto& state = next(0.5F);
            CHECK(state.last_reset == KHAOZ_RENDER_RESET_AMBIENT_OCCLUSION);
            CHECK(frames.current().images.motion.slots.front() == -1.0F);
            record_refused();
            CHECK(state.history_valid == 1);
            CHECK(state.last_reset == KHAOZ_RENDER_RESET_FIRST_FRAME);
            CHECK(state.keyed_rigid == 1);
            CHECK(frames.current().images.motion.slots.front() == 0.0F);
            CHECK(frames.current().images.motion.frame[32] == 1.0F);
            CHECK(frames.current().first_unported_feature() == 0);
            CHECK(next(0.0F).history_valid == 1);
        }
        SUBCASE("Losing it drops the history that used it") {
            next(0.5F);
            frames.note_recorded();
            const auto& state = next(0.5F);
            CHECK(state.history_valid == 1);
            CHECK(frames.current().images.motion.slots.front() == 0.0F);
            record_refused();
            CHECK(state.history_valid == 0);
            CHECK(state.last_reset == KHAOZ_RENDER_RESET_AMBIENT_OCCLUSION);
            CHECK(frames.current().images.motion.slots.front() == -1.0F);
            CHECK(next(0.0F).history_valid == 1);
        }
        SUBCASE("A later view leaves the recorded settings alone") {
            next(0.5F);
            frames.note_recorded();
            packet.prepare(frames);
            record_refused();
            CHECK(next(0.5F).history_valid == 1);
        }
    }

    TEST_CASE("OnlyAGraphicsRefusalFallsBack") {
        const auto refuse = [](khaoz_status status, uint32_t reason) {
            return refused_creation([&] {
                khaoz_gpu_refusal refusal{};
                refusal.reason = reason;
                throw gfx::error{gfx::operation::create_texture, status, refusal};
            });
        };
        CHECK_FALSE(refused_creation([] {}));
        const auto refusal = refuse(KHAOZ_ERROR_OUT_OF_MEMORY, KHAOZ_GPU_REASON_DRIVER).value_or(creation_refusal{});
        CHECK(refusal.status == KHAOZ_ERROR_OUT_OF_MEMORY);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_RECORD_GPU_FAILURE);
        CHECK(refusal.gpu_reason == KHAOZ_GPU_REASON_DRIVER);

        CHECK_THROWS_AS(static_cast<void>(refuse(KHAOZ_ERROR_OUT_OF_MEMORY, KHAOZ_GPU_REASON_NONE)), gfx::error);
        CHECK_THROWS_AS(static_cast<void>(refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DEVICE_LOST)), gfx::error);
        CHECK_THROWS_AS(static_cast<void>(refused_creation([] { throw std::bad_alloc{}; })), std::bad_alloc);

        const auto refuse_program = [](const creation_refusal& cause) {
            return refused_creation([&] {
                khaoz_render_program_refusal error{};
                error.render.reason = cause.reason;
                error.gpu_refusal.reason = cause.gpu_reason;
                throw frame_program_failure{cause.status, error};
            });
        };
        const auto program =
            refuse_program({KHAOZ_ERROR_INTERNAL, KHAOZ_RENDER_REASON_PROGRAM_CREATION, KHAOZ_GPU_REASON_SHADER_MODULE})
                .value_or(creation_refusal{});
        CHECK(program.status == KHAOZ_ERROR_INTERNAL);
        CHECK(program.reason == KHAOZ_RENDER_REASON_PROGRAM_CREATION);
        CHECK(program.gpu_reason == KHAOZ_GPU_REASON_SHADER_MODULE);
        const creation_refusal host_allocation{KHAOZ_ERROR_OUT_OF_MEMORY, KHAOZ_RENDER_REASON_PROGRAM_HOST_ALLOCATION,
                                               KHAOZ_GPU_REASON_NONE};
        CHECK_THROWS_AS(static_cast<void>(refuse_program(host_allocation)), frame_program_failure);
    }
}

} // namespace khaoz::render
