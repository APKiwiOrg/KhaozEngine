#include "render/frame_packet.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <span>

namespace khaoz::render {
namespace {

constexpr uint64_t feature_bit(uint32_t id) { return UINT64_C(1) << (id - 1); }

struct decal_packet {
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(decal_packet), 6};
    std::array<khaoz_render_packet_block, 6> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(decal_packet, view), sizeof(view), 1, sizeof(view), 0},
        {KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES, offsetof(decal_packet, required), sizeof(required), 1, sizeof(required),
         0},
        {KHAOZ_RENDER_BLOCK_SHADOW_SETTINGS, offsetof(decal_packet, shadow), sizeof(shadow), 1, sizeof(shadow), 0},
        {KHAOZ_RENDER_BLOCK_SHADOW_BLOBS, offsetof(decal_packet, blob), sizeof(blob), 1, sizeof(blob), 0},
        {KHAOZ_RENDER_BLOCK_GROUND_DECALS, offsetof(decal_packet, decals), sizeof(decals), 4,
         sizeof(khaoz_render_ground_decal), 0},
        {KHAOZ_RENDER_BLOCK_DECAL_SETTINGS, offsetof(decal_packet, settings), sizeof(settings), 1, sizeof(settings), 0},
    }};
    khaoz_render_frame_view view{};
    khaoz_render_required_features required{};
    khaoz_render_shadow_settings shadow{};
    khaoz_render_shadow_blob blob{};
    std::array<khaoz_render_ground_decal, 4> decals{};
    khaoz_render_decal_settings settings{};

    decal_packet() {
        for (std::size_t lane = 0; lane < 16; lane += 5)
            view.view_projection[lane] = 1.0F;
        required.bits =
            feature_bit(KHAOZ_RENDER_FEATURE_BLOB_SHADOWS) | feature_bit(KHAOZ_RENDER_FEATURE_GROUND_DECALS);
        shadow.requested_mode = shadow.effective_mode = KHAOZ_RENDER_SHADOW_BLOB;
        shadow.blob_opacity = 0.5F;
        shadow.blob_fade_height = 4.0F;
        blob.radius = 0.5F;
        blob.strength = 1.0F;
        for (auto& decal : decals)
            decal.size[0] = 0.25F;
        settings.quality = KHAOZ_RENDER_DECAL_FULL;
    }

    prepared_frame prepare() const {
        frame_packet packet;
        khaoz_render_refusal error{};
        REQUIRE(read_frame_packet(this, sizeof(decal_packet), packet, error));
        prepared_frame frame;
        packet.pack(frame, KHAOZ_GPU_BACKEND_VULKAN);
        return frame;
    }

    uint32_t refusal() const { return prepare().first_unported_feature(); }
};

bool operator==(const decal_run& left, const decal_run& right) {
    return left.blend == right.blend && left.background == right.background && left.start == right.start &&
           left.count == right.count;
}

} // namespace

TEST_SUITE("RenderGroundDecals") {
    TEST_CASE("DecalFeaturesNeedAVisibleStreamAndADefinedQuality") {
        const decal_packet valid;
        CHECK(valid.refusal() == 0);

        auto packet = valid;
        packet.settings.quality = KHAOZ_RENDER_DECAL_REDUCED;
        CHECK(packet.refusal() == 0);
        packet.required.bits |= feature_bit(KHAOZ_RENDER_FEATURE_RESERVED_1);
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_RESERVED_1);

        for (const uint32_t quality : {0U, 3U}) {
            packet = valid;
            packet.required.bits = 0;
            packet.settings.quality = quality;
            CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_BLOB_SHADOWS);
            packet.shadow.effective_mode = KHAOZ_RENDER_SHADOW_OFF;
            CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_GROUND_DECALS);
        }

        packet = valid;
        packet.header.block_count = 5;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_BLOB_SHADOWS);
        packet.header.block_count = 4;
        packet.required.bits = feature_bit(KHAOZ_RENDER_FEATURE_GROUND_DECALS);
        packet.shadow.effective_mode = KHAOZ_RENDER_SHADOW_OFF;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_GROUND_DECALS);

        packet = valid;
        packet.blob.height_above_ground = 4.0F;
        CHECK(packet.refusal() == KHAOZ_RENDER_FEATURE_BLOB_SHADOWS);
        packet.required.bits = 0;
        CHECK(packet.refusal() == 0);
    }

    TEST_CASE("BackgroundInstancesFollowTheSurfaceRunsInSubmissionOrder") {
        decal_packet packet;
        packet.decals[0].void_fallback = 1;
        packet.decals[0].void_dim = 2.0F;
        packet.decals[1].void_dim = 0.5F;
        packet.decals[2].blend = KHAOZ_RENDER_DECAL_ADDITIVE;
        packet.decals[2].void_fallback = 1;
        packet.decals[3].blend = KHAOZ_RENDER_DECAL_ADDITIVE;
        const auto frame = packet.prepare();
        const auto& batch = frame.images.decals.batch(decal_stage::ground_decals);

        REQUIRE(batch.runs.size() == 4);
        CHECK(batch.runs[0] == decal_run{KHAOZ_RENDER_DECAL_ALPHA, false, 0, 2});
        CHECK(batch.runs[1] == decal_run{KHAOZ_RENDER_DECAL_ADDITIVE, false, 2, 2});
        CHECK(batch.runs[2] == decal_run{KHAOZ_RENDER_DECAL_ALPHA, true, 4, 1});
        CHECK(batch.runs[3] == decal_run{KHAOZ_RENDER_DECAL_ADDITIVE, true, 5, 1});
        REQUIRE(batch.instances.size() == 6);
        CHECK(batch.instances[0].extra == frame_vec4{0.0F, 0.0F, 1.0F, 1.0F});
        CHECK(batch.instances[1].extra == frame_vec4{});
        CHECK(batch.instances[4].extra == frame_vec4{0.0F, 1.0F, 1.0F, 0.0F});
        CHECK(frame.images.decals.batch(decal_stage::blob_shadows).runs.size() == 1);
    }

    TEST_CASE("DecalBoundsFillTheScreenBehindTheCameraAndKeepNaN") {
        decal_packet packet;
        packet.view.view_projection[8] = packet.view.view_projection[9] = 0.0F;
        packet.view.view_projection[11] = 1.0F;
        packet.view.view_projection[15] = 0.0F;
        const auto rect = [&] {
            return packet.prepare().images.decals.batch(decal_stage::ground_decals).instances.front().screen_rect;
        };
        CHECK(rect() == frame_vec4{-1.0F, -1.0F, 1.0F, 1.0F});
        packet.decals[0].center[2] = 4.0F;
        const auto bounded = rect();
        CHECK(bounded[0] > -0.2F);
        CHECK(bounded[2] < 0.2F);
        packet.decals[0].center[0] = std::numeric_limits<float>::quiet_NaN();
        for (const float edge : rect())
            CHECK(std::isnan(edge));
    }
}

} // namespace khaoz::render
