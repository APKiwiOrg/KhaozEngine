#include "render/point_light_clusters.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <limits>
#include <span>
#include <vector>

namespace {

using khaoz::render::point_cluster_grid;
using khaoz::render::point_light_clusters;
using khaoz::render::point_light_image;

struct cluster_fixture {
    khaoz_render_frame_view view{};
    khaoz_render_point_cluster_view cluster_view{
        .inverse_raster_view_projection = {16, 0, 0, 0, 0, 9, 0, 0, 0, 0, -24, 0, 0, 0, -1, 1},
        .camera_forward = {0, 0, -1},
        .has_inverse = 1,
        .fused_transforms = 0,
        .shadows_enabled = 0,
    };

    cluster_fixture() {
        constexpr std::array projection{1.0F / 16, 0.0F, 0.0F,       0.0F, 0.0F, 1.0F / 9, 0.0F,       0.0F,
                                        0.0F,      0.0F, -1.0F / 24, 0.0F, 0.0F, 0.0F,     -1.0F / 24, 1.0F};
        std::ranges::copy(projection, view.projection);
    }

    void perspective() {
        constexpr std::array projection{1, 0, 0, 0, 0, 1, 0, 0, 0, 0, -2, -1, 0, 0, -2, 0};
        constexpr std::array inverse{1.0F, 0.0F, 0.0F, 0.0F,  0.0F, 1.0F, 0.0F,  0.0F,
                                     0.0F, 0.0F, 0.0F, -0.5F, 0.0F, 0.0F, -1.0F, 1.0F};
        std::ranges::copy(projection, view.projection);
        std::ranges::copy(inverse, cluster_view.inverse_raster_view_projection);
    }
};

} // namespace

TEST_SUITE("RenderPointLights") {
    TEST_CASE("ClusterGridUsesTheManagedDepthSplits") {
        cluster_fixture fixture;
        point_cluster_grid grid;
        SUBCASE("orthographic") {
            REQUIRE(grid.prepare(fixture.view, fixture.cluster_view));
            CHECK(grid.depth == khaoz::render::frame_vec4{1, 25, 0, 0});
            CHECK(grid.slice_depth[12] == 13.0F);
        }
        SUBCASE("perspective") {
            fixture.perspective();
            REQUIRE(grid.prepare(fixture.view, fixture.cluster_view));
            CHECK(grid.depth == khaoz::render::frame_vec4{1, 2, 0.693147182F, 1});
            CHECK(grid.slice_depth[12] == 1.41421354F);
        }
    }

    TEST_CASE("ClusterImageStoresSubmittedIndicesAndZeroPadsTheUsedPrefix") {
        cluster_fixture fixture;
        const std::array lights{
            point_light_image{.position_radius = {100, 100, 100, 1}},
            point_light_image{.position_radius = {1, 0, -1.5F, 0.25F}},
            point_light_image{.position_radius = {1, 0, -1.5F, 0.25F}},
            point_light_image{.position_radius = {5, 0, -2.5F, 0.25F}},
            point_light_image{.position_radius = {0, 0, 0, -1}},
            point_light_image{.position_radius = {0, 0, 0, std::numeric_limits<float>::infinity()}},
        };
        point_light_clusters clusters;
        clusters.build(lights, fixture.view, fixture.cluster_view);
        REQUIRE(clusters.image().size() == point_light_clusters::count + 4);
        CHECK(clusters.image()[72] == 2);
        CHECK(clusters.image()[218] == 513);
        const auto tail = clusters.image().last(4);
        CHECK(std::ranges::equal(tail, std::array{1U, 2U, 3U, 0U}));
        CHECK(clusters.diagnostics().light_reference_count == 3);
    }

    TEST_CASE("TheSixtyFifthReferenceSwitchesToTheFullQueue") {
        cluster_fixture fixture;
        const std::vector<point_light_image> lights(65, point_light_image{.position_radius = {0, 0, -12, 100}});
        point_light_clusters clusters;
        clusters.build(std::span{lights}.first<64>(), fixture.view, fixture.cluster_view);
        REQUIRE(clusters.image().size() == point_light_clusters::count * 65);
        CHECK(clusters.image()[1] == (64U << 8U) + 64U);
        CHECK(clusters.diagnostics().overflowed_cluster_count == 0);

        clusters.build(lights, fixture.view, fixture.cluster_view);
        CHECK(clusters.diagnostics().light_reference_count == point_light_clusters::count * 64);
        CHECK(clusters.diagnostics().overflowed_cluster_count == point_light_clusters::count);
        REQUIRE(clusters.image().size() == point_light_clusters::count);
        CHECK(std::ranges::all_of(clusters.image(), [](uint32_t header) { return header == 255; }));
    }

    TEST_CASE("InvalidCameraFallsBackAndEmptyQueueDisablesTheGrid") {
        cluster_fixture fixture;
        fixture.cluster_view.has_inverse = 0;
        point_light_clusters clusters;
        const std::array lights{point_light_image{.position_radius = {1, 0, -1.5F, 0.25F}}};
        clusters.build(lights, fixture.view, fixture.cluster_view);
        CHECK(clusters.depth() == point_cluster_grid::disabled_depth);
        CHECK(clusters.diagnostics().projection == KHAOZ_RENDER_POINT_CLUSTER_INVALID);
        CHECK(clusters.diagnostics().overflowed_cluster_count == point_light_clusters::count);
        REQUIRE(clusters.image().size() == point_light_clusters::count);
        CHECK(std::ranges::all_of(clusters.image(), [](uint32_t header) { return header == 255; }));

        clusters.build({}, fixture.view, fixture.cluster_view);
        CHECK(clusters.diagnostics().submitted_light_count == 0);
        CHECK(clusters.diagnostics().overflowed_cluster_count == 0);
        CHECK(clusters.depth() == point_cluster_grid::disabled_depth);
        CHECK(clusters.image().empty());
    }
}
