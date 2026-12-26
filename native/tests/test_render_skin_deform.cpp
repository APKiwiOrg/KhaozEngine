#include "render/skin_deform.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <bit>
#include <limits>

namespace {

using namespace khaoz::render;

constexpr float not_a_number = std::numeric_limits<float>::quiet_NaN();
constexpr float infinity = std::numeric_limits<float>::infinity();

constexpr std::array<khaoz_render_bone_matrix, 5> bones{{
    {{.91F, .13F, -.37F, 0, -.21F, 1.07F, .19F, 0, .33F, -.29F, .83F, 0, .7F, -1.3F, 2.1F, 1}},
    {{.53F, -.71F, .41F, 0, .67F, .59F, -.23F, 0, -.17F, .47F, .97F, 0, -.9F, .35F, .45F, 1}},
    {{1.21F, .07F, .03F, 0, -.11F, .77F, .61F, 0, .05F, -.63F, .73F, 0, .15F, .25F, -.55F, 1}},
    {{-1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, .3F, 0, 0, 1}},
    {{0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, .2F, .4F, .6F, 1}},
}};

struct source_vertex {
    frame_vec3 position{1.3F, -.7F, .9F};
    frame_vec3 normal{.48F, .6F, .7F};
    frame_vec4 color{.1F, .2F, .3F, .4F};
    std::array<float, 2> uv{.5F, .75F};
    frame_vec4 bones{};
    frame_vec4 weights{1, 0, 0, 0};
    frame_vec4 tangent{.6F, .1F, .79F, 1};
};

rest_pose pose_of(const source_vertex& vertex) { return rest_pose{std::as_bytes(std::span{&vertex, 1})}; }

constexpr std::array<float, 16> placing_world{.8F,  .3F,   -.52F, 0, -.17F, 1.1F,  .37F, 0,
                                              .61F, -.23F, .79F,  0, 3.3F,  -1.7F, .9F,  1};

// Position, normal and tangent.
using deformed_bits = std::array<uint32_t, 10>;
using placed_bits = std::array<uint32_t, 3>;

placed_bits bits_of(const frame_vec3& position) {
    placed_bits bits{};
    for (std::size_t axis = 0; axis < bits.size(); ++axis)
        bits[axis] = std::bit_cast<uint32_t>(position[axis]);
    return bits;
}

} // namespace

