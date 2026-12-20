#include "render/directional_cascade_math.hpp"

#include <doctest/doctest.h>

namespace khaoz::render {

TEST_CASE("A single cascade ends at the near shadow distance" * doctest::test_suite("RenderDirectionalCascades")) {
    khaoz_render_shadow_settings settings{};
    settings.cascade_count = 1;
    settings.cascade_split_depths[0] = 8.0F;
    settings.cascade_split_depths[4] = 12.0F;
    const auto splits = cascade_splits(settings);
    REQUIRE(splits.size() == 1);
    CHECK(splits[0] == 8.0F);
}

TEST_CASE("A multi-cascade split preserves both ends and favors near detail" *
          doctest::test_suite("RenderDirectionalCascades")) {
    khaoz_render_shadow_settings settings{};
    settings.cascade_count = 3;
    settings.cascade_split_depths[8] = 8.0F;
    settings.cascade_split_depths[9] = 26.75F;
    settings.cascade_split_depths[10] = 60.0F;
    const auto splits = cascade_splits(settings);
    REQUIRE(splits.size() == 3);
    CHECK(splits[0] == 8.0F);
    CHECK(splits[2] == 60.0F);
    CHECK(splits[1] > splits[0]);
    CHECK(splits[1] < (splits[0] + splits[2]) * 0.5F);
    CHECK(splits[1] == 26.75F);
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
    khaoz_render_shadow_settings settings{};
    settings.resolution = 1024;
    settings.hold_caster_height = 12.0F;
    settings.hold_texels = 1.0F;
    settings.light_hold_angle = 0.00001F;
    const cascade_vec high{0.0F, -1.0F, 0.0F};
    const cascade_vec grazing{0.0F, 0.0F, 1.0F};
    CHECK_FALSE(adopt_cascade_light(high, {0.00001F, -1.0F, 0.0F}, 10.0F, settings));
    CHECK(adopt_cascade_light(grazing, {0.00001F, 0.0F, 1.0F}, 10.0F, settings));
    settings.light_hold_angle = 0.1F;
    CHECK(adopt_cascade_light(high, {0.00001F, -1.0F, 0.0F}, 10.0F, settings));
}

TEST_CASE("A singular camera yields no live cascade fit" * doctest::test_suite("RenderDirectionalCascades")) {
    khaoz_render_shadow_settings settings{};
    settings.resolution = 512;
    settings.cascade_count = 3;
    std::optional<cascade_light_basis> held;
    CHECK(fit_directional_cascades(settings, {}, {}, {}, held).count == 0);
}

} // namespace khaoz::render
