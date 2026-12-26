#include "render/frame_packet.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <iterator>
#include <memory>
#include <optional>
#include <span>

namespace {

using namespace khaoz::render;

constexpr frame_vec3 origin{64.0F, 0.5F, -32.0F};
constexpr uint32_t skin_bones = 2;
// At file scope, because MSVC finds no constant of a function in a default initializer of its local struct.
constexpr uint32_t crowded_rows = 4096;
constexpr interior_cut_image interior{.field = 5, .window = {1, 2, 3, 4}, .heights = {5, 6}};
constexpr std::array<khaoz_render_bone_matrix, skin_bones> bones{};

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

khaoz_render_outline_part part_of(uint64_t mesh, khaoz_render_outline_part_kind kind = KHAOZ_RENDER_OUTLINE_RIGID) {
    khaoz_render_outline_part part{};
    part.mesh_key = mesh;
    part.kind = static_cast<uint32_t>(kind);
    part.bone_count = kind == KHAOZ_RENDER_OUTLINE_SKINNED ? skin_bones : 0;
    std::ranges::copy(matrix_from(static_cast<float>(mesh)), std::begin(part.transform));
    return part;
}

khaoz_render_outline_group group_of(uint32_t first, uint32_t count,
                                    khaoz_render_outline_occlusion occlusion = KHAOZ_RENDER_OUTLINE_SCENE_DEPTH) {
    khaoz_render_outline_group group{};
    group.width = 2.5F;
    group.first_part = first;
    group.part_count = count;
    group.occlusion = static_cast<uint32_t>(occlusion);
    return group;
}

constexpr uint64_t opaque_mesh = 7;
constexpr uint64_t cutout_mesh = 8;
constexpr uint64_t live_skin = 9;
constexpr uint64_t gone = 99;

frame_packet outlined(std::span<const khaoz_render_outline_group> groups,
                      std::span<const khaoz_render_outline_part> parts) {
    frame_packet packet;
    packet.outline_groups = std::as_bytes(groups);
    packet.outline_parts = std::as_bytes(parts);
    packet.outline_meshes.resolve_cutoff = [](const void*, uint64_t key) noexcept {
        return key == opaque_mesh ? std::optional{0.0F} : key == cutout_mesh ? std::optional{0.5F} : std::nullopt;
    };
    packet.outline_meshes.skins.resolve = [](const void*, uint64_t key) noexcept {
        return key == live_skin ? std::optional{skinned_mesh_facts{skin_bones, 0.25F, {}}} : std::nullopt;
    };
    packet.outline_bones = std::as_bytes(std::span{bones});
    std::ranges::copy(origin, std::begin(packet.view.render_origin));
    packet.view.internal_width = 320;
    packet.view.internal_height = 180;
    packet.view.display_width = 640;
    packet.view.display_height = 400;
    return packet;
}

khaoz_render_feature refusal_of(const frame_packet& packet) {
    prepared_frame frame;
    packet.pack(frame, KHAOZ_GPU_BACKEND_VULKAN);
    return static_cast<khaoz_render_feature>(frame.first_unported_feature());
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
        rows[1].flags = KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS;
        const auto raster = matrix_from(500.0F);
        silhouette_images images;
        images.pack(std::as_bytes(std::span{rows}), raster, origin, interior);
        CHECK(std::ranges::equal(images.meshes, std::array<uint64_t, 3>{7, 8, 9}));
        REQUIRE(images.slots.size() == rows.size());
        for (uint32_t index = 0; index < rows.size(); ++index) {
            CAPTURE(index);
            const auto& slot = images.slots[index];
            CHECK(slot.view_projection == raster);
            CHECK(slot.world == relative(matrix_from(static_cast<float>(index))));
            CHECK(slot.color == frame_vec4{0.1F, 0.2F, 0.3F, static_cast<float>(index)});
            const bool cut = index == 1;
            CHECK(slot.params == frame_vec4{0.25F * static_cast<float>(index + 1), cut ? 1.0F : 0.0F});
            CHECK(slot.interior_window == (cut ? interior.window : frame_vec4{}));
            CHECK(slot.interior_heights == (cut ? interior.heights : frame_vec4{}));
        }
        images.pack({}, raster, origin, interior);
        CHECK(images.slots.empty());
        CHECK(images.meshes.empty());
    }

