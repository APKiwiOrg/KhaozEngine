#include "render/skin_deform.hpp"

#include <doctest/doctest.h>

#include <bit>
#include <limits>

namespace {

using namespace khaoz::render;

constexpr float infinity = std::numeric_limits<float>::infinity();

struct source_vertex {
    frame_vec3 position{1.3F, -.7F, .9F};
    frame_vec3 normal{.48F, .6F, .7F};
    frame_vec4 color{.1F, .2F, .3F, .4F};
    std::array<float, 2> uv{.5F, .75F};
    frame_vec4 bones{};
    frame_vec4 weights{1, 0, 0, 0};
    frame_vec4 tangent{.6F, .1F, .79F, 1};
};

} // namespace

TEST_SUITE("RenderSkinDeform") {
    TEST_CASE("AWeightedIndexPastEveryPaletteCannotPoseAndIsReadAsBoneZero") {
        std::array<source_vertex, 3> vertices{};
        vertices[1].bones[3] = 127.99F;
        vertices[2].bones[3] = -.99F;
        const auto pose = [&] { return rest_pose{std::as_bytes(std::span{vertices})}; };
        CHECK_FALSE(pose().first_unposable());
        for (const float index : {-1.0F, 128.0F, 1e30F, 2147483648.0F, infinity, -infinity}) {
            CAPTURE(index);
            vertices[1].bones[3] = index;
            const auto rest = pose();
            CHECK(rest.first_unposable() == std::optional{1U});
            CHECK(rest.vertices()[1].bones == std::array<uint32_t, 4>{});
        }
        vertices[1].weights = {};
        CHECK_FALSE(pose().first_unposable());
    }
}
