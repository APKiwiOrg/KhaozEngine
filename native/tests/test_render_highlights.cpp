#include "render/frame_packet.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <iterator>
#include <span>

namespace {

using namespace khaoz::render;

constexpr frame_vec3 origin{64.0F, 0.5F, -32.0F};

std::array<float, 16> matrix_from(float first) {
    std::array<float, 16> matrix{};
    std::ranges::generate(matrix, [next = first]() mutable { return next++; });
    return matrix;
}

std::array<float, 16> relative(std::array<float, 16> world) {
    for (std::size_t axis = 0; axis < origin.size(); ++axis)
        world[12 + axis] -= origin[axis];
    return world;
}

} // namespace

TEST_SUITE("RenderHighlights") {
    TEST_CASE("AHullKeepsTheSlotOfItsQueuePlaceRelativeToTheRenderOrigin") {
        std::array<khaoz_render_silhouette, 3> rows{};
        for (uint32_t index = 0; index < rows.size(); ++index) {
            auto& row = rows[index];
            row.mesh_key = 7 + index;
            std::ranges::copy(matrix_from(static_cast<float>(index)), std::begin(row.transform));
            std::ranges::copy(std::array{0.1F, 0.2F, 0.3F, static_cast<float>(index)}, std::begin(row.color));
            row.width = 0.25F * static_cast<float>(index + 1);
        }
        const auto raster = matrix_from(500.0F);
        silhouette_images images;
        images.pack(std::as_bytes(std::span{rows}), raster, origin);
        CHECK(std::ranges::equal(images.meshes, std::array<uint64_t, 3>{7, 8, 9}));
        REQUIRE(images.slots.size() == rows.size());
        for (uint32_t index = 0; index < rows.size(); ++index) {
            CAPTURE(index);
            const auto& slot = images.slots[index];
            CHECK(slot.view_projection == raster);
            CHECK(slot.world == relative(matrix_from(static_cast<float>(index))));
            CHECK(slot.color == frame_vec4{0.1F, 0.2F, 0.3F, static_cast<float>(index)});
            CHECK(slot.params == frame_vec4{0.25F * static_cast<float>(index + 1)});
            CHECK(slot.interior_window == frame_vec4{});
            CHECK(slot.interior_heights == frame_vec4{});
        }
        images.pack({}, raster, origin);
        CHECK(images.slots.empty());
        CHECK(images.meshes.empty());
    }

    TEST_CASE("AHighlightFeatureNeedsRowsToDraw") {
        constexpr auto refusal = [](const frame_packet& packet) {
            prepared_frame frame;
            packet.pack(frame, KHAOZ_GPU_BACKEND_VULKAN);
            return frame.first_unported_feature();
        };
        frame_packet packet;
        packet.required_features = UINT64_C(1) << (KHAOZ_RENDER_FEATURE_SILHOUETTES - 1);
        CHECK(refusal(packet) == KHAOZ_RENDER_FEATURE_SILHOUETTES);
        const khaoz_render_silhouette hull{};
        packet.silhouettes = std::as_bytes(std::span{&hull, 1});
        CHECK(refusal(packet) == 0);
    }
}
