#include "render/directional_cascade_math.hpp"

#include <doctest/doctest.h>

namespace khaoz::render {

TEST_CASE("A single cascade ends at the near shadow distance" * doctest::test_suite("RenderDirectionalCascades")) {
    const auto splits = cascade_splits(1, {.near_distance = 8.0F, .far_distance = 60.0F});
    CHECK(splits[0] == 8.0F);
}

TEST_CASE("A multi-cascade split preserves both ends and favors near detail" *
          doctest::test_suite("RenderDirectionalCascades")) {
    const auto splits = cascade_splits(3, {.near_distance = 8.0F, .far_distance = 60.0F});
    CHECK(splits[0] == 8.0F);
    CHECK(splits[2] == 60.0F);
    CHECK(splits[1] > splits[0]);
    CHECK(splits[1] < (splits[0] + splits[2]) * 0.5F);
}

TEST_CASE("A cascade keeps a caster in front of the light near plane" *
          doctest::test_suite("RenderDirectionalCascades")) {
    const cascade_cull cull{cascade_matrix_identity, 1024};
    CHECK(cull.intersects({0.0F, 0.0F, -5.0F}, 0.25F));
    CHECK_FALSE(cull.intersects({0.0F, 0.0F, 5.0F}, 0.25F));
    CHECK_FALSE(cull.intersects({2.0F, 0.0F, 0.5F}, 0.25F));
}

TEST_CASE("A grazing sun disables the hold budget that holds the same change higher up" *
          doctest::test_suite("RenderDirectionalCascades")) {
    CHECK_FALSE(adopt_cascade_light({0.0F, -1.0F, 0.0F}, {0.00001F, -1.0F, 0.0F}, 10.0F, 1024, 12.0F, 1.0F));
    CHECK(adopt_cascade_light({0.0F, 0.0F, 1.0F}, {0.00001F, 0.0F, 1.0F}, 10.0F, 1024, 12.0F, 1.0F));
}

TEST_CASE("A singular camera yields no live cascade fit" * doctest::test_suite("RenderDirectionalCascades")) {
    khaoz_render_shadow_settings settings{};
    settings.resolution = 512;
    settings.cascade_count = 3;
    std::optional<cascade_light_basis> held;
    CHECK(fit_directional_cascades(settings, {}, {}, {}, held).count == 0);
}

} // namespace khaoz::render