    TEST_CASE("OnlyThePartsAndGroupsThatDrawTakeAPlace") {
        std::array parts{part_of(opaque_mesh), part_of(gone),        part_of(opaque_mesh), part_of(cutout_mesh),
                         part_of(gone),        part_of(cutout_mesh), part_of(opaque_mesh)};
        parts[2].dissolve = 1.0F;
        parts[3].dissolve = 0.25F;
        parts[3].dissolve_complement = 1.0F;
        parts[5].dissolve_complement = 1.0F;
        parts[6].flags = KHAOZ_RENDER_RIGID_ANCHORED | KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS;
        parts[6].anchor_x = INT64_C(1) << 40;
        const std::array groups{group_of(0, 4), group_of(4, 2), group_of(6, 1, KHAOZ_RENDER_OUTLINE_NOT_OCCLUDED)};
        auto packet = outlined(groups, parts);
        packet.view.render_origin[0] = 0x1p40F;
        const auto projection = matrix_from(500.0F);
        outline_images images;
        images.pack(packet, interior, projection, false);

        CHECK(std::ranges::equal(images.parts, std::array{opaque_mesh, cutout_mesh, opaque_mesh}, {},
                                 &outline_part::mesh_key));
        REQUIRE(images.groups.size() == 2);
        CHECK(images.composites.size() == 2);
        CHECK(std::array{images.groups[0].first, images.groups[0].count} == std::array{0U, 2U});
        CHECK(std::array{images.groups[1].first, images.groups[1].count} == std::array{2U, 1U});
        CHECK(images.groups[0].occluded);
        CHECK_FALSE(images.groups[1].occluded);
        REQUIRE(images.slots.size() == 3);
        CHECK(images.slots[0].view_projection == projection);
        CHECK(images.slots[0].params == frame_vec4{});
        CHECK(images.slots[1].params == frame_vec4{0.5F, 0.25F, 1.0F, 0.0F});
        CHECK(images.slots[1].world[13] == parts[3].transform[13] - origin[1]);
        // The anchor and the origin cancel before the part's own place is added, so a far part keeps its bits.
        CHECK(images.slots[2].world[12] == parts[6].transform[12]);
        CHECK(images.slots[2].render_origin == frame_vec4{0x1p40F, origin[1], origin[2], 0.0F});
        CHECK(images.slots[1].interior_window == frame_vec4{});
        CHECK(images.slots[1].interior_heights == frame_vec4{});
        CHECK(images.slots[2].params == frame_vec4{0.0F, 0.0F, 0.0F, 1.0F});
        CHECK(images.slots[2].interior_window == interior.window);
        CHECK(images.slots[2].interior_heights == interior.heights);
        images.drop_interior_cut();
        CHECK(images.slots[2].interior_window == frame_vec4{});
        CHECK(images.slots[2].interior_heights == frame_vec4{});
    }

    TEST_CASE("ACompositeMeasuresTheBorderInDisplayPixels") {
        const std::array parts{part_of(opaque_mesh)};
        std::array groups{group_of(0, 1)};
        std::ranges::copy(std::array{0.1F, 0.2F, 0.3F, 0.4F}, std::begin(groups[0].color));
        groups[0].internal_to_display_log2 = 0.75F;
        auto packet = outlined(groups, parts);
        packet.post.clear_color[0] = 0.125F;
        const auto composite = [&](bool mipped) {
            outline_images images;
            images.pack(packet, {}, matrix_from(0.0F), mipped);
            return images.composites.at(0);
        };
        CHECK(composite(false).color == frame_vec4{0.1F, 0.2F, 0.3F, 0.4F});
        CHECK(composite(false).params == frame_vec4{1.0F / 640.0F, 1.0F / 400.0F, 2.5F, 0.125F});
        CHECK(composite(false).mode == frame_vec4{0.0F, 400.0F / 180.0F - 1.0F, 0.0F, 0.0F});
        CHECK(composite(true).mode[2] == 0.75F);
        groups[0].internal_to_display_log2 = -1.0F;
        groups[0].occlusion = KHAOZ_RENDER_OUTLINE_NOT_OCCLUDED;
        packet.quality.pixelated = 1;
        CHECK(composite(true).mode == frame_vec4{1.0F, 0.0F, 0.0F, 1.0F});
    }

    TEST_CASE("AGroupNamesPartsThePacketCarries") {
        struct outline_packet {
            khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(outline_packet), 3};
            std::array<khaoz_render_packet_block, 3> blocks{{
                {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(outline_packet, view), sizeof(view), 1, sizeof(view), 0},
                {KHAOZ_RENDER_BLOCK_OUTLINE_GROUPS, offsetof(outline_packet, groups), sizeof(groups), 2,
                 sizeof(khaoz_render_outline_group), 0},
                {KHAOZ_RENDER_BLOCK_OUTLINE_PARTS, offsetof(outline_packet, parts), sizeof(parts), 3,
                 sizeof(khaoz_render_outline_part), 0},
            }};
            khaoz_render_frame_view view{};
            std::array<khaoz_render_outline_group, 2> groups{group_of(0, 1), group_of(1, 2)};
            std::array<khaoz_render_outline_part, 3> parts{};
        } packet;
        frame_packet decoded;
        khaoz_render_refusal refusal{};
        REQUIRE(read_frame_packet(&packet, sizeof(packet), decoded, refusal));

