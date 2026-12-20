#include "render/frame_packet.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>

namespace khaoz::render {

TEST_SUITE("RenderPackers") {
    TEST_CASE("DirectionalIndirectPreservesAuthoredAndAtmosphereBlackAndClearsUniform") {
        frame_packet packet;
        packet.post.flags = KHAOZ_RENDER_POST_HDR;
        packet.post.indirect_mode = KHAOZ_RENDER_INDIRECT_DIRECTIONAL;
        packet.post.ambient_color[1] = .7F;
        prepared_frame frame;
        auto pack = [&] {
            packet.pack(frame, KHAOZ_GPU_BACKEND_VULKAN);
            CHECK(frame.first_unported_feature() == 0);
            return std::span{frame.images.model}.subspan<344>();
        };
        auto tail = pack();
        CHECK(tail[0] == 1.0F);
        CHECK(tail[5] == .7F / .282095F);
        CHECK(std::ranges::all_of(tail.subspan(8), [](float v) { return v == 0; }));

        auto& sample = packet.environment.sample;
        sample.irradiance_rgb[26] = -.125F;
        tail = pack();
        CHECK(tail[5] == 0.0F);
        CHECK(tail[38] == -.125F);
        CHECK(tail[39] == 0.0F);

        packet.environment.flags = KHAOZ_RENDER_ENVIRONMENT_SKY | KHAOZ_RENDER_ENVIRONMENT_ATMOSPHERE;
        packet.post.background = KHAOZ_RENDER_BACKGROUND_ATMOSPHERE;
        sample.ambient_color[1] = .7F;
        sample.irradiance_rgb[26] = 0;
        tail = pack();
        CHECK(tail[0] == 1.0F);
        CHECK(std::ranges::all_of(tail.subspan(1), [](float v) { return v == 0; }));

        sample.irradiance_rgb[0] = 3.0F;
        packet.post.indirect_mode = KHAOZ_RENDER_INDIRECT_UNIFORM;
        CHECK(std::ranges::all_of(pack(), [](float v) { return v == 0; }));
        frame.required_features = UINT64_C(1) << (KHAOZ_RENDER_FEATURE_DIRECTIONAL_INDIRECT - 1U);
        CHECK(frame.first_unported_feature() == KHAOZ_RENDER_FEATURE_DIRECTIONAL_INDIRECT);
    }
}

} // namespace khaoz::render