TEST_SUITE("RenderSkinDeform") {
    // Printed by SkinningMath.SkinVertex and Vector3.Transform, and for the plain form by their formulas with a
    // separate multiply and add.
    TEST_CASE("AVertexDeformsToTheBitsManagedWrites") {
        struct deform_case {
            const char* name;
            source_vertex vertex;
            deformed_bits fused;
            deformed_bits plain;
            placed_bits placed_fused;
            placed_bits placed_plain;
        };
        const std::array cases{
            deform_case{"four bones",
                        {.bones = {0, 1, 2, 3}, .weights = {.37F, .29F, .23F, .11F}, .tangent = {.6F, .1F, .79F, -1}},
                        {0x3f6f0b8c, 0xbf9aac86, 0x3fb90678, 0x3ef7c56e, 0x3ed15cce, 0x3f4610ed, 0x3f0f2ba7, 0xbdddbb5c,
                         0x3f526785, 0xbf800000},
                        {0x3f6f0b8c, 0xbf9aac86, 0x3fb90678, 0x3ef7c56e, 0x3ed15cce, 0x3f4610ed, 0x3f0f2ba6, 0xbdddbb5b,
                         0x3f526785, 0xbf800000},
                        {0x40a44b64, 0xc045385e, 0x3f8dfd28},
                        {0x40a44b65, 0xc045385e, 0x3f8dfd28}},
            deform_case{"unnormalised weights",
                        {.bones = {2, 1, 0, 1}, .weights = {.83F, 1.7F, .31F, .09F}, .tangent = {.1F, .9F, .4F, 1}},
                        {0x3f42fb7a, 0xc0139c8c, 0x408238c5, 0x3f0e97a0, 0x3e923803, 0x3f47a555, 0x3ee5d116, 0x3f3c376b,
                         0x3f020685, 0x3f800000},
                        {0x3f42fb7a, 0xc0139c8c, 0x408238c5, 0x3f0e97a1, 0x3e923803, 0x3f47a556, 0x3ee5d116, 0x3f3c376a,
                         0x3f020685, 0x3f800000},
                        {0x40d9149a, 0xc09e39ba, 0x403762ec},
                        {0x40d9149a, 0xc09e39ba, 0x403762ec}},
            deform_case{"too little weight to read a bone",
                        {.bones = {500, -3, not_a_number, 1}, .weights = {4e-9F, 3e-9F, 0, 0}},
                        {0x3fa66666, 0xbf333333, 0x3f666666, 0x3eec705b, 0x3f13c63a, 0x3f2c6743, 0x3f1a0e1e, 0x3dcd6827,
                         0x3f4ad6da, 0x3f800000},
                        {0x3fa66666, 0xbf333333, 0x3f666666, 0x3eec705b, 0x3f13c63a, 0x3f2c6743, 0x3f1a0e1e, 0x3dcd6827,
                         0x3f4ad6da, 0x3f800000},
                        {0x40a04189, 0xc0125e36, 0x3f2d0e56},
                        {0x40a04189, 0xc0125e35, 0x3f2d0e57}},
            deform_case{"just enough weight",
                        {.bones = {0, 1, 0, 0}, .weights = {2e-8F, 3e-8F, 0, 0}},
                        {0x32b91cf1, 0xb38039eb, 0x33e1d9d0, 0x3f1358f9, 0x3eddd8c1, 0x3f318a6e, 0x3f03ac31, 0xbc888d3c,
                         0x3f5b7fec, 0x3f800000},
                        {0x32b91cf1, 0xb38039eb, 0x33e1d9d0, 0x3f1358f9, 0x3eddd8c1, 0x3f318a6e, 0x3f03ac31, 0xbc888d3e,
                         0x3f5b7fec, 0x3f800000},
                        {0x40533333, 0xbfd9999b, 0x3f666667},
                        {0x40533333, 0xbfd9999b, 0x3f666667}},
            deform_case{"no tangent",
                        {.bones = {1, 0, 0, 0}, .weights = {.75F, .25F, 0, 0}, .tangent = {1e-7F, 0, 0, 1}},
                        {0xbd3020b0, 0xbf751eb8, 0x40048b44, 0x3f112728, 0x3ecdefc7, 0x3f3805ab, 0, 0, 0, 0},
                        {0xbd3020b0, 0xbf751eb8, 0x40048b44, 0x3f112728, 0x3ecdefc6, 0x3f3805ab, 0, 0, 0, 0},
                        {0x40962249, 0xc04f84cb, 0x400d1134},
                        {0x40962249, 0xc04f84cb, 0x400d1134}},
            deform_case{"a flat bone keeps the rest directions",
                        {.bones = {4, 0, 0, 0}},
                        {0x3e4ccccd, 0x3ecccccd, 0x3f19999a, 0x3ef5c28f, 0x3f19999a, 0x3f333333, 0x3f19999a, 0x3dcccccd,
                         0x3f4a3d71, 0x3f800000},
                        {0x3e4ccccd, 0x3ecccccd, 0x3f19999a, 0x3ef5c28f, 0x3f19999a, 0x3f333333, 0x3f19999a, 0x3dcccccd,
                         0x3f4a3d71, 0x3f800000},
                        {0x40708312, 0xbfab4396, 0x3fb58106},
                        {0x40708312, 0xbfab4396, 0x3fb58106}},
            deform_case{"reflected bone",
                        {.bones = {3, 0, 0, 0}},
                        {0xbf7fffff, 0xbf333333, 0x3f666666, 0xbeec705b, 0x3f13c63a, 0x3f2c6743, 0xbf1a0e1e, 0x3dcd6827,
                         0x3f4ad6da, 0x3f800000},
                        {0xbf7fffff, 0xbf333333, 0x3f666666, 0xbeec705b, 0x3f13c63a, 0x3f2c6743, 0xbf1a0e1e, 0x3dcd6827,
                         0x3f4ad6da, 0x3f800000},
                        {0x404ac083, 0xc03e872b, 0x3fef9db2},
                        {0x404ac083, 0xc03e872b, 0x3fef9db2}},
            deform_case{"identity past the given bones and truncated indices",
                        {.bones = {127.9F, 1.75F, -.5F, not_a_number}, .weights = {.5F, .2F, .2F, .1F}},
                        {0x3f973b64, 0xbf8d6d5c, 0x3fc2fb7e, 0x3f0592e8, 0x3f07e397, 0x3f2af66b, 0x3f204737, 0x3d24b7ec,
                         0x3f4759ea, 0x3f800000},
                        {0x3f973b64, 0xbf8d6d5c, 0x3fc2fb7e, 0x3f0592e8, 0x3f07e397, 0x3f2af66b, 0x3f204738, 0x3d24b7ec,
                         0x3f4759ea, 0x3f800000},
                        {0x40ab9784, 0xc03a52b9, 0x3f8a4474},
                        {0x40ab9784, 0xc03a52b8, 0x3f8a4474}},
        };
        for (const auto& row : cases) {
            CAPTURE(row.name);
            const auto rest = pose_of(row.vertex);
            CHECK_FALSE(rest.first_unposable());
            for (const bool fused : {true, false}) {
                CAPTURE(fused);
                deformed_vertex written{};
                deform_skin(rest, bones, fused, std::span{&written, 1});
                deformed_bits bits{};
                auto next = bits.begin();
                const auto append = [&](std::span<const float> lanes) {
                    next = std::ranges::transform(lanes, next, [](float lane) {
                               return std::bit_cast<uint32_t>(lane);
                           }).out;
                };
                append(written.position);
                append(written.normal);
                append(written.tangent);
                CHECK(bits == (fused ? row.fused : row.plain));
                CHECK(written.color == row.vertex.color);
                CHECK(written.uv == row.vertex.uv);
                // The last position of a skin comes from its rest vertices or, without a last pose, from the deformed
                // ones.
                const skin_placement placement{placing_world, fused};
                frame_vec3 placed{};
                place_rest(rest, bones, placement, std::span{&placed, 1});
                CHECK(bits_of(placed) == (fused ? row.placed_fused : row.placed_plain));
                placed = {};
                place_deformed(std::span{&written, 1}, placement, std::span{&placed, 1});
                CHECK(bits_of(placed) == (fused ? row.placed_fused : row.placed_plain));
            }
        }
    }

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