        const auto refuses = [&](uint64_t carried, uint64_t end) {
            refusal = {};
            CHECK_FALSE(read_frame_packet(&packet, sizeof(packet), decoded, refusal));
            CHECK(refusal.reason == KHAOZ_RENDER_REASON_OUTLINE_PART_RANGE);
            CHECK(refusal.block_kind == KHAOZ_RENDER_BLOCK_OUTLINE_GROUPS);
            CHECK(refusal.block_index == 1);
            CHECK(refusal.descriptor_value == 1);
            CHECK(refusal.expected == carried);
            CHECK(refusal.actual == end);
        };
        packet.groups[1].part_count = 3;
        refuses(3, 4);
        packet.groups[1].first_part = UINT32_MAX;
        refuses(3, uint64_t{UINT32_MAX} + 3);
        packet.groups[0].part_count = 0;
        packet.groups[1] = group_of(0, 1);
        packet.header.block_count = 2;
        refuses(0, 1);
    }

    TEST_CASE("GroupsThatShareTheirPartsFitOneBufferOfSlots") {
        struct outline_packet {
            khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(outline_packet), 3};
            std::array<khaoz_render_packet_block, 3> blocks{{
                {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(outline_packet, view), sizeof(view), 1, sizeof(view), 0},
                {KHAOZ_RENDER_BLOCK_OUTLINE_GROUPS, offsetof(outline_packet, groups), sizeof(groups), crowded_rows,
                 sizeof(khaoz_render_outline_group), 0},
                {KHAOZ_RENDER_BLOCK_OUTLINE_PARTS, offsetof(outline_packet, parts), sizeof(parts), crowded_rows,
                 sizeof(khaoz_render_outline_part), 0},
            }};
            khaoz_render_frame_view view{};
            std::array<khaoz_render_outline_group, crowded_rows> groups{};
            std::array<khaoz_render_outline_part, crowded_rows> parts{};
        };
        const auto packet = std::make_unique<outline_packet>();
        packet->groups.fill(group_of(0, crowded_rows));
        frame_packet decoded;
        khaoz_render_refusal refusal{};
        // 4096 times 4096 slots of 256 bytes are one more than a 32-bit size names.
        CHECK_FALSE(read_frame_packet(packet.get(), sizeof(outline_packet), decoded, refusal));
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_BLOCK_COUNT);
        CHECK(refusal.block_kind == KHAOZ_RENDER_BLOCK_OUTLINE_GROUPS);
        CHECK(refusal.descriptor_value == crowded_rows - 1);
        CHECK(refusal.expected == crowded_rows - 1);
        CHECK(refusal.actual == crowded_rows);
        packet->groups.back().part_count = crowded_rows - 1;
        CHECK(read_frame_packet(packet.get(), sizeof(outline_packet), decoded, refusal));
    }

    TEST_CASE("AHighlightFeatureNeedsRowsToDraw") {
        frame_packet packet;
        packet.required_features = UINT64_C(1) << (KHAOZ_RENDER_FEATURE_SILHOUETTES - 1U);
        CHECK(refusal_of(packet) == KHAOZ_RENDER_FEATURE_SILHOUETTES);
        const khaoz_render_silhouette hull{};
        packet.silhouettes = std::as_bytes(std::span{&hull, 1});
        CHECK(refusal_of(packet) == 0);
        packet.required_features = UINT64_C(1) << (KHAOZ_RENDER_FEATURE_TARGET_OUTLINES - 1U);
        CHECK(refusal_of(packet) == KHAOZ_RENDER_FEATURE_TARGET_OUTLINES);
    }

    TEST_CASE("OnlyAKindOrAnOcclusionWithoutANameLeavesAnOutlineUnported") {
        std::array parts{part_of(opaque_mesh), part_of(live_skin, KHAOZ_RENDER_OUTLINE_SKINNED)};
        std::array groups{group_of(0, 2)};
        CHECK(refusal_of(outlined(groups, parts)) == 0);
        parts[1].kind = KHAOZ_RENDER_OUTLINE_SKINNED + 1U;
        CHECK(refusal_of(outlined(groups, parts)) == KHAOZ_RENDER_FEATURE_TARGET_OUTLINES);
        parts[1] = part_of(live_skin, KHAOZ_RENDER_OUTLINE_SKINNED);
        groups[0].occlusion = KHAOZ_RENDER_OUTLINE_NOT_OCCLUDED + 1U;
        CHECK(refusal_of(outlined(groups, parts)) == KHAOZ_RENDER_FEATURE_TARGET_OUTLINES);
    }
}
